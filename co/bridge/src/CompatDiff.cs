using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一条差异：范围（节名，或 db:<库名>）、条目键、added / removed / changed，基线值与当前值。
    internal sealed class CompatChange
    {
        public string Scope;
        public string Key;
        public string Change;
        public object Before;
        public object After;
    }

    // 一个范围的评估结果。
    internal sealed class CompatScopeEval
    {
        public CompatScope Scope;
        public string Status;
        public int Changes;
        // 探测失败的原因，或基线、state.json 用不了的原因。
        public string Error;
        // 基线（连同已自动记录的）里还没有的部分，由 CompatAdopt 记录；没有为 null。
        public CompatScope Fresh;
    }

    // 整体评估：summary、各节、各账套库，以及全部差异（按范围、键排序）。
    internal sealed class CompatEval
    {
        public string Summary = "pending";
        public List<CompatScopeEval> Sections = new List<CompatScopeEval>();
        public List<CompatScopeEval> Databases = new List<CompatScopeEval>();
        public List<CompatChange> Changes = new List<CompatChange>();
    }

    // 评估的输入：当前清单、基线（没有为 null）以及几个进程状态。
    internal sealed class CompatEvalInput
    {
        public CompatInventory Latest;
        public CompatInventory Baseline;
        // 接受这份基线之后自动记录的部分（CompatAdopt.For 核对过）；没有为 null。
        public CompatInventory Recorded;
        // 配置 compatPatchVendors。
        public string[] Vendors = new string[0];
        // 没有可比的基线时的原因（格式不同、空文件）；没有为 null。
        public string BaselineNote;
        // 本进程有一轮服务器侧探测完成了（成功或失败）。
        public bool ServerDone;
        // 本进程最近一轮服务器侧探测整体失败的原因（超时、出错）；成功为 null。
        public string ServerError;
        // baseline.json、state.json 读不了或写不进去的原因；没有问题为 null。
        public string StoreError;
    }

    // 状态规则（纯函数）。比较的一边是基线加上之后自动记录的部分（CompatAdopt.Merge），哪些差异算数见 CompatWatch。
    // 范围状态：drift（有差异；最近一次失败时按最近一次成功的内容算）→ unknown（最近一次失败）→ new（已接受的基线里没有这个范围，
    // 只有自动记录的）→ ok。账套库只和同一归属（SameOwner）的比较，归属不同按没有处理。
    // summary：pending（本进程还没有一轮服务器侧探测完成）→ drift（任一范围 drift）→ unknown（服务器侧探测失败、某一节整体失败
    // 或 compat 下的文件读写不了）→ no_baseline（没有可比的基线）→ ok。账套库是 new 或 unknown 不影响 summary。
    internal static class CompatDiff
    {
        const string DbPrefix = "db:";

        public static bool IsDb(string scope)
        {
            return scope.StartsWith(DbPrefix, StringComparison.Ordinal);
        }

        public static int Compare(CompatChange a, CompatChange b)
        {
            int byScope = CompatNames.Comparer.Compare(a.Scope, b.Scope);
            return byScope != 0 ? byScope : CompatNames.Comparer.Compare(a.Key, b.Key);
        }

        // accepted 是已接受的基线里的这个范围（没有为 null）。
        public static string ScopeStatus(CompatScope accepted, CompatScope current, int changes)
        {
            if (changes > 0)
            {
                return "drift";
            }
            if (current.Error != null)
            {
                return "unknown";
            }
            return accepted == null ? "new" : "ok";
        }

        public static string Summary(bool serverDone, bool failed, bool hasBaseline, bool anyDrift)
        {
            if (!serverDone)
            {
                return "pending";
            }
            if (anyDrift)
            {
                return "drift";
            }
            if (failed)
            {
                return "unknown";
            }
            return hasBaseline ? "ok" : "no_baseline";
        }

        public static CompatEval Evaluate(CompatEvalInput input)
        {
            CompatEval eval = new CompatEval();
            bool failed = input.ServerError != null || input.StoreError != null;
            for (int i = 0; i < CompatSections.Names.Length; i++)
            {
                CompatScope cur;
                if (input.Latest.Sections.TryGetValue(CompatSections.Names[i], out cur))
                {
                    failed |= cur.Error != null;
                    eval.Sections.Add(One(eval, input, cur, false));
                }
            }
            List<string> keys = new List<string>(input.Latest.Databases.Keys);
            keys.Sort(CompatNames.Comparer);
            for (int i = 0; i < keys.Count; i++)
            {
                eval.Databases.Add(One(eval, input, input.Latest.Databases[keys[i]], true));
            }
            eval.Changes.Sort(Compare);
            eval.Summary = Summary(input.ServerDone, failed, input.Baseline != null, eval.Changes.Count != 0);
            return eval;
        }

        // 一份清单里与 current 对应的范围；账套库归属不同的不算。没有为 null。
        public static CompatScope Find(CompatInventory inv, CompatScope current, bool db)
        {
            CompatScope scope;
            if (inv == null || !(db ? inv.Databases : inv.Sections).TryGetValue(current.Name, out scope) || scope.Items == null)
            {
                return null;
            }
            return !db || CompatScope.SameOwner(scope, current) ? scope : null;
        }

        static CompatScopeEval One(CompatEval eval, CompatEvalInput input, CompatScope current, bool db)
        {
            CompatScopeEval one = new CompatScopeEval();
            one.Scope = current;
            one.Error = current.Error ?? input.StoreError ?? (input.Baseline == null ? input.BaselineNote : null);
            CompatScope accepted = Find(input.Baseline, current, db);
            if (current.Items != null)
            {
                CompatScope before = CompatAdopt.Merge(accepted, Find(input.Recorded, current, db));
                CompatWatch watch = new CompatWatch((db ? DbPrefix : "") + current.Name, before, current, input.Vendors).Run();
                eval.Changes.AddRange(watch.Changes);
                one.Changes = watch.Changes.Count;
                one.Fresh = CompatAdopt.Fresh(before, current, watch.Fresh);
            }
            one.Status = ScopeStatus(accepted, current, one.Changes);
            return one;
        }
    }
}
