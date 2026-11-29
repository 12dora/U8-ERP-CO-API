using System.Collections.Generic;

namespace U8Co
{
    // 总账 .NET 组件路由在登录前的处理（第二级写入，只对测试账套开放，登录子系统 GL）：
    // gl/vouchers/compact（凭证整理）随总账凭证路由校验字段（GlRoutes.Check），这里只查测试账套名单；
    // gl/options（总账选项修改）不带 type、id，先校验字段（400，GlOptionsReq），再查测试账套名单（403），审计 action gl_options。
    internal static partial class Requests
    {
        // 总账凭证路由里的第二级写入：取消记账（GlUnpost）、凭证整理（GlCompact）。其余总账凭证路由不动。
        static void GlTestGate(WorkItem item, string path)
        {
            if (path == GlUnpostReq.Path)
            {
                TestAccountGate.Require(item, GlUnpostReq.TestOnly);
            }
            if (path == GlCompactReq.Path)
            {
                TestAccountGate.Require(item, GlCompactReq.TestOnly);
            }
        }

        // 不是 gl/options 返回 false，不动任务。
        static bool ApplyGlOptions(Dictionary<string, object> body, WorkItem item, string path)
        {
            if (!GlOptionsReq.IsPath(path))
            {
                return false;
            }
            GlOptionsAsk ask = GlOptionsReq.Parse(body, 0);
            TestAccountGate.Require(item, GlOptionsReq.TestOnly);
            item.SubId = GlOptionsReq.Sub;
            item.Action = GlOptionsReq.Action;
            CoRows.Note(item, "总账选项 " + ask.Summary());
            return true;
        }
    }
}
