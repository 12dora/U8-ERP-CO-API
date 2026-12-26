using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>错误代码和接口路径的中文说明。没有收录的返回 null，界面显示原文。</summary>
    public static class ErrorTexts
    {
        const string Prefix = "/u8co/v1/";

        static readonly Dictionary<string, string> Codes = new Dictionary<string, string>
        {
            { "bad_request", "请求内容不正确" }, { "unauthorized", "签名、时间或来源计算机不对" }, { "forbidden", "没有所需权限" },
            { "account_not_allowed", "账套未开放" }, { "account_read_only", "账套只读" }, { "login_failed", "登录 U8 失败" },
            { "feature_disabled", "该写入功能未打开" }, { "test_account_only", "只对测试账套开放" }, { "write_not_allowed", "写入规则未放行" },
            { "operator_not_allowed", "操作员不能在此账套写入" }, { "operator_forbidden", "操作员不在允许范围" }, { "write_limit", "超过写入规则的上限" },
            { "write_policy_unavailable", "写入规则不可用" }, { "write_frozen", "写入已暂停" }, { "write_window", "不在允许写入的时段" },
            { "write_quota", "写入次数已达上限" }, { "u8_license_hold", "U8 登录数已达上限" }, { "u8_license_full", "U8 许可点数已满" },
            { "cross_month", "登录日期与单据日期不在同一个月" }, { "no_permission", "操作员没有权限" }, { "not_found", "单据或档案不存在" },
            { "report_not_found", "报表不存在" }, { "state_mismatch", "单据当前状态不允许" }, { "u8_rejected", "U8 拒绝了操作" },
            { "parity_violation", "单据未通过一致性校验" }, { "workflow_enabled", "单据走审批流" }, { "workflow_unknown", "没有查到审批流配置" },
            { "workflow_disabled", "单据没有启用审批流" }, { "already_submitted", "单据已提交审批" }, { "not_submitted", "单据未提交审批" },
            { "not_current_approver", "不是当前审批人" }, { "stock_shortage", "库存不足" }, { "over_dispatch", "超过发货数量" },
            { "code_taken", "单号已被使用" }, { "code_auto_only", "单号只能自动编号" }, { "code_unissued", "单号尚未被编号规则使用" },
            { "period_closed", "所在月份已结账" }, { "idempotency_mismatch", "同一幂等键的内容不同" }, { "key_fenced", "幂等键已封存" },
            { "abbrname_taken", "客户简称已被使用" }, { "name_taken", "客户名称已被使用" }, { "expect_mismatch", "现有数据与预期不符" },
            { "too_many", "数量超过上限" }, { "too_many_downstream", "下游单据过多" }, { "cascade_incomplete", "部分下游单据不能修改" },
            { "cascade_mismatch", "下游单据的数据与预期不符" }, { "cascade_changed", "关联单据已变化" }, { "not_audited", "单据未审核" },
            { "account_protected", "账套受保护" }, { "account_exists", "目标账套已存在" }, { "job_busy", "已有账套维护任务在执行" },
            { "insufficient_disk", "磁盘空间不足" }, { "missing_filter", "缺少必填的查询条件" }, { "bad_filter", "查询条件不正确" },
            { "cursor_expired", "翻页结果已过期" }, { "report_not_verified", "报表未在只读账套开放" }, { "report_not_runnable", "报表不能通过接口运行" },
            { "report_failed", "报表执行失败" }, { "report_timeout", "报表运行超时" }, { "busy", "请求过多，队列已满" }, { "busy_timeout", "排队超时" },
            { "rate_limited", "调用过于频繁" }, { "stopping", "服务正在停止" }, { "compose_time_cap", "组合写入超时，已回滚" }, { "compose_lock", "组合写入未锁定单据，已回滚" },
            { "ia_timeout", "存货核算超时，已回滚" }, { "store_unavailable", "幂等记录不可用" }, { "ledger_unavailable", "幂等台账不可用" },
            { "com_unavailable", "U8 组件不可用" }, { "u8_unavailable", "U8 服务不可用" }, { "u8_service_error", "U8 应用服务出错" },
            { "u8_fields_ignored", "部分字段未写入" }, { "unhealthy", "服务状态异常" }, { "outcome_unknown", "执行结果未知" }, { "internal", "内部错误" }
        };

        // 长的在前：先匹配更具体的一段。
        static readonly string[,] Areas = new string[,]
        {
            { "gl/vouchers/", "总账凭证" }, { "gl/transfer/", "转账凭证" }, { "gl/", "总账" }, { "vouchers/attachments/", "单据附件" }, { "vouchers/", "单据" },
            { "archives/", "档案" }, { "arap/", "应收应付" }, { "ia/", "存货核算" }, { "stock/", "库存" }, { "notes/", "票据" }, { "fa/", "固定资产" },
            { "openings/", "期初" }, { "periods/", "会计期间" }, { "workflow/", "审批" }, { "perm/", "权限" }, { "meta/", "字段信息" },
            { "idempotency/", "幂等记录" }, { "compat/", "兼容检查" }, { "accounts/", "账套维护" }
        };

        static readonly Dictionary<string, string> Verbs = new Dictionary<string, string>
        {
            { "load", "读取" }, { "get", "读取" }, { "get_many", "读取" }, { "view", "查看" }, { "list", "列表" }, { "create", "新增" }, { "update", "修改" },
            { "delete", "删除" }, { "verify", "审核" }, { "unverify", "弃审" }, { "audit", "审核" }, { "unaudit", "弃审" }, { "close", "关闭" }, { "open", "打开" },
            { "cancel", "取消" }, { "post", "记账" }, { "unpost", "取消记账" }, { "sign", "签字" }, { "unsign", "取消签字" }, { "void", "作废" },
            { "unvoid", "取消作废" }, { "voucher", "制单" }, { "writeoff", "核销" }, { "submit", "提交" }, { "approve", "同意" }, { "reject", "退回" },
            { "status", "状态" }, { "options", "选项" }, { "fields", "字段" }, { "copy", "复制" }, { "period_end", "期末处理" }, { "head_fix", "修改表头" },
            { "tax_fix", "修改税额" }, { "so_defines", "修改自定义项" }, { "customer_fields", "修改客户" }, { "transfer", "转账" }, { "reverse", "冲销" }
        };

        public static string Code(string code)
        {
            string text;
            return code != null && Codes.TryGetValue(code, out text) ? text : null;
        }

        public static string Operation(string path)
        {
            if (path == null || !path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return null;
            }
            string rest = path.Substring(Prefix.Length);
            if (rest == "login-check")
            {
                return "登录检查";
            }
            if (rest == "compose")
            {
                return "组合写入";
            }
            if (rest.StartsWith("reports/", StringComparison.Ordinal))
            {
                return "报表查询";
            }
            string verb;
            Verbs.TryGetValue(rest.Substring(rest.LastIndexOf('/') + 1), out verb);
            for (int i = 0; i < Areas.GetLength(0); i++)
            {
                if (rest.StartsWith(Areas[i, 0], StringComparison.Ordinal))
                {
                    return verb == null ? Areas[i, 1] : Areas[i, 1] + "：" + verb;
                }
            }
            return null;
        }
    }
}
