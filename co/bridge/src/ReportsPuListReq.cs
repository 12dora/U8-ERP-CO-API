using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // purchase_price_history、inspection_pending、unbilled_receipts、purchase_receipts_daily 的参数。
    // 四张报表共用一个对象，各取所需；空数组、空串表示不限。
    internal sealed class PuListArgs
    {
        public string Source = "invoice";
        public string Kind = "incoming";
        public string Stage = "declare";
        public string Basis = "invoice";
        public string GroupBy = "day";
        public string By = "material";
        public string[] Inv = new string[0];
        public string[] Vendor = new string[0];
        public string[] Wh = new string[0];
        public string DateFrom = "";
        public string DateTo = "";
        public bool Unverified;
        // unbilled_receipts 是否列采购期初入库单。
        public bool Opening = true;
        // 翻页游标绑定的报表和过滤条件摘要（ReportsPuPage.Mark）。
        public string Mark = "";
        // after 游标解析后的（单据日期、行 id）；AfterDate 为空串表示从头读。
        public string AfterDate = "";
        public int AfterId;
        public int Limit;
    }

    // 字段名由 Requests.ReportSpecs 把关，这里只校验取值，登录前抛 400；处理函数里再解析一次。
    internal static class ReportsPuListReq
    {
        internal static readonly string[] Sources = new string[] { "order", "receipt", "invoice" };
        static readonly string[] Kinds = new string[] { "incoming", "product" };
        static readonly string[] Stages = new string[] { "declare", "check", "receipt" };
        static readonly string[] Bases = new string[] { "invoice", "settle" };
        static readonly string[] Periods = new string[] { "day", "month" };
        static readonly string[] Dims = new string[] { "material", "vendor", "warehouse" };

        // 价格历史的取数单据；权限规则也按它分条（取值不对的按缺省认，随后由 History 拒绝）。
        internal static string SourceOf(Dictionary<string, object> body)
        {
            return OneOf(body, "source", "invoice", Sources);
        }

        // 待检队列的「种类:阶段」；权限规则按它分条（取值不对的按缺省认，随后由 Inspection 拒绝）。
        internal static string QueueOf(Dictionary<string, object> body)
        {
            return OneOf(body, "kind", "incoming", Kinds) + ":" + OneOf(body, "stage", "declare", Stages);
        }

        internal static string[] Queues()
        {
            List<string> all = new List<string>();
            foreach (string kind in Kinds)
            {
                foreach (string stage in Stages)
                {
                    all.Add(kind + ":" + stage);
                }
            }
            return all.ToArray();
        }

        static string OneOf(Dictionary<string, object> body, string key, string fallback, string[] values)
        {
            string text = GlReq.Field(body, key) as string;
            return text != null && Array.IndexOf(values, text) >= 0 ? text : fallback;
        }

        // 登录前校验，只抛 400；不是这四张报表时什么也不做。
        internal static void Check(string name, Dictionary<string, object> body)
        {
            if (name == ReportsPuReq.PriceHistory)
            {
                History(body);
            }
            else if (name == ReportsPuReq.Inspection)
            {
                Inspection(body);
            }
            else if (name == ReportsPuReq.Unbilled)
            {
                Unbilled(body);
            }
            else if (name == ReportsPuReq.Daily)
            {
                Daily(body);
            }
        }

        internal static PuListArgs History(Dictionary<string, object> body)
        {
            PuListArgs a = Common(body, 500, 2000);
            a.Source = SaArgs.Pick(body, "source", "invoice", Sources);
            a.DateFrom = SaArgs.NeedDate(body, "date_from");
            SaArgs.Order(a.DateFrom, a.DateTo);
            a.Unverified = SaArgs.Bool(body, "include_unverified", false);
            if (a.Inv.Length == 0 && a.Vendor.Length == 0)
            {
                throw GlReq.Bad("inv 和 vendor 至少要给一个", "inv");
            }
            return a;
        }

        internal static PuListArgs Inspection(Dictionary<string, object> body)
        {
            PuListArgs a = Common(body, 200, 1000);
            a.Kind = SaArgs.Pick(body, "kind", "incoming", Kinds);
            a.Stage = SaArgs.Pick(body, "stage", "declare", Stages);
            if (a.Kind == "product" && a.Vendor.Length > 0)
            {
                throw GlReq.Bad("产品检验没有供应商，不能按 vendor 过滤", "vendor");
            }
            After(a, body, ReportsPuReq.Inspection);
            return a;
        }

        internal static PuListArgs Unbilled(Dictionary<string, object> body)
        {
            PuListArgs a = Common(body, 200, 1000);
            a.Basis = SaArgs.Pick(body, "basis", "invoice", Bases);
            a.Wh = SaArgs.Codes(body, "wh");
            a.Opening = SaArgs.Bool(body, "include_opening", true);
            After(a, body, ReportsPuReq.Unbilled);
            return a;
        }

        internal static PuListArgs Daily(Dictionary<string, object> body)
        {
            PuListArgs a = Common(body, 1000, 5000);
            a.DateFrom = SaArgs.NeedDate(body, "date_from");
            SaArgs.Order(a.DateFrom, a.DateTo);
            a.GroupBy = SaArgs.Pick(body, "group_by", "day", Periods);
            a.By = SaArgs.Pick(body, "by", "material", Dims);
            a.Wh = SaArgs.Codes(body, "wh");
            a.Unverified = SaArgs.Bool(body, "include_unverified", false);
            return a;
        }

        static PuListArgs Common(Dictionary<string, object> body, int limit, int max)
        {
            PuListArgs a = new PuListArgs();
            a.Inv = SaArgs.Codes(body, "inv");
            a.Vendor = SaArgs.Codes(body, "vendor");
            a.DateFrom = GlReq.OptDate(GlReq.Field(body, "date_from"), "date_from");
            a.DateTo = GlReq.OptDate(GlReq.Field(body, "date_to"), "date_to");
            SaArgs.Order(a.DateFrom, a.DateTo);
            a.Limit = SaArgs.Int(body, "limit", limit, 1, max);
            return a;
        }

        // 游标绑定报表和过滤条件，须在全部条件解析完之后调用。
        static void After(PuListArgs a, Dictionary<string, object> body, string report)
        {
            a.Mark = ReportsPuPage.Mark(report, a);
            string[] parts = Reports.Uncursor(GlReq.Field(body, "after") as string, 3);
            if (parts == null)
            {
                return;
            }
            DateTime day;
            if (!DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out a.AfterId)
                || parts[2] != a.Mark)
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            a.AfterDate = parts[0];
        }
    }
}
