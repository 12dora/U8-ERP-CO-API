using System.Collections.Generic;

namespace U8Co
{
    // gl/transfer/fx（汇兑损益结转）在登录前的处理：不带 type、id；先校验字段（400，GlFxReq），再查测试账套名单
    // （403 test_account_only），都在登录 U8 之前。登录子系统 GL，审计 action gl_transfer_fx。处理在 GlFx。
    internal static partial class Requests
    {
        // 不是汇兑损益结转返回 false，不动任务。
        static bool ApplyGlFx(Dictionary<string, object> body, WorkItem item, string path)
        {
            if (!GlFxReq.IsPath(path))
            {
                return false;
            }
            GlFxAsk ask = GlFxReq.Parse(body, 0);
            TestAccountGate.Require(item, GlFxReq.TestOnly);
            item.SubId = GlFxReq.Sub;
            item.Action = GlFxReq.Action;
            CoRows.Note(item, ask.Title());
            return true;
        }
    }
}
