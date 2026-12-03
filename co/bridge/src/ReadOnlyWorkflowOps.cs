using System;

namespace U8Co
{
    // 只读例外 type=workflow 的可开放 (op, 单据类型)，与 API readonly_workflow_ops 同一份内容。
    // 审批流只开放审批人自己的两步：approve（同意）与 disagree（不同意）；submit、withdraw、return、abandon、resubmit
    // 不能开放（配置加载即报错）。单据类型只能是四张质量单据（Kinds），配置必须写 voucher，一项一对。放行要求路径恰为
    // /u8co/v1/workflow/<op>、请求体 type 等于规则的 voucher（区分大小写）、写入分类 op 是 workflow（WriteClass）。
    // 只有当前审批人能操作由 U8 自己保证，这里不另查。callers 规则与 operators 规则都可以用（ConfigRulesReadOnly.CallerAllowed）。
    internal static class ReadOnlyWorkflowOps
    {
        internal const string Root = "/u8co/v1/workflow/";
        internal const string ClassOp = "workflow";
        internal static readonly string[] Ops = new string[] { "approve", "disagree" };
        internal static readonly string[] Kinds = new string[]
        {
            "qm_incoming_check", "qm_product_check", "qm_incoming_reject", "qm_product_reject"
        };

        internal static bool IsOp(string op)
        {
            return op != null && Array.IndexOf(Ops, op) >= 0;
        }

        internal static bool IsKind(string kind)
        {
            return kind != null && Array.IndexOf(Kinds, kind) >= 0;
        }

        // 路径恰为 workflow/<op>、op 与单据类型都可开放、请求体 type 等于规则的单据类型、写入分类是 workflow 才放行。
        internal static bool Covers(ReadOnlyExceptionRule rule, string path, string type, string classOp)
        {
            if (rule == null || rule.Archives != null || !IsOp(rule.Op) || !IsKind(rule.Voucher))
            {
                return false;
            }
            return string.Equals(path, Root + rule.Op, StringComparison.Ordinal)
                && string.Equals(type, rule.Voucher, StringComparison.Ordinal)
                && string.Equals(classOp, ClassOp, StringComparison.Ordinal);
        }
    }
}
