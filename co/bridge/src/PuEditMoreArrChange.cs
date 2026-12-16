using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 已审核蓝字到货单变更（vouchers/change，type=arrival）：
    // 复用 PuEditMore 的字段、重算、同来源增行和订单回写核对，设置 m_bAlterPO=true 与表头 cchanger；
    // U8 实测不拦截低于下游数量（已入库 / 已退货 / 已拒收），因此事务内 UPDLOCK 锁定 PU_ArrivalVouchs 校验数量下限，
    // 保存后再次核对实际落库数量、PO_Podetails.iArrQTY/fPoArrQuantity/iArrMoney 与 cVerifier/cChanger 保持。
    internal static partial class PuArr
    {
        const string ArrFloorSql = "select Autoid as id, isnull(ivouchrowno,0) as no, convert(varchar(40), isnull(iQuantity,0)) as q, "
            + "convert(varchar(40), isnull(fValidInQuan,0)) as vin, convert(varchar(40), isnull(fInValidInQuan,0)) as ivin, "
            + "convert(varchar(40), isnull(fRetQuantity,0)) as ret, convert(varchar(40), isnull(fRefuseQuantity,0)) as ref "
            + "from PU_ArrivalVouchs with (updlock, holdlock) where ID=?";
        const string ArrSavedSql = "select Autoid as id, convert(varchar(40), isnull(iQuantity,0)) as q from PU_ArrivalVouchs where ID=?";

        internal static ApiResult EditChange(WorkContext ctx, VoucherKind kind, int id, PuEditReq req,
            object[] rawLines, ChangeAsk ask)
        {
            Dictionary<string, object> row = CoRows.HeadRow(ctx.Conn, kind, id);
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            string bill = CoRows.Col(row, "bill_type");
            if (bill.Length > 0 && bill != "0")
            {
                throw new BridgeException(400, "bad_request", "仅支持蓝字到货单");
            }
            GateArrivalChange(ctx, kind, id, row, rawLines);
            return RunArrivalChange(ctx, kind, id, req, ask);
        }

        static void GateArrivalChange(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> row, object[] rawLines)
        {
            PurchaseCo.RefuseFlow(ctx.Conn, kind, row);
            if (CoRows.Col(row, "closer").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            VoucherChangeGate.RequireVerified(row, false);
            string bus = Rows.Scalar(ctx.Conn, "select cBusType from PU_ArrivalVouch where ID=?", new object[] { id });
            if (bus == null || bus.Trim() != "普通采购")
            {
                throw new BridgeException(409, "state_mismatch", "只支持变更普通采购的单据");
            }
            VoucherChangeGate.RefuseClosedLines(ctx.Conn, kind, id, rawLines);
        }

        static ApiResult RunArrivalChange(WorkContext ctx, VoucherKind kind, int id, PuEditReq req, ChangeAsk ask)
        {
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                PuSession.UseStored(ctx, kind, id);
                PuInv.Open(ctx, 2, "0", out info, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                PurchaseCo.ReadPu(co, doms, id, ctx.Item);
                CoRows.RequireHead(doms[0], kind.IdColumn, id);
                PuEditMore.ApplyHead(ctx, doms[0], req.Head);
                VoucherChange.StampHead(ctx, doms[0], ask);
                Dictionary<int, decimal> added = new Dictionary<int, decimal>();
                PuEditShape shape = EditShape(doms[0], 1);
                shape.AddLines = delegate(object body, List<string> schema, int startNo)
                {
                    ArrAddRun run = new ArrAddRun();
                    run.Ctx = ctx;
                    run.ArrId = id;
                    run.Head = doms[0];
                    run.Body = body;
                    run.Req = req;
                    run.Schema = schema;
                    run.StartRowNo = startNo;
                    added = ApplyArrAdds(run);
                };
                Dictionary<int, decimal> drops = PuEditMore.ApplyLines(doms[1], req, shape);
                PuEditCheck arrCheck = ArrivedCheck(ctx, id, drops, added, doms[1]);
                PuEditCheck floorCheck = ArrFloorCheck(id, req);
                PuEditCheck keptCheck = ArrKeptCheck(kind, id);
                string label = "到货单变更（" + id.ToString(CultureInfo.InvariantCulture) + "）";
                PuEditCheck all = PuEditMore.Chain(label, null, floorCheck, arrCheck, keptCheck);
                PuEditMore.SaveTran(ctx, co, doms, id, all, true);
                return PuEditMore.AfterSaved(ctx, kind, id);
            }
            finally
            {
                ComUtil.Final(doms[1]);
                ComUtil.Final(doms[0]);
                ComUtil.Final(co);
                ComUtil.Final(info);
            }
        }

        static PuEditCheck ArrFloorCheck(int id, PuEditReq req)
        {
            Dictionary<int, ArrFloor> floors = null;
            PuEditCheck check = new PuEditCheck();
            check.Label = "到货单变更下游数量下限";
            check.Before = delegate(object conn)
            {
                floors = ReadArrFloors(conn, id);
                RefuseArrBelow(req.Lines, floors);
            };
            check.After = delegate(object conn)
            {
                RequireArrSavedFloors(conn, id, floors);
            };
            return check;
        }

        static PuEditCheck ArrKeptCheck(VoucherKind kind, int id)
        {
            PuEditCheck check = new PuEditCheck();
            check.Label = "到货单变更保持已审核";
            check.Before = delegate(object conn) { };
            check.After = delegate(object conn) { VoucherChangeGate.RequireKept(conn, kind, id); };
            return check;
        }

        static Dictionary<int, ArrFloor> ReadArrFloors(object conn, int id)
        {
            Dictionary<int, ArrFloor> map = new Dictionary<int, ArrFloor>();
            List<Dictionary<string, object>> rows = Rows.Query(conn, ArrFloorSql, new object[] { id }, LineCap.Max + 1);
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                ArrFloor f = new ArrFloor();
                f.No = CoRows.AsId(CoRows.Col(rows[i], "no"));
                f.Qty = PuInv.Num(CoRows.Col(rows[i], "q"));
                f.Min = ArrFloor.Sum(PuInv.Num(CoRows.Col(rows[i], "vin")), PuInv.Num(CoRows.Col(rows[i], "ivin")),
                    PuInv.Num(CoRows.Col(rows[i], "ret")), PuInv.Num(CoRows.Col(rows[i], "ref")));
                map[CoRows.AsId(CoRows.Col(rows[i], "id"))] = f;
            }
            return map;
        }

        // 保存前：删除有下游数量的行、请求数量低于下游数量下限 → 409 state_mismatch。
        internal static void RefuseArrBelow(List<PuEditLine> lines, Dictionary<int, ArrFloor> floors)
        {
            for (int i = 0; lines != null && i < lines.Count; i++)
            {
                ArrFloor f;
                if (lines[i].Op == "add" || !floors.TryGetValue(lines[i].Id, out f))
                {
                    continue;
                }
                if (lines[i].Op == "delete")
                {
                    if (f.Min > 0m)
                    {
                        throw new BridgeException(409, "state_mismatch", ArrFloor.DeleteMsg(f.No));
                    }
                    continue;
                }
                if (lines[i].HasQty && f.Below(lines[i].Qty))
                {
                    throw new BridgeException(409, "state_mismatch", ArrFloor.BelowMsg(f.No));
                }
            }
        }

        // 保存后：核对落库数量不低于下游下限、有下游的行未被删除。
        static void RequireArrSavedFloors(object conn, int id, Dictionary<int, ArrFloor> floors)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, ArrSavedSql, new object[] { id }, LineCap.Max + 1);
            HashSet<int> now = new HashSet<int>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                int lineId = CoRows.AsId(CoRows.Col(rows[i], "id"));
                now.Add(lineId);
                ArrFloor f;
                if (!floors.TryGetValue(lineId, out f))
                {
                    continue;
                }
                decimal qty = PuInv.Num(CoRows.Col(rows[i], "q"));
                if (qty != f.Qty && f.Below(qty))
                {
                    throw new BridgeException(409, "state_mismatch", ArrFloor.BelowMsg(f.No));
                }
            }
            foreach (KeyValuePair<int, ArrFloor> pair in floors)
            {
                if (!now.Contains(pair.Key) && pair.Value.Min > 0m)
                {
                    throw new BridgeException(409, "state_mismatch", ArrFloor.DeleteMsg(pair.Value.No));
                }
            }
        }
    }

    // 到货单行的下游数量下限：已入库（合格 + 不合格）+ 已退货 + 已拒收。
    internal sealed class ArrFloor
    {
        internal int No;
        internal decimal Qty;
        internal decimal Min;

        internal bool Below(decimal qty)
        {
            return Min > 0m && qty < Min;
        }

        internal static decimal Sum(decimal validIn, decimal invalidIn, decimal ret, decimal refuse)
        {
            return Math.Abs(validIn) + Math.Abs(invalidIn) + Math.Abs(ret) + Math.Abs(refuse);
        }

        internal static string BelowMsg(int no)
        {
            return "第 " + no.ToString(CultureInfo.InvariantCulture) + " 行数量不能小于已入库/已退货/已拒收数量";
        }

        internal static string DeleteMsg(int no)
        {
            return "第 " + no.ToString(CultureInfo.InvariantCulture) + " 行已有入库/退货/拒收，不能删除";
        }
    }
}
