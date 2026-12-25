using System;
using System.Collections.Generic;
using System.Data;

namespace U8Co
{
    // 生产订单子件增删改（vouchers/update，type=production_order，行上带 components）：走 U8 生产订单卡片子件页同一套 BF 保存
    // （MoOrderU8），没动的子件保留 AllocateId。只在请求带 components 时走这里，行字段和替代料的修改见 MoUpdate。步骤：
    // 1. 请求连接上读快照（MoUpdateSql.Load），按快照做计划和闸门（MoCompPlan），权限（修改规则 + 子件规则，已审核另要「变更」），
    //    存货、仓库、引用检查（MoCompSql）；
    // 2. 建 U8M 线程上下文（MoU8Ctx，登录子系统 MO），删除的子件先问 U8 有没有材料出库 / 领料申请（GetSTFlag / GetSTApplyFlag）；
    // 3. 装载整张订单（未审核 LoadData，已审核 LoadAuditData，每行并入子件和替代料），在数据集上改（MoCompDs），预演到此为止；
    // 4. 保存（未审核 HMOSaveWithDocNoPara，已审核 AuditdMoSave(1)），在 U8 的事务里提交，报错整体回滚；
    // 5. 新连接上回读核对（MoCompCheck）：不符 504 outcome_unknown；保存报错且库里没变 409 u8_rejected（IPC 503）。
    internal static class MoComp
    {
        public const string CompRule = "write:production_order:components";
        public const string AuditCompRule = "write:production_order:components_audited";
        public const string AuditChangeRule = "write:production_order:change_audited";

