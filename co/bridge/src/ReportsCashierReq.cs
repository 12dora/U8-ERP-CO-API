using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // bank_diary / cash_diary 的参数。Flag 是科目标志列 bbank 或 bcash（只取 ReportsCashierReq 的常量）；
    // Range 是与 gl_detail 同一口径的科目、期间或日期、include_sub、include_unposted、limit。
    internal sealed class CashierDiaryArgs
    {
        public string Flag;
        public DetailArgs Range;
        public bool SignedOnly;
        // 期间大于 12 的记录也列出。
        public bool Adjust;
    }

    // funds_daily 的参数。Date 是报表日期，取请求的 date（同时是登录日期）。
    internal sealed class CashierFundsArgs
    {
        public string Date;
        public bool Unposted;
        public string Kind;
        public int GradeFrom;
        public int GradeTo;
        public string Activity;
    }

    // 出纳账报表族：bank_diary 银行日记账、cash_diary 现金日记账（同一处理函数，按路由取科目标志）、funds_daily 资金日报。
    // 资金科目只按 U8 科目属性 code.bbank / code.bcash 认定。登录子系统 GL。
    internal static class ReportsCashierReq
    {
        internal const string BankName = "bank_diary";
        internal const string CashName = "cash_diary";
        internal const string FundsName = "funds_daily";
        internal const string BankFlag = "bbank";
        internal const string CashFlag = "bcash";

        static readonly string[] Kinds = new string[] { "bank", "cash", "both" };
        static readonly string[] Activities = new string[] { "all", "moved", "nonzero" };

        internal static readonly string[] Names = new string[] { BankName, CashName, FundsName };

        // 路由 → 允许的请求字段。
        internal static readonly string[][] Specs = new string[][]
        {
            DiarySpec(BankName),
            DiarySpec(CashName),
            // 资金日报的报表日期就是公共字段 date（登录日期），这里不再重复登记。
            new string[] { Requests.ReportRoot + FundsName, "include_unposted", "kind", "grade_from", "grade_to", "activity" }
        };

        static string[] DiarySpec(string name)
        {
            return new string[]
            {
                Requests.ReportRoot + name, "code", "include_sub", "fiscal_year", "period_from", "period_to", "date_from",
                "date_to", "include_unposted", "cashier_signed_only", "include_adjust", "after", "limit"
            };
        }

        internal static bool Owns(string name)
        {
            return Array.IndexOf(Names, name) >= 0;
        }

        // 登录前校验取值，只抛 400。
        internal static void Check(string name, Dictionary<string, object> body)
        {
            if (name == FundsName)
            {
                Funds(body);
                return;
            }
            Diary(name, body);
        }

        // 不是本族的报表返回 null。
        internal static string SubOf(string name, Dictionary<string, object> body)
        {
            return Owns(name) ? "GL" : null;
        }

        internal static void AddRunners(Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map)
        {
            map.Add(BankName, ReportsCashier.Diary);
            map.Add(CashName, ReportsCashier.Diary);
            map.Add(FundsName, ReportsCashierFunds.Run);
        }

        internal static CashierDiaryArgs Diary(string name, Dictionary<string, object> body)
        {
            if (name != BankName && name != CashName)
            {
                throw GlReq.Bad("未知的报表 " + name);
            }
            CashierDiaryArgs q = new CashierDiaryArgs();
            q.Flag = name == BankName ? BankFlag : CashFlag;
            // 请求里没有辅助项字段（Specs 不放行），取值规则与科目明细账完全一致。
            q.Range = ReportsDetailReq.Parse(ReportsDetailReq.GlName, body);
            q.SignedOnly = ReportsStockReq.OptBool(body, "cashier_signed_only", false);
            q.Adjust = ReportsStockReq.OptBool(body, "include_adjust", false);
            return q;
        }

        internal static CashierFundsArgs Funds(Dictionary<string, object> body)
        {
            CashierFundsArgs q = new CashierFundsArgs();
            q.Date = FundsDate(body);
            q.Unposted = ReportsStockReq.OptBool(body, "include_unposted", false);
            q.Kind = OneOf(body, "kind", Kinds, "both");
            q.GradeFrom = ReportsStockReq.OptInt(body, "grade_from", 1, 1, 9);
            q.GradeTo = ReportsStockReq.OptInt(body, "grade_to", 9, 1, 9);
            if (q.GradeFrom > q.GradeTo)
            {
                throw GlReq.Bad("grade_from 不能大于 grade_to", "grade_from");
            }
            q.Activity = OneOf(body, "activity", Activities, "moved");
            return q;
        }

        static string FundsDate(Dictionary<string, object> body)
        {
            string date = GlReq.OptDate(GlReq.Field(body, "date"), "date");
            if (date.Length == 0)
            {
                throw GlReq.Bad("缺少字段 date", "date");
            }
            int year = int.Parse(date.Substring(0, 4), CultureInfo.InvariantCulture);
            if (year < 2000 || year > 2099)
            {
                throw GlReq.Bad("date 的年份必须在 2000 到 2099 之间", "date");
            }
            return date;
        }

        static string OneOf(Dictionary<string, object> body, string key, string[] allowed, string fallback)
        {
            object raw = GlReq.Field(body, key);
            if (raw == null)
            {
                return fallback;
            }
            string text = raw as string;
            if (text == null || Array.IndexOf(allowed, text) < 0)
            {
                throw GlReq.Bad(key + " 只能是 " + string.Join("、", allowed), key);
            }
            return text;
        }
    }
}
