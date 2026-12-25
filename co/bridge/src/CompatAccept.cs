using System;
using System.Collections.Generic;

namespace U8Co
{
    // 接受基线时新基线的内容：各范围最近一次成功的内容。这次没有读到的条目不丢掉还能用的参照：读到的字段用这次的，其余沿用
    // 上次读到的，再没有就用原来的（原基线加自动记录），列进 Kept；都没有的列进 Unread，第一次读到时自动记录。
    // 纯函数，参数不修改。
    internal sealed class CompatAccept
    {
        public readonly CompatInventory Baseline = new CompatInventory();
        public readonly List<string> Kept = new List<string>();
        public readonly List<string> Unread = new List<string>();
        readonly CompatInventory _old;
        readonly CompatInventory _recorded;

        // old 是原来的基线，没有为 null。
        public CompatAccept(CompatInventory state, CompatInventory old, string note)
        {
            _old = old;
            _recorded = old == null ? null : CompatAdopt.For(old, state.Recorded);
            Baseline.Id = Guid.NewGuid().ToString("N");
            Baseline.CheckedAt = state.CheckedAt;
            Baseline.AcceptedAt = CompatTime.Now();
            Baseline.Note = note ?? "";
            Baseline.BridgeVersion = AppInfo.Version;
            foreach (CompatScope scope in state.Sections.Values)
            {
                Baseline.Sections[scope.Name] = Section(scope);
            }
            foreach (CompatScope scope in state.Databases.Values)
            {
                Database(scope);
            }
            if (old != null)
            {
                Unseen(old, state);
                Unseen(_recorded, state);
            }
        }

        CompatScope Reference(CompatScope scope, bool db)
        {
            return CompatAdopt.Merge(CompatDiff.Find(_old, scope, db), CompatDiff.Find(_recorded, scope, db));
        }

        CompatScope Section(CompatScope scope)
        {
            CompatScope old = Reference(scope, false);
            SortedDictionary<string, object> items = CompatScope.NewItems();
            foreach (KeyValuePair<string, object> pair in scope.Items ?? CompatScope.NewItems())
            {
                object known;
                object value = pair.Value;
                if (CompatFacts.Unread(value) && old != null && old.Items.TryGetValue(pair.Key, out known) && !CompatFacts.Unread(known))
                {
                    value = CompatFacts.Carry(value, known);
                }
                items[pair.Key] = value;
                if (CompatFacts.Failed(pair.Value))
                {
                    (CompatFacts.Unread(value) ? Unread : Kept).Add(scope.Name + " " + pair.Key);
                }
            }
            return scope.With(items, scope.Watched);
        }

        void Database(CompatScope scope)
        {
            CompatScope use = scope.Items != null ? scope : Reference(scope, true);
            if (use == null)
            {
                Unread.Add("db:" + scope.Name);
                return;
            }
            if (use != scope)
            {
                Kept.Add("db:" + scope.Name);
            }
            Baseline.Databases[scope.Name] = use.With(use.Items, use.Watched);
        }

        // state.json 里没有的账套库（如文件损坏）：原来有的参照留着。
        void Unseen(CompatInventory inv, CompatInventory state)
        {
            foreach (CompatScope scope in inv.Databases.Values)
            {
                if (!state.Databases.ContainsKey(scope.Name) && !Baseline.Databases.ContainsKey(scope.Name))
                {
                    Database(scope.With(null, scope.Watched));
                }
            }
        }
    }
}
