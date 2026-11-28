using System;
using System.Collections.Generic;

namespace U8Co
{
    // 存货核算账表族 Ia：ia_journal 存货流水账、ia_ledger 存货明细账、ia_en_summary 发出商品汇总表。
    // 字段名由 Specs（Requests.ReportSpecs）把关，取值由 Check 在登录前校验（ReportsIaParse），处理函数里再解析一次。
    // 三张的登录子系统都是 IA（同 ia/post）。
    internal static class ReportsIaReq
    {
        internal const string JournalName = "ia_journal";
        internal const string LedgerName = "ia_ledger";
        internal const string EnName = "ia_en_summary";

        internal static readonly string[] Names = new string[] { JournalName, LedgerName, EnName };

        // 路由 → 允许的请求字段。
        internal static readonly string[][] Specs = new string[][]
        {
            new string[]
            {
                Requests.ReportRoot + JournalName, "fiscal_year", "period_from", "period_to", "inv", "wh", "vou_type",
                "date_from", "date_to", "after", "limit"
            },
            new string[]
            {
                Requests.ReportRoot + LedgerName, "fiscal_year", "period_from", "period_to", "inv", "wh", "batch", "after",
                "limit"
            },
            new string[]
            {
                Requests.ReportRoot + EnName, "fiscal_year", "period_from", "period_to", "inv", "wh", "customer", "bus_type",
                "by_wh", "by_customer", "nonzero", "after", "limit"
            }
        };

        internal static bool Owns(string name)
        {
            return Array.IndexOf(Names, name) >= 0;
        }

        // 登录前校验取值，只抛 400。
        internal static void Check(string name, Dictionary<string, object> body)
        {
            ReportsIaParse.Parse(name, body);
        }

        // 不是本族的报表返回 null。
        internal static string SubOf(string name, Dictionary<string, object> body)
        {
            return Owns(name) ? "IA" : null;
        }

        internal static void AddRunners(Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map)
        {
            map.Add(JournalName, ReportsIaJournal.Run);
            map.Add(LedgerName, ReportsIaLedger.Run);
            map.Add(EnName, ReportsIaEn.Run);
        }
    }
}
