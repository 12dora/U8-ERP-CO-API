using System;

namespace U8Co
{
    // U8 组件登记任务时给 UFSYSTEM..UA_TaskLog 取随机主键，偶尔与已有行重复，U8 按业务拒绝返回这条数据库错误。
    // 与单据内容无关，重发即可，所以在错误出口改成 503 busy_timeout（未执行，可重试）。只在能确定没有写入时改：
    // 一次一张单据、一个事务的单据路由返回的 409 u8_rejected（结果不明时它们给 504），以及已回滚的组合写入。
    // 一次提交几张的（凭证复制、存货制单、期末结转、期初结存单等）前面几张可能已提交，原样返回。
    internal static class TaskIdClash
    {
        internal const string Shown = "U8 登记任务时编号重复，没有执行，请重试";
        const string Root = "/u8co/v1/vouchers/";
        static readonly string[] Single = new string[] { "create", "generate", "update", "change", "verify", "delete", "close" };

        public static BridgeException Map(WorkItem item, BridgeException ex)
        {
            if (ex.Status != 409 || ex.Code != "u8_rejected" || !Hit(ex.Message) || !Untouched(item, ex))
            {
                return ex;
            }
            BridgeException busy = new BridgeException(503, "busy_timeout", Shown);
            return ex.ComposeStep.HasValue ? busy.WithCompose(ex.ComposeStep.Value, ex.ComposePath, ex.RolledBack).WithWarnings(ex.Warnings) : busy;
        }

        static bool Untouched(WorkItem item, BridgeException ex)
        {
            if (ex.ComposeStep.HasValue)
            {
                return ex.RolledBack == true;
            }
            string path = item.Path ?? "";
            return path.StartsWith(Root, StringComparison.Ordinal) && Array.IndexOf(Single, path.Substring(Root.Length)) >= 0
                && (item.Type == null || item.Type.Name != "stock_opening");
        }

        static bool Hit(string message)
        {
            return message.IndexOf("UA_TaskLog", StringComparison.OrdinalIgnoreCase) >= 0
                && message.IndexOf("PRIMARY KEY", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
