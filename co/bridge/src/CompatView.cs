using System;
using System.Collections.Generic;

namespace U8Co
{
    // compat/status、compat/check、--check-compat 的响应体：
    // {ok, summary, checked_at, baseline:{accepted_at, note}|null, sections:[…], databases:[…], changes:[…] (至多 200 条),
    //  changes_truncated, recorded[, inventory:{范围: {键: 值}}]}。范围名是节名，账套库为 db:<库名>。
    internal static class CompatView
    {
        public const int MaxChanges = 200;

        internal static List<object> Changes(CompatEval eval)
        {
            List<object> changes = new List<object>();
            for (int i = 0; i < eval.Changes.Count && i < MaxChanges; i++)
            {
                changes.Add(ChangeOf(eval.Changes[i]));
            }
            return changes;
        }

        internal static object BaselineOf(CompatInventory baseline)
        {
            if (baseline == null)
            {
                return null;
            }
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["accepted_at"] = baseline.AcceptedAt;
            map["note"] = baseline.Note ?? "";
            return map;
        }

        internal static List<object> Sections(CompatEval eval)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < eval.Sections.Count; i++)
            {
                CompatScopeEval s = eval.Sections[i];
                Dictionary<string, object> map = new Dictionary<string, object>();
                map["name"] = s.Scope.Name;
                map["status"] = s.Status;
                map["items"] = Count(s.Scope);
                map["changes"] = s.Changes;
                map["error"] = s.Error;
                list.Add(map);
            }
            return list;
        }

        internal static List<object> Databases(CompatEval eval)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < eval.Databases.Count; i++)
            {
                CompatScopeEval d = eval.Databases[i];
                Dictionary<string, object> map = new Dictionary<string, object>();
                map["key"] = d.Scope.Name;
                map["acc"] = CompatJson.Acc(d.Scope);
                map["year"] = CompatJson.Year(d.Scope);
                map["checked_at"] = d.Scope.CheckedAt;
                map["status"] = d.Status;
                map["objects"] = Count(d.Scope);
                map["changes"] = d.Changes;
                map["error"] = d.Error;
                list.Add(map);
            }
            return list;
        }

        // 最近一次探测的条目数（账套库是对象数）；最近一次失败为 0。
        internal static int Count(CompatScope scope)
        {
            return scope.Current == null ? 0 : scope.Current.Count;
        }

        // 账套库清单的输出写法：每一项一条，键是 <对象>、<对象>.<列>、<对象>(params)、<对象>#body 等。
        internal static Dictionary<string, object> Flat(IDictionary<string, object> items)
        {
            if (items == null)
            {
                return null;
            }
            Dictionary<string, object> flat = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> obj in items)
            {
                foreach (KeyValuePair<string, object> part in (CompatParts)obj.Value)
                {
                    flat[CompatParts.KeyOf(obj.Key, part.Key)] = part.Value;
                }
            }
            return flat;
        }

        static Dictionary<string, object> ChangeOf(CompatChange c)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["scope"] = c.Scope;
            map["key"] = c.Key;
            map["change"] = c.Change;
            map["before"] = c.Before;
            map["after"] = c.After;
            return map;
        }

        // 没有结果的范围为 null（原因在 sections / databases 那一行）。
        internal static Dictionary<string, object> Inventory(CompatEval eval)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < eval.Sections.Count; i++)
            {
                map[eval.Sections[i].Scope.Name] = eval.Sections[i].Scope.Current;
            }
            for (int i = 0; i < eval.Databases.Count; i++)
            {
                map["db:" + eval.Databases[i].Scope.Name] = Flat(eval.Databases[i].Scope.Current);
            }
            return map;
        }
    }

    // 审计事件的字段。只有键（ProgID、u8Home 下的文件名、库名、对象名），没有完整路径、连接串和账套数据。
    internal static class CompatAudit
    {
        public static Dictionary<string, object> Check(CompatEval eval, CompatRound round)
        {
            Dictionary<string, object> evt = new Dictionary<string, object>();
            evt["summary"] = eval.Summary;
            Dictionary<string, object> sections = new Dictionary<string, object>();
            for (int i = 0; i < eval.Sections.Count; i++)
            {
                CompatScopeEval s = eval.Sections[i];
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["status"] = s.Status;
                one["items"] = CompatView.Count(s.Scope);
                one["changes"] = s.Changes;
                sections[s.Scope.Name] = one;
            }
            evt["sections"] = sections;
            evt["duration_ms"] = round.DurationMs;
            if (round.Error != null)
            {
                evt["error"] = round.Error;
            }
            return evt;
        }

        public static Dictionary<string, object> Db(CompatEval eval, string key, long durationMs)
        {
            Dictionary<string, object> evt = new Dictionary<string, object>();
            evt["db"] = key;
            evt["status"] = "unknown";
            for (int i = 0; i < eval.Databases.Count; i++)
            {
                CompatScopeEval d = eval.Databases[i];
                if (string.Equals(d.Scope.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    evt["status"] = d.Status;
                    evt["objects"] = CompatView.Count(d.Scope);
                    evt["changes"] = d.Changes;
                    if (d.Scope.Error != null)
                    {
                        evt["error"] = d.Scope.Error;
                    }
                }
            }
            evt["duration_ms"] = durationMs;
            return evt;
        }

        public static Dictionary<string, object> Drift(CompatEval eval, int maxKeys)
        {
            Dictionary<string, object> evt = new Dictionary<string, object>();
            List<object> keys = new List<object>();
            for (int i = 0; i < eval.Changes.Count && keys.Count < maxKeys; i++)
            {
                keys.Add(Line(eval.Changes[i]));
            }
            evt["changes"] = eval.Changes.Count;
            evt["keys"] = keys;
            List<object> absolute = new List<object>();
            for (int i = 0; i < eval.Sections.Count; i++)
            {
                if (eval.Sections[i].Scope.Name == CompatSections.Signatures && eval.Sections[i].Status == "drift")
                {
                    absolute.Add(eval.Sections[i].Scope.Name);
                }
            }
            evt["absolute"] = absolute;
            return evt;
        }

        // 范围、键、变化；补丁的键是注册表子键，另带显示名；依赖另带有差异的对象名。
        static string Line(CompatChange c)
        {
            object value = c.After ?? c.Before;
            string text = c.Scope + " " + c.Key + " " + c.Change;
            if (c.Scope == CompatSections.Patches)
            {
                return text + " " + CompatPatches.Text(value, "name");
            }
            Dictionary<string, object> deps = value as Dictionary<string, object>;
            if (deps == null || !CompatDiff.IsDb(c.Scope))
            {
                return text;
            }
            return text + " " + string.Join(",", CompatNames.Set(deps.Keys, ((Dictionary<string, object>)c.Before ?? deps).Keys));
        }

        // kept：这次没读到、沿用原来参照的条目；unread：没读到、也没有参照的。
        public static Dictionary<string, object> Accepted(CompatAccept accept)
        {
            Dictionary<string, object> evt = new Dictionary<string, object>();
            evt["sections"] = Counts(accept.Baseline.Sections);
            evt["databases"] = Counts(accept.Baseline.Databases);
            evt["note"] = accept.Baseline.Note;
            evt["kept"] = accept.Kept;
            evt["unread"] = accept.Unread;
            return evt;
        }

        public static Dictionary<string, object> Counts(Dictionary<string, CompatScope> scopes)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            List<string> keys = new List<string>(scopes.Keys);
            keys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                map[keys[i]] = scopes[keys[i]].Size;
            }
            return map;
        }
    }
}
