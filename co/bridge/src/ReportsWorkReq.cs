using System;
using System.Collections.Generic;

namespace U8Co
{
    // 工作清单与系统资料报表族 Work：arap_pending_vouchers 待制单清单、options 系统选项。
    // 字段名由 Specs（Requests.ReportSpecs）把关，取值由 Check 在登录前校验，处理函数里再解析一次。
    // 登录子系统：待制单清单按 flag（AR / AP），系统选项 GL。
    internal static class ReportsWorkReq
    {
        internal static readonly string[] Names = new string[] { ReportsArapPendReq.Name, ReportsOptionsReq.Name };

        // 路由 → 允许的请求字段。系统选项一次给全，没有 after、limit。
        internal static readonly string[][] Specs = new string[][]
        {
            new string[]
            {
                Requests.ReportRoot + ReportsArapPendReq.Name, "flag", "date_from", "date_to", "kind", "partner", "after", "limit"
            },
            new string[] { Requests.ReportRoot + ReportsOptionsReq.Name, "sys_id", "names", "fiscal_year" }
        };

        // 登录前校验取值，只抛 400。
        internal static void Check(string name, Dictionary<string, object> body)
        {
            if (name == ReportsArapPendReq.Name)
            {
                ReportsArapPendReq.Parse(body);
                return;
            }
            if (name == ReportsOptionsReq.Name)
            {
                ReportsOptionsReq.Parse(body);
                return;
            }
            throw GlReq.Bad("未知的报表 " + name);
        }

        // 不是本族的报表返回 null。
        internal static string SubOf(string name, Dictionary<string, object> body)
        {
            if (name == ReportsArapPendReq.Name)
            {
                return ReportsArapPendReq.SubOf(body);
            }
            return name == ReportsOptionsReq.Name ? "GL" : null;
        }

        // 权限规则键；不是本族的报表返回 null（PermRegistry.ReportKey）。
        internal static string RuleKey(string name, Dictionary<string, object> body)
        {
            if (name == ReportsArapPendReq.Name)
            {
                return ReportsArapPendReq.RuleKey(body);
            }
            return name == ReportsOptionsReq.Name ? ReportsOptionsReq.RuleKey(body) : null;
        }

        internal static void AddRunners(Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map)
        {
            map.Add(ReportsArapPendReq.Name, ReportsArapPend.Run);
            map.Add(ReportsOptionsReq.Name, ReportsOptions.Run);
        }
    }
}
