using System.Collections.Generic;

namespace U8Co
{
    // 自动记录：接受基线之后才开始监控的部分（引用清单、签名表新增的条目，新年度库、新账套，正常使用中新增的表和列）第一次见到时
    // 记下，之后照它比较。记录属于某一份基线（Id 相同），重新接受基线后作废。全是纯函数，参数不修改。
    internal static class CompatAdopt
    {
        // 属于这份基线的记录：基线换了从空的开始。
        public static CompatInventory For(CompatInventory baseline, CompatInventory recorded)
        {
            if (recorded != null && recorded.Id == baseline.Id)
            {
                return recorded;
            }
            CompatInventory next = new CompatInventory();
            next.Id = baseline.Id;
            return next;
        }

        // 加上这次评估里要记录的；没有要加的返回原来那份。
        public static CompatInventory Add(CompatInventory recorded, CompatEval eval)
        {
            CompatInventory next = recorded.Copy();
            bool any = Add(next.Sections, eval.Sections, false);
            any |= Add(next.Databases, eval.Databases, true);
            return any ? next : recorded;
        }

        static bool Add(Dictionary<string, CompatScope> map, List<CompatScopeEval> scopes, bool db)
        {
            bool any = false;
            for (int i = 0; i < scopes.Count; i++)
            {
                CompatScope fresh = scopes[i].Fresh;
                if (fresh != null)
                {
                    CompatScope old;
                    bool keep = map.TryGetValue(fresh.Name, out old) && (!db || CompatScope.SameOwner(old, fresh));
                    map[fresh.Name] = keep ? Merge(old, fresh) : fresh;
                    any = true;
                }
            }
            return any;
        }

        // 两份合成一份：同一条目以 first 的为准（first 没读全、不比较的除外）。有一份为 null 时返回另一份。
        // second 写明监控、而 first 只由名字模式匹配到的对象，在不在以 second 的为准。
        public static CompatScope Merge(CompatScope first, CompatScope second)
        {
            if (first == null || second == null)
            {
                return first ?? second;
            }
            SortedDictionary<string, object> items = CompatScope.NewItems();
            Fill(items, second.Items);
            Fill(items, first.Items);
            foreach (string name in second.Watched)
            {
                if (!first.Watched.Contains(name) && !second.Items.ContainsKey(name))
                {
                    items.Remove(name);
                }
            }
            return first.With(items, CompatNames.Set(first.Watched, second.Watched));
        }

        // more 的各项并进 sum，两边都有的以 more 的为准（见 Prefer）。
        static void Fill(IDictionary<string, object> sum, IDictionary<string, object> more)
        {
            foreach (KeyValuePair<string, object> pair in more)
            {
                object known;
                sum[pair.Key] = sum.TryGetValue(pair.Key, out known) ? Prefer(pair.Value, known, sum is CompatParts) : pair.Value;
            }
        }

        // 同一条目的两份：对象按各项、对象里的依赖（part 为 true）按各个被依赖的对象合并；其余取 first，
        // 它没读全或不比较时取 second。
        static object Prefer(object first, object second, bool part)
        {
            bool merges = first is CompatParts || (part && first is Dictionary<string, object>);
            if (!merges || !(second is IDictionary<string, object>))
            {
                return CompatFacts.Unread(first) || CompatFacts.NotCompared.Equals(first) ? second : first;
            }
            IDictionary<string, object> both = new CompatParts();
            if (!(first is CompatParts))
            {
                both = new Dictionary<string, object>(CompatNames.Comparer);
            }
            Fill(both, (IDictionary<string, object>)second);
            Fill(both, (IDictionary<string, object>)first);
            return both;
        }

        // 现在的 now 比 before 多出来、要记录的部分（条目已由 CompatWatch 挑好）；没有为 null。
        // 新写明监控的对象连同它现在在不在一起记：不在的没有条目；原来由名字模式匹配到、现在还在的只记种类，其余各项照 before。
        public static CompatScope Fresh(CompatScope before, CompatScope now, SortedDictionary<string, object> items)
        {
            HashSet<string> watched = CompatNames.Set(now.Watched);
            if (before == null)
            {
                return now.With(items, watched);
            }
            watched.ExceptWith(before.Watched);
            if (items.Count == 0 && watched.Count == 0)
            {
                return null;
            }
            SortedDictionary<string, object> all = CompatScope.NewItems();
            foreach (string name in watched)
            {
                object known;
                if (now.Items.ContainsKey(name) && before.Items.TryGetValue(name, out known))
                {
                    CompatParts present = new CompatParts();
                    present[CompatParts.Kind] = CompatWatch.KindOf((CompatParts)known);
                    all[name] = present;
                }
            }
            Fill(all, items);
            return now.With(all, watched);
        }

        // 自动记录的条目总数。
        public static int Count(CompatInventory recorded)
        {
            int n = 0;
            foreach (CompatScope scope in recorded.Sections.Values)
            {
                n += scope.Size;
            }
            foreach (CompatScope scope in recorded.Databases.Values)
            {
                n += scope.Size;
            }
            return n;
        }
    }
}
