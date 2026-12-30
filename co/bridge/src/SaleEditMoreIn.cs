using System.Collections.Generic;

namespace U8Co
{
    internal static partial class SaleEditMore
    {
        // 已审核发货单变更的表头日期、行数量，在调用方已开的事务里（销售出库单复合修改 StockEditSrcJoint）：闸门、读入、改 DOM、
        // Save 状态 2 和核对同 Change，不提交、不回读（由调用方提交后回读）。在事务里读入，DOM 的 ufts 是本事务里的最新值
        // （出库单修改回写发货行累计出库后发货单 ufts 会变，事务外读入的 DOM 保存时 U8 报「已经被其他操作人员修改」）。
        // head 只带要改的表头字段（复合修改只给 ddate，可为空表）；同 Change 经 Clean 校验。
        internal static void ChangeIn(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines,
            ChangeAsk ask)
        {
            SaleEditPlan plan = Prepare(ctx, kind, id, head ?? new Dictionary<string, object>(), lines, ask);
            if (plan.NoOp)
            {
                return;
            }
            DocMark.Upstream(ctx.Conn, kind, id);
            DocMark.Touched(kind, id);
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, plan.Vt, out sys, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                string err = SaSession.ReadSa(co, doms, id, ctx.Item);
                if (err.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", err);
                }
                CoRows.RequireHead(doms[0], kind.IdColumn, id);
                Apply(ctx, co, doms, plan);
                SaveIn(ctx, co, doms, plan);
            }
            finally
            {
                SaSession.Release(sys, co, doms);
            }
        }

        // 发货单修改 / 变更的空白 cunitid 等同未传（不清空、不触发修改）。
        internal static void DropBlankUnit(VoucherKind kind, Dictionary<string, object> fields)
        {
            object raw;
            if (kind != null && kind.Name == SalePins.Dispatch && fields != null
                && fields.TryGetValue("cunitid", out raw) && SoUnits.IsBlankUnit(raw))
            {
                fields.Remove("cunitid");
            }
        }

        // 发货单修改 / 变更的 cunitid 与行上现有单位相同时剥离：不标记行、不查换算率、不触发保存。
        internal static void DropSameUnit(VoucherKind kind, string currentUnit, Dictionary<string, object> fields)
        {
            object raw;
            if (kind != null && kind.Name == SalePins.Dispatch && fields != null
                && fields.TryGetValue("cunitid", out raw) && !SoUnits.UnitDiffers(Cell(raw), currentUnit))
            {
                fields.Remove("cunitid");
            }
        }

        static bool HasEffectiveRow(List<SaleEditRow> rows)
        {
            if (rows == null)
            {
                return false;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Deleted || rows[i].Added || rows[i].Touched)
                {
                    return true;
                }
            }
            return false;
        }

        // 剥离同单位覆盖等无效改动后，整张计划是否还剩实际要落库的变更。
        internal static bool HasEffectiveChange(SaleEditPlan plan)
        {
            if (plan == null)
            {
                return false;
            }
            bool head = plan.Head != null && plan.Head.Count > 0;
            bool pins = plan.Pins != null && plan.Pins.Items.Count > 0;
            return head || pins || CodeKeep.Active(plan.Keep) || HasEffectiveRow(plan.Rows);
        }
    }
}
