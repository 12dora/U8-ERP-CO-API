using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 账套复制与清理的 U8 结构化知识库（内嵌资源 res/account-copy.json，启动时加载并校验）。
    internal sealed class AccountCopyData
    {
        public const string Resource = "res/account-copy.json";
        public const int ExpectedVersion = 1;

        static readonly Regex SafeIdent = new Regex("^[A-Za-z_][A-Za-z0-9_]*\\z", RegexOptions.CultureInvariant);
        static readonly Regex SafeExt = new Regex("^\\.[A-Za-z0-9]{1,8}\\z", RegexOptions.CultureInvariant);
        static readonly string[] RootKeys = new string[]
        {
            "version", "markerTable", "markerVersion", "coreTables", "coreDeleteOrder", "runtimeTables", "naming"
        };
        static readonly string[] TableKeys = new string[]
        {
            "table", "accColumn", "userColumn", "excludeColumn", "excludeValues", "columns", "columnRoles", "batched"
        };
        static readonly string[] NamingKeys = new string[]
        {
            "dataDbPattern", "metaDbPattern", "dataDirPattern", "dataFileBase", "metaFileBase",
            "primaryDataExt", "secondaryDataExt", "logExt",
            "defaultLaneSnapshotMarker", "defaultLaneDirPattern", "defaultLaneSessionFile",
            "defaultNameTemplate", "accountNameMaxLength"
        };

        static readonly object Gate = new object();
        static AccountCopyData _cached;

        public int Version;
        public string MarkerTable;
        public int MarkerVersion;
        public AccountTableSpec[] CoreTables = new AccountTableSpec[0];
        public AccountTableSpec[] CoreDeleteOrder = new AccountTableSpec[0];
        public AccountTableSpec[] RuntimeTables = new AccountTableSpec[0];
        public AccountNamingSpec Naming;
        public Dictionary<string, AccountTableSpec> ByName =
            new Dictionary<string, AccountTableSpec>(StringComparer.OrdinalIgnoreCase);

        public static AccountCopyData Current
        {
            get
            {
                lock (Gate)
                {
                    if (_cached == null)
                    {
                        _cached = LoadEmbedded();
                    }
                    return _cached;
                }
            }
        }

        // 启动时显式调用：数据文件损坏或缺失时像配置错误一样拒绝启动。
        public static AccountCopyData LoadEmbedded()
        {
            Stream stream = typeof(AccountCopyData).Assembly.GetManifestResourceStream(Resource);
            if (stream == null)
            {
                throw new InvalidOperationException("缺少内嵌数据文件 " + Resource);
            }
            string text;
            using (StreamReader reader = new StreamReader(stream, new UTF8Encoding(false), true))
            {
                text = reader.ReadToEnd();
            }
            return Parse(text);
        }

        internal static AccountCopyData Parse(string jsonText)
        {
            Dictionary<string, object> root = DeserializeObject(jsonText);
            CheckKeys(root, RootKeys, Resource);
            AccountCopyData data = new AccountCopyData();
            data.Version = NeedInt(root, "version", 1, 100);
            if (data.Version != ExpectedVersion)
            {
                throw new InvalidOperationException(Resource + " 版本不受支持：" + data.Version);
            }
            data.MarkerTable = NeedIdent(root, "markerTable");
            data.MarkerVersion = NeedInt(root, "markerVersion", 1, 100);
            data.CoreTables = ParseTables(root, "coreTables", true);
            data.RuntimeTables = ParseTables(root, "runtimeTables", false);
            IndexTables(data);
            data.CoreDeleteOrder = ParseDeleteOrder(root, data);
            data.Naming = ParseNaming(root);
            return data;
        }

        public bool IsCoreTableName(string tableName)
        {
            for (int i = 0; i < CoreTables.Length; i++)
            {
                if (string.Equals(CoreTables[i].Table, tableName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public AccountTableSpec FindTable(string tableName)
        {
            if (string.IsNullOrEmpty(tableName))
            {
                return null;
            }
            AccountTableSpec spec;
            return ByName.TryGetValue(tableName, out spec) ? spec : null;
        }

        public string FormatDataDb(string acc, int beginYear)
        {
            AssertAccount(acc);
            if (beginYear < 1990 || beginYear > 2100)
            {
                throw new InvalidOperationException("启用年度无效");
            }
            return Naming.DataDbPattern
                .Replace("{acc}", acc)
                .Replace("{year}", beginYear.ToString(CultureInfo.InvariantCulture));
        }

        public string FormatDataDb(string acc, string beginYearText)
        {
            int year;
            if (string.IsNullOrEmpty(beginYearText) || beginYearText.Length != 4
                || !int.TryParse(beginYearText, NumberStyles.None, CultureInfo.InvariantCulture, out year))
            {
                throw new InvalidOperationException("启用年度无效");
            }
            return FormatDataDb(acc, year);
        }

        public string FormatMetaDb(string acc)
        {
            AssertAccount(acc);
            return Naming.MetaDbPattern.Replace("{acc}", acc);
        }

        public string DataDbPrefix(string acc)
        {
            AssertAccount(acc);
            string pat = Naming.DataDbPattern;
            int yearPos = pat.IndexOf("{year}", StringComparison.Ordinal);
            string prefix = yearPos >= 0 ? pat.Substring(0, yearPos) : pat;
            return prefix.Replace("{acc}", acc);
        }

        public string FormatDataDir(string dataRoot, string acc, int beginYear)
        {
            if (string.IsNullOrEmpty(dataRoot))
            {
                throw new InvalidOperationException("缺少 accountOps.dataRoot");
            }
            AssertAccount(acc);
            string rel = Naming.DataDirPattern
                .Replace("{acc}", acc)
                .Replace("{year}", beginYear.ToString(CultureInfo.InvariantCulture));
            return dataRoot.TrimEnd('\\') + "\\" + rel.TrimStart('\\');
        }

        // 从 UFDATA_<acc>_<year> 名称提取来源账套号；不符合命名模式返回 null。
        public string ExtractDataDbAccount(string dbName)
        {
            if (string.IsNullOrEmpty(dbName))
            {
                return null;
            }
            string pat = Regex.Escape(Naming.DataDbPattern)
                .Replace(Regex.Escape("{acc}"), "([0-9]{3})")
                .Replace(Regex.Escape("{year}"), "[0-9]{4}");
            Match m = Regex.Match(dbName.Trim(), "^" + pat + "\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return m.Success ? m.Groups[1].Value : null;
        }

        static Dictionary<string, object> DeserializeObject(string jsonText)
        {
            object raw;
            try
            {
                raw = new JavaScriptSerializer().DeserializeObject(jsonText ?? "");
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException(Resource + " 不是有效 JSON：" + ex.Message);
            }
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw new InvalidOperationException(Resource + " 顶层必须是 JSON 对象");
            }
            return map;
        }

        static AccountTableSpec[] ParseTables(Dictionary<string, object> root, string field, bool requireColumns)
        {
            IList rawList = NeedList(root, field);
            if (rawList.Count == 0)
            {
                throw new InvalidOperationException(Resource + "." + field + " 不能为空");
            }
            AccountTableSpec[] result = new AccountTableSpec[rawList.Count];
            for (int i = 0; i < rawList.Count; i++)
            {
                Dictionary<string, object> item = rawList[i] as Dictionary<string, object>;
                if (item == null)
                {
                    throw new InvalidOperationException(Resource + "." + field + " 项必须是对象");
                }
                result[i] = ParseOneTable(item, field, requireColumns);
            }
            return result;
        }

        static AccountTableSpec ParseOneTable(Dictionary<string, object> item, string parent, bool requireColumns)
        {
            CheckKeys(item, TableKeys, Resource + "." + parent);
            AccountTableSpec spec = new AccountTableSpec(NeedIdent(item, "table"), NeedIdent(item, "accColumn"));
            spec.UserColumn = OptionalIdent(item, "userColumn");
            spec.ExcludeColumn = OptionalIdent(item, "excludeColumn");
            spec.ExcludeValues = OptionalStrings(item, "excludeValues");
            if (spec.ExcludeValues.Length > 0 && string.IsNullOrEmpty(spec.ExcludeColumn))
            {
                throw new InvalidOperationException(Resource + " 指定 excludeValues 时必须提供 excludeColumn");
            }
            spec.Columns = OptionalIdents(item, "columns");
            if (requireColumns && spec.Columns.Length == 0)
            {
                throw new InvalidOperationException(Resource + " 核心表 " + spec.Table + " 缺少 columns 清单");
            }
            spec.ColumnRoles = AccountCopySchema.ParseIdentMap(item, "columnRoles", spec.Columns, Resource, SafeIdent);
            spec.Batched = ConfigRules.OptionalBool(item, "batched", false);
            return spec;
        }

        static void IndexTables(AccountCopyData data)
        {
            AddIndex(data, data.CoreTables);
            AddIndex(data, data.RuntimeTables);
        }

        static void AddIndex(AccountCopyData data, AccountTableSpec[] specs)
        {
            for (int i = 0; i < specs.Length; i++)
            {
                if (data.ByName.ContainsKey(specs[i].Table))
                {
                    throw new InvalidOperationException(Resource + " 重复定义表：" + specs[i].Table);
                }
                data.ByName[specs[i].Table] = specs[i];
            }
        }

        static AccountTableSpec[] ParseDeleteOrder(Dictionary<string, object> root, AccountCopyData data)
        {
            IList rawList = NeedList(root, "coreDeleteOrder");
            if (rawList.Count != data.CoreTables.Length)
            {
                throw new InvalidOperationException(Resource + ".coreDeleteOrder 必须与 coreTables 一一对应");
            }
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AccountTableSpec[] order = new AccountTableSpec[rawList.Count];
            for (int i = 0; i < rawList.Count; i++)
            {
                string name = rawList[i] as string;
                AccountTableSpec spec = data.FindTable(name);
                if (spec == null || !IsCoreTable(data, spec) || !seen.Add(spec.Table))
                {
                    throw new InvalidOperationException(Resource + ".coreDeleteOrder 含无效或重复核心表：" + (name ?? ""));
                }
                order[i] = spec;
            }
            return order;
        }

        static bool IsCoreTable(AccountCopyData data, AccountTableSpec target)
        {
            for (int i = 0; i < data.CoreTables.Length; i++)
            {
                if (ReferenceEquals(data.CoreTables[i], target))
                {
                    return true;
                }
            }
            return false;
        }

        static AccountNamingSpec ParseNaming(Dictionary<string, object> root)
        {
            object raw;
            if (!root.TryGetValue("naming", out raw) || !(raw is Dictionary<string, object>))
            {
                throw new InvalidOperationException(Resource + " 缺少 naming 对象");
            }
            Dictionary<string, object> map = (Dictionary<string, object>)raw;
            CheckKeys(map, NamingKeys, Resource + ".naming");
            AccountNamingSpec n = new AccountNamingSpec();
            n.DataDbPattern = NeedPattern(map, "dataDbPattern", "{acc}", "{year}");
            n.MetaDbPattern = NeedPattern(map, "metaDbPattern", "{acc}", null);
            n.DataDirPattern = NeedPattern(map, "dataDirPattern", "{acc}", "{year}");
            n.DataFileBase = NeedIdent(map, "dataFileBase");
            n.MetaFileBase = NeedIdent(map, "metaFileBase");
            n.PrimaryDataExt = NeedExt(map, "primaryDataExt");
            n.SecondaryDataExt = NeedExt(map, "secondaryDataExt");
            n.LogExt = NeedExt(map, "logExt");
            n.DefaultLaneSnapshotMarker = NeedNonEmpty(map, "defaultLaneSnapshotMarker");
            n.DefaultLaneDirPattern = NeedPattern(map, "defaultLaneDirPattern", "{acc}", null);
            n.DefaultLaneSessionFile = NeedNonEmpty(map, "defaultLaneSessionFile");
            n.DefaultNameTemplate = NeedPattern(map, "defaultNameTemplate", "{prefix}", null);
            if (!n.DefaultNameTemplate.StartsWith("{prefix}", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(Resource + ".naming.defaultNameTemplate 必须以 {prefix} 开头");
            }
            n.AccountNameMaxLength = NeedInt(map, "accountNameMaxLength", 10, 200);
            return n;
        }

        static void CheckKeys(Dictionary<string, object> map, string[] allowed, string scope)
        {
            foreach (string k in map.Keys)
            {
                if (Array.IndexOf(allowed, k) < 0)
                {
                    throw new InvalidOperationException(scope + " 含未知字段：" + k);
                }
            }
        }

        static int NeedInt(Dictionary<string, object> map, string key, int min, int max)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || raw == null || raw is bool)
            {
                throw new InvalidOperationException(Resource + " 缺少整数字段 " + key);
            }
            int v = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            if (v < min || v > max)
            {
                throw new InvalidOperationException(Resource + "." + key + " 超出范围");
            }
            return v;
        }

        static string NeedNonEmpty(Dictionary<string, object> map, string key)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || !(raw is string))
            {
                throw new InvalidOperationException(Resource + " 缺少字符串字段 " + key);
            }
            string s = ((string)raw).Trim();
            if (s.Length == 0)
            {
                throw new InvalidOperationException(Resource + "." + key + " 不能为空");
            }
            return s;
        }

        static string NeedIdent(Dictionary<string, object> map, string key)
        {
            string s = NeedNonEmpty(map, key);
            if (!SafeIdent.IsMatch(s))
            {
                throw new InvalidOperationException(Resource + "." + key + " 非法标识符：" + s);
            }
            return s;
        }

        static string OptionalIdent(Dictionary<string, object> map, string key)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || raw == null)
            {
                return "";
            }
            string s = raw as string;
            if (string.IsNullOrEmpty(s) || !SafeIdent.IsMatch(s))
            {
                throw new InvalidOperationException(Resource + "." + key + " 非法标识符");
            }
            return s;
        }

        static string NeedPattern(Dictionary<string, object> map, string key, string tokenA, string tokenB)
        {
            string s = NeedNonEmpty(map, key);
            if (s.IndexOf(tokenA, StringComparison.Ordinal) < 0
                || (tokenB != null && s.IndexOf(tokenB, StringComparison.Ordinal) < 0))
            {
                throw new InvalidOperationException(Resource + "." + key + " 缺少必需占位符");
            }
            return s;
        }

        static string NeedExt(Dictionary<string, object> map, string key)
        {
            string s = NeedNonEmpty(map, key);
            if (!SafeExt.IsMatch(s))
            {
                throw new InvalidOperationException(Resource + "." + key + " 扩展名格式无效：" + s);
            }
            return s;
        }

        static IList NeedList(Dictionary<string, object> map, string key)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || !(raw is IList))
            {
                throw new InvalidOperationException(Resource + " 缺少数组字段 " + key);
            }
            return (IList)raw;
        }

        static string[] OptionalStrings(Dictionary<string, object> map, string key)
        {
            object raw;
            if (!map.TryGetValue(key, out raw) || raw == null)
            {
                return new string[0];
            }
            IList list = raw as IList;
            if (list == null)
            {
                throw new InvalidOperationException(Resource + "." + key + " 必须是字符串数组");
            }
            string[] outArr = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                string one = list[i] as string;
                if (string.IsNullOrEmpty(one))
                {
                    throw new InvalidOperationException(Resource + "." + key + " 含空项");
                }
                outArr[i] = one;
            }
            return outArr;
        }

        static string[] OptionalIdents(Dictionary<string, object> map, string key)
        {
            string[] items = OptionalStrings(map, key);
            for (int i = 0; i < items.Length; i++)
            {
                if (!SafeIdent.IsMatch(items[i]))
                {
                    throw new InvalidOperationException(Resource + "." + key + " 含非法标识符：" + items[i]);
                }
            }
            return items;
        }

        static void AssertAccount(string acc)
        {
            if (!AccountRange.IsAccountCode(acc))
            {
                throw new InvalidOperationException("账套号必须是 3 位数字");
            }
        }
    }
}
