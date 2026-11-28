using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 待制单清单 arap_pending_vouchers 的参数（只读）。字段名由 Requests.ReportSpecs 把关，这里只校验取值，登录前抛 400；
    // 处理函数里按登录日期补缺省日期后再校验一次区间。
    internal sealed class PendListArgs
    {
        // AR 应收、AP 应付，也是登录子系统。
        public string Flag = "";
        // 登记日期（含两端）；解析时空串表示取登录月份的首日 / 末日（ReportsArapPendReq.Range）。
        public string DateFrom = "";
        public string DateTo = "";
        // 类别：bill 单据、process 往来处理、writeoff 核销；空串表示全部。
        public string Kind = "";
        public string Partner = "";
        public int Limit;
        // 游标：{ 登记日期, 类别序号, 键 1, 键 2 }；没有为 null。
        public string[] After;
    }

    internal static class ReportsArapPendReq
    {
        internal const string Name = "arap_pending_vouchers";
        internal const int DefaultLimit = 50;
        internal const int MaxLimit = 200;
        internal const int MaxDays = 366;
        const int PartnerMax = 60;
        const int MinYear = 1900;
        const int MaxYear = 2099;
        const string RangeHint = "按登记日期分段查询，每次不超过 366 天";

        // 类别名；序号（下标加 1）也是同一登记日期内的排序先后。
        internal static readonly string[] Classes = new string[] { "bill", "process", "writeoff" };

        internal static string RuleKey(Dictionary<string, object> body)
        {
            return "report:" + Name + ":" + ((Requests.Field(body, "flag") as string) == "AP" ? "ap" : "ar");
        }

        internal static string SubOf(Dictionary<string, object> body)
        {
            return (Requests.Field(body, "flag") as string) == "AP" ? "AP" : "AR";
        }

        internal static PendListArgs Parse(Dictionary<string, object> body)
        {
            PendListArgs a = new PendListArgs();
            a.Flag = Requests.Field(body, "flag") as string;
            if (a.Flag != "AR" && a.Flag != "AP")
            {
                throw GlReq.Bad("flag 只能是 AR 或 AP", "flag");
            }
            a.DateFrom = Date(body, "date_from");
            a.DateTo = Date(body, "date_to");
            if (a.DateFrom.Length > 0 && a.DateTo.Length > 0)
            {
                CheckRange(a.DateFrom, a.DateTo);
            }
            a.Kind = Kind(Requests.Field(body, "kind"));
            a.Partner = Partner(Requests.Field(body, "partner"));
            object limit = Requests.Field(body, "limit");
            a.Limit = limit == null ? DefaultLimit : GlReq.IntIn(limit, "limit", 1, MaxLimit);
            a.After = Cursor(Requests.Field(body, "after"));
            return a;
        }

        // 缺省日期取登录月份的首日、末日，然后校验区间。
        internal static void Range(PendListArgs a, string loginDate)
        {
            DateTime day;
            if (!TryDay(loginDate, out day))
            {
                throw GlReq.Bad("登录日期无效", "date");
            }
            if (a.DateFrom.Length == 0)
            {
                a.DateFrom = Text(new DateTime(day.Year, day.Month, 1));
            }
            if (a.DateTo.Length == 0)
            {
                a.DateTo = Text(new DateTime(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month)));
            }
            CheckRange(a.DateFrom, a.DateTo);
        }

        // date_to 的次日（SQL 用左闭右开区间）。
        internal static string NextDay(string date)
        {
            DateTime day;
            TryDay(date, out day);
            return Text(day.AddDays(1));
        }

        static void CheckRange(string from, string to)
        {
            DateTime first;
            DateTime last;
            TryDay(from, out first);
            TryDay(to, out last);
            if (first > last)
            {
                throw GlReq.Bad("date_from 不能晚于 date_to", "date_from").WithHint("只给一端时另一端取登录月份，请同时给两端");
            }
            if ((last - first).Days + 1 > MaxDays)
            {
                throw GlReq.Bad("登记日期区间不能超过 366 天", "date_to").WithHint(RangeHint);
            }
        }

        static string Date(Dictionary<string, object> body, string key)
        {
            string text = GlReq.OptDate(Requests.Field(body, key), key);
            DateTime day;
            if (text.Length > 0 && (!TryDay(text, out day) || day.Year < MinYear || day.Year > MaxYear))
            {
                throw GlReq.Bad(key + " 超出可查询的年度", key);
            }
            return text;
        }

        static bool TryDay(string text, out DateTime day)
        {
            return DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
        }

        static string Text(DateTime day)
        {
            return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        static string Kind(object raw)
        {
            if (raw == null)
            {
                return "";
            }
            string text = raw as string;
            if (text == null || Array.IndexOf(Classes, text) < 0)
            {
                throw GlReq.Bad("kind 只能是 bill、process 或 writeoff", "kind");
            }
            return text;
        }

        static string Partner(object raw)
        {
            if (raw == null)
            {
                return "";
            }
            string text = raw as string;
            text = text == null ? "" : text.Trim();
            if (text.Length == 0 || text.Length > PartnerMax || HasControl(text))
            {
                throw GlReq.Bad("partner 必须是 1 到 60 个字符，不含控制字符", "partner");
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

        // after：解出四段并逐段核对，任何不合法都 400（field 都是 after）。
        static string[] Cursor(object raw)
        {
            if (raw == null)
            {
                return null;
            }
            string text = raw as string;
            if (text == null)
            {
                throw BadCursor();
            }
            string[] parts;
            try
            {
                parts = Reports.Uncursor(text, 4);
            }
            catch (BridgeException)
            {
                throw BadCursor();
            }
            if (parts != null && !CursorOk(parts))
            {
                throw BadCursor();
            }
            return parts;
        }

        // 登记日期、类别序号、两个键；键在任何一行上都不为空。
        static bool CursorOk(string[] parts)
        {
            DateTime day;
            int rank;
            return TryDay(parts[0], out day) && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out rank)
                && rank >= 1 && rank <= Classes.Length && parts[2].Length > 0 && parts[3].Length > 0;
        }

        static BridgeException BadCursor()
        {
            return GlReq.Bad("after 游标无效", "after");
        }
    }
}
