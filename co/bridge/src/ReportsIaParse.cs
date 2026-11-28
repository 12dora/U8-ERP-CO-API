using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 存货核算账表的参数。空串表示请求没有给该条件。
    internal sealed class IaReportArgs
    {
        public int Year;
        public int From;
        public int To;
        public int Limit;
        public string Inv = "";
        public string Wh = "";
        public string Batch = "";
        public string VouType = "";
        public string DateFrom = "";
        public string DateTo = "";
        public string Customer = "";
        public string BusType = "";
        public bool ByWh = true;
        public bool ByCustomer = true;
        public bool NonZero = true;
        // 流水账、明细账的翻页位置；首页为 null。
        public IaCursor After;
        // 发出商品汇总表的翻页位置：{ 存货, 仓库, 客户 }；首页为 null。
        public string[] GroupAfter;
    }

    // 流水账、明细账的游标：（会计期间、单据日期、AutoID）。Stamp 为空串表示该行没有单据日期。
    internal sealed class IaCursor
    {
        public int Month;
        public string Stamp;
        public int Id;
    }

    // 存货核算账表请求取值的校验：只抛 400，不连库。
    internal static class ReportsIaParse
    {
        internal const int DefaultLimit = 200;
        internal const int MaxLimit = 1000;
        internal const string StampFormat = "yyyy-MM-dd HH:mm:ss.fff";
        // 日期条件和游标时间戳的年份范围：下限是 SQL Server datetime 的下限，超出范围转换或比较时会溢出。
        const int MinDateYear = 1753;
        const int MaxDateYear = 2099;

        internal static IaReportArgs Parse(string name, Dictionary<string, object> body)
        {
            switch (name)
            {
                case ReportsIaReq.JournalName:
                    return Journal(body);
                case ReportsIaReq.LedgerName:
                    return Ledger(body);
                case ReportsIaReq.EnName:
                    return En(body);
                default:
                    throw GlReq.Bad("未知的报表 " + name);
            }
        }

        static IaReportArgs Journal(Dictionary<string, object> body)
        {
            IaReportArgs q = Common(body);
            q.VouType = Text(body, "vou_type", 4);
            q.DateFrom = Date(body, "date_from");
            q.DateTo = Date(body, "date_to");
            if (q.DateFrom.Length > 0 && q.DateTo.Length > 0 && string.CompareOrdinal(q.DateFrom, q.DateTo) > 0)
            {
                throw GlReq.Bad("date_from 不能晚于 date_to", "date_from");
            }
            if (q.Inv.Length == 0 && q.From != q.To)
            {
                throw GlReq.Bad("未指定 inv 时一次只能查询一个会计期间", "period_to")
                    .WithHint("请指定 inv，或让 period_from 与 period_to 相同");
            }
            q.After = Cursor(body, q);
            return q;
        }

        static IaReportArgs Ledger(Dictionary<string, object> body)
        {
            IaReportArgs q = Common(body);
            if (q.Inv.Length == 0)
            {
                throw GlReq.Bad("缺少字段 inv", "inv");
            }
            q.Batch = Text(body, "batch", 60);
            q.After = Cursor(body, q);
            return q;
        }

        static IaReportArgs En(Dictionary<string, object> body)
        {
            IaReportArgs q = Common(body);
            q.Customer = Text(body, "customer", 20);
            q.BusType = Text(body, "bus_type", 12);
            q.ByWh = ReportsStockReq.OptBool(body, "by_wh", true);
            q.ByCustomer = ReportsStockReq.OptBool(body, "by_customer", true);
            q.NonZero = ReportsStockReq.OptBool(body, "nonzero", true);
            q.GroupAfter = Reports.Uncursor(After(body), 3);
            return q;
        }

        // 三张共有：会计年度、期间范围（必填）、行数、存货、仓库。
        static IaReportArgs Common(Dictionary<string, object> body)
        {
            IaReportArgs q = new IaReportArgs();
            q.Year = NeedInt(body, "fiscal_year", 2000, 2099);
            q.From = NeedInt(body, "period_from", 1, 12);
            q.To = NeedInt(body, "period_to", 1, 12);
            if (q.From > q.To)
            {
                throw GlReq.Bad("period_from 不能大于 period_to", "period_from");
            }
            q.Limit = ReportsStockReq.OptInt(body, "limit", DefaultLimit, 1, MaxLimit);
            q.Inv = Text(body, "inv", 60);
            q.Wh = Text(body, "wh", 10);
            return q;
        }

        static int NeedInt(Dictionary<string, object> body, string key, int min, int max)
        {
            object raw = GlReq.Field(body, key);
            if (raw == null)
            {
                throw GlReq.Bad("缺少字段 " + key, key);
            }
            return GlReq.IntIn(raw, key, min, max);
        }

        // 可选文本：给了就必须是 1 到 max 个字符、不全是空白、不含控制字符（长度和控制字符按原值判断）；返回值去掉首尾空格。
        static string Text(Dictionary<string, object> body, string key, int max)
        {
            object raw = GlReq.Field(body, key);
            if (raw == null)
            {
                return "";
            }
            string text = raw as string;
            if (text == null || !ReportsStockReq.Clean(text, max) || text.Trim().Length == 0)
            {
                throw GlReq.Bad(key + " 必须是 1 到 " + max.ToString(CultureInfo.InvariantCulture) + " 个字符，不含控制字符", key);
            }
            return text.Trim(' ');
        }

        static string Date(Dictionary<string, object> body, string key)
        {
            string text = GlReq.OptDate(GlReq.Field(body, key), key);
            if (text.Length == 0)
            {
                return text;
            }
            int year = int.Parse(text.Substring(0, 4), CultureInfo.InvariantCulture);
            if (year < MinDateYear || year > MaxDateYear)
            {
                throw GlReq.Bad(key + " 超出可查询的日期范围", key);
            }
            return text;
        }

        static string After(Dictionary<string, object> body)
        {
            return GlReq.Field(body, "after") as string;
        }

        // 游标必须落在本次查询的期间范围内。
        static IaCursor Cursor(Dictionary<string, object> body, IaReportArgs q)
        {
            string[] parts = Reports.Uncursor(After(body), 3);
            if (parts == null)
            {
                return null;
            }
            IaCursor c = new IaCursor();
            c.Stamp = parts[1];
            if (!Number(parts[0], out c.Month) || !Number(parts[2], out c.Id) || c.Month < q.From || c.Month > q.To
                || !StampOk(c.Stamp))
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            return c;
        }

        static bool Number(string text, out int value)
        {
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        static bool StampOk(string text)
        {
            if (text.Length == 0)
            {
                return true;
            }
            DateTime day;
            return DateTime.TryParseExact(text, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
                && day.Year >= MinDateYear && day.Year <= MaxDateYear;
        }
    }
}
