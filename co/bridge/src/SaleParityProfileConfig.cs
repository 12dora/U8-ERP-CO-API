using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8Co
{
    // config.json 的 parityProfile 配置加载与启动校验：
    // 形如 {"801": "profiles/801"}，目录内放 <route>.json（dispatch_from_order.json、invoice_from_dispatch.json）。
    // 缺省不启用；配置了就严格校验目录与文件，任何格式/内容问题在启动时抛 InvalidOperationException 拒绝启动。
    internal static class SaleParityProfileConfig
    {
        public const string Key = "parityProfile";
        const int MaxFileBytes = 2 * 1024 * 1024;
        static readonly Regex ColKeyPattern = new Regex("^(head|body)\\.[a-z0-9_]{1,128}\\z", RegexOptions.CultureInvariant);
        static readonly string[] TopKeys = new string[] { "ok", "route", "window", "n_docs", "n_lines", "columns", "skipped" };
        static readonly string[] WindowKeys = new string[] { "date_from", "date_to" };
        static readonly string[] ColKeys = new string[] { "class", "counts" };
        static readonly string[] CountKeys = new string[] { "SAME", "DIFF", "TARGET_NULL", "SOURCE_NULL", "BOTH_NULL" };
        static readonly string[] Classes = new string[]
        {
            SaleParityProfile.ClassCopy, SaleParityProfile.ClassOwn, SaleParityProfile.ClassMixed, SaleParityProfile.ClassUnknown
        };

        public static Dictionary<string, AccountParityProfile> Load(Dictionary<string, object> map, string[] allowedAccounts)
        {
            Dictionary<string, AccountParityProfile> result =
                new Dictionary<string, AccountParityProfile>(StringComparer.Ordinal);
            object raw;
            if (map == null || !map.TryGetValue(Key, out raw) || raw == null)
            {
                return result;
            }
            Dictionary<string, object> obj = raw as Dictionary<string, object>;
            if (obj == null)
            {
                throw new InvalidOperationException(Key + " 必须是对象，形如 {\"801\":\"profiles/801\"}");
            }
            string[] allowed = allowedAccounts ?? new string[0];
            foreach (KeyValuePair<string, object> pair in obj)
            {
                CheckAccount(pair.Key, allowed);
                string dir = ResolveDir(pair.Key, pair.Value);
                result[pair.Key] = LoadDir(dir);
            }
            return result;
        }

        public static AccountParityProfile For(BridgeConfig cfg, string acc)
        {
            Dictionary<string, AccountParityProfile> map = cfg == null ? null : cfg.ParityProfiles;
            AccountParityProfile found;
            if (map == null || string.IsNullOrEmpty(acc) || !map.TryGetValue(acc, out found))
            {
                return null;
            }
            return found;
        }

        public static ParityProfile ForRoute(BridgeConfig cfg, string acc, string route)
        {
            AccountParityProfile acct = For(cfg, acc);
            return acct == null ? null : acct.ForRoute(route);
        }

        public static string Describe(BridgeConfig cfg)
        {
            Dictionary<string, AccountParityProfile> map = cfg == null ? null : cfg.ParityProfiles;
            if (map == null || map.Count == 0)
            {
                return Key + "（单据画像）: 关闭";
            }
            List<string> accs = new List<string>(map.Keys);
            accs.Sort(StringComparer.Ordinal);
            List<string> parts = new List<string>(accs.Count);
            for (int i = 0; i < accs.Count; i++)
            {
                AccountParityProfile acct = map[accs[i]];
                List<string> routes = new List<string>(acct.ByRoute.Keys);
                routes.Sort(StringComparer.Ordinal);
                parts.Add(accs[i] + "=" + acct.Dir + "(" + string.Join(",", routes.ToArray()) + ")");
            }
            return Key + "（单据画像）: " + string.Join("; ", parts.ToArray());
        }

        // 从目录加载并严格校验已知路径的 <route>.json（--selftest 可直接传临时目录调用）。
        internal static AccountParityProfile LoadDir(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                throw new InvalidOperationException(Key + " 目录不存在：" + (dir ?? ""));
            }
            AccountParityProfile acct = new AccountParityProfile();
            acct.Dir = dir;
            string[] routes = SaleParityProfile.KnownRoutes;
            for (int i = 0; i < routes.Length; i++)
            {
                string file = Path.Combine(dir, routes[i] + ".json");
                if (!File.Exists(file))
                {
                    continue;
                }
                acct.ByRoute[routes[i]] = LoadFile(file, routes[i]);
            }
            if (acct.ByRoute.Count == 0)
            {
                throw new InvalidOperationException(Key + " 目录中没有画像文件：" + dir);
            }
            return acct;
        }

        static ParityProfile LoadFile(string file, string expectedRoute)
        {
            FileInfo info = new FileInfo(file);
            if (info.Length > MaxFileBytes)
            {
                throw new InvalidOperationException("画像文件过大：" + file);
            }
            string text;
            try
            {
                text = File.ReadAllText(file, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("画像文件无法读取：" + file + "（" + ex.Message + "）");
            }
            return ParseJson(text, expectedRoute);
        }

        // 纯 JSON 解析与严格校验（--selftest 直接测）。
        internal static ParityProfile ParseJson(string json, string expectedRoute)
        {
            object raw;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = MaxFileBytes;
                raw = ser.DeserializeObject(json ?? "");
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException("画像不是有效 JSON：" + ex.Message);
            }
            Dictionary<string, object> obj = raw as Dictionary<string, object>;
            if (obj == null)
            {
                throw new InvalidOperationException("画像顶层必须是 JSON 对象");
            }
            RejectUnknown(obj, TopKeys, "画像");
            string route = NeedString(obj, "route", "画像");
            if (SaleParityProfile.SpecFor(route) == null)
            {
                throw new InvalidOperationException("画像 route 不支持：" + route);
            }
            if (!string.IsNullOrEmpty(expectedRoute) && !string.Equals(route, expectedRoute, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("画像 route 与文件名不符：" + route + " != " + expectedRoute);
            }
            ParityProfile profile = new ParityProfile();
            profile.Route = route;
            ParseWindow(obj, profile);
            profile.NDocs = NeedNonNegInt(obj, "n_docs", "画像");
            ParseColumns(obj, profile);
            return profile;
        }

        static void ParseWindow(Dictionary<string, object> obj, ParityProfile profile)
        {
            Dictionary<string, object> win = NeedObj(obj, "window", "画像");
            RejectUnknown(win, WindowKeys, "画像.window");
            profile.DateFrom = NeedString(win, "date_from", "画像.window");
            profile.DateTo = NeedString(win, "date_to", "画像.window");
        }

        static void ParseColumns(Dictionary<string, object> obj, ParityProfile profile)
        {
            Dictionary<string, object> cols = NeedObj(obj, "columns", "画像");
            foreach (KeyValuePair<string, object> pair in cols)
            {
                string key = pair.Key.ToLowerInvariant();
                if (!ColKeyPattern.IsMatch(key))
                {
                    throw new InvalidOperationException("画像列名格式不合法：" + pair.Key);
                }
                Dictionary<string, object> entry = pair.Value as Dictionary<string, object>;
                if (entry == null)
                {
                    throw new InvalidOperationException("画像列项必须是对象：" + pair.Key);
                }
                RejectUnknown(entry, ColKeys, "画像.columns." + pair.Key);
                profile.Columns[key] = ParseCol(key, entry);
            }
        }

        static ProfileCol ParseCol(string key, Dictionary<string, object> entry)
        {
            string cls = NeedString(entry, "class", "画像.columns." + key);
            if (!Listed(Classes, cls))
            {
                throw new InvalidOperationException("画像列分类无效：" + key + "=" + cls);
            }
            Dictionary<string, object> countsObj = NeedObj(entry, "counts", "画像.columns." + key);
            RejectUnknown(countsObj, CountKeys, "画像.columns." + key + ".counts");
            ProfileCol col = new ProfileCol();
            col.Name = key;
            col.Class = cls;
            col.Counts.Same = NeedNonNegInt(countsObj, "SAME", key);
            col.Counts.Diff = NeedNonNegInt(countsObj, "DIFF", key);
            col.Counts.TargetNull = NeedNonNegInt(countsObj, "TARGET_NULL", key);
            col.Counts.SourceNull = NeedNonNegInt(countsObj, "SOURCE_NULL", key);
            col.Counts.BothNull = NeedNonNegInt(countsObj, "BOTH_NULL", key);
            // 分类以计数为准：旧规则生成或手工改过的文件，分类与计数不符就拒绝，避免把 1%–99% 的列当成「自有」而跳过。
            string expected = SaleParityProfile.Classify(col.Counts);
            if (!string.Equals(expected, cls, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("画像列分类与计数不符：" + key + "=" + cls + "，按计数应为 " + expected);
            }
            return col;
        }

        static void CheckAccount(string acc, string[] allowed)
        {
            if (!ConfigRules.AccountDigits(acc))
            {
                throw new InvalidOperationException(Key + " 的键必须是 3 位数字账套号：" + acc);
            }
            if (!Listed(allowed, acc))
            {
                throw new InvalidOperationException(Key + " 的账套必须在 allowedAccounts 里：" + acc);
            }
        }

        static string ResolveDir(string acc, object raw)
        {
            string text = raw as string;
            if (text == null || text.Trim().Length == 0)
            {
                throw new InvalidOperationException(Key + "." + acc + " 必须是非空目录路径");
            }
            text = text.Trim();
            string full = Path.IsPathRooted(text) ? text : Path.Combine(Paths.Root, text);
            return Paths.UnderRoot(full);
        }

        static Dictionary<string, object> NeedObj(Dictionary<string, object> map, string key, string where)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || !(raw is Dictionary<string, object>))
            {
                throw new InvalidOperationException(where + " 缺少对象字段 " + key);
            }
            return (Dictionary<string, object>)raw;
        }

        static string NeedString(Dictionary<string, object> map, string key, string where)
        {
            object raw;
            string text = map.TryGetValue(key, out raw) ? raw as string : null;
            if (string.IsNullOrEmpty(text))
            {
                throw new InvalidOperationException(where + " 缺少字符串字段 " + key);
            }
            return text;
        }

        static int NeedNonNegInt(Dictionary<string, object> map, string key, string where)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || !(raw is int) || (int)raw < 0)
            {
                throw new InvalidOperationException(where + " 字段 " + key + " 必须是非负整数");
            }
            return (int)raw;
        }

        static void RejectUnknown(Dictionary<string, object> map, string[] known, string where)
        {
            foreach (string key in map.Keys)
            {
                if (!Listed(known, key))
                {
                    throw new InvalidOperationException(where + " 含未知字段 " + key);
                }
            }
        }

        static bool Listed(string[] list, string value)
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (string.Equals(list[i], value, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
