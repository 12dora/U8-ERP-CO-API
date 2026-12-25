using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;

namespace U8Co
{
    // 生产订单修改（vouchers/update，type=production_order，id=MoId），登录子系统 MO，与 U8 生产订单卡片同一套组件（MoOrderU8）：
    // 装载整张订单 → 在 U8 业务对象上赋值（MoOrderBe，U8 当场检查）→ 保存（未审核 HMOSaveWithDocNoPara，已审核 AuditdMoSave，
    // 状态保持已审核），在 U8 的事务里提交，报错整体回滚。子件保留 AllocateId，数量和需求日期由 U8 重算。
    // 请求点到的行不能关闭、不是集合订单、不受审批流控制，且同为未审核或同为已审核；报检、入库、领料方面的限制由 U8 判断。
    // 保存后在新连接上回读核对（MoUpdateCheck），不符 504 outcome_unknown；保存报错且库里没变 409 u8_rejected（IPC 503）。
    // 行上带了 allocations（子件的替代料）时在同一个数据集上换，与行字段一次保存。
    // 行上带了 components（子件增删改）的请求交给 MoComp（同一套装载 / 保存）。见 docs/u8-notes.md「生产订单修改」。
    internal static class MoUpdate
    {
        public const string UpdateRule = "write:production_order:update";

        public static ApiResult Run(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines)
        {
            U8Resolve.Enter();
            try
            {
                return Core(ctx, kind, id, head, lines);
            }
            finally
            {
                U8Resolve.Leave();
            }
        }

        static ApiResult Core(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines)
        {
            if (kind == null || kind.Name != "production_order")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持修改");
            }
            MoUpdateAsk ask = MoUpdateReq.Parse(head, lines);
            if (ask.HasComps)
            {
                return MoComp.Run(ctx, kind, id, ask);
            }
            PermContext perm = PermCheck.Of(ctx);
            PermRule rule = PermRegistry.ForKey(UpdateRule);
            PermCheck.RequireRule(perm, rule);
            MoSnap before = MoUpdateSql.Load(ctx.Conn, id);
            if (before.Lines.Count == 0)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            MoDelete.CheckRows(perm, rule, RowsOf(before.Lines));
            Perms(perm, ask, before);
            MoUpdateSql.Digits(ctx.Conn, before);
            MoUpdateSubs.Capture(ctx.Conn, before);
            MoUpdateSubsReq.Resolve(ctx.Conn, ask, before, ctx.Item.Date ?? "");
            MoPlan plan = MoUpdatePlan.Build(ask, before);
            bool audited = MoUpdatePlan.Gate(plan);
            CheckRefs(ctx, perm, rule, plan);
            MoDry.UpdateInput(plan);
            if (!plan.Changed && !plan.SubsChanged)
            {
                DryRun.Stop(ctx, "无改动，不调用 U8");
                return MoUpdateCheck.Result(kind, id, before, plan);
            }
            Exception lost = Write(ctx, id, plan, audited);
            MoSnap after = Reread(ctx, id, before);
            if (lost != null && Untouched(before, after))
            {
                throw MoApi.Failed(lost);
            }
            Confirm(ctx, plan, before, after, lost);
            return MoUpdateCheck.Result(kind, id, after, plan);
        }

        // 请求点到的已审核行要「变更」权限；带 allocations 的行按子件修改查，对象另加子件（存货、仓库）和请求的替代存货。
        static void Perms(PermContext perm, MoUpdateAsk ask, MoSnap before)
        {
            List<MoLineRow> named = before.Lines.FindAll(delegate(MoLineRow line)
            {
                return ask.HeadRemark != null || ask.Edits.Exists(delegate(MoEdit e) { return e.LineId == line.MoDId; });
            });
            MoComp.Require(perm, named, false, RowsOf(named));
            List<MoLineRow> edited = new List<MoLineRow>();
            List<Dictionary<string, object>> comps = new List<Dictionary<string, object>>();
            foreach (MoEdit edit in ask.Edits)
            {
                MoLineRow line = before.LineById(edit.LineId);
                if (edit.Allocs == null || line == null)
                {
                    continue;
                }
                edited.Add(line);
                foreach (MoAllocEdit a in edit.Allocs)
                {
                    MoAllocRow row = MoUpdateSubsReq.Find(before, line, a);
                    comps.Add(MoComp.PermRow(row.InvCode, row.Wh));
                    a.Subs.ForEach(delegate(BomSub sub) { comps.Add(MoComp.PermRow(sub.InvCode, "")); });
                }
            }
            comps.InsertRange(0, RowsOf(edited));
            MoComp.Require(perm, edited, true, comps);
        }

