using System;
using System.Collections.Generic;

namespace U8Co
{
    // 权限快照缓存：键 = 账套 + 请求年度 + 登录年度 + 模块选项摘要 + 操作员，过期秒数取配置 permCacheSeconds（缺省 60，0 不缓存），最多 256 条。
    // 只在登录成功（或登录缓存命中）之后读，所以命中缓存不会绕过口令检查。登录失败时 StaExec 调 Forget 清掉该操作员。
    // 每次查缓存先做一次轻量的 AccInformation 选项查询（约 40 余行）：模块选项一变键就变、缓存立即失效；
    // 账套级开关（AA_BusObject_base）与授权行变更仍受 permCacheSeconds 过期时间约束。
    internal static class PermCache
    {
        const int MaxEntries = 256;
        public const int DefaultSeconds = 60;
        static volatile int _seconds = DefaultSeconds;
        static readonly object Gate = new object();
        static readonly Dictionary<string, PermContext> Map = new Dictionary<string, PermContext>(StringComparer.Ordinal);

        // 当前过期秒数（perm/snapshot 的 ttl_s、健康检查的 perm_cache_s 都读这里）。
        public static int Seconds
        {
            get { return _seconds; }
        }

        // 进程启动时按 permCacheSeconds 设置，0 不缓存：每次查询都重新读库，也不留条目。
        public static void Configure(int seconds)
        {
            _seconds = seconds < 0 ? 0 : seconds;
        }

        static long TtlTicks
        {
            get { return (long)_seconds * TimeSpan.TicksPerSecond; }
        }

        public static PermContext Get(object conn, string acc, int year, int dateYear, string op)
        {
            PermModuleOptions opts = PermModuleOptions.Load(conn);
            return Get(acc, year, dateYear, op, opts.Signature(),
                delegate { return PermLoad.Load(conn, acc, year, dateYear, op, opts); });
        }

        // 读库的动作由调用方给出（自检用）。
        internal static PermContext Get(string acc, int year, int dateYear, string op, Func<PermContext> load)
        {
            return Get(acc, year, dateYear, op, "", load);
        }

        internal static PermContext Get(string acc, int year, int dateYear, string op, string optKey, Func<PermContext> load)
        {
            long ttl = TtlTicks;
            if (ttl <= 0)
            {
                return load();
            }
            string key = KeyOf(acc, year, dateYear, op, optKey);
            long now = DateTime.UtcNow.Ticks;
            lock (Gate)
            {
                PermContext hit;
                if (Map.TryGetValue(key, out hit))
                {
                    if (now - hit.LoadedTicks < ttl && now >= hit.LoadedTicks)
                    {
                        return hit;
                    }
                    Map.Remove(key);
                }
            }
            // 读库在锁外：同一操作员并发时各读一次，最后写入的留下，结果相同。
            PermContext fresh = load();
            lock (Gate)
            {
                Purge(DateTime.UtcNow.Ticks, ttl);
                Map[key] = fresh;
            }
            return fresh;
        }

        // 登录失败：删掉该账套、该操作员的所有年度的条目。
        public static void Forget(string acc, string op)
        {
            string prefix = Part(acc) + "|";
            string tail = "|" + Part(Upper(op));
            lock (Gate)
            {
                List<string> drop = new List<string>();
                foreach (string key in Map.Keys)
                {
                    if (key.StartsWith(prefix, StringComparison.Ordinal) && key.EndsWith(tail, StringComparison.Ordinal))
                    {
                        drop.Add(key);
                    }
                }
                for (int i = 0; i < drop.Count; i++)
                {
                    Map.Remove(drop[i]);
                }
            }
        }

        // 追加到 StaWorker.HealthJson（紧跟 LoginCache 的片段）：当前生效的过期秒数，0 即不缓存。
        public static string HealthFragment()
        {
            return ",\"perm_cache_s\":" + _seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        internal static int Count
        {
            get
            {
                lock (Gate)
                {
                    return Map.Count;
                }
            }
        }

        public static void Clear()
        {
            lock (Gate)
            {
                Map.Clear();
            }
        }

        // 调用方持有 Gate。先丢过期的，仍满就丢最早读的。
        static void Purge(long now, long ttl)
        {
            List<string> stale = new List<string>();
            string oldest = null;
            long oldestTicks = long.MaxValue;
            foreach (KeyValuePair<string, PermContext> pair in Map)
            {
                if (now - pair.Value.LoadedTicks >= ttl)
                {
                    stale.Add(pair.Key);
                }
                else if (pair.Value.LoadedTicks < oldestTicks)
                {
                    oldestTicks = pair.Value.LoadedTicks;
                    oldest = pair.Key;
                }
            }
            for (int i = 0; i < stale.Count; i++)
            {
                Map.Remove(stale[i]);
            }
            if (Map.Count >= MaxEntries && oldest != null)
            {
                Map.Remove(oldest);
            }
        }

        // 每段带长度前缀，操作员里有分隔符也不会撞键。操作员不分大小写（U8 登录不分）；末尾保持操作员段供 Forget 匹配。
        internal static string KeyOf(string acc, int year, int dateYear, string op)
        {
            return KeyOf(acc, year, dateYear, op, "");
        }

        internal static string KeyOf(string acc, int year, int dateYear, string op, string optKey)
        {
            return Part(acc) + "|" + year.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|"
                + dateYear.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + Part(optKey) + "|"
                + Part(Upper(op));
        }

        static string Upper(string text)
        {
            return (text ?? "").ToUpperInvariant();
        }

        static string Part(string text)
        {
            string value = text ?? "";
            return value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + value;
        }
    }
}
