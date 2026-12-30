using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 保存与核对：CoTrans 里先 UPDLOCK 读来源累计数（SaleGen.EditBase），Save 状态 1（留在本事务里），
    // 提交前核对来源累计数按行数量差变化、本单的行数和数量与请求一致；不符回滚 409 u8_rejected，
    // U8 已自行提交时 StockCall.AfterCheck 改报 504。提交后的回读失败 504 outcome_unknown。
    internal static partial class SaleEditMore
    {
        static readonly string[] FreeCols = new string[] {
            "bFree1", "bFree2", "bFree3", "bFree4", "bFree5", "bFree6", "bFree7", "bFree8", "bFree9", "bFree10"
        };

        static void SaveEdit(WorkContext ctx, object co, object[] doms, SaleEditPlan plan)
        {
            bool open = false;
            try
            {
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                SaveIn(ctx, co, doms, plan);
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(ctx.Conn, ctx.Item, open);
                throw;
            }
        }

        // 事务已由调用方打开（SaveEdit，或销售出库单复合修改 StockEditSrcJoint）：基线、Save、扩展项、核对都在里面，
        // 不提交；异常照抛，由开事务的一方回滚。
        static void SaveIn(WorkContext ctx, object co, object[] doms, SaleEditPlan plan)
        {
            SaleEditBack back = SaleGen.EditBase(ctx.Conn, plan);
            RecheckAdds(plan, back);
            RecheckRoom(ctx.Conn, plan, back);
            SaleOutLink.OutEditSnap outSnap = SaleOutLink.CaptureEdit(ctx.Conn, plan);
            // 改单号：事务里锁住该单号再查一次占用（CodeKeep）。
            CodeKeep.Lock(ctx.Conn, plan.Keep);
            // 变更（已审核发货单）用 VoucherState 2，修改用 1（实测：已审核单据状态 1 被拒）。
            short state = plan.Change != null ? (short)2 : (short)1;
            object[] args = new object[] { doms[0], doms[1], state, "" };
            object ret = ComUtil.CallRef(co, "Save", args, new int[] { 3 });
            ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
            string msg = ret == null ? "" : Convert.ToString(ret);
            CoRows.Note(ctx.Item, "Save " + msg);
            if (msg.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", msg);
            }
            WorkItem item = ctx.Item;
            StockCall.AfterCheck(ctx, delegate(object conn)
            {
                CodeKeep.Verify(conn, item, plan.Keep);
                SaleGen.EditCheck(conn, item, back);
                RequireLines(conn, item, plan);
                // 发货单表头扩展自定义项与表体 cunitid：Save 之后、提交之前同一事务里补写并回读，不符 409 回滚（预演随事务回滚）。
                BindAddedPinKeys(plan);
                SalePins.Settle(conn, item, plan.Pins, plan.Id, plan.Code);
                SaleOutLink.VerifyEdit(conn, item, plan, outSnap);
                RequireAmounts(conn, item, plan);
                if (plan.Change != null)
                {
                    VoucherChangeGate.RequireKept(conn, plan.Kind, plan.Id);
                }
            }, plan.Kind.Title + " " + (CodeKeep.Active(plan.Keep) ? plan.Keep.Code : plan.Code));
        }

        static void BindAddedPinKeys(SaleEditPlan plan)
        {
            if (plan.Pins == null || plan.Rows == null)
            {
                return;
            }
            Dictionary<string, int> byPath = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                if (row.Added && row.SavedLineId > 0)
                {
                    byPath[FieldPath.Join(FieldPath.Item("lines", row.At), "cunitid")] = row.SavedLineId;
                }
            }
            plan.Pins.BindKeysByPath(byPath);
        }

        // 本单：删掉的行不在了，其余行的数量等于请求（没改的等于原值），新增行一行对一行找得到，行数对得上
        // （原有行 − 删除 + 新增）。
        static void RequireLines(object conn, WorkItem item, SaleEditPlan plan)
        {
            List<Dictionary<string, object>> now = LineCap.QueryLines(conn, plan.Invoice ? InvLinesSql : DispLinesSql,
                new object[] { plan.Id });
            Dictionary<int, decimal> got = new Dictionary<int, decimal>();
            for (int i = 0; i < now.Count; i++)
            {
                got[CoRows.AsId(CoRows.Col(now[i], "id"))] = PuInv.Num(CoRows.Col(now[i], "q"));
            }
            int want = 0;
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                if (!row.Deleted)
                {
                    want = want + 1;
                }
                if (!row.Added)
                {
                    RequireOld(item, row, got);
                }
            }
            RequireAdded(item, plan, now);
            RequireBlueLinks(item, plan, now);
            if (got.Count != want)
            {
                CoRows.Note(item, "回写核对 本单行数 " + got.Count.ToString(CultureInfo.InvariantCulture)
                    + "/" + want.ToString(CultureInfo.InvariantCulture));
                throw new BridgeException(409, "u8_rejected", "U8 保存的明细与请求不一致");
            }
        }

        static void RequireOld(WorkItem item, SaleEditRow row, Dictionary<int, decimal> got)
        {
            decimal qty;
            bool has = got.TryGetValue(row.LineId, out qty);
            if (row.Deleted ? has : (!has || Math.Abs(qty - row.New) > 0.000001m))
            {
                LinesFail(item, row, has ? Num(qty) : "无");
            }
        }

        static void LinesFail(WorkItem item, SaleEditRow row, string actual)
        {
            CoRows.Note(item, "回写核对 本单行" + row.LineId.ToString(CultureInfo.InvariantCulture)
                + " 数量 " + Num(row.Old) + "→" + actual + " 应为 " + (row.Deleted ? "删除" : Num(row.New)));
            throw new BridgeException(409, "u8_rejected", "U8 保存的明细与请求不一致");
        }

        // 发货单表体的自由项只收存货启用了的（Inventory.bFreeN）。
        static void CheckFree(object conn, SaleEditPlan plan)
        {
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                if (row.Fields == null)
                {
                    continue;
                }
                foreach (string key in row.Fields.Keys)
                {
                    if (ArapReq.Span(key, "cfree", 1, 10))
                    {
                        RequireFree(conn, row.Inv, int.Parse(key.Substring(5), CultureInfo.InvariantCulture));
                    }
                }
            }
        }

        static void RequireFree(object conn, string inv, int n)
        {
            string sql = "select convert(varchar(5), isnull(" + FreeCols[n - 1] + ",0)) from Inventory where cInvCode=?";
            if (!Values.Flag(Rows.Scalar(conn, sql, new object[] { inv })))
            {
                throw new BridgeException(400, "bad_request",
                    "存货 " + inv + " 未启用自由项 cfree" + n.ToString(CultureInfo.InvariantCulture));
            }
        }

        // CommitSeen 之后回读失败不能报成普通错误，调用方会以为没改而重投。
        static ApiResult AfterSave(WorkContext ctx, VoucherKind kind, int id, string code)
        {
            try
            {
                return EditMsg.Saved(ctx, kind, id, null, 0);
            }
            catch (Exception ex)
            {
                string no = code == null ? "" : code.Trim();
                throw EditMsg.Lost(ctx, ex, "已保存但回读失败，单号 " + no
                    + "，标识 " + id.ToString(CultureInfo.InvariantCulture));
            }
        }
    }
}
