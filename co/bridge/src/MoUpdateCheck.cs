using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 生产订单修改后的回读核对（新连接上的 MoSnap 对 MoPlan）：
    // 增删的行同请求（MoUpdateLines.Diff）；其余每行存货、状态不变，请求能改的字段等于目标；子件按 AllocateId 一个不多一个不少，MoUpdateCols 名单里的列不变
    // （改了开工 / 完工日期的行不比需求日期），已领数量不变，替代料等于目标；没改数量的行子件数量也不变。
    // 改了数量的行，件数和变动用量子件的数量由 U8 重算，以回读为准，不另算一遍；固定用量子件的数量不变。
    // 列出全部不符项；调用方据此报 504 outcome_unknown，不能让用料悄悄丢掉。
    internal static class MoUpdateCheck
    {
        const decimal Eps = 0.000001m;
        // mom_moallocate.FVFlag：1 变动用量，其余为固定用量。
        const string Variable = "1";

        public static List<string> Diff(MoPlan plan, MoSnap after)
        {
            List<string> bad = new List<string>();
            MoUpdateLines.Diff(plan, after, bad);
            DefineDiff(MoCreateFields.Head, plan.HeadDefines, after.HeadDefines, "表头 ", bad);
            for (int i = 0; i < plan.Lines.Count; i++)
            {
                MoTarget t = plan.Lines[i];
                if (t.Deleted)
                {
                    continue;
                }
                MoLineRow row = after.LineById(t.Row.MoDId);
                if (row == null)
                {
                    bad.Add("第 " + N(t.Row.SortSeq) + " 行不见了");
                    continue;
                }
                LineDiff(t, row, bad);
                AllocDiff(t, plan.Allocs[t.Row.MoDId], after.AllocsOf(row.MoDId), bad);
            }
            return bad;
        }

        static void LineDiff(MoTarget t, MoLineRow row, List<string> bad)
        {
            string at = "第 " + N(t.Row.SortSeq) + " 行";
            Check(bad, Same(row.InvCode, t.Row.InvCode), at + "存货变成 " + row.InvCode);
            Check(bad, row.Status == t.Row.Status, at + "状态 " + t.Row.Status + " → " + row.Status);
            Check(bad, Near(row.Qty, t.Qty), at + "数量 " + D(row.Qty) + "，应为 " + D(t.Qty));
            Check(bad, row.Start == t.Start && row.Due == t.Due,
                at + "日期 " + row.Start + "～" + row.Due + "，应为 " + t.Start + "～" + t.Due);
            Check(bad, t.QtyChanged || SameNumber(row.AuxQty, t.Row.AuxQty), at + "件数变成 " + row.AuxQty);
            Check(bad, Same(row.MoType, t.MoType) && Same(row.Dept, t.Dept) && Same(row.Wh, t.Wh), at + "类别、部门或仓库与请求不符");
            Check(bad, row.Remark == t.Remark, at + "备注与请求不符");
            DefineDiff(MoCreateFields.LineDefines, t.Defines, row.Defines, at, bad);
        }

        static void DefineDiff(MoField[] fields, Dictionary<string, string> want, Dictionary<string, string> got, string at, List<string> bad)
        {
            foreach (MoField f in MoCreateFields.Changed(fields, want, got))
            {
                bad.Add(at + f.Key + " 与请求不符");
            }
        }

        static void Check(List<string> bad, bool ok, string text)
        {
            if (!ok)
            {
                bad.Add(text);
            }
        }

        static void AllocDiff(MoTarget line, List<MoAllocTarget> want, List<MoAllocRow> got, List<string> bad)
        {
            string at = "第 " + N(line.Row.SortSeq) + " 行";
            if (got.Count != want.Count)
            {
                bad.Add(at + "子件 " + N(want.Count) + " 行变成 " + N(got.Count) + " 行");
                return;
            }
            bool dates = line.Start == line.Row.Start && line.Due == line.Row.Due;
            for (int i = 0; i < want.Count; i++)
            {
                MoAllocRow old = want[i].Row;
                MoAllocRow a = ById(got, old.AllocateId);
                if (a == null)
                {
                    bad.Add(at + "子件 " + old.InvCode + "（行号 " + N(old.SortSeq) + "）不见了");
                    continue;
                }
                Check(bad, SameAlloc(line, old, a), at + "子件 " + old.InvCode + " 有未请求的变化（数量 " + D(old.Qty) + " → " + D(a.Qty) + "）");
                List<string> cols = MoUpdateCols.Changed(old.Keep, a.Keep, dates);
                if (!MoSubs.SameSet(a.SubRows, MoUpdateSubs.WantOf(want[i])))
                {
                    cols.Add("替代料");
                }
                Check(bad, cols.Count == 0, at + "子件 " + a.InvCode + " 的 " + string.Join("、", cols.ToArray()) + " 与目标不符");
            }
        }

        // 行号、存货、已领数量不变；数量、件数只有改了数量的行上的变动用量子件可以变。
        static bool SameAlloc(MoTarget line, MoAllocRow old, MoAllocRow a)
        {
            bool scaled = line.QtyChanged && old.FVFlag == Variable;
            return (scaled || (Near(a.Qty, old.Qty) && SameNumber(a.AuxQty, old.AuxQty))) && Near(a.IssQty, old.IssQty)
                && a.SortSeq == old.SortSeq && Same(a.InvCode, old.InvCode) && SameNumber(a.UpperMoQty, old.UpperMoQty);
        }

        // 件数等可空数值：原文相同，或都有值且数值相等。
        static bool SameNumber(string now, string old)
        {
            return now == old || (now.Length > 0 && old.Length > 0 && Near(MoUpdateSql.Dec(now), MoUpdateSql.Dec(old)));
        }

        static MoAllocRow ById(List<MoAllocRow> got, int allocateId)
        {
            for (int i = 0; i < got.Count; i++)
            {
                if (got[i].AllocateId == allocateId)
                {
                    return got[i];
                }
            }
            return null;
        }

        static bool Near(decimal a, decimal b)
        {
            decimal d = a - b;
            return d < Eps && d > -Eps;
        }

        static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), System.StringComparison.OrdinalIgnoreCase);
        }

        static string N(int n)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        static string D(decimal d)
        {
            return d.ToString("0.######", CultureInfo.InvariantCulture);
        }

        // 响应：与生产订单新增相同的 ok、type、id、code、state、lines、allocates、details（每行 line_id、sort_seq、inv_code、
        // qty、status、allocates），另给 changed（本次改动的行数，含只改了替代料的行）；改了替代料时另给 allocations
        // （这些子件回读的替代料，MoUpdateSubs.Output）。
        public static ApiResult Result(VoucherKind kind, int id, MoSnap after, MoPlan plan)
        {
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
                line["qty"] = MoCreateSql.Dec(D(row.Qty));
                line["status"] = MoUpdateSql.Int(row.Status);
                line["allocates"] = n;
                details.Add(line);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name;
            body["id"] = id;
            body["code"] = after.Code;
            body["state"] = State(after);
            body["lines"] = after.Lines.Count;
            body["allocates"] = allocates;
            body["details"] = details;
            body["changed"] = Changed(plan);
            List<object> subs = MoUpdateSubs.Output(plan, after);
            if (subs != null)
            {
                body["allocations"] = subs;
            }
            return ApiResult.Ok(body);
        }

        // 同 MoCloseSql / vouchers/load：全部行 Status 3 或 4 且审核人非空才算已审核；审核人、日期取第一行。
        internal static Dictionary<string, object> State(MoSnap after)
        {
            bool verified = after.Lines.Count > 0;
            for (int i = 0; i < after.Lines.Count; i++)
            {
                MoLineRow row = after.Lines[i];
                verified = verified && (row.Status == "3" || row.Status == "4") && row.Verifier.Length > 0;
            }
            Dictionary<string, object> state = new Dictionary<string, object>();
            state["verified"] = verified;
            state["verifier"] = verified ? after.Lines[0].Verifier : "";
            state["verified_at"] = verified ? after.Lines[0].VerifiedAt : "";
            return state;
        }

        // 改了字段或改了子件替代料的行数；改了表头自定义项时为全部行。
        static int Changed(MoPlan plan)
        {
            if (plan.HeadChanges.Count > 0)
            {
                return plan.Lines.Count + plan.Added.Count;
            }
            int n = plan.Added.Count;
            for (int i = 0; i < plan.Lines.Count; i++)
            {
                if (plan.Lines[i].Touched || SubsTouched(plan.Allocs[plan.Lines[i].Row.MoDId]))
                {
                    n++;
                }
            }
            return n;
        }

        static bool SubsTouched(List<MoAllocTarget> allocs)
        {
            for (int i = 0; i < allocs.Count; i++)
            {
                if (allocs[i].Given && allocs[i].SubsChanged)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
