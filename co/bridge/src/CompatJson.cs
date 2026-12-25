using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace U8Co
{
    // CompatInventory 与 JSON 对象（JavaScriptSerializer 的字典）互转。读文件时形状不对一律抛 InvalidDataException：
    // format 必须是整数，时间（含文件事实里的 mtime_utc）都必须是 yyyy-MM-ddTHH:mm:ssZ；两种文件都必须有 sections，
    // 基线还必须有 id、accepted_at，且 sections 不能为空；state.json 还必须有 recorded（自动记录的部分，
    // baseline 是它所补充的基线的 id，有记录时必须有；各范围都必须有 items）。
    // 账套库条目除 UFSystem（读回后用规范名）外都必须带账套号。
    internal static class CompatJson
    {
        // 条目的内容、写法变了就加一：不同格式的文件互相不能比较，按没有这个文件处理。
        public const int Format = 2;
        const int MaxJson = 256 * 1024 * 1024;

        // 解析 baseline.json 或 state.json 的文本。形状不对返回 null，error 为原因；别的格式、空的基线 {} 按没有文件处理，note 说明。
        // serverOnly：先去掉账套库部分再校验，那部分的问题不影响服务器侧（--check-compat）。
        public static CompatInventory Parse(string text, bool baseline, bool serverOnly, out string error, out string note)
        {
            string name = baseline ? CompatStore.BaselineName : CompatStore.StateName;
            error = null;
            note = null;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = MaxJson;
                Dictionary<string, object> map = ser.DeserializeObject(text) as Dictionary<string, object>;
                note = NotUsable(name, map, baseline);
                if (note != null)
                {
                    return null;
                }
                if (serverOnly && map != null)
                {
                    map.Remove("databases");
                    DropDatabases(map);
                }
                return FromMap(map, baseline);
            }
            catch (Exception ex)
            {
                error = name + " 无法读取（" + ex.GetType().Name + "）";
                return null;
            }
        }

        static void DropDatabases(Dictionary<string, object> map)
        {
            object recorded;
            if (map.TryGetValue("recorded", out recorded) && recorded is Dictionary<string, object>)
            {
                ((Dictionary<string, object>)recorded).Remove("databases");
            }
        }

        static string NotUsable(string name, Dictionary<string, object> map, bool baseline)
        {
            if (baseline && map != null && map.Count == 0)
            {
                return name + " 是空对象，按没有这个文件处理";
            }
            object format;
            if (map == null || !map.TryGetValue("format", out format) || !(format is int) || (int)format == Format)
            {
                return null;
            }
            string text = name + " 的格式（" + ((int)format).ToString(CultureInfo.InvariantCulture) + "）与这一版自检（"
                + Format.ToString(CultureInfo.InvariantCulture) + "）不同，";
            return text + (baseline ? "不能比较：核对当前环境后用 --compat-accept 重新接受基线" : "按没有这个文件处理");
        }

        public static string Serialize(CompatInventory inv, bool baseline)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = MaxJson;
            return ser.Serialize(ToMap(inv, baseline));
        }

        static Dictionary<string, object> ToMap(CompatInventory inv, bool baseline)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["format"] = Format;
            if (baseline)
            {
                map["id"] = inv.Id;
                map["accepted_at"] = inv.AcceptedAt;
                map["note"] = inv.Note ?? "";
                map["bridge_version"] = inv.BridgeVersion;
            }
            map["checked_at"] = inv.CheckedAt;
            AddScopes(map, inv);
            if (!baseline)
            {
                Dictionary<string, object> recorded = new Dictionary<string, object>();
                recorded["baseline"] = inv.Recorded.Id;
                AddScopes(recorded, inv.Recorded);
                map["recorded"] = recorded;
            }
            return map;
        }

        static void AddScopes(Dictionary<string, object> map, CompatInventory inv)
        {
            map["sections"] = ScopesMap(inv.Sections, false);
            map["databases"] = ScopesMap(inv.Databases, true);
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
            map["items"] = scope.Items;
            if (db)
            {
                List<string> watched = new List<string>(scope.Watched);
                watched.Sort(StringComparer.Ordinal);
                map["acc"] = Acc(scope);
                map["year"] = Year(scope);
                map["watched"] = watched;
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

        static CompatInventory FromMap(Dictionary<string, object> map, bool baseline)
        {
            object format;
            if (map == null || !map.TryGetValue("format", out format) || !(format is int))
            {
                throw new InvalidDataException("不是 JSON 对象，或 format 无效");
            }
            CompatInventory inv = Scopes(map);
            inv.CheckedAt = Time(map, "checked_at");
            if (!baseline)
            {
                Dictionary<string, object> recorded = Object(map, "recorded");
                Require(recorded != null, "缺少 recorded");
                inv.Recorded = Scopes(recorded);
                inv.Recorded.Id = Text(recorded, "baseline");
                CheckRecorded(inv.Recorded);
                return inv;
            }
            inv.Id = Text(map, "id");
            inv.AcceptedAt = Time(map, "accepted_at");
            inv.Note = Text(map, "note");
            inv.BridgeVersion = Text(map, "bridge_version");
            // 没有服务器侧各节的基线没有可比的东西。
            Require(!string.IsNullOrEmpty(inv.Id) && inv.AcceptedAt != null && inv.Sections.Count > 0,
                "基线缺少 id、accepted_at，或 sections 为空");
            return inv;
        }

        // 不知道属于哪份基线、或没有内容的记录不能用，也不能当成没有记录：那样会把 U8 的变化重新记成参照。
        static void CheckRecorded(CompatInventory recorded)
        {
            List<CompatScope> scopes = new List<CompatScope>(recorded.Sections.Values);
            scopes.AddRange(recorded.Databases.Values);
            Require(scopes.Count == 0 || !string.IsNullOrEmpty(recorded.Id), "recorded 缺少 baseline");
            Require(scopes.TrueForAll(delegate(CompatScope scope) { return scope.Items != null; }), "recorded 的范围缺少 items");
        }

        static void Require(bool ok, string problem)
        {
            if (!ok)
            {
                throw new InvalidDataException(problem);
            }
        }

        static CompatInventory Scopes(Dictionary<string, object> map)
        {
            CompatInventory inv = new CompatInventory();
            Dictionary<string, object> sections = Object(map, "sections");
            Require(sections != null, "缺少 sections");
            foreach (string name in sections.Keys)
            {
                inv.Sections[name] = Common(name, sections, false);
            }
            Dictionary<string, object> databases = Object(map, "databases") ?? new Dictionary<string, object>();
            foreach (string name in databases.Keys)
            {
                CompatScope scope = Database(name, databases);
                inv.Databases[scope.Name] = scope;
            }
            return inv;
        }

        static CompatScope Database(string name, Dictionary<string, object> map)
        {
            bool system = CompatScope.IsSystemDb(name);
            CompatScope scope = Common(name, map, true);
            Dictionary<string, object> raw = Object(map, name);
            scope.Name = system ? CompatDbProbe.UfSystem : name;
            scope.Acc = system ? null : Text(raw, "acc");
            scope.Year = system ? 0 : YearOf(raw);
            Require(system || !string.IsNullOrEmpty(scope.Acc), "账套库 " + name + " 缺少账套号");
            if (scope.Items != null)
            {
                object watched;
                raw.TryGetValue("watched", out watched);
                scope.Watched = CompatNames.Set(Names("watched", watched));
            }
            return scope;
        }

        static CompatScope Common(string name, Dictionary<string, object> map, bool db)
        {
            Dictionary<string, object> raw = Object(map, name);
            Require(raw != null, "范围 " + name + " 不是对象");
            CompatScope scope = new CompatScope();
            scope.Name = name;
            scope.CheckedAt = Time(raw, "checked_at");
            scope.Error = Text(raw, "error");
            scope.Items = Items(raw, db);
            Require(scope.Items != null || scope.Error != null, "范围 " + name + " 没有内容");
            return scope;
        }

        static List<string> Names(string key, object value)
        {
            object[] list = value as object[];
            if (list == null || Array.Exists(list, delegate(object one) { return !(one is string); }))
            {
                throw new InvalidDataException(key + " 不是名字列表");
            }
            return new List<string>(Array.ConvertAll<object, string>(list, delegate(object one) { return (string)one; }));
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

        static SortedDictionary<string, object> Items(Dictionary<string, object> raw, bool db)
        {
            Dictionary<string, object> map = Object(raw, "items");
            if (map == null)
            {
                return null;
            }
            SortedDictionary<string, object> items = CompatScope.NewItems();
            foreach (KeyValuePair<string, object> pair in map)
            {
                items[pair.Key] = db ? Parts(pair.Key, Object(map, pair.Key)) : Value(pair.Key, pair.Value);
            }
            return items;
        }

        static CompatParts Parts(string name, Dictionary<string, object> map)
        {
            Require(map != null, "对象 " + name + " 没有内容");
            CompatParts parts = new CompatParts();
            foreach (KeyValuePair<string, object> pair in map)
            {
                parts[pair.Key] = Value(name + pair.Key, pair.Value);
            }
            return parts;
        }

        // 文本，或对象（文件事实、依赖的定义）。
        static object Value(string key, object value)
        {
            Dictionary<string, object> map = value as Dictionary<string, object>;
            Require(map != null || value is string, "条目 " + key + " 的值无效");
            if (map == null)
            {
                return value;
            }
            Time(map, "mtime_utc");
            return new Dictionary<string, object>(map, CompatNames.Comparer);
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
    }
}
