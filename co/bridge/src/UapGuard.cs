using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 通用报表的护栏：每个调用方 + 账套同时只跑一个请求（含翻页），报表组件执行（GetSql）每分钟不超过 ratePerMinute 次；
    // 超出回 429 rate_limited，detail.retry_after_seconds 是建议等待秒数（API 补 Retry-After 头）。只在内存里记数，重启清零。
    internal static class UapGuard
    {
        const long Window = 60L * TimeSpan.TicksPerSecond;
        static readonly object Gate = new object();
        static readonly Dictionary<string, List<long>> Hits = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        static readonly HashSet<string> Busy = new HashSet<string>(StringComparer.Ordinal);

        // 稀缺产品包缺省成员（租约读不到包成员时用）：HK 是成本管理 CA。
        static readonly Dictionary<string, string[]> KnownPacks = BuildKnown();

        static Dictionary<string, string[]> BuildKnown()
        {
            Dictionary<string, string[]> map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            map["HK"] = new string[] { "CA" };
            return map;
        }

        public static string KeyOf(WorkItem item)
        {
            string caller = item == null ? null : item.Caller;
            string who = caller != null && caller.Length > 0 ? "c:" + caller : "o:" + (item == null ? "" : item.Operator ?? "");
            return (item == null ? "" : item.Acc ?? "") + "|" + who;
        }

        // 占住并发名额；同一键已有请求在跑时 429。返回的键交给 Leave。
        public static string Enter(string key)
        {
            lock (Gate)
            {
                if (!Busy.Add(key))
                {
                    throw Limited(5, "同一调用方在该账套上已有通用报表在运行，请稍后重试");
                }
            }
            return key;
        }

        public static void Leave(string key)
        {
            if (key == null)
            {
                return;
            }
            lock (Gate)
            {
                Busy.Remove(key);
            }
        }

        // 记一次报表组件执行；一分钟内已满时 429，不记。now 为 UTC 刻度（自检传入）。
        public static void Count(string key, int perMinute, long now)
        {
            lock (Gate)
            {
                List<long> list;
                if (!Hits.TryGetValue(key, out list))
                {
                    list = new List<long>();
                    Hits[key] = list;
                }
                list.RemoveAll(delegate(long t) { return now - t >= Window; });
                if (list.Count >= perMinute)
                {
                    long wait = (list[0] + Window - now + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond;
                    throw Limited((int)Math.Max(1L, wait), "通用报表每分钟最多运行 "
                        + perMinute.ToString(CultureInfo.InvariantCulture) + " 次，请稍后重试");
                }
                list.Add(now);
            }
        }

        static BridgeException Limited(int seconds, string message)
        {
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["retry_after_seconds"] = seconds;
            return new BridgeException(429, "rate_limited", message).WithDetail(detail);
        }

        // 自检用：清空计数与并发名额。
        internal static void ResetForTest()
        {
            lock (Gate)
            {
                Hits.Clear();
                Busy.Clear();
            }
        }

        public static bool IsScarce(string sub)
        {
            return IsScarce(sub, UapConfig.Current.ScarcePacks, LicenseState.Packs());
        }

        // 子系统属于配置的稀缺产品包：先看租约读到的包成员，读不到该包时用缺省成员表。
        internal static bool IsScarce(string sub, string[] packs, Dictionary<string, LicensePack> live)
        {
            if (sub == null || packs == null)
            {
                return false;
            }
            for (int i = 0; i < packs.Length; i++)
            {
                if (InPack(sub, packs[i], live))
                {
                    return true;
                }
            }
            return false;
        }

        static bool InPack(string sub, string pack, Dictionary<string, LicensePack> live)
        {
            LicensePack p;
            if (live != null && live.TryGetValue(pack, out p) && p != null && p.Modules.Count > 0)
            {
                return p.Modules.Exists(delegate(string m) { return string.Equals(m, sub, StringComparison.OrdinalIgnoreCase); });
            }
            string[] known;
            return KnownPacks.TryGetValue(pack, out known) && Array.IndexOf(known, sub.ToUpperInvariant()) >= 0;
        }
    }
}
