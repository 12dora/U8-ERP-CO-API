using System.Collections.Generic;

namespace U8Co
{
    // fa/changes/create（固定资产变动单新增）在登录前的处理：不带 type、id；先校验字段（400，FaChangeReq），
    // 登录子系统取 FaChangeReq.Sub（与固定资产卡片写入一致）。审计 action fa_change_create（RequestsIa.IaAction 一档）。处理在 FaChange。
    internal static partial class Requests
    {
        // 不是这条路由返回 false，不动任务。
        static bool ApplyFaChange(Dictionary<string, object> body, WorkItem item, string path)
        {
            if (!FaChangeReq.IsPath(path))
            {
                return false;
            }
            FaChangeAsk ask = FaChangeReq.Parse(body);
            item.SubId = FaChangeReq.Sub;
            item.Action = FaChangeReq.Action;
            CoRows.Note(item, FaChangeReq.Title(ask));
            return true;
        }
    }
}
