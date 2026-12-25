using System;
using System.Collections.Generic;

namespace U8Co
{
    // 字段权限里「物理列 → 单据响应通用键名」的唯一归属：U8 按物理列（cWhCode、cMemo）登记拒绝，单据的列表、搜索、一致性校验、
    // 追溯节点和读取的顶层、state 用通用键名（wh_code、memo）返回同一列，由这里给遮蔽范围补上别名。
    // 对应从列表定义（ListSql.ColumnKeys）得出，新增类型或附加列不用另写。报表和库存流水不是单据，不在内（PermColumnReports）。
    internal static class PermColumnKeys
    {
        internal const string PartnerName = VoucherSearchSql.PartnerName;

        // { "vouchers/list、vouchers/search 的筛选键…", 它比较的列的列表键… }。已审核、已关闭、红字和主键不遮，不在内。
        static readonly string[][] Conditions = new string[][]
        {
            new string[] { "code code_from code_to code_like", "code" },
            new string[] { "cus_code", "cus_code" }, new string[] { "ven_code", "ven_code" },
            new string[] { "partner", "cus_code", "ven_code" },
            new string[] { "wh_code warehouse", "wh_code" }, new string[] { "dep_code dept", "dep_code" },
            new string[] { "person_code person", "person_code" }, new string[] { "maker", "maker" },
            new string[] { "date_from date_to", "doc_date" },
            new string[] { ListLineFilters.InventoryKey, "inv_code" }, new string[] { "settled", "settled" }
        };

        // 列表定义得出的 { 物理列, 列表键 }，按类型算好。
        static readonly Dictionary<string, List<string[]>> Lists = BuildLists();

        static Dictionary<string, List<string[]>> BuildLists()
        {
            Dictionary<string, List<string[]>> map = new Dictionary<string, List<string[]>>(StringComparer.Ordinal);
            foreach (string name in ListKinds.Names())
            {
                map[name] = ListSql.ColumnKeys(ListKinds.Find(name));
            }
            return map;
        }

        // 该类型列表定义的全部键，加搜索的往来单位名称。
        internal static void List(ColScope scope, string type)
        {
            List<string[]> pairs;
            if (type != null && Lists.TryGetValue(type, out pairs))
            {
                foreach (string[] pair in pairs)
                {
                    scope.Alias(pair[0], pair[1]);
                }
            }
            scope.Alias("cCusName", PartnerName);
            scope.Alias("cVenName", PartnerName);
        }

        // 追溯的一个节点（日期的键是 date）；也用于判断来源单据的单号能否查看。
        internal static ColScope Row(string type)
        {
            ColScope scope = new ColScope("", PermColumnMap.KeysOfType(type));
            List(scope, type);
            foreach (string[] pair in scope.Aliases.ToArray())
            {
                if (pair[1] == "doc_date")
                {
                    scope.Alias(pair[0], "date");
                }
            }
            return scope;
        }

        // 筛选键比较的列：列表键，按表体过滤的另加物理列（ListLineFilters）。不按单据列筛选的键返回空表。
        internal static List<string> Filtered(ListKind kind, string key)
        {
            List<string> names = new List<string>();
            foreach (string[] row in Conditions)
            {
                if (Array.IndexOf(row[0].Split(' '), key) < 0)
                {
                    continue;
                }
                for (int i = 1; i < row.Length; i++)
                {
                    names.Add(row[i]);
                }
                string column = kind == null ? null : ListLineFilters.Column(kind, key) ?? ListLineFilters.Column(kind, row[1]);
                foreach (string[] one in PermColumnSql.Refs(column))
                {
                    names.Add(one[1]);
                }
            }
            return names;
        }
    }
}
