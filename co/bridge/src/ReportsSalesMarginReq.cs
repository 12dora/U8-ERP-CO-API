using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 销售毛利分析 sales_margin 的参数。字段名由 Requests.ReportSpecs（Specs）把关，这里只校验取值，登录前抛 400；处理函数里再解析一次。
    internal sealed class SalesMarginArgs
    {
        public string DateFrom = "";
        // 空串表示取登录日期。
        public string DateTo = "";
        // customer、inventory、department、person 中不重复的若干项；空数组只出合计。
        public string[] GroupBy = new string[] { "customer" };
        public string[] Customers = new string[0];
        public string[] Invs = new string[0];
        public string InvClass = "";
        public string[] Departments = new string[0];
        public string[] Persons = new string[0];
        public bool Unverified;
        public int Limit = 200;
    }

    internal static class ReportsSalesMarginReq
    {
        internal const string Name = "sales_margin";
        internal const string RuleKey = "report:" + Name;
        internal static readonly string[] Dims = new string[] { "customer", "inventory", "department", "person" };
        internal static readonly string[] Names = new string[] { Name };
        internal static readonly string[][] Specs = new string[][]
        {
            new string[]
            {
                Requests.ReportRoot + Name, "date_from", "date_to", "group_by", "customer", "inv", "inv_class", "department",
                "person", "include_unverified", "limit"
            }
        };

        public static bool Owns(string name)
        {
            return Array.IndexOf(Names, name) >= 0;
        }

        // 登录前校验，只抛 400。不是本族的报表直接放过。
        public static void Check(string name, Dictionary<string, object> body)
        {
            if (Owns(name))
            {
                Parse(body);
            }
        }

        // 登录子系统：销售管理 SA。不是本族的报表返回 null。
        public static string SubOf(string name, Dictionary<string, object> body)
        {
            return Owns(name) ? "SA" : null;
        }

        public static void AddRunners(Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map)
        {
            map.Add(Name, ReportsSalesMargin.Run);
        }

        public static SalesMarginArgs Parse(Dictionary<string, object> body)
        {
            SalesMarginArgs a = new SalesMarginArgs();
            a.DateFrom = SaArgs.NeedDate(body, "date_from");
            a.DateTo = GlReq.OptDate(GlReq.Field(body, "date_to"), "date_to");
            SaArgs.Order(a.DateFrom, a.DateTo);
            a.GroupBy = GroupBy(GlReq.Field(body, "group_by"));
            a.Customers = SaArgs.Codes(body, "customer");
            a.Invs = SaArgs.Codes(body, "inv");
            a.InvClass = ReportsStockReq.OptPrefix(body, "inv_class");
            a.Departments = SaArgs.Codes(body, "department");
            a.Persons = SaArgs.Codes(body, "person");
            a.Unverified = ReportsMfgParse.Bool(body, "include_unverified", false);
            a.Limit = ReportsMfgParse.Int(body, "limit", 200, 1, 1000);
            return a;
        }

        // 分组维度：缺省 customer；给了就是 Dims 里不重复的若干项（0 到 4 个），顺序即分组键的顺序。
        static string[] GroupBy(object raw)
        {
            if (raw == null)
            {
                return new string[] { "customer" };
            }
            string message = "group_by 只能是 " + string.Join("、", Dims) + " 中不重复的若干项";
            IList list = raw as ArrayList;
            if (list == null)
            {
                list = raw as object[];
            }
            if (list == null || list.Count > Dims.Length)
            {
                throw GlReq.Bad(message, "group_by");
            }
            List<string> dims = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                string text = list[i] as string;
                if (text == null || Array.IndexOf(Dims, text) < 0 || dims.Contains(text))
                {
                    throw GlReq.Bad(message, FieldPath.Item("group_by", i));
                }
                dims.Add(text);
            }
            return dims.ToArray();
        }
    }
}
