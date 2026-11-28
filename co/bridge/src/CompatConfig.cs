using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 兼容性自检的三个配置键：compatIntervalMinutes（服务器侧探测间隔，0–1440，0 只在启动时跑，缺省 60）、
    // compatDailyDb（每个账套库每天第一次业务登录后顺带探测库结构，缺省 true）、
    // compatPatchVendors（patches 节按发行者或显示名匹配的厂商关键字，缺省 用友 / yonyou / ufida，[] 关掉这一节）。
    internal static class CompatRules
    {
        public const int MaxVendors = 20;
        public const int MaxVendorLength = 64;
        public static readonly string[] DefaultVendors = new string[] { "用友", "yonyou", "ufida" };

        public static void Load(BridgeConfig cfg, Dictionary<string, object> map)
        {
            cfg.CompatIntervalMinutes = BridgeConfig.OptionalInt(map, "compatIntervalMinutes", 60, 0, 1440);
            cfg.CompatDailyDb = ConfigRules.OptionalBool(map, "compatDailyDb", true);
            cfg.CompatPatchVendors = Vendors(map);
        }

        static string[] Vendors(Dictionary<string, object> map)
        {
            object raw;
            if (!map.TryGetValue("compatPatchVendors", out raw))
            {
                return (string[])DefaultVendors.Clone();
            }
            IList list = raw as IList;
            if (list == null || list.Count > MaxVendors)
            {
                throw new InvalidOperationException("compatPatchVendors 必须是至多 " + MaxVendors + " 个字符串的数组");
            }
            List<string> vendors = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < list.Count; i++)
            {
                string text = list[i] as string;
                string trimmed = text == null ? "" : text.Trim();
                if (trimmed.Length == 0 || trimmed.Length > MaxVendorLength)
                {
                    throw new InvalidOperationException("compatPatchVendors 的每一项必须是 1 到 " + MaxVendorLength + " 个字符的字符串");
                }
                if (!seen.Add(trimmed))
                {
                    throw new InvalidOperationException("compatPatchVendors 含重复项 " + trimmed);
                }
                vendors.Add(trimmed);
            }
            return vendors.ToArray();
        }

        public static string[] Describe(BridgeConfig cfg)
        {
            string interval = cfg.CompatIntervalMinutes == 0 ? "0（只在启动时）" : cfg.CompatIntervalMinutes + " 分钟";
            string vendors = cfg.CompatPatchVendors.Length == 0 ? "[]（不查已装补丁）" : string.Join(",", cfg.CompatPatchVendors);
            return new string[]
            {
                "compatIntervalMinutes（兼容性自检服务器侧探测间隔）: " + interval,
                "compatDailyDb（每个账套库每天第一次登录后顺带探测库结构）: " + (cfg.CompatDailyDb ? "true" : "false"),
                "compatPatchVendors（已装补丁按厂商筛选）: " + vendors
            };
        }
    }
}
