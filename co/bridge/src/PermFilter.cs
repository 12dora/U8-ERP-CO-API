using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 字段权限与查询条件：vouchers/list、vouchers/search 的筛选、排序落在操作员无权查看的列上，或报表按看不见的金额筛选时
    // 403 no_permission（field 指出请求字段），否则能从返回哪些行反推出被遮蔽的值。看不看得见与出口遮蔽（PermMask）是同一判断，
    // 请求键到列的对应见 PermColumnKeys.Filtered。由 PermGate 在处理函数之前调用；只读权限快照，不查库，没有拒绝字段时直接返回。
    internal static class PermFilter
    {
        static readonly string[] DocDate = new string[] { "doc_date" };
        const string OpenOnly = "open_only";
        const string DispatchMatch = Requests.ReportRoot + ReportsSaReq.DispatchMatch;

        public static void Check(PermContext p, WorkItem item)
        {
            if (p == null || p.Supervisor || p.Columns.Count == 0 || item == null || item.Body == null || !Queries(item.Path))
            {
                return;
            }
            List<ColScope> scopes = PermColumnMap.Plan(item);
            if (item.Path == DispatchMatch)
            {
                Report(p, scopes, item);
                return;
            }
            if (item.Path == Requests.ListPath)
            {
                Conditions(p, scopes, item, Map(item.Body, "filter"), "filter.");
            }
            else
            {
                Conditions(p, scopes, item, item.Body, "");
                Defines(p, scopes, Map(item.Body, VoucherSearchDefines.Field));
            }
            Order(p, scopes, item);
        }

        // 带筛选条件的读接口。单张读取（vouchers/load 等）按单据定位，不在内。
        static bool Queries(string path)
        {
            return path == Requests.ListPath || path == VoucherSearch.Path || path == DispatchMatch;
        }

        static void Conditions(PermContext p, List<ColScope> scopes, WorkItem item, IDictionary<string, object> map,
            string prefix)
        {
            if (map == null)
            {
                return;
            }
            ListKind kind = ListKinds.Find(PermColumnMap.BodyText(item, "type"));
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (!Given(pair.Key, pair.Value))
                {
                    continue;
                }
                // 按来源单号筛选比的是来源单据的单号列，按来源类型的权限判断；source_id 是主键。
                bool source = pair.Key == ListSourceFilter.CodeKey;
                Require(p, source ? Source(map) : scopes, PermColumnKeys.Filtered(kind, source ? "code" : pair.Key),
                    "无权按 " + prefix + pair.Key + " 筛选：缺少字段查看权限", prefix + pair.Key);
            }
        }

        // false 的开关不筛选（settled 除外：true、false 都是条件）；null、空串、空数组同没给。
        static bool Given(string key, object value)
        {
            if (value == null || "".Equals(value) || (false.Equals(value) && key != "settled"))
            {
                return false;
            }
            ICollection items = value as ICollection;
            return items == null || items.Count > 0;
        }

        static List<ColScope> Source(IDictionary<string, object> map)
        {
            object type;
            map.TryGetValue(ListSourceFilter.TypeKey, out type);
            List<ColScope> scopes = new List<ColScope>();
            scopes.Add(PermColumnKeys.Row(type as string));
            return scopes;
        }

        static void Defines(PermContext p, List<ColScope> scopes, IDictionary<string, object> defines)
        {
            if (defines == null)
            {
                return;
            }
            foreach (string key in defines.Keys)
            {
                string field = VoucherSearchDefines.Field + "." + key;
                Require(p, scopes, new string[] { key }, "无权按 " + field + " 筛选：缺少字段查看权限", field);
            }
        }

        // 降序按单据日期翻页，游标带日期。
        static void Order(PermContext p, List<ColScope> scopes, WorkItem item)
        {
            if (PermColumnMap.BodyText(item, "order") == "desc")
            {
                Require(p, scopes, DocDate, "无权按单据日期降序排列：缺少字段查看权限", "order");
            }
        }

        // 发货匹配的「只看未完成」按未收款金额计算，金额看不见时不能用。其他报表没有按金额筛选的条件。
        static void Report(PermContext p, List<ColScope> scopes, WorkItem item)
        {
            if (true.Equals(Requests.Field(item.Body, OpenOnly)))
            {
                Require(p, scopes, new string[] { "open_receipt" }, "无权按 " + OpenOnly + " 筛选：缺少字段查看权限", OpenOnly);
            }
        }

        static void Require(PermContext p, List<ColScope> scopes, IList<string> names, string message, string field)
        {
            foreach (ColScope scope in scopes)
            {
                if (PermMask.Hides(p, scope, names))
                {
                    throw new BridgeException(403, "no_permission", message, field);
                }
            }
        }

        static IDictionary<string, object> Map(Dictionary<string, object> body, string key)
        {
            object raw;
            body.TryGetValue(key, out raw);
            return raw as IDictionary<string, object>;
        }
    }
}