        // 装载 → 赋值、换替代料 → 保存。返回保存开始后的异常（由回读判断结果）。
        static Exception Write(WorkContext ctx, int id, MoPlan plan, bool audited)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "没有 U8 登录");
            }
            using (MoU8Ctx u8 = MoU8Ctx.Open(ctx.Session.Token))
            {
                MoOrderU8 bf = MoOrderU8.Bind(u8, ctx.Item);
                DataSet ds = bf.Load(id, audited);
                bf.Edit(ds, plan);
                foreach (MoAllocTarget t in MoUpdateSubs.Pairs(plan).Values)
                {
                    MoSubsDs.Replace(ds, t);
                }
                MoCompDs.ExpectKept(ds);
                DryRun.Stop(ctx, audited ? "U8 BFMomProcess_AuditdMoSave" : "U8 BFMomProcess_HMOSaveWithDocNoPara");
                return bf.Save(ds, audited);
            }
        }

        // 换了的类别、部门、仓库：档案检查同新增，并查操作员对新部门、新仓库的数据权限。
        static void CheckRefs(WorkContext ctx, PermContext perm, PermRule rule, MoPlan plan)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            for (int i = 0; i < plan.Lines.Count; i++)
            {
                MoTarget t = plan.Lines[i];
                MoLine line = new MoLine();
                line.Seq = t.Row.SortSeq;
                line.Start = t.Start;
                line.MoType = t.MoType == t.Row.MoType ? "" : t.MoType;
                line.Dept = t.Dept == t.Row.Dept ? "" : t.Dept;
                line.Wh = t.Wh == t.Row.Wh ? "" : t.Wh;
                if (line.MoType.Length + line.Dept.Length + line.Wh.Length == 0)
                {
                    continue;
                }
                MoCreateSql.CheckRefs(ctx.Conn, line);
                Dictionary<string, object> row = new Dictionary<string, object>(t.Row.Row);
                row["MDeptCode"] = t.Dept;
                row["WhCode"] = t.Wh;
                rows.Add(row);
            }
            MoDelete.CheckRows(perm, rule, rows);
        }

        static List<Dictionary<string, object>> RowsOf(List<MoLineRow> lines)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            for (int i = 0; i < lines.Count; i++)
            {
                rows.Add(lines[i].Row);
            }
            return rows;
        }

        // 新连接上回读（含每个子件的替代料，供核对和响应）。
        internal static MoSnap Reread(WorkContext ctx, int id, MoSnap before)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                MoSnap after = MoUpdateSql.Load(conn, id);
                MoUpdateSubs.Capture(conn, after);
                after.QtyDigits = before.QtyDigits;
                after.AuxDigits = before.AuxDigits;
                return after;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "MoUpdate " + MoApi.FirstLine(ex.Message));
                throw new BridgeException(504, "outcome_unknown", "已提交修改但未能回读，生产订单 " + before.Code);
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        // U8 正常返回且回读等于目标才算成功；U8 报错而库里有变化、或回读不符一律 504，消息带前几项不符，审计 detail 记全部。
        internal static void Confirm(WorkContext ctx, MoPlan plan, MoSnap before, MoSnap after, Exception lost)
        {
            List<string> bad = MoUpdateCheck.Diff(plan, after);
            if (lost == null && bad.Count == 0)
            {
                return;
            }
            CoRows.Note(ctx.Item, "MoUpdate 回读" + (bad.Count == 0 ? "一致" : "不符：" + string.Join("；", bad.ToArray())));
            string head = lost == null ? "U8 返回成功但回读与请求不符"
                : "U8 修改调用报错但库里已有改动，结果未知";
            if (lost != null)
            {
                string text = MoApi.FirstLine(lost.Message);
                head += text.Length > 0 ? "（" + text + "）" : "";
            }
            int shown = Math.Min(3, bad.Count);
            throw new BridgeException(504, "outcome_unknown",
                head + "，生产订单 " + before.Code + (bad.Count == 0 ? "" : "：") + string.Join("；", bad.GetRange(0, shown).ToArray())
                + (bad.Count > shown ? "等 " + bad.Count.ToString(CultureInfo.InvariantCulture) + " 项" : "") + "。请到 U8 客户端核对用料");
        }

        // 回读与修改前的快照完全相同（行字段、每行子件数、数量和 MoUpdateCols 名单里的列都没变）。
        static bool Untouched(MoSnap before, MoSnap after)
        {
            try
            {
                return MoUpdateCheck.Diff(MoUpdatePlan.Build(new MoUpdateAsk(), before), after).Count == 0;
            }
            catch (BridgeException)
            {
                return false;
            }
        }
    }
}