        public static ApiResult Run(WorkContext ctx, VoucherKind kind, int id, MoUpdateAsk ask)
        {
            PermContext perm = PermCheck.Of(ctx);
            PermCheck.RequireRule(perm, PermRegistry.ForKey(MoUpdate.UpdateRule));
            MoSnap before = MoUpdateSql.Load(ctx.Conn, id);
            if (before.Lines.Count == 0)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            MoUpdateSql.Digits(ctx.Conn, before);
            // 先定位，再查功能和数据权限（403 先于任何回显库里值的闸门），最后过闸门。
            MoCompRun run = MoCompPlan.Locate(ask, before);
            Perms(perm, run);
            MoCompPlan.Gate(run, before);
            MoCompSql.Check(ctx.Conn, run, ctx.Item.Date ?? "");
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "没有 U8 登录");
            }
            Exception lost;
            using (MoU8Ctx u8 = MoU8Ctx.Open(ctx.Session.Token))
            {
                MoOrderU8 bf = MoOrderU8.Bind(u8, ctx.Item);
                StGates(bf, run);
                DataSet ds = bf.Load(id, run.Audited);
                MoCompDs.Apply(ds, run, ctx.Item);
                DryInput(run);
                // 预演（校验模式）：数据集改完就停，不保存。
                DryRun.Stop(ctx, run.Audited ? "U8 BFMomProcess_AuditdMoSave" : "U8 BFMomProcess_HMOSaveWithDocNoPara");
                MoUpdateSubs.Capture(ctx.Conn, before);
                lost = bf.Save(ds, run.Audited);
            }
            MoSnap after = MoUpdate.Reread(ctx, id, before);
            MoCompCheck.Confirm(ctx, run, before, after, lost);
            return MoCompCheck.Result(kind, id, after, run);
        }

        // 数据权限：改动涉及的订单行（存货、部门、仓库）和每个子件（存货、原仓库和目标仓库），对象同生产订单。
        static void Perms(PermContext perm, MoCompRun run)
        {
            List<Dictionary<string, object>> rows = PermRows(run);
            MoDelete.CheckRows(perm, PermRegistry.ForKey(MoUpdate.UpdateRule), rows);
            Require(perm, run.Ops.ConvertAll<MoLineRow>(delegate(MoCompOp op) { return op.Line; }), true, rows);
        }

        // 生产订单修改在修改规则（MO02001M）之外的权限，行字段、替代料、子件共用：已审核行要「变更」（MO03002M）；comps 表示改子件或
        // 其替代料，未审核行另要子件修改（MO02001IM / MO03001IM），已审核行另要已审核子件修改（MO03002IM）。
        // 按行状态取（混合的两套都要，随后闸门拒绝）；rows 是受控对象，每条规则都查。
        internal static void Require(PermContext perm, List<MoLineRow> lines, bool comps, List<Dictionary<string, object>> rows)
        {
            bool audited = lines.Exists(delegate(MoLineRow line) { return line.Status == "3"; });
            bool open = lines.Exists(delegate(MoLineRow line) { return line.Status != "3"; });
            List<string> keys = new List<string>();
            if (comps && open)
            {
                keys.Add(CompRule);
            }
            if (comps && audited)
            {
                keys.Add(AuditCompRule);
            }
            if (audited)
            {
                keys.Add(AuditChangeRule);
            }
            for (int i = 0; i < keys.Count; i++)
            {
                PermRule rule = PermRegistry.ForKey(keys[i]);
                PermCheck.RequireRule(perm, rule);
                MoDelete.CheckRows(perm, rule, rows);
            }
        }

        static List<Dictionary<string, object>> PermRows(MoCompRun run)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            List<int> seen = new List<int>();
            for (int i = 0; i < run.Ops.Count; i++)
            {
                MoCompOp op = run.Ops[i];
                if (!seen.Contains(op.Line.MoDId))
                {
                    seen.Add(op.Line.MoDId);
                    rows.Add(op.Line.Row);
                }
                rows.Add(PermRow(op.InvCode, op.Wh));
                // 修改、删除：原仓库也要有权限（改仓库时原、新两个都查）。
                if (!op.IsAdd && !string.Equals(op.Before.Wh, op.Wh, StringComparison.OrdinalIgnoreCase))
                {
                    rows.Add(PermRow(op.InvCode, op.Before.Wh));
                }
            }
            return rows;
        }

        internal static Dictionary<string, object> PermRow(string inv, string wh)
        {
            Dictionary<string, object> comp = new Dictionary<string, object>();
            comp["InvCode"] = inv;
            comp["MDeptCode"] = "";
            comp["WhCode"] = wh;
            return comp;
        }

        // U8 卡片删除子件前的检查：有材料出库（GetSTFlag）或领料申请（GetSTApplyFlag）就不删。
        static void StGates(MoOrderU8 bf, MoCompRun run)
        {
            for (int i = 0; i < run.Ops.Count; i++)
            {
                MoCompOp op = run.Ops[i];
                if (!op.IsDelete)
                {
                    continue;
                }
                if (bf.StFlag(op.Before.AllocateId))
                {
                    throw new BridgeException(409, "state_mismatch", MoCompSql.OutText);
                }
                if (bf.StApplyFlag(op.Before.AllocateId))
                {
                    throw new BridgeException(409, "state_mismatch", MoCompSql.AppText);
                }
            }
        }

        // 预演 detail.input：分支和每项改动的目标值。
        static void DryInput(MoCompRun run)
        {
            if (!DryRun.Active)
            {
                return;
            }
            List<object> items = new List<object>();
            for (int i = 0; i < run.Ops.Count; i++)
            {
                MoCompOp op = run.Ops[i];
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["line_id"] = op.Line.MoDId;
                item["op"] = op.Edit.Op;
                item["allocate_id"] = op.IsAdd ? 0 : op.Before.AllocateId;
                item["sort_seq"] = op.SortSeq;
                item["inv_code"] = op.InvCode;
                item["qty"] = MoCreateSql.Dec(MoCompPlan.Dec(op.Qty));
                items.Add(item);
            }
            Dictionary<string, object> input = new Dictionary<string, object>();
            input["audited"] = run.Audited;
            input["components"] = items;
            DryRun.Set("input", input);
        }
    }
}
