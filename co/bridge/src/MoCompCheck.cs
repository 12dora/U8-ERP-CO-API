using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 子件增删改保存后的回读核对与响应（Diff 是纯逻辑，--selftest 覆盖）。回读是新连接上的 MoUpdateSql.Load（全部子件 +
    // MoUpdateCols 名单里的列）。成功的条件：没动的子件 AllocateId 和全部列都不变；修改的子件 AllocateId 不变、目标列等于请求；
    // 删除的子件不在了；新增的子件按（行、行号、存货）恰好找到一个新 AllocateId，数量、用量等于请求；别处没有多出的子件。
    internal static class MoCompCheck
    {
        public static void Confirm(WorkContext ctx, MoCompRun run, MoSnap before, MoSnap after, Exception lost)
        {
            List<string> bad = Diff(run, before, after);
            CoRows.Note(ctx.Item, "MoComp 回读 " + (bad.Count == 0 ? "一致" : "不符 " + string.Join("；", bad.ToArray())));
            // 保存报错且库里什么都没变：先按 U8 拒绝报（请求值与现值相同时回读也「一致」，不能当成功）。
            if (lost != null && Same(before, after))
            {
                throw MoApi.IsIpc(lost.Message) ? new BridgeException(503, "u8_unavailable", "U8 生产制造服务未运行")
                    : MoApi.Refused(lost.Message);
            }
            if (bad.Count == 0)
            {
                return;
            }
            string head = lost == null ? "U8 返回成功但回读与请求不符" : "U8 保存报错但库里已有改动，结果未知";
            if (lost != null && MoApi.FirstLine(lost.Message).Length > 0)
            {
                head += "（" + MoApi.FirstLine(lost.Message) + "）";
            }
            int shown = Math.Min(3, bad.Count);
            throw new BridgeException(504, "outcome_unknown", head + "，生产订单 " + before.Code + "："
                + string.Join("；", bad.GetRange(0, shown).ToArray())
                + (bad.Count > shown ? "等 " + MoCompPlan.Num(bad.Count) + " 项" : "") + "。请到 U8 客户端核对子件");
        }

        // 子件全部不变（用于保存报错时判断 U8 是否什么都没写）。
        internal static bool Same(MoSnap before, MoSnap after)
        {
            return Diff(new MoCompRun(), before, after).Count == 0;
        }

        internal static List<string> Diff(MoCompRun run, MoSnap before, MoSnap after)
        {
            List<string> bad = new List<string>();
            Dictionary<int, MoAllocRow> now = new Dictionary<int, MoAllocRow>();
            for (int i = 0; i < after.Allocs.Count; i++)
            {
                now[after.Allocs[i].AllocateId] = after.Allocs[i];
            }
            HashSet<int> old = new HashSet<int>();
            for (int i = 0; i < before.Allocs.Count; i++)
            {
                MoAllocRow a = before.Allocs[i];
                old.Add(a.AllocateId);
                MoAllocRow b;
                now.TryGetValue(a.AllocateId, out b);
                Old(run.ById(a.AllocateId), a, b, bad);
            }
            Fresh(run, after, old, bad);
            return bad;
        }

        static void Old(MoCompOp op, MoAllocRow a, MoAllocRow b, List<string> bad)
        {
            string who = "子件 " + MoCompPlan.Num(a.AllocateId);
            if (op != null && op.IsDelete)
            {
                if (b != null)
                {
                    bad.Add(who + " 未删除");
                }
                return;
            }
            if (b == null)
            {
                bad.Add(who + " 不见了");
                return;
            }
            if (op == null)
            {
                if (!Unchanged(a, b))
                {
                    bad.Add(who + " 有未请求的变化");
                }
                return;
            }
            Targets(op, b, who, bad);
        }

        static bool Plain(MoAllocRow a, MoAllocRow b)
        {
            return a.MoDId == b.MoDId && a.SortSeq == b.SortSeq && MoAllocRow.Norm(a.InvCode) == MoAllocRow.Norm(b.InvCode)
                && a.Qty == b.Qty && a.AuxQty == b.AuxQty && a.IssQty == b.IssQty && a.UpperMoQty == b.UpperMoQty;
        }

        static bool Unchanged(MoAllocRow a, MoAllocRow b)
        {
            if (!Plain(a, b) || a.Subs != b.Subs || a.Keep.Count != b.Keep.Count)
            {
                return false;
            }
            foreach (KeyValuePair<string, string> kv in a.Keep)
            {
                string v;
                if (!b.Keep.TryGetValue(kv.Key, out v) || v != kv.Value)
                {
                    return false;
                }
            }
            return true;
        }

        // 修改的子件：存货、行号、已领不变，目标列等于请求（没给的列等于原值）。
        static void Targets(MoCompOp op, MoAllocRow b, string who, List<string> bad)
        {
            MoAllocRow a = op.Before;
            Check(bad, who, "存货", MoAllocRow.Norm(a.InvCode) == MoAllocRow.Norm(b.InvCode) && a.SortSeq == b.SortSeq);
            Check(bad, who, "已领数量", a.IssQty == b.IssQty);
            Values(op, b, who, bad);
            Texts(op, b, who, bad);
        }

        // 仓库、备注、需求日期（修改、新增共用）。
        static void Texts(MoCompOp op, MoAllocRow b, string who, List<string> bad)
        {
            Check(bad, who, "仓库", MoAllocRow.Norm(op.Wh) == MoAllocRow.Norm(b.Wh));
            Check(bad, who, "备注", (op.Remark ?? "").Trim() == (b.Remark ?? "").Trim());
            Check(bad, who, "需求日期", op.StartDem == MoCompPlan.Day(b.Get("StartDemDate"))
                && op.EndDem == MoCompPlan.Day(b.Get("EndDemDate")));
        }

        static void Values(MoCompOp op, MoAllocRow b, string who, List<string> bad)
        {
            Check(bad, who, "数量", op.Qty == b.Qty);
            Check(bad, who, "件数", op.AuxQty < 0m || op.AuxQty == MoUpdateSql.Dec(b.AuxQty));
            Check(bad, who, "用量", op.BaseN == b.BaseN && op.BaseD == b.BaseD);
            Check(bad, who, "损耗率", op.Scrap == b.CompScrap);
            Check(bad, who, "领料方式", op.Wip == MoUpdateSql.Int(b.Get("WIPType")));
        }

        static void Check(List<string> bad, string who, string what, bool ok)
        {
            if (!ok)
            {
                bad.Add(who + " " + what + "与请求不符");
            }
        }

        // 新出现的子件：每个都要对上一项新增（行、行号、存货），每项新增恰好对上一个。
        static void Fresh(MoCompRun run, MoSnap after, HashSet<int> old, List<string> bad)
        {
            for (int i = 0; i < after.Allocs.Count; i++)
            {
                MoAllocRow b = after.Allocs[i];
                if (old.Contains(b.AllocateId))
                {
                    continue;
                }
                MoCompOp op = AddFor(run, b);
                if (op == null || op.NewId != 0)
                {
                    bad.Add("多出子件 " + MoCompPlan.Num(b.AllocateId) + "（" + b.InvCode + "）");
                    continue;
                }
                op.NewId = b.AllocateId;
                string who = "新增子件 " + b.InvCode;
                Values(op, b, who, bad);
                Texts(op, b, who, bad);
            }
            for (int i = 0; i < run.Ops.Count; i++)
            {
                if (run.Ops[i].IsAdd && run.Ops[i].NewId == 0)
                {
                    bad.Add("新增子件 " + run.Ops[i].InvCode + " 没有写入");
                }
            }
        }

        static MoCompOp AddFor(MoCompRun run, MoAllocRow b)
        {
            string key = MoCompOp.KeyOf(b.MoDId, b.SortSeq, b.InvCode);
            for (int i = 0; i < run.Ops.Count; i++)
            {
                if (run.Ops[i].IsAdd && run.Ops[i].Key == key)
                {
                    return run.Ops[i];
                }
            }
            return null;
        }

        // 响应：同生产订单修改（ok、type、id、code、state、lines、allocates、details、changed），改动的行另带 components
        // （每项 allocate_id、sort_seq、inv_code、qty、op；新增的是新 AllocateId，删除的是原值）。
        public static ApiResult Result(VoucherKind kind, int id, MoSnap after, MoCompRun run)
        {
            List<int> touched = run.LineIds();
            List<object> details = new List<object>();
            int allocates = 0;
            for (int i = 0; i < after.Lines.Count; i++)
            {
                MoLineRow row = after.Lines[i];
                int n = after.AllocsOf(row.MoDId).Count;
                allocates += n;
                Dictionary<string, object> line = new Dictionary<string, object>();
                line["line_id"] = row.MoDId;
                line["sort_seq"] = row.SortSeq;
                line["inv_code"] = row.InvCode;
                line["qty"] = MoCreateSql.Dec(MoCompPlan.Dec(row.Qty));
                line["status"] = MoUpdateSql.Int(row.Status);
                line["allocates"] = n;
                if (touched.Contains(row.MoDId))
                {
                    line["components"] = Items(run, row.MoDId);
                }
                details.Add(line);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name;
            body["id"] = id;
            body["code"] = after.Code;
            body["state"] = MoUpdateCheck.State(after);
            body["lines"] = after.Lines.Count;
            body["allocates"] = allocates;
            body["details"] = details;
            body["changed"] = touched.Count;
            return ApiResult.Ok(body);
        }

        static List<object> Items(MoCompRun run, int moDId)
        {
            List<object> items = new List<object>();
            for (int i = 0; i < run.Ops.Count; i++)
            {
                MoCompOp op = run.Ops[i];
                if (op.Line.MoDId != moDId)
                {
                    continue;
                }
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["allocate_id"] = op.IsAdd ? op.NewId : op.Before.AllocateId;
                item["sort_seq"] = op.SortSeq;
                item["inv_code"] = op.InvCode;
                item["qty"] = MoCreateSql.Dec(MoCompPlan.Dec(op.Qty));
                item["op"] = op.Edit.Op;
                items.Add(item);
            }
            return items;
        }
    }
}
