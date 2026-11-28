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
        // 本进程有一轮服务器侧探测完成了（成功或失败）。
        public bool ServerDone;
        // 本进程最近一轮服务器侧探测整体失败的原因（超时、出错）；成功为 null。
        public string ServerError;
        // baseline.json 存在但读不了（或丢了缺少账套号的库）的原因；没有问题为 null。
        public string BaselineError;
        // latest.json 读不了或丢了缺少账套号的库；下一轮服务器侧探测成功并写回 latest.json 后清掉。
        public string LatestError;
    }

    // 差异与状态规则（纯函数）。
    // 范围状态：unknown（没有结果）→ drift（signatures 自己报了不匹配，不看基线）→ new（基线里没有这个范围）→ drift（有差异）→ ok。
    // 没有结果的范围按最近一次成功的清单（Previous）算差异，状态仍是 unknown。账套库只和同一归属（SameOwner）的基线比较，
    // 归属不同按基线里没有（new）。
    // summary：pending（本进程还没有一轮服务器侧探测完成）→ unknown（服务器侧探测失败、某一节整体失败或 compat 下的文件损坏）
    // → drift（任一范围 drift）→ no_baseline（没有基线文件）→ ok。账套库是 new 或 unknown 不影响 summary。
    internal static class CompatDiff
    {
        public static List<CompatChange> Diff(string scope, IDictionary<string, object> before, IDictionary<string, object> after)
        {
            List<CompatChange> list = new List<CompatChange>();
            foreach (KeyValuePair<string, object> pair in after)
            {
                object old;
                if (!before.TryGetValue(pair.Key, out old))
                {
                    list.Add(Change(scope, pair.Key, "added", null, pair.Value));
                }
                else if (CompatJson.Canon(old) != CompatJson.Canon(pair.Value))
                {
                    list.Add(Change(scope, pair.Key, "changed", old, pair.Value));
                }
            }
            foreach (KeyValuePair<string, object> pair in before)
            {
                if (!after.ContainsKey(pair.Key))
                {
                    list.Add(Change(scope, pair.Key, "removed", pair.Value, null));
                }
            }
            list.Sort(Compare);
            return list;
        }

        static CompatChange Change(string scope, string key, string kind, object before, object after)
        {
            CompatChange c = new CompatChange();
            c.Scope = scope;
            c.Key = key;
            c.Change = kind;
            c.Before = before;
            c.After = after;
            return c;
        }

        public static int Compare(CompatChange a, CompatChange b)
        {
            int byScope = string.CompareOrdinal(a.Scope, b.Scope);
            return byScope != 0 ? byScope : string.CompareOrdinal(a.Key, b.Key);
        }

        public static string ScopeStatus(CompatScope baseline, CompatScope current, int changes)
        {
            if (current == null || current.Items == null)
            {
                return "unknown";
            }
            if (current.Absolute)
            {
                return "drift";
            }
            if (baseline == null || baseline.Items == null)
            {
                return "new";
            }
            return changes > 0 ? "drift" : "ok";
        }

        public static string Summary(bool serverDone, bool failed, bool hasBaseline, bool anyDrift)
        {
            if (!serverDone)
            {
                return "pending";
            }
            if (failed)
            {
                return "unknown";
            }
            if (anyDrift)
            {
                return "drift";
            }
            return hasBaseline ? "ok" : "no_baseline";
        }

        public static CompatEval Evaluate(CompatEvalInput input)
        {
            CompatEval eval = new CompatEval();
            CompatInventory latest = input.Latest ?? new CompatInventory();
            CompatInventory baseline = input.Baseline;
            bool failed = input.ServerError != null || input.BaselineError != null || input.LatestError != null;
            for (int i = 0; i < CompatSections.Names.Length; i++)
            {
                CompatScope cur;
                if (!latest.Sections.TryGetValue(CompatSections.Names[i], out cur))
                {
                    continue;
                }
                failed |= cur.Error != null;
                eval.Sections.Add(One(eval, cur.Name, Find(baseline, cur.Name, false), cur));
            }
            List<string> keys = new List<string>(latest.Databases.Keys);
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < keys.Count; i++)
            {
                CompatScope cur = latest.Databases[keys[i]];
                CompatScope before = Find(baseline, cur.Name, true);
                eval.Databases.Add(One(eval, "db:" + cur.Name, CompatScope.SameOwner(before, cur) ? before : null, cur));
            }
            eval.Changes.Sort(Compare);
            eval.Summary = Summary(input.ServerDone, failed, baseline != null, AnyDrift(eval));
            return eval;
        }

        static CompatScope Find(CompatInventory baseline, string name, bool db)
        {
            if (baseline == null)
            {
                return null;
            }
            CompatScope scope;
            Dictionary<string, CompatScope> map = db ? baseline.Databases : baseline.Sections;
            return map.TryGetValue(name, out scope) ? scope : null;
        }

        static CompatScopeEval One(CompatEval eval, string scopeName, CompatScope baseline, CompatScope current)
        {
            List<CompatChange> changes = new List<CompatChange>();
            CompatScope good = current.Good;
            if (good != null && baseline != null && baseline.Items != null)
            {
                changes = Diff(scopeName, baseline.Items, good.Items);
            }
            eval.Changes.AddRange(changes);
            CompatScopeEval one = new CompatScopeEval();
            one.Scope = current;
            one.Changes = changes.Count;
            one.Status = ScopeStatus(baseline, current, changes.Count);
            return one;
        }

        static bool AnyDrift(CompatEval eval)
        {
            List<CompatScopeEval> all = new List<CompatScopeEval>(eval.Sections);
            all.AddRange(eval.Databases);
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Status == "drift")
                {
                    return true;
                }
            }
            return false;
        }
    }
}
