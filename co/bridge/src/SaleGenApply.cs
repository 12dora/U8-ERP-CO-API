using System;
using System.Collections.Generic;

namespace U8Co
{
    // 退货申请单新增（vouchers/create，type=sale_return_apply）：每行参照一条已审核、未关闭的蓝字发货单行。
    // 销售 CO VT 34、卡片 SA31：GetDefaultVoucherDom 取模板，表头照第一条发货行所在发货单的参照视图（Sales_FHD_T）抄，
    // 表体照发货行参照视图（Sales_FHD_W）抄，数量写负数、金额按比例缩放（负）后单行 BodyCheck，挂原发货行（iDLsID、cDLCode、
    // iCorID，同 U8 申请单 iCorID = iDLsID），订单行由视图带过来。Save 由 U8 自行提交（ReturnsApplyTran）：调用前重查来源与
    // 可申请数量，GetVoucherNO 取号、Save(头, 体, (short)0, "")，之后核对新单行数与负数量合计（不符 504）。所有行须同一客户、同一币种。
    internal static partial class SaleGen
    {
        const string AppSrcSql = "select h.DLID, h.cDLCode, h.cCusCode, h.cexch_name, h.cVerifier, h.cCloser, h.cVouchType, "
            + "h.bReturnFlag, h.bFirst, d.cSCloser from DispatchLists d inner join DispatchList h on h.DLID=d.DLID where d.iDLsID=?";
        const string AppReasonSql = "select top 1 cReasonCode from Reason where cReasonCode=?";
        const string AppSavedSql = "select count(*) as n, sum(case when iQuantity >= 0 then 1 else 0 end) as pos, "
            + "convert(varchar(40), isnull(sum(-iQuantity),0)) as back from SA_ReturnsApplyDetail where ID=?";
        internal const string AppHeadSkip = SaStamp.Cols + ",id,dlid,ccode,cdlcode,ufts,cmaker,cverifier,dverifydate,ivtid,ddate,"
            + "editprop,cmemo,ccloser,iswfcontrolled,iverifystate,ireturncount,icreditstate,iprintcount,csysbarcode,"
            + "ccurrentauditor,iflowid,cvouchtype,breturnflag,bfirst,sbvid,csbvcode,csocode";
        const string AppLineSkip = "autoid,id,dlid,editprop,ufts,corufts,cbsysbarcode,cscloser,fretqty,fretsum,isaleoutid,"
            + "isaleoutrowno,csaleoutcode,cverifymemo,icorid,irowno,ccode,cdlcode,idlsid,creasoncode,cmemo,cbodymemo";

        internal static ApiResult CreateApply(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, object[] lines)
        {
            Dictionary<string, object> fields = head ?? new Dictionary<string, object>();
            List<ApplyPlanLine> plan = PlanApply(ctx.Conn, lines ?? new object[0]);
            object srcHead = null;
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            string code;
            int id;
            try
            {
                srcHead = LoadRef(ctx.Conn, InvRefHead, plan[0].DlId, "参照视图没有该发货单");
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, ReturnsApplyRead.SaVt, out sys, out co);
                SoDom.Templates(co, ctx.Conn, ReturnsApplyRead.Card, ctx.Item, doms);
                FillAppHead(ctx, sys, doms, srcHead, fields);
                DropAll(doms[1]);
                for (int i = 0; i < plan.Count; i++)
                {
                    FillAppLine(ctx, co, doms, plan[i]);
                }
                id = SaveApply(ctx, co, doms, plan, out code);
            }
            finally
            {
                ComUtil.Final(srcHead);
                SaSession.Release(sys, co, doms);
            }
            return ReturnsApply.Saved(ctx, kind, id, code);
        }

        static List<ApplyPlanLine> PlanApply(object conn, object[] lines)
        {
            List<ApplyPlanLine> plan = new List<ApplyPlanLine>();
            string party = null;
            for (int i = 0; i < lines.Length; i++)
            {
                ApplyPlanLine line = PlanAppLine(conn, (Dictionary<string, object>)lines[i], i);
                party = RequireSameParty(party, line.Party);
                line.RowNo = i + 1;
                ReturnsApplyDom.RequireRoom(conn, line.LineId, null, line.Qty);
                plan.Add(line);
            }
            return plan;
        }

        // 一条参照发货单行的申请行（新增、修改加行共用）：来源通过门槛、原因码存在；可申请数量由调用方核对。
        internal static ApplyPlanLine PlanAppLine(object conn, Dictionary<string, object> map, int at)
        {
            int lineId = ReturnsApplyReq.IdOf(map, "source_line_id", at);
            Dictionary<string, object> src = Rows.One(conn, AppSrcSql, new object[] { lineId });
            if (src == null)
            {
                throw BridgeException.BadField("lines." + at + ".source_line_id", "明细行不存在");
            }
            RequireAppSource(src);
            ApplyPlanLine line = new ApplyPlanLine();
            line.At = at;
            line.LineId = lineId;
            line.Party = CoRows.Col(src, "cCusCode") + "|" + CoRows.Col(src, "cexch_name");
            line.DlId = CoRows.AsId(CoRows.Col(src, "DLID"));
            line.DlCode = CoRows.Col(src, "cDLCode");
            line.Qty = ReturnsApplyReq.Qty(map, "quantity", at);
            line.Fields = map;
            RequireReason(conn, TextOf(map, "creasoncode"), at);
            return line;
        }

