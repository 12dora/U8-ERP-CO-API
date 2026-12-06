using System;
using System.Collections.Generic;

namespace U8Co
{
    // vouchers/view 的元数据缓存（卡片、模板项、枚举名），做法同 WfNodes：键带账套/年度（WfNodes.AccKey），
    // 每条 10 分钟过期（改了显示模板、枚举不重启也能跟上），最多 256 条，满了先丢过期的、还满就全清。
    // 账套键为空时不缓存。缓存里的对象只读；会被改的（模板项的 Row）由调用方取副本。
    internal sealed class ViewMetaCache<T> where T : class
    {
        internal const int Max = 256;
        internal static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(10);
        readonly TimeSpan _ttl;
        readonly object _gate = new object();
        readonly Dictionary<string, Entry> _map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        sealed class Entry
        {
            public T Value;
            public DateTime Expires;
        }

        internal ViewMetaCache(TimeSpan ttl)
        {
            _ttl = ttl;
        }

        internal int Count
        {
            get
            {
                lock (_gate)
                {
                    return _map.Count;
                }
            }
        }

        // 键：账套/年度|部分…；账套键为空返回 null（不缓存）。
        internal static string Key(string acc, string part)
        {
            return string.IsNullOrEmpty(acc) ? null : acc + "|" + (part ?? "").Trim();
        }

        internal T Get(string key)
        {
            if (key == null)
            {
                return null;
            }
            lock (_gate)
            {
                Entry entry;
                if (!_map.TryGetValue(key, out entry))
                {
                    return null;
                }
                if (entry.Expires > DateTime.UtcNow)
                {
                    return entry.Value;
                }
                _map.Remove(key);
                return null;
            }
        }

        internal void Put(string key, T value)
        {
            if (key == null || value == null)
            {
                return;
            }
            Entry entry = new Entry();
            entry.Value = value;
            entry.Expires = DateTime.UtcNow + _ttl;
            lock (_gate)
            {
                if (_map.Count >= Max && !_map.ContainsKey(key))
                {
                    Evict(DateTime.UtcNow);
                }
                _map[key] = entry;
            }
        }

        // 调用方持有 _gate。
        void Evict(DateTime now)
        {
            List<string> expired = new List<string>();
            foreach (KeyValuePair<string, Entry> pair in _map)
            {
                if (pair.Value.Expires <= now)
                {
                    expired.Add(pair.Key);
                }
            }
            foreach (string key in expired)
            {
                _map.Remove(key);
            }
            if (_map.Count >= Max)
            {
                _map.Clear();
            }
        }
    }

    // vouchers/view 用到的四份缓存（卡片、模板项、枚举取值、自定义项名称），另加 meta/view 的模板清单。
    internal static class VoucherViewCache
    {
        // 账套/年度|卡片号 → 卡片元数据（vouchers 一行、两个视图的列、表体表的标识列）。
        internal static readonly ViewMetaCache<ViewCard> Cards = new ViewMetaCache<ViewCard>(ViewMetaCache<ViewCard>.DefaultTtl);
        // 账套/年度|模板号 → 模板的全部可见项（取出后复制再用）。
        internal static readonly ViewMetaCache<List<ViewItem>> Items =
            new ViewMetaCache<List<ViewItem>>(ViewMetaCache<List<ViewItem>>.DefaultTtl);
        // 账套/年度|模板号 → 该模板全部枚举项的取值（EnumType → code → name）。
        internal static readonly ViewMetaCache<Dictionary<string, Dictionary<string, string>>> Enums =
            new ViewMetaCache<Dictionary<string, Dictionary<string, string>>>(
                ViewMetaCache<Dictionary<string, Dictionary<string, string>>>.DefaultTtl);

        // 账套/年度|userdef → 自定义项设置的名称（类别|字段名 → 项名、名称；ViewUserDef.Names）。
        internal static readonly ViewMetaCache<Dictionary<string, ViewUdName>> UserDefs =
            new ViewMetaCache<Dictionary<string, ViewUdName>>(ViewMetaCache<Dictionary<string, ViewUdName>>.DefaultTtl);

        // 账套/年度|卡片号 → 卡片的显示模板（缺省在前，meta/view 用，MetaView.Templates）。
        internal static readonly ViewMetaCache<List<ViewTpl>> Templates =
            new ViewMetaCache<List<ViewTpl>>(ViewMetaCache<List<ViewTpl>>.DefaultTtl);

        // 模板项的副本（OrderHead 会写 Row，缓存里的不改）。
        internal static List<ViewItem> Copy(List<ViewItem> items)
        {
            List<ViewItem> list = new List<ViewItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                list.Add(items[i].Copy());
            }
            return list;
        }
    }
}
