using System.Collections.Generic;

namespace U8Co
{
    // ia/estimate_cost（存货核算暂估成本录入）在登录前的处理：不带 type、id；先校验字段（400，IaEstimateReq），
    // 再查第二级写入开关和测试账套名单（403），都在登录 U8 之前。登录子系统 IA。处理在 IaEstimate。
    internal static partial class Requests
    {
        // 不是这条路由返回 false，不动任务。
        static bool ApplyIaEstimate(Dictionary<string, object> body, WorkItem item, string path)
        {
            if (!IaEstimateReq.IsPath(path))
            {
                return false;
            }
            IaEstimateAsk ask = IaEstimateReq.Parse(body);
            TestAccountGate.Require(item, IaEstimateReq.TestOnly);
            item.SubId = IaReq.Sub;
            item.Action = IaEstimateReq.Action;
            CoRows.Note(item, IaEstimateReq.Title(ask));
            return true;
        }
    }
}
