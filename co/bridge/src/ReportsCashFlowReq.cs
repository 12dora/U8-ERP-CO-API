using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // cash_flow_detail、cash_flow_vouchers 的参数。会计年度取 ReportArgs.FiscalYear；To 为 0 表示缺省（登录月份）。
    internal sealed class CashLineArgs
    {
        public int Year;
        public int From;
        public int To;
        public bool Unposted;
        // 现金流量项目编码；空串表示不限。
        public string Item;
        public int Limit;
        // after 游标各段（顺序同各自的排序键，已转成 SQL 参数值）；第一页为 null。第一段总是会计期间。
        public object[] After;
    }

    // 现金流报表族 CashFlow：cash_flow_detail 现金流量明细表（分录行）、cash_flow_vouchers 现金流量凭证查询（一张凭证一行）。
    // 字段名由 Specs 把关，取值（含 after 游标）由 Check 在登录前校验，处理函数里再解析一次。登录子系统 GL。
    internal static class ReportsCashFlowReq
    {
        internal const string DetailName = "cash_flow_detail";
        internal const string VoucherName = "cash_flow_vouchers";
        internal const int DefaultLimit = 200;
        internal const int MaxLimit = 1000;
        const int MaxItem = 60;
        const string BadCursor = "after 游标无效";

        internal static readonly string[] Names = new string[] { DetailName, VoucherName };

        internal static readonly string[][] Specs = new string[][]
        {
            Spec(DetailName), Spec(VoucherName)
        };

        static string[] Spec(string name)
        {
            return new string[]
            {
                Requests.ReportRoot + name, "fiscal_year", "period_from", "period_to", "include_unposted", "item", "after",
                "limit"
            };
        }

        internal static bool Owns(string name)
        {
            return Array.IndexOf(Names, name) >= 0;
        }

        // 登录前校验取值，只抛 400。
        internal static void Check(string name, Dictionary<string, object> body)
        {
            Parse(name, body);
        }

        // 不是本族的报表返回 null。
        internal static string SubOf(string name, Dictionary<string, object> body)
        {
            return Owns(name) ? "GL" : null;
        }

        internal static void AddRunners(Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map)
        {
            map.Add(DetailName, ReportsCashFlowDetail.Run);
            map.Add(VoucherName, ReportsCashFlowVouchers.Run);
        }

        internal static CashLineArgs Parse(string name, Dictionary<string, object> body)
        {
            if (!Owns(name))
            {
                throw GlReq.Bad("未知的报表 " + name);
            }
            // 期间与 include_unposted 的取值规则同 cash_flow。
            FinCashArgs range = ReportsFinParse.Cash(body);
            CashLineArgs q = new CashLineArgs();
            q.From = range.From;
            q.To = range.To;
            q.Unposted = range.Unposted;
            q.Item = Item(GlReq.Field(body, "item"));
            object limit = GlReq.Field(body, "limit");
            q.Limit = limit == null ? DefaultLimit : GlReq.IntIn(limit, "limit", 1, MaxLimit);
            q.After = After(name, GlReq.Field(body, "after"));
            return q;
        }

        // 处理函数入口：解析请求，补上会计年度和缺省的截止期间。
        internal static CashLineArgs Resolve(WorkContext ctx, ReportArgs a)
        {
            CashLineArgs q = Parse(a.Name, ctx.Item.Body);
            q.Year = a.FiscalYear;
            q.To = ReportsFinCash.PeriodTo(ctx, q.Year, q.From, q.To);
            return q;
        }

        // 两张报表共用的响应头。
        internal static Dictionary<string, object> Body(CashLineArgs q)
        {
            Dictionary<string, object> body = Reports.Body();
            body["fiscal_year"] = q.Year;
            body["period_from"] = q.From;
            body["period_to"] = q.To;
            body["include_unposted"] = q.Unposted;
            body["item"] = q.Item.Length == 0 ? null : q.Item;
            return body;
        }

        static string Item(object raw)
        {
            if (raw == null)
            {
                return "";
            }
            string text = raw as string;
            text = text == null ? "" : text.Trim();
            if (text.Length == 0 || text.Length > MaxItem || HasControl(text))
            {
                throw GlReq.Bad("item 必须是 1 到 60 个字符的现金流量项目编码", "item");
            }
            return text;
        }

        static bool HasControl(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsControl(text[i]))
                {
                    return true;
                }
            }
            return false;
        }

        // 明细游标：期间、日期、类别序号、凭证号、分录号、项目、行主键；凭证游标：期间、类别序号、凭证号。
        static object[] After(string name, object raw)
        {
            if (raw == null)
            {
                return null;
            }
            string text = raw as string;
            if (text == null)
            {
                throw GlReq.Bad(BadCursor, "after");
            }
            bool detail = name == DetailName;
            string[] parts = Reports.Uncursor(text, detail ? 7 : 3);
            if (parts == null)
            {
                return null;
            }
            if (!detail)
            {
                return new object[] { Int(parts[0]), Int(parts[1]), Int(parts[2]) };
            }
            return new object[]
            {
                Int(parts[0]), Day(parts[1]), Int(parts[2]), Int(parts[3]), Int(parts[4]), parts[5], Int(parts[6])
            };
        }

        static int Int(string text)
        {
            return ReportsDetailReq.CursorInt(text);
        }

        // 游标里的日期 yyyy-MM-dd 转成 yyyyMMdd：与 datetime 列比较时不受服务器日期格式设置影响。
        static string Day(string text)
        {
            DateTime day;
            if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw GlReq.Bad(BadCursor, "after");
            }
            return day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }
    }
}
