using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 模块记录级数据权限选项表的资源加载与强校验：从内嵌 JSON（res/perm-module-options.json）读出，
    // 在启动和 --check-config 时显式校验（schema/version、未知键、模块名、对象白名单、选项标识符正则、重复对），
    // 任一项非法则抛出 InvalidOperationException 拒绝启动。
    internal sealed class PermModuleOptionsTable
    {
        public const string Resource = "res/perm-module-options.json";
        public const string SchemaName = "u8co.perm-module-options";
        public const int SchemaVersion = 1;

        static readonly Regex ModulePattern = new Regex("^[A-Z][A-Z0-9_]{0,15}\\z", RegexOptions.CultureInvariant);
        static readonly Regex ObjPattern = new Regex("^[a-z][a-z0-9_]{0,31}\\z", RegexOptions.CultureInvariant);
        static readonly Regex IdentPattern = new Regex("^[A-Za-z_][A-Za-z0-9_]{0,63}\\z", RegexOptions.CultureInvariant);
        static readonly HashSet<string> TopKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "schema", "version", "modules", "objects", "options"
        };
        static readonly HashSet<string> OptionKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "module", "obj", "option", "master", "inverted", "verified"
        };
        static readonly object Gate = new object();
        static PermModuleOptionsTable _current;

        public readonly int Version;
        public readonly HashSet<string> Modules;
        public readonly HashSet<string> Objects;
        public readonly PermOptionSpec[] AllSpecs;
        public readonly PermOptionSpec[] ActiveSpecs;
        public readonly Dictionary<string, PermOptionSpec> SpecMap;
        public readonly string[] ActiveModules;
        public readonly string LoadSql;

        PermModuleOptionsTable(int version, HashSet<string> modules, HashSet<string> objects,
            PermOptionSpec[] allSpecs, PermOptionSpec[] activeSpecs, Dictionary<string, PermOptionSpec> specMap)
        {
            Version = version;
            Modules = modules;
            Objects = objects;
            AllSpecs = allSpecs;
            ActiveSpecs = activeSpecs;
            SpecMap = specMap;
            ActiveModules = BuildModules(activeSpecs);
            LoadSql = BuildLoadSql(activeSpecs);
        }

        public static PermModuleOptionsTable Current
        {
            get { return EnsureLoaded(); }
        }

        public static PermModuleOptionsTable EnsureLoaded()
        {
            lock (Gate)
            {
                if (_current == null)
                {
                    _current = Parse(ReadResource());
                }
                return _current;
            }
        }

        public bool IsKnownModule(string module)
        {
            return !string.IsNullOrEmpty(module) && Modules.Contains(module.Trim());
        }

        public PermOptionSpec Find(string module, string obj)
        {
            if (string.IsNullOrEmpty(module) || string.IsNullOrEmpty(obj))
            {
                return null;
            }
            PermOptionSpec spec;
            return SpecMap.TryGetValue(Key(module, obj), out spec) ? spec : null;
        }

        internal static string Key(string left, string right)
        {
            return left.Trim().ToUpperInvariant() + ":" + right.Trim().ToLowerInvariant();
        }

        static string ReadResource()
        {
            Stream stream = typeof(PermModuleOptionsTable).Assembly.GetManifestResourceStream(Resource);
            if (stream == null)
            {
                throw new InvalidOperationException("缺少内嵌资源 " + Resource);
            }
            using (StreamReader reader = new StreamReader(stream, new UTF8Encoding(false), true))
            {
                return reader.ReadToEnd();
            }
        }

        // 纯解析与校验（自检可直接传测试 JSON 测负向分支）。
        internal static PermModuleOptionsTable Parse(string json)
        {
            Dictionary<string, object> root = ParseRoot(json);
            CheckKeys(root, TopKeys, Resource);
            string schema = RequireText(root, "schema", Resource);
            if (!string.Equals(schema, SchemaName, StringComparison.Ordinal))
            {
                throw Bad("schema 不匹配：" + schema);
            }
            int version = RequireVersion(root);
            HashSet<string> modules = ParseModules(root);
            HashSet<string> objects = ParseObjects(root);
            return BuildTable(version, modules, objects, ParseOptions(root, modules, objects));
        }

        static Dictionary<string, object> ParseRoot(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                throw Bad("文件为空");
            }
            object parsed;
            try
            {
                parsed = new JavaScriptSerializer().DeserializeObject(json);
            }
            catch (Exception ex)
            {
                throw Bad("JSON 语法错误：" + ex.Message);
            }
            Dictionary<string, object> root = parsed as Dictionary<string, object>;
            if (root == null)
            {
                throw Bad("顶层必须是 JSON 对象");
            }
            return root;
        }

        static int RequireVersion(Dictionary<string, object> root)
        {
            object raw;
            if (!root.TryGetValue("version", out raw) || !(raw is int))
            {
                throw Bad("缺少整数 version");
            }
            int version = (int)raw;
            if (version != SchemaVersion)
            {
                throw Bad("不支持的 version：" + version.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return version;
        }

        static HashSet<string> ParseModules(Dictionary<string, object> root)
        {
            object[] items = RequireArray(root, "modules", Resource);
            if (items.Length == 0)
            {
                throw Bad("modules 不能为空");
            }
            HashSet<string> modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Length; i++)
            {
                string mod = items[i] as string;
                if (mod == null || !ModulePattern.IsMatch(mod))
                {
                    throw Bad("modules 项非法：" + Convert.ToString(items[i], System.Globalization.CultureInfo.InvariantCulture));
                }
                if (!modules.Add(mod))
                {
                    throw Bad("modules 重复：" + mod);
                }
            }
            return modules;
        }

        static HashSet<string> ParseObjects(Dictionary<string, object> root)
        {
            object[] items = RequireArray(root, "objects", Resource);
            if (items.Length == 0)
            {
                throw Bad("objects 不能为空");
            }
            HashSet<string> allowed = AllowedObjects();
            HashSet<string> objects = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < items.Length; i++)
            {
                string obj = items[i] as string;
                if (obj == null || !ObjPattern.IsMatch(obj) || !allowed.Contains(obj))
                {
                    throw Bad("objects 项非法：" + Convert.ToString(items[i], System.Globalization.CultureInfo.InvariantCulture));
                }
                if (!objects.Add(obj))
                {
                    throw Bad("objects 重复：" + obj);
                }
            }
            return objects;
        }

        static PermOptionSpec[] ParseOptions(Dictionary<string, object> root, HashSet<string> modules,
            HashSet<string> objects)
        {
            object[] items = RequireArray(root, "options", Resource);
            if (items.Length == 0)
            {
                throw Bad("options 不能为空");
            }
            PermOptionSpec[] list = new PermOptionSpec[items.Length];
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Length; i++)
            {
                PermOptionSpec spec = ParseSpec(items[i], modules, objects, i);
                if (!seen.Add(Key(spec.Module, spec.Obj)))
                {
                    throw Bad("重复的 (module, obj)：" + spec.Module + "." + spec.Obj);
                }
                list[i] = spec;
            }
            return list;
        }

        static PermOptionSpec ParseSpec(object raw, HashSet<string> modules, HashSet<string> objects, int index)
        {
            string label = "options[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
            Dictionary<string, object> row = raw as Dictionary<string, object>;
            if (row == null)
            {
                throw Bad(label + " 必须是对象");
            }
            CheckKeys(row, OptionKeys, label);
            string mod = RequireText(row, "module", label);
            if (!ModulePattern.IsMatch(mod) || !modules.Contains(mod))
            {
                throw Bad(label + " 未知模块：" + mod);
            }
            string obj = RequireText(row, "obj", label);
            if (!objects.Contains(obj))
            {
                throw Bad(label + " 未知对象：" + obj);
            }
            bool verified = OptionalBool(row, "verified", true, label);
            string opt = OptionalIdent(row, "option", label);
            string master = OptionalIdent(row, "master", label);
            bool inverted = OptionalBool(row, "inverted", false, label);
            ValidateOptionFlags(opt, master, inverted, verified, label);
            return new PermOptionSpec(mod, obj, opt, master, inverted, verified);
        }

        static void ValidateOptionFlags(string opt, string master, bool inverted, bool verified, string label)
        {
            if (opt == null && verified)
            {
                throw Bad(label + " 已核对选项缺少 option");
            }
            if (opt == null && (master != null || inverted))
            {
                throw Bad(label + " option 为空时不能设 master 或 inverted");
            }
        }

        static PermModuleOptionsTable BuildTable(int version, HashSet<string> modules, HashSet<string> objects,
            PermOptionSpec[] allSpecs)
        {
            List<PermOptionSpec> active = new List<PermOptionSpec>();
            Dictionary<string, PermOptionSpec> map = new Dictionary<string, PermOptionSpec>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < allSpecs.Length; i++)
            {
                PermOptionSpec spec = allSpecs[i];
                map[Key(spec.Module, spec.Obj)] = spec;
                if (spec.Verified)
                {
                    active.Add(spec);
                }
            }
            return new PermModuleOptionsTable(version, modules, objects, allSpecs, active.ToArray(), map);
        }

        internal static HashSet<string> AllowedObjects()
        {
            HashSet<string> set = new HashSet<string>(PermObj.ReadObjects(), StringComparer.Ordinal);
            set.Add(PermObj.User);
            set.Add(PermObj.Position);
            return set;
        }

        static void CheckKeys(Dictionary<string, object> map, HashSet<string> allowed, string label)
        {
            foreach (string key in map.Keys)
            {
                if (!allowed.Contains(key))
                {
                    throw Bad(label + " 含未知键：" + key);
                }
            }
        }

        static object[] RequireArray(Dictionary<string, object> map, string key, string label)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || raw == null)
            {
                throw Bad(label + " 缺少 " + key);
            }
            object[] arr = raw as object[];
            if (arr != null)
            {
                return arr;
            }
            ArrayList list = raw as ArrayList;
            if (list != null)
            {
                return list.ToArray();
            }
            throw Bad(label + "." + key + " 必须是数组");
        }

        static string RequireText(Dictionary<string, object> map, string key, string label)
        {
            object raw;
            string text = map.TryGetValue(key, out raw) ? raw as string : null;
            if (string.IsNullOrEmpty(text))
            {
                throw Bad(label + " 缺少字符串 " + key);
            }
            return text;
        }

        static string OptionalIdent(Dictionary<string, object> map, string key, string label)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || raw == null)
            {
                return null;
            }
            string text = raw as string;
            if (text == null || !IdentPattern.IsMatch(text))
            {
                throw Bad(label + "." + key + " 不是合法标识符");
            }
            return text;
        }

        static bool OptionalBool(Dictionary<string, object> map, string key, bool fallback, string label)
        {
            object raw;
            if (!map.TryGetValue(key, out raw))
            {
                return fallback;
            }
            if (!(raw is bool))
            {
                throw Bad(label + "." + key + " 必须是布尔值");
            }
            return (bool)raw;
        }

        static string[] BuildModules(PermOptionSpec[] specs)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < specs.Length; i++)
            {
                set.Add(specs[i].Module);
            }
            List<string> list = new List<string>(set);
            list.Sort(StringComparer.Ordinal);
            return list.ToArray();
        }

        static string BuildLoadSql(PermOptionSpec[] specs)
        {
            if (specs.Length == 0)
            {
                return "";
            }
            HashSet<string> mods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < specs.Length; i++)
            {
                mods.Add(specs[i].Module);
                names.Add(specs[i].Option);
                if (specs[i].Master != null)
                {
                    names.Add(specs[i].Master);
                }
            }
            return "SELECT UPPER(LTRIM(RTRIM(i.cSysID))) AS m, LTRIM(RTRIM(i.cName)) AS n,"
                + " LTRIM(RTRIM(CONVERT(nvarchar(50), ISNULL(i.cValue, N'')))) AS v"
                + " FROM AccInformation i WHERE i.cSysID IN (" + InLiterals(mods)
                + ") AND i.cName IN (" + InLiterals(names) + ")";
        }

        static string InLiterals(HashSet<string> values)
        {
            List<string> list = new List<string>(values);
            list.Sort(StringComparer.Ordinal);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }
                sb.Append("N'").Append(list[i]).Append("'");
            }
            return sb.ToString();
        }

        static InvalidOperationException Bad(string detail)
        {
            return new InvalidOperationException("模块权限选项表无效（" + Resource + "）：" + detail);
        }
    }
}
