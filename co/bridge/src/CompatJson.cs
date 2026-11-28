using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace U8Co
{
    // CompatInventory 与 JSON 对象（JavaScriptSerializer 的字典）互转。读文件时形状不对一律抛 InvalidDataException：
    // format 必须是 1，时间（含文件事实里的 mtime_utc、previous 的 checked_at）都必须是 yyyy-MM-ddTHH:mm:ssZ，absolute 必须是布尔；
    // 两种文件都必须有 sections，基线还必须有 accepted_at，且 sections 不能为空。
    // 账套库条目除 UFSystem（不区分大小写，读回后用规范名）外都必须带账套号，没有的丢掉并计入 Dropped。
    internal static class CompatJson
    {
        public const int Format = 1;
        const int MaxJson = 256 * 1024 * 1024;

        // 解析文件文本。空对象 {} 按没有文件处理（warning 说明）；形状不对返回 null，error 为原因；
        // 丢了缺少账套号的库时返回清单，error 也有值（这份文件的状态记 unknown）。
        public static CompatInventory Parse(string name, string text, bool baseline, out string error, out string warning)
        {
            return Parse(name, text, baseline, false, out error, out warning);
        }

        // serverOnly：先去掉 databases 再校验，账套库部分的问题不影响服务器侧（--check-compat）。
        public static CompatInventory Parse(string name, string text, bool baseline, bool serverOnly, out string error,
            out string warning)
        {
            error = null;
            warning = null;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = MaxJson;
                Dictionary<string, object> map = ser.DeserializeObject(text) as Dictionary<string, object>;
                if (map != null && map.Count == 0)
                {
                    warning = name + " 是空对象，按没有这个文件处理";
                    return null;
                }
                if (serverOnly && map != null)
                {
                    map.Remove("databases");
                }
                CompatInventory inv = FromMap(map, baseline);
                if (inv.Dropped > 0)
                {
                    error = name + " 有 " + inv.Dropped.ToString(CultureInfo.InvariantCulture) + " 个账套库缺少账套号，已忽略";
                }
                return inv;
            }
            catch (Exception ex)
            {
                error = name + " 无法读取（" + ex.GetType().Name + "）";
                return null;
            }
        }

        public static string Serialize(CompatInventory inv, bool baseline)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = MaxJson;
            return ser.Serialize(ToMap(inv, baseline));
        }

        public static Dictionary<string, object> ToMap(CompatInventory inv, bool baseline)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["format"] = Format;
            if (baseline)
            {
                map["accepted_at"] = inv.AcceptedAt;
                map["note"] = inv.Note ?? "";
                map["bridge_version"] = inv.BridgeVersion ?? AppInfo.Version;
            }
            map["checked_at"] = inv.CheckedAt;
            map["sections"] = ScopesMap(inv.Sections, false);
            map["databases"] = ScopesMap(inv.Databases, true);
            return map;
        }

        static Dictionary<string, object> ScopesMap(Dictionary<string, CompatScope> scopes, bool db)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            List<string> keys = new List<string>(scopes.Keys);
            keys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                map[scopes[keys[i]].Name] = ScopeMap(scopes[keys[i]], db);
            }
            return map;
        }

        static Dictionary<string, object> ScopeMap(CompatScope scope, bool db)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["checked_at"] = scope.CheckedAt;
            map["error"] = scope.Error;
            if (db)
            {
                map["acc"] = Acc(scope);
                map["year"] = Year(scope);
                map["refs"] = scope.Refs;
            }
            else
            {
                map["absolute"] = scope.Absolute;
            }
            map["items"] = scope.Items;
            if (scope.Items == null && scope.Previous != null)
            {
                Dictionary<string, object> prev = new Dictionary<string, object>();
                prev["checked_at"] = scope.Previous.CheckedAt;
                prev["items"] = scope.Previous.Items;
                map["previous"] = prev;
            }
            return map;
        }

        // 输出用的账套号、年度：UFSystem 与没有年度的为 null。
        public static object Acc(CompatScope scope)
        {
            return CompatScope.IsSystemDb(scope.Name) ? null : scope.Acc;
        }

        public static object Year(CompatScope scope)
        {
            return CompatScope.IsSystemDb(scope.Name) || scope.Year <= 0 ? null : (object)scope.Year;
        }

        public static CompatInventory FromMap(Dictionary<string, object> map, bool baseline)
        {
            if (map == null)
            {
                throw new InvalidDataException("不是 JSON 对象");
            }
            object format;
            if (!map.TryGetValue("format", out format) || !(format is int) || (int)format != Format)
            {
                throw new InvalidDataException("format 无效");
            }
            CompatInventory inv = new CompatInventory();
            inv.CheckedAt = Time(map, "checked_at");
            inv.AcceptedAt = Time(map, "accepted_at");
            inv.Note = Text(map, "note");
            inv.BridgeVersion = Text(map, "bridge_version");
            Dictionary<string, object> sections = Object(map, "sections");
            Require(inv, sections, baseline);
            ReadSections(sections, inv);
            ReadDatabases(Object(map, "databases"), inv);
            return inv;
        }

        // 写入方总会写的结构：sections；基线另有 accepted_at，sections 不为空（没有服务器侧各节的基线没有可比的东西）。
        static void Require(CompatInventory inv, Dictionary<string, object> sections, bool baseline)
        {
            if (sections == null)
            {
                throw new InvalidDataException("缺少 sections");
            }
            if (baseline && (inv.AcceptedAt == null || sections.Count == 0))
            {
                throw new InvalidDataException("基线缺少 accepted_at，或 sections 为空");
            }
        }

        static void ReadSections(Dictionary<string, object> map, CompatInventory inv)
        {
            if (map == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                Dictionary<string, object> raw = Scope(pair);
                CompatScope scope = Common(pair.Key, raw);
                scope.Absolute = Flag(raw, "absolute");
                inv.Sections[pair.Key] = scope;
            }
        }

        static void ReadDatabases(Dictionary<string, object> map, CompatInventory inv)
        {
            if (map == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                Dictionary<string, object> raw = Scope(pair);
                bool system = CompatScope.IsSystemDb(pair.Key);
                CompatScope scope = Common(system ? CompatDbProbe.UfSystem : pair.Key, raw);
                scope.Acc = system ? null : Text(raw, "acc");
                if (!system && string.IsNullOrEmpty(scope.Acc))
                {
                    inv.Dropped++;
                    continue;
                }
                scope.Year = system ? 0 : YearOf(raw);
                scope.Refs = Text(raw, "refs");
                inv.Databases[scope.Name] = scope;
            }
        }

        static Dictionary<string, object> Scope(KeyValuePair<string, object> pair)
        {
            Dictionary<string, object> raw = pair.Value as Dictionary<string, object>;
            if (raw == null)
            {
                throw new InvalidDataException("范围 " + pair.Key + " 不是对象");
            }
            return raw;
        }

        static CompatScope Common(string name, Dictionary<string, object> raw)
        {
            CompatScope scope = new CompatScope();
            scope.Name = name;
            scope.CheckedAt = Time(raw, "checked_at");
            scope.Error = Text(raw, "error");
            scope.Items = Items(raw);
            Dictionary<string, object> prev = Object(raw, "previous");
            if (prev == null)
            {
                return scope;
            }
            // 有当前清单时 previous 不用，但同样校验。
            CompatScope old = new CompatScope();
            old.Name = name;
            old.CheckedAt = Time(prev, "checked_at");
            old.Items = Items(prev);
            if (scope.Items == null && old.Items != null)
            {
                scope.Previous = old;
            }
            return scope;
        }

        static int YearOf(Dictionary<string, object> raw)
        {
            object value;
            if (!raw.TryGetValue("year", out value) || value == null)
            {
                return 0;
            }
            if (!(value is int))
            {
                throw new InvalidDataException("year 不是整数");
            }
            return (int)value;
        }

        static SortedDictionary<string, object> Items(Dictionary<string, object> raw)
        {
            Dictionary<string, object> map = Object(raw, "items");
            if (map == null)
            {
                return null;
            }
            SortedDictionary<string, object> items = CompatScope.NewItems();
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (!(pair.Value is string) && !(pair.Value is Dictionary<string, object>))
                {
                    throw new InvalidDataException("条目 " + pair.Key + " 的值无效");
                }
                Dictionary<string, object> facts = pair.Value as Dictionary<string, object>;
                if (facts != null)
                {
                    Time(facts, "mtime_utc");
                }
                items[pair.Key] = pair.Value;
            }
            return items;
        }

        static string Time(Dictionary<string, object> map, string key)
        {
            string text = Text(map, key);
            if (text != null && !CompatTime.Valid(text))
            {
                throw new InvalidDataException(key + " 不是 UTC 时间");
            }
            return text;
        }

        // 没有这个键为 false；有就必须是布尔。
        static bool Flag(Dictionary<string, object> map, string key)
        {
            object value;
            if (!map.TryGetValue(key, out value))
            {
                return false;
            }
            if (!(value is bool))
            {
                throw new InvalidDataException(key + " 不是布尔");
            }
            return (bool)value;
        }

        static string Text(Dictionary<string, object> map, string key)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null)
            {
                return null;
            }
            string text = value as string;
            if (text == null)
            {
                throw new InvalidDataException(key + " 不是字符串");
            }
            return text;
        }

        static Dictionary<string, object> Object(Dictionary<string, object> map, string key)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null)
            {
                return null;
            }
            Dictionary<string, object> obj = value as Dictionary<string, object>;
            if (obj == null)
            {
                throw new InvalidDataException(key + " 不是对象");
            }
            return obj;
        }

        // 比较用的规范文本：对象按键排序，数字一律按十进制不变区域格式（文件里读回的 int 与探测得到的 long 相同）。
        public static string Canon(object value)
        {
            if (value == null)
            {
                return "null";
            }
            string text = value as string;
            if (text != null)
            {
                return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            }
            if (value is bool)
            {
                return (bool)value ? "true" : "false";
            }
            IDictionary dict = value as IDictionary;
            if (dict != null)
            {
                return CanonDict(dict);
            }
            if (value is int || value is long || value is decimal || value is double)
            {
                return Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            }
            return "\"" + Convert.ToString(value, CultureInfo.InvariantCulture) + "\"";
        }

        static string CanonDict(IDictionary dict)
        {
            List<string> keys = new List<string>();
            foreach (object key in dict.Keys)
            {
                keys.Add(Convert.ToString(key, CultureInfo.InvariantCulture));
            }
            keys.Sort(StringComparer.Ordinal);
            List<string> parts = new List<string>(keys.Count);
            for (int i = 0; i < keys.Count; i++)
            {
                parts.Add(Canon(keys[i]) + ":" + Canon(dict[keys[i]]));
            }
            return "{" + string.Join(",", parts.ToArray()) + "}";
        }
    }
}
