using System;
using System.Collections.Generic;

namespace U8Co
{
    // UFSystem 按账套过滤的表结构定义（来自内嵌版本化数据文件 res/account-copy.json）。
    internal sealed class AccountTableSpec
    {
        public string Table;
        public string AccColumn;
        public string UserColumn = "";
        public string ExcludeColumn = "";
        public string[] ExcludeValues = new string[0];
        public string[] Columns = new string[0];
        public Dictionary<string, string> ColumnRoles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool Batched;

        public AccountTableSpec(string table, string accColumn)
        {
            Table = table;
            AccColumn = accColumn;
        }

        public string RoleColumn(string role, string fallback)
        {
            string col;
            if (ColumnRoles != null && ColumnRoles.TryGetValue(role, out col) && !string.IsNullOrEmpty(col))
            {
                return col;
            }
            return fallback;
        }
    }

    // U8 账套数据库与文件命名约定（来自 res/account-copy.json，全仓唯一属主）。
    internal sealed class AccountNamingSpec
    {
        public string DataDbPattern;
        public string MetaDbPattern;
        public string DataDirPattern;
        public string DataFileBase;
        public string MetaFileBase;
        public string PrimaryDataExt;
        public string SecondaryDataExt;
        public string LogExt;
        public string DefaultLaneSnapshotMarker;
        public string DefaultLaneDirPattern;
        public string DefaultLaneSessionFile;
        public string DefaultNameTemplate;
        public int AccountNameMaxLength;
    }

    // 表列清单运行期强校验（纯函数，--selftest 直接覆盖）。
    internal static class AccountCopySchema
    {
        public static string[] FilterWritableColumns(AccountTableSpec spec, string[] catalogWritable)
        {
            if (spec == null || catalogWritable == null || catalogWritable.Length == 0)
            {
                throw new InvalidOperationException("目录可写列清单为空");
            }
            HashSet<string> allowed = new HashSet<string>(spec.Columns, StringComparer.OrdinalIgnoreCase);
            List<string> selected = new List<string>(catalogWritable.Length);
            for (int i = 0; i < catalogWritable.Length; i++)
            {
                if (allowed.Count == 0 || allowed.Contains(catalogWritable[i]))
                {
                    selected.Add(catalogWritable[i]);
                }
            }
            AssertRequiredColumnsPresent(spec, selected);
            return selected.ToArray();
        }

        static void AssertRequiredColumnsPresent(AccountTableSpec spec, List<string> selected)
        {
            HashSet<string> present = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
            if (!present.Contains(spec.AccColumn))
            {
                throw new InvalidOperationException("UFSystem 表 " + spec.Table + " 缺少账套列：" + spec.AccColumn);
            }
            if (!string.IsNullOrEmpty(spec.UserColumn) && !present.Contains(spec.UserColumn))
            {
                throw new InvalidOperationException("UFSystem 表 " + spec.Table + " 缺少操作员列：" + spec.UserColumn);
            }
            foreach (KeyValuePair<string, string> pair in spec.ColumnRoles)
            {
                if (!present.Contains(pair.Value))
                {
                    throw new InvalidOperationException("UFSystem 表 " + spec.Table + " 缺少必需列：" + pair.Value);
                }
            }
        }

        public static Dictionary<string, string> ParseIdentMap(
            Dictionary<string, object> map, string key, string[] validColumns,
            string resource, System.Text.RegularExpressions.Regex safeIdent)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            object raw;
            if (!map.TryGetValue(key, out raw) || raw == null)
            {
                return result;
            }
            Dictionary<string, object> obj = raw as Dictionary<string, object>;
            if (obj == null)
            {
                throw new InvalidOperationException(resource + "." + key + " 必须是对象");
            }
            HashSet<string> colSet = new HashSet<string>(validColumns, StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, object> pair in obj)
            {
                string val = pair.Value as string;
                if (string.IsNullOrEmpty(val) || !safeIdent.IsMatch(val))
                {
                    throw new InvalidOperationException(resource + "." + key + " 含非法列名");
                }
                if (colSet.Count > 0 && !colSet.Contains(val))
                {
                    throw new InvalidOperationException(resource + "." + key + " 引用了未在 columns 中声明的列：" + val);
                }
                result[pair.Key] = val;
            }
            return result;
        }
    }
}
