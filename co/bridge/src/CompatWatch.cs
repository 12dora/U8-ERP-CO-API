using System.Collections.Generic;

namespace U8Co
{
    // 比较一个范围的两份内容，哪些差异算 U8 的变化只在这里定。监控什么是桥自己的名单，比较的是 U8 的状态：名单变了不是 U8 变了。
    // - 账套库：名单里写明的对象出现、消失算；只由名字模式匹配到的对象（用户新建、停用一类设置时增减的表）出现、消失不算。
    //   两边都有的对象，列、参数、定义、依赖、触发器的增减和变化都算；*_extradefine（扩展自定义项）表多出列不算。
    //   已接受的基线写明某个对象不存在时，它出现总是算，不会被自动记录盖过。
    //   定义为 CompatFacts.NotCompared 的等于没有监控：以后读到定义时自动记录，之后照它比较。
    // - patches：清单是全部已装程序，匹配 compatPatchVendors 的才比较，两边用同一份配置。
    // - signatures：不匹配、缺失的行总是差异，其余的都不是。
    // - 其余各节：被监控的文件在 U8 里不存在时也有值，条目增减只来自桥自己的名单，不算。
    // Changes 是差异；Fresh 是之前没有、要自动记录的条目（CompatAdopt）。
    internal sealed class CompatWatch
    {
        const string UserColumns = "_extradefine";
        readonly string _scope;
        readonly CompatScope _before;
        readonly CompatScope _now;
        readonly string[] _vendors;
        public readonly List<CompatChange> Changes = new List<CompatChange>();
        public readonly SortedDictionary<string, object> Fresh = CompatScope.NewItems();

        // before 为 null 表示没有可比的，now 必须有内容。
        public CompatWatch(string scope, CompatScope before, CompatScope now, string[] vendors)
        {
            _scope = scope;
            _before = before;
            _now = now;
            _vendors = vendors;
        }

        public CompatWatch Run()
        {
            foreach (KeyValuePair<string, object> pair in _now.Items)
            {
                object old = null;
                if (_before != null)
                {
                    _before.Items.TryGetValue(pair.Key, out old);
                }
                Compare(pair.Key, old, pair.Value);
            }
            if (_before != null)
            {
                foreach (KeyValuePair<string, object> pair in _before.Items)
                {
                    if (!_now.Items.ContainsKey(pair.Key))
                    {
                        Gone(pair.Key, pair.Value);
                    }
                }
            }
            Changes.Sort(CompatDiff.Compare);
            return this;
        }

        void Compare(string key, object old, object now)
        {
            CompatParts parts = now as CompatParts;
            if (parts != null)
            {
                Object(key, (CompatParts)old, parts);
            }
            else if (_scope == CompatSections.Signatures)
            {
                Signature(key, old, now);
            }
            else if (_scope == CompatSections.Patches && _before != null)
            {
                Patch(key, old, now);
            }
            else
            {
                Item(key, old, now);
            }
        }

        void Gone(string key, object old)
        {
            CompatParts parts = old as CompatParts;
            if (parts != null && _before.Watched.Contains(key) && CompatNames.Covers(_now.Watched, key))
            {
                Report(CompatParts.KeyOf(key, CompatParts.Kind), KindOf(parts), null);
            }
            else if (_scope == CompatSections.Patches)
            {
                Patch(key, old, null);
            }
        }

        internal static object KindOf(CompatParts parts)
        {
            object kind;
            return parts.TryGetValue(CompatParts.Kind, out kind) ? kind : "";
        }

        void Signature(string key, object old, object now)
        {
            if ("ok".Equals(now))
            {
                if (old == null || CompatFacts.Unread(old))
                {
                    Fresh[key] = now;
                }
            }
            else if (!CompatFacts.Unread(now))
            {
                Report(key, CompatFacts.Unread(old) ? null : old, now);
            }
        }

        void Patch(string key, object old, object now)
        {
            if ((CompatPatches.Relevant(_vendors, old) || CompatPatches.Relevant(_vendors, now)) && !CompatFacts.Same(old, now))
            {
                Report(key, old, now);
            }
        }

        // 之前没读全、这次读到了的：读到的部分没有差异就记下完整的一份。
        void Item(string key, object old, object now)
        {
            if (old != null && !CompatFacts.Same(old, now))
            {
                Report(key, old, now);
            }
            else if ((old == null || CompatFacts.Unread(old)) && !CompatFacts.Unread(now))
            {
                Fresh[key] = now;
            }
        }

        void Object(string name, CompatParts old, CompatParts now)
        {
            if (old != null)
            {
                Parts(name, old, now);
            }
            else if (_before != null && _before.Watched.Contains(name))
            {
                Report(CompatParts.KeyOf(name, CompatParts.Kind), null, KindOf(now));
            }
            else
            {
                Fresh[name] = now;
            }
        }

        void Parts(string name, CompatParts old, CompatParts now)
        {
            CompatParts more = new CompatParts();
            foreach (KeyValuePair<string, object> pair in now)
            {
                object known;
                string key = CompatParts.KeyOf(name, pair.Key);
                if (old.TryGetValue(pair.Key, out known))
                {
                    Part(key, known, pair.Value);
                    object learned = Learned(known, pair.Value);
                    if (learned != null)
                    {
                        more[pair.Key] = learned;
                    }
                }
                else if (pair.Key[0] == '.' && CompatNames.Like(name, "%" + UserColumns))
                {
                    more[pair.Key] = pair.Value;
                }
                else
                {
                    Report(key, null, pair.Value);
                }
            }
            foreach (KeyValuePair<string, object> pair in old)
            {
                if (!now.ContainsKey(pair.Key))
                {
                    Report(CompatParts.KeyOf(name, pair.Key), pair.Value, null);
                }
            }
            if (more.Count > 0)
            {
                Fresh[name] = more;
            }
        }

        // 之前不比较、现在读到了定义的部分（依赖逐个对象看）；没有为 null。
        static object Learned(object old, object now)
        {
            Dictionary<string, object> before = old as Dictionary<string, object>;
            Dictionary<string, object> after = now as Dictionary<string, object>;
            if (before == null || after == null)
            {
                return CompatFacts.NotCompared.Equals(old) && !CompatFacts.NotCompared.Equals(now) ? now : null;
            }
            Dictionary<string, object> learned = new Dictionary<string, object>(CompatNames.Comparer);
            foreach (KeyValuePair<string, object> pair in after)
            {
                object known;
                object one = before.TryGetValue(pair.Key, out known) ? Learned(known, pair.Value) : null;
                if (one != null)
                {
                    learned[pair.Key] = one;
                }
            }
            return learned.Count > 0 ? learned : null;
        }

        // 依赖只列有差异的对象。
        void Part(string key, object old, object now)
        {
            if (CompatFacts.Same(old, now))
            {
                return;
            }
            Dictionary<string, object> before = old as Dictionary<string, object>;
            Dictionary<string, object> after = now as Dictionary<string, object>;
            if (before == null || after == null)
            {
                Report(key, old, now);
                return;
            }
            List<string> names = CompatFacts.Differing(before, after);
            Report(key, CompatFacts.Pick(before, names), CompatFacts.Pick(after, names));
        }

        void Report(string key, object before, object after)
        {
            CompatChange c = new CompatChange();
            c.Scope = _scope;
            c.Key = key;
            c.Change = before == null ? "added" : after == null ? "removed" : "changed";
            c.Before = before;
            c.After = after;
            Changes.Add(c);
        }
    }
}
