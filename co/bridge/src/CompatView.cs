using System;
using System.Collections.Generic;

namespace U8Co
{
    // compat/status、compat/check、--check-compat 的响应体：
    // {ok, summary, checked_at, baseline:{accepted_at, note}|null, sections:[…], databases:[…], changes:[…] (至多 200 条),
    //  changes_truncated[, inventory:{范围: {键: 值}}]}。范围名是节名，账套库为 db:<库名>。
    internal static class CompatView
    {
        public const int MaxChanges = 200;

        public static Dictionary<string, object> Status(CompatEval eval, CompatInventory latest, CompatInventory baseline,
            bool detail)
        {
            return CompatSnapshot.Build(eval, latest, baseline, true, null).Status(detail);
        }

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
                map["items"] = s.Scope.Items == null ? 0 : s.Scope.Items.Count;
                map["changes"] = s.Changes;
                map["error"] = s.Scope.Error;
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
                map["objects"] = Objects(d.Scope.Items);
                map["changes"] = d.Changes;
                map["error"] = d.Scope.Error;
                list.Add(map);
            }
            return list;
        }

        // 对象条目的键是裸对象名；列、参数、定义文本的键带 .、(、#。
        internal static int Objects(IDictionary<string, object> items)
        {
            if (items == null)
            {
                return 0;
            }
            int n = 0;
            foreach (string key in items.Keys)
            {
                if (key.IndexOfAny(new char[] { '.', '(', '#' }) < 0)
                {
                    n++;
                }
            }
            return n;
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
                map[eval.Sections[i].Scope.Name] = eval.Sections[i].Scope.Items;
            }
            for (int i = 0; i < eval.Databases.Count; i++)
            {
                map["db:" + eval.Databases[i].Scope.Name] = eval.Databases[i].Scope.Items;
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
                one["items"] = s.Scope.Items == null ? 0 : s.Scope.Items.Count;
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
                    evt["objects"] = CompatView.Objects(d.Scope.Items);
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
                keys.Add(eval.Changes[i].Scope + " " + eval.Changes[i].Key + " " + eval.Changes[i].Change);
            }
            evt["changes"] = eval.Changes.Count;
            evt["keys"] = keys;
            List<object> absolute = new List<object>();
            for (int i = 0; i < eval.Sections.Count; i++)
            {
                if (eval.Sections[i].Scope.Absolute)
                {
                    absolute.Add(eval.Sections[i].Scope.Name);
                }
            }
            evt["absolute"] = absolute;
            return evt;
        }

        public static Dictionary<string, object> Accepted(CompatInventory inv)
        {
            Dictionary<string, object> evt = new Dictionary<string, object>();
            evt["sections"] = Counts(inv.Sections);
            evt["databases"] = Counts(inv.Databases);
            evt["note"] = inv.Note ?? "";
            return evt;
        }

        public static Dictionary<string, object> Counts(Dictionary<string, CompatScope> scopes)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            List<string> keys = new List<string>(scopes.Keys);
            keys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                CompatScope s = scopes[keys[i]];
                map[keys[i]] = s.Items == null ? 0 : s.Items.Count;
            }
            return map;
        }
    }
}
