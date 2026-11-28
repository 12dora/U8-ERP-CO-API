using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // cost_finished、cost_wip 的参数。期间是 1 到 12；MoCode、CostCenter 空串表示不限；After 为 null 表示第一页。
    internal sealed class CaDetailArgs
    {
        public int Year;
        public int From;
        public int To;
        public string[] Inv = new string[0];
        public string MoCode = "";
        public string CostCenter = "";
        public bool ByElement;
        public bool IncludeZero;
        public int Limit;
        public CaDetailCursor After;
    }

    // 游标指向上一页最后一行：期间（YYYYMM）、成本核算对象、批号、成本项目（按要素汇总时不用；项目列为空时 null）、成本要素。
    internal sealed class CaDetailCursor
    {
        public int Period;
        public int ObjectId;
        public string Batch;
        public string Item;
        public int Element;
    }

    // 成本明细报表族 CaDetail：cost_finished 完工产品成本明细、cost_wip 在产品成本明细（成本管理 CA 的计算结果，只读）。
    // 字段名由 Specs（Requests.ReportSpecs）把关，取值由 Check 在登录前校验，处理函数里再解析一次。登录子系统 GL（不登录 CA）。
    internal static class ReportsCaDetailReq
    {
        internal const string FinishedName = "cost_finished";
        internal const string WipName = "cost_wip";

        // 一次最多查几个会计期间（一个期间约两万行明细）。
        internal const int MaxPeriods = 3;
        internal const int DefaultLimit = 500;
        internal const int MaxLimit = 2000;
        const int MaxCode = 60;
        const int MaxCenter = 40;

        // 游标里成本项目的前缀：N 表示项目列为空，V 后面是项目编码。
        const string NoItem = "N";
        const string HasItem = "V";

        internal static readonly string[] Names = new string[] { FinishedName, WipName };

        internal static readonly string[][] Specs = new string[][] { Spec(FinishedName), Spec(WipName) };

        static string[] Spec(string name)
        {
            return new string[]
            {
                Requests.ReportRoot + name, "fiscal_year", "period_from", "period_to", "inv", "mo_code", "cost_center", "by",
                "include_zero", "after", "limit"
            };
        }

        internal static bool Owns(string name)
        {
            return Array.IndexOf(Names, name) >= 0;
        }

        // 登录前校验取值，只抛 400。
        internal static void Check(string name, Dictionary<string, object> body)
        {
            if (!Owns(name))
            {
                throw GlReq.Bad("未知的报表 " + name);
            }
            Parse(body);
        }

        // 不是本族的报表返回 null。
        internal static string SubOf(string name, Dictionary<string, object> body)
        {
            return Owns(name) ? "GL" : null;
        }

        internal static void AddRunners(Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map)
        {
            map.Add(FinishedName, ReportsCaDetail.Finished);
            map.Add(WipName, ReportsCaDetail.Wip);
        }

        internal static CaDetailArgs Parse(Dictionary<string, object> body)
        {
            CaDetailArgs q = new CaDetailArgs();
            Periods(q, body);
            q.Inv = ReportsAcctParse.Codes(body, "inv");
            q.MoCode = Code(body, "mo_code", MaxCode);
            q.CostCenter = Code(body, "cost_center", MaxCenter);
            q.ByElement = ByElement(GlReq.Field(body, "by"));
            q.IncludeZero = ReportsStockReq.OptBool(body, "include_zero", false);
            object limit = GlReq.Field(body, "limit");
            q.Limit = limit == null ? DefaultLimit : GlReq.IntIn(limit, "limit", 1, MaxLimit);
            q.After = After(GlReq.Field(body, "after") as string, q);
            return q;
        }

        static void Periods(CaDetailArgs q, Dictionary<string, object> body)
        {
            q.Year = Need(body, "fiscal_year", 2000, 2099);
            q.From = Need(body, "period_from", 1, 12);
            q.To = Need(body, "period_to", 1, 12);
            if (q.From > q.To)
            {
                throw GlReq.Bad("period_from 不能大于 period_to", "period_from");
            }
            if (q.To - q.From + 1 > MaxPeriods)
            {
                throw GlReq.Bad("一次最多查询 " + MaxPeriods.ToString(CultureInfo.InvariantCulture) + " 个会计期间", "period_to")
                    .WithHint("请按期间分次查询");
            }
        }

        static int Need(Dictionary<string, object> body, string key, int min, int max)
        {
            object raw = GlReq.Field(body, key);
            if (raw == null)
            {
                throw GlReq.Bad("缺少字段 " + key, key);
            }
            return GlReq.IntIn(raw, key, min, max);
        }

        // 可选编码：缺省空串（不限）；给了就必须是去掉首尾空白后 1 到 max 个字符，不含控制字符。
        static string Code(Dictionary<string, object> body, string key, int max)
        {
            object raw = GlReq.Field(body, key);
            if (raw == null)
            {
                return "";
            }
            string text = raw as string;
            text = text == null ? "" : text.Trim();
            if (!ReportsStockReq.Clean(text, max))
            {
                throw GlReq.Bad(key + " 必须是 1 到 " + max.ToString(CultureInfo.InvariantCulture) + " 个字符，不含控制字符", key);
            }
            return text;
        }

        static bool ByElement(object raw)
        {
            if (raw == null)
            {
                return false;
            }
            string text = raw as string;
            if (text != "item" && text != "element")
            {
                throw GlReq.Bad("by 只能是 item 或 element", "by");
            }
            return text == "element";
        }

        // next 游标：按 by 分两种长度；期间必须落在本次查询范围内。
        internal static string Cursor(CaDetailCursor c, bool byElement)
        {
            string period = c.Period.ToString(CultureInfo.InvariantCulture);
            string obj = c.ObjectId.ToString(CultureInfo.InvariantCulture);
            string element = c.Element.ToString(CultureInfo.InvariantCulture);
            if (byElement)
            {
                return Reports.Cursor(period, obj, c.Batch, element);
            }
            return Reports.Cursor(period, obj, c.Batch, c.Item == null ? NoItem : HasItem + c.Item, element);
        }

        static CaDetailCursor After(string text, CaDetailArgs q)
        {
            string[] parts = Reports.Uncursor(text, q.ByElement ? 4 : 5);
            if (parts == null)
            {
                return null;
            }
            CaDetailCursor c = new CaDetailCursor();
            c.Period = CursorInt(parts[0]);
            c.ObjectId = CursorInt(parts[1]);
            c.Batch = parts[2];
            c.Item = q.ByElement ? null : CursorItem(parts[3]);
            c.Element = CursorInt(parts[parts.Length - 1]);
            if (c.Period < q.Year * 100 + q.From || c.Period > q.Year * 100 + q.To)
            {
                throw BadCursor();
            }
            return c;
        }

        static string CursorItem(string part)
        {
            if (part == NoItem)
            {
                return null;
            }
            if (!part.StartsWith(HasItem, StringComparison.Ordinal))
            {
                throw BadCursor();
            }
            return part.Substring(HasItem.Length);
        }

        static int CursorInt(string part)
        {
            int value;
            if (!int.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            {
                throw BadCursor();
            }
            return value;
        }

        static BridgeException BadCursor()
        {
            return GlReq.Bad("after 游标无效", "after");
        }
    }
}