        // 一张申请单上的行同一客户、同一币种；party 为 null 时以本行为准。
        internal static string RequireSameParty(string party, string next)
        {
            if (party != null && !Same(party, next))
            {
                throw new BridgeException(400, "bad_request", "参照的发货单行必须是同一客户、同一币种");
            }
            return next;
        }

        // 调用前重查来源发货单行（表头、行仍已审核、未关闭）。
        internal static void RequireAppSourceOpen(object conn, int lineId)
        {
            Dictionary<string, object> src = Rows.One(conn, AppSrcSql, new object[] { lineId });
            if (src == null)
            {
                throw new BridgeException(409, "state_mismatch", "原发货单行不存在");
            }
            RequireAppSource(src);
        }

        // 来源：蓝字（bReturnFlag=0、cVouchType 05）、非期初、已审核、整单和行都未关闭。
        static void RequireAppSource(Dictionary<string, object> src)
        {
            if (CoRows.FlagOf(src, "bReturnFlag") || CoRows.Col(src, "cVouchType") != "05")
            {
                throw new BridgeException(400, "bad_request", "仅支持参照蓝字发货单");
            }
            if (CoRows.FlagOf(src, "bFirst"))
            {
                throw new BridgeException(400, "bad_request", "不支持期初发货单");
            }
            if (CoRows.Col(src, "cVerifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (CoRows.Col(src, "cCloser").Length > 0 || CoRows.Col(src, "cSCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
        }

        static void RequireReason(object conn, string code, int index)
        {
            if (code.Length > 0 && Rows.Scalar(conn, AppReasonSql, new object[] { code }) == null)
            {
                throw BridgeException.BadField("lines." + index + ".creasoncode", "退货原因码不存在：" + code);
            }
        }

        static void FillAppHead(WorkContext ctx, object sys, object[] doms, object srcHead, Dictionary<string, object> head)
        {
            DropExtra(doms[0]);
            object row = OneRow(doms[0]);
            List<object> srcRows = DomRows.RowsOf(srcHead);
            if (srcRows.Count < 1)
            {
                throw new BridgeException(409, "state_mismatch", "参照视图没有该发货单");
            }
            DomRows.CopyInto(doms[0], row, srcRows[0], AppHeadSkip);
            List<string> schema = DomRows.Schema(doms[0]);
            // 表头主键属性必须在，值为空串。
            DomRows.Set(doms[0], row, "id", "", schema);
            DomRows.Set(doms[0], row, "ccode", "", schema);
            ApplyFields(doms[0], row, head, true);
            if (TextOf(head, "ddate").Length == 0)
            {
                DomRows.Set(doms[0], row, "ddate", LoginDate(ctx), schema);
            }
            DomRows.Set(doms[0], row, "editprop", "A", schema);
            DomRows.Set(doms[0], row, "cMaker", User(ctx), schema);
            SoSave.Stamp(ctx, sys, doms[0], ReturnsApplyRead.Card);
        }

        // 在表体末尾按发货行参照视图加一行（editprop=A）。
        internal static void FillAppLine(WorkContext ctx, object co, object[] doms, ApplyPlanLine line)
        {
            int index = DomRows.RowsOf(doms[1]).Count;
            object src = null;
            try
            {
                src = LoadRef(ctx.Conn, InvRefBody, line.LineId, "参照视图没有该发货单行");
                List<object> srcRows = DomRows.RowsOf(src);
                if (srcRows.Count < 1)
                {
                    throw new BridgeException(409, "state_mismatch", "参照视图没有该发货单行");
                }
                DomRows.AddRow(doms[1]);
                DomRows.CopyInto(doms[1], At(doms[1], index), srcRows[0], AppLineSkip);
                decimal full = Dec(DomRows.Get(srcRows[0], "iquantity"));
                List<string> schema = DomRows.Schema(doms[1]);
                ReturnsApplyDom.SetQty(doms[1], At(doms[1], index), line.Qty, full == 0m ? 0m : -line.Qty / full, schema);
                SaleTaxFlag.Keep(ctx, doms[1], At(doms[1], index), schema);
                ReturnsApplyDom.Recalc(ctx, co, doms, At(doms[1], index));
                PinAppLine(doms[1], At(doms[1], index), line, schema);
            }
            finally
            {
                ComUtil.Final(src);
            }
        }

        // 调用方字段（仓库、备注、原因码、自定义项）必须在模板 schema 里；再挂原发货行、行号、editprop=A。
        static void PinAppLine(object body, object row, ApplyPlanLine line, List<string> schema)
        {
            foreach (string key in line.Fields.Keys)
            {
                if (!Meta(key) && !ReturnsApplyDom.Has(schema, key))
                {
                    throw BridgeException.BadField("lines." + line.At + "." + key, "未知字段 " + key);
                }
            }
            ApplyFields(body, row, line.Fields, false);
            string dl = Id(line.LineId);
            DomRows.Set(body, row, "idlsid", dl, schema);
            DomRows.Set(body, row, "icorid", dl, schema);
            DomRows.Set(body, row, "cdlcode", line.DlCode, schema);
            DomRows.Set(body, row, "irowno", Id(line.RowNo), schema);
            DomRows.Set(body, row, "editprop", "A", schema);
            if (DomRows.Get(row, "cwhcode").Trim().Length == 0)
            {
                throw BridgeException.BadField("lines." + line.At + ".cwhcode", "必须指定仓库");
            }
        }

        // Save 自行提交（ReturnsApplyTran）：调用前不加锁重查来源发货单（表头、行仍已审核、未关闭）和可申请数量（同一发货行的
        // 多行合计），GetVoucherNO 取号，Save；之后找新主键、核对行，失败一律 504（已提交，回滚不了）。
        static int SaveApply(WorkContext ctx, object co, object[] doms, List<ApplyPlanLine> plan, out string savedCode)
        {
            savedCode = "";
            RecheckApply(ctx.Conn, plan);
            // 预演停在取号之前：GetVoucherNO 会占用单据号。
            DryRun.Stop(ctx, ReturnsApplyTran.What + " Save");
            // GetVoucherNO 不给号时交给 Save（按 U8 的编号规则），保存后按主键回读单号。
            int max = SavedVoucher.MaxBefore(ctx.Conn, ReturnsApplyRead.KindName);
            string no = SoSave.VoucherNo(co, doms, ctx.Item, "cCode");
            if (no.Length > 0)
            {
                SoDom.SetAttr(doms[0], "cCode", no);
            }
            object[] args = ReturnsApplyTran.Save(ctx, co, doms, (short)0, "新增退货申请单 " + no);
            int id = 0;
            StockCall.AfterCheck(ctx, delegate(object conn)
            {
                SavedAsk saved = SavedVoucher.Confirm(ctx, ReturnsApplyRead.KindName, args[3], doms[0], max);
                id = saved.Id;
                no = saved.SavedCode;
                RequireAppSaved(conn, ctx.Item, id, plan);
            }, "退货申请单 " + no);
            savedCode = no;
            DocMark.Created(ctx.Conn, ReturnsApplyRead.KindName, id, no);
            return id;
        }

        // 调用前的重查（不能带锁：Save 自己开事务）。同一发货行的多行合计后比可申请数量。
        static void RecheckApply(object conn, List<ApplyPlanLine> plan)
        {
            Dictionary<int, decimal> sum = new Dictionary<int, decimal>();
            for (int i = 0; i < plan.Count; i++)
            {
                RequireAppSourceOpen(conn, plan[i].LineId);
                decimal had;
                sum.TryGetValue(plan[i].LineId, out had);
                sum[plan[i].LineId] = had + plan[i].Qty;
            }
            foreach (KeyValuePair<int, decimal> pair in sum)
            {
                ReturnsApplyDom.RequireRoom(conn, pair.Key, null, pair.Value);
            }
        }

        static void RequireAppSaved(object conn, WorkItem item, int id, List<ApplyPlanLine> plan)
        {
            Dictionary<string, object> row = Rows.One(conn, AppSavedSql, new object[] { id });
            decimal want = 0m;
            for (int i = 0; i < plan.Count; i++)
            {
                want = want + plan[i].Qty;
            }
            decimal n = row == null ? 0m : PuInv.Num(CoRows.Col(row, "n"));
            decimal pos = row == null ? 0m : PuInv.Num(CoRows.Col(row, "pos"));
            decimal back = row == null ? 0m : PuInv.Num(CoRows.Col(row, "back"));
            if (n == plan.Count && pos == 0m && StockUnits.QtySame(back, want))
            {
                return;
            }
            NoteBack(item, "退货申请单 " + Id(id) + " 行数 " + Num(n) + " 非负行 " + Num(pos) + " 数量合计 " + Num(back) + "/" + Num(want));
            throw new BridgeException(409, "u8_rejected", "U8 保存的退货申请单行与请求不一致");
        }

        internal sealed class ApplyPlanLine
        {
            internal int At;
            internal int RowNo;
            internal string Party;
            internal int LineId;
            internal int DlId;
            internal string DlCode;
            internal decimal Qty;
            internal Dictionary<string, object> Fields;
        }
    }
}
