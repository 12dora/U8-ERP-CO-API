using System;
using System.Collections.Generic;

namespace U8Co
{
    // 库存展望 stock_forecast 的参数。字段名由 Requests.ReportSpecs（Specs）把关，这里只校验取值，登录前抛 400；处理函数里再解析一次。
    internal sealed class StockForecastArgs
    {
        public string[] Inv = new string[0];
        public string[] Wh = new string[0];
        public string InvClass = "";
        // 空串表示取登录日期。
        public string DateTo = "";
        public bool ByWh = true;
        public bool NonZero = true;
        // 为 true 时现存量取整表数量，不扣冻结行和冻结数量。
        public bool IncludeFrozen;
        // 为 true 时每行另带按日期排列的预计收发明细（events）。
        public bool Timeline;
        // 翻页游标解开后的 { 存货, 仓库 }；null 表示从头读。
        public string[] After;
        public int Limit = 200;
    }

    internal static class ReportsStockForecastReq
    {
        internal const string Name = "stock_forecast";
        internal const string RuleKey = "report:" + Name;
        internal static readonly string[] Names = new string[] { Name };
        internal static readonly string[][] Specs = new string[][]
        {
            new string[]
            {
                Requests.ReportRoot + Name, "inv", "wh", "inv_class", "date_to", "by_wh", "nonzero", "include_frozen",
                "timeline", "after", "limit"
            }
        };
        // 带 events 时每页最多这么多行（每行的明细一并取回）。
        internal const int MaxTimelineRows = 100;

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

        // 登录子系统：库存 ST。不是本族的报表返回 null。
        public static string SubOf(string name, Dictionary<string, object> body)
        {
            return Owns(name) ? "ST" : null;
        }

        public static void AddRunners(Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map)
        {
            map.Add(Name, ReportsStockForecast.Run);
        }

        public static StockForecastArgs Parse(Dictionary<string, object> body)
        {
            StockForecastArgs a = new StockForecastArgs();
            a.Inv = ReportsMfgParse.Codes(body, "inv");
            a.Wh = ReportsMfgParse.Codes(body, "wh");
            a.InvClass = ReportsStockReq.OptPrefix(body, "inv_class");
            a.DateTo = GlReq.OptDate(GlReq.Field(body, "date_to"), "date_to");
            a.ByWh = ReportsMfgParse.Bool(body, "by_wh", true);
            a.NonZero = ReportsMfgParse.Bool(body, "nonzero", true);
            a.IncludeFrozen = ReportsMfgParse.Bool(body, "include_frozen", false);
            a.Timeline = ReportsMfgParse.Bool(body, "timeline", false);
            object after = GlReq.Field(body, "after");
            if (after != null && !(after is string))
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            a.After = Reports.Uncursor((string)after, 2);
            a.Limit = ReportsMfgParse.Int(body, "limit", a.Timeline ? 50 : 200, 1, a.Timeline ? MaxTimelineRows : 1000);
            return a;
        }
    }
}
