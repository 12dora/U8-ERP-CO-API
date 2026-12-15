using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 只读例外 type=arap 的可开放 (op, 单据类型)，与 API readonly_arap_ops 同一份内容。
    // 应收应付开放五个 op：手工核销 writeoff（路径 /u8co/v1/arap/writeoff）、制单 voucher（路径 /u8co/v1/arap/voucher）、应收侧
    // 取消核销 writeoff_cancel（路径 /u8co/v1/arap/writeoff/cancel）、应收凭证重做 voucher_redo（路径 /u8co/v1/arap/voucher/redo，
    // voucher 只能是 sale_invoice（RedoKinds），按请求体顶层 type 比较，且请求体 flag 必须是 AR）与取消制单 voucher_delete
    // （路径 /u8co/v1/arap/voucher/delete，voucher 可以是 sale_invoice 或 purchase_invoice（DeleteKinds），请求体 flag 须与
    // voucher 同侧（AR / AP）且顶层 type 等于 voucher；带 with_arap_unverify: true 时另由 ReadOnlyGate.Joint 要求匹配的
    // vouchers/arap_unverify 规则）；
    // 自动核销 arap/writeoff/auto、取消处理 arap/process/cancel、
    // 处理制单等其它 arap 路由不能开放（配置加载即报错）。voucher 必须写，一项一对：writeoff 只能是收款单 ar_receipt 或付款单
    // ap_payment（WriteoffKinds），按请求体 receipt.type 比较；voucher 只能是 VoucherKinds 里的一种，按请求体顶层 type 比较，
    // 合并制单的 ids 里每一项的 type 也必须是它；writeoff_cancel 只能是 ar_receipt（CancelKinds），请求体没有 receipt，
    // 按请求体 flag 比较（必填，只认 AR；付款核销 AP 的取消、缺 flag 都不放行）。放行还要求路径恰为 PathOf(op)
    // （writeoff_cancel 是 arap/writeoff/cancel，voucher_redo 是 arap/voucher/redo，voucher_delete 是 arap/voucher/delete，
    // 其余 arap/<op>）、写入分类是 (arap, op)（WriteClass），比较区分大小写。
    // callers 规则与 operators 规则都可以用（ConfigRulesReadOnly.CallerAllowed）。
    // 制单带 with_arap_verify: true（只用于发票预演：同一回滚事务里先应收 / 应付审核再拼凭证）时，除了命中 arap/voucher 规则，
    // 必须是预演（dry_run: true），且它先做的审核（同账套、同操作员、同 caller_trust、该单据类型的 vouchers/verify
    // action=arap_verify）单独发也会被某条 vouchers/arap_verify 规则放行（两条的 operators、callers 规则可以不同），
    // 由 ReadOnlyGate.Matches 判定（PreAuditKind；同 API readonly_exceptions.match_of）。with_arap_verify 不是布尔时不放行。
    internal static class ReadOnlyArapOps
    {
        internal const string Root = "/u8co/v1/arap/";
        internal const string ClassType = "arap";
        internal const string ReceiptField = "receipt";
        internal const string Writeoff = "writeoff";
        internal const string Voucher = "voucher";
        internal const string WriteoffCancel = "writeoff_cancel";
        internal const string VoucherRedo = "voucher_redo";
        internal const string VoucherDelete = "voucher_delete";
        // 取消核销请求体的应收侧标志（flag 是 AR / AP，必填）。
        internal const string ArFlag = "AR";
        internal static readonly string[] Ops = new string[] { Writeoff, Voucher, WriteoffCancel, VoucherRedo, VoucherDelete };
        internal static readonly string[] WriteoffKinds = new string[] { "ar_receipt", "ap_payment" };
        internal static readonly string[] CancelKinds = new string[] { "ar_receipt" };
        internal static readonly string[] RedoKinds = new string[] { "sale_invoice" };
        internal static readonly string[] DeleteKinds = ArapVoucherReq.DropKinds;
        internal static readonly string[] VoucherKinds = new string[] { "sale_invoice", "ar_receipt", "purchase_invoice", "ap_payment" };

        internal static bool IsOp(string op)
        {
            return op != null && Array.IndexOf(Ops, op) >= 0;
        }

        // 该 op 可开放的单据类型；不是可开放的 op 时为空。
        internal static string[] KindsOf(string op)
        {
            if (op == Writeoff)
            {
                return WriteoffKinds;
            }
            if (op == WriteoffCancel)
            {
                return CancelKinds;
            }
            if (op == VoucherRedo)
            {
                return RedoKinds;
            }
            if (op == VoucherDelete)
            {
                return DeleteKinds;
            }
            return op == Voucher ? VoucherKinds : new string[0];
        }

        // 该 op 放行的路径：writeoff_cancel 是 arap/writeoff/cancel，voucher_redo 是 arap/voucher/redo，
        // voucher_delete 是 arap/voucher/delete，其余 arap/<op>。
        internal static string PathOf(string op)
        {
            if (op == VoucherRedo)
            {
                return Root + "voucher/redo";
            }
            if (op == VoucherDelete)
            {
                return Root + "voucher/delete";
            }
            return Root + (op == WriteoffCancel ? "writeoff/cancel" : op);
        }

        internal static bool IsKind(string op, string kind)
        {
            return kind != null && Array.IndexOf(KindsOf(op), kind) >= 0;
        }

        // 路径恰为 PathOf(op)、op 与单据类型都可开放、写入分类是 (arap, op)、请求体单据类型等于规则的单据类型才放行
        // （取消核销看 flag 是 AR；凭证重做看 flag 是 AR 且顶层 type 等于规则的单据类型）。
        internal static bool Covers(ReadOnlyExceptionRule rule, string path, string classType, string classOp,
            Dictionary<string, object> body)
        {
            if (rule == null || rule.Archives != null || !IsOp(rule.Op) || !IsKind(rule.Op, rule.Voucher))
            {
                return false;
            }
            if (!string.Equals(path, PathOf(rule.Op), StringComparison.Ordinal)
                || !string.Equals(classType, ClassType, StringComparison.Ordinal)
                || !string.Equals(classOp, rule.Op, StringComparison.Ordinal))
            {
                return false;
            }
            return BodyOk(rule, body);
        }

        // 请求体按 op 比较：制单看 type（与 ids），取消核销看 flag，凭证重做看 flag 与 type，取消制单看 flag、type 与
        // with_arap_unverify 形状，核销看 receipt.type。
        static bool BodyOk(ReadOnlyExceptionRule rule, Dictionary<string, object> body)
        {
            if (rule.Op == Voucher)
            {
                return VoucherKindOk(body, rule.Voucher);
            }
            if (rule.Op == WriteoffCancel)
            {
                return IsAr(body);
            }
            if (rule.Op == VoucherRedo)
            {
                return IsAr(body) && string.Equals(Requests.Field(body, "type") as string, rule.Voucher, StringComparison.Ordinal);
            }
            if (rule.Op == VoucherDelete)
            {
                return DeleteBodyOk(body, rule.Voucher);
            }
            return string.Equals(ReceiptKind(body), rule.Voucher, StringComparison.Ordinal);
        }

        // 取消制单：flag 须与 voucher 同侧（sale_invoice → AR，purchase_invoice → AP），顶层 type 等于 voucher；
        // with_arap_unverify 给了却不是布尔时不放行；为 true 时另由 ReadOnlyGate.Joint 要求匹配的 vouchers/arap_unverify 例外。
        static bool DeleteBodyOk(Dictionary<string, object> body, string kind)
        {
            object unverify = Requests.Field(body, ArapVoucherDrop.WithUnverifyField);
            if (unverify != null && !(unverify is bool))
            {
                return false;
            }
            string side = ArapVoucherReq.FlagOf(kind);
            return side != null
                && string.Equals(Requests.Field(body, "flag") as string, side, StringComparison.Ordinal)
                && string.Equals(Requests.Field(body, "type") as string, kind, StringComparison.Ordinal);
        }

        // 请求体 flag 恰为 AR（必填、区分大小写）。
        static bool IsAr(Dictionary<string, object> body)
        {
            return string.Equals(Requests.Field(body, "flag") as string, ArFlag, StringComparison.Ordinal);
        }

        // 请求体 receipt.type；receipt 不是对象或 type 不是字符串时为 null（不命中）。
        static string ReceiptKind(Dictionary<string, object> body)
        {
            Dictionary<string, object> receipt = Requests.Field(body, ReceiptField) as Dictionary<string, object>;
            return Requests.Field(receipt, "type") as string;
        }

        // 制单带 with_arap_verify: true 时它先审核的单据类型（顶层 type；合并制单的 ids 由 VoucherKindOk 保证都是它），
        // 只读闸门要这一类的 arap_verify 也命中才放行；别的路径、不带或为 false 时为 null（同 API pre_audit_ask）。
        // 没有 type 时为空串（不是 null），仍按要审核处理、匹配不到任何规则（失败即拒绝）。
        internal static string PreAuditKind(string path, Dictionary<string, object> body)
        {
            object on = Requests.Field(body, ArapVoucherPreAudit.Field);
            if (!string.Equals(path, Root + Voucher, StringComparison.Ordinal) || !(on is bool) || !(bool)on)
            {
                return null;
            }
            return (Requests.Field(body, "type") as string) ?? "";
        }

        // 制单：顶层 type 等于规则的单据类型；带 ids（合并制单）时必须是数组，每一项都是对象且 type 也等于它。
        // with_arap_verify 给了却不是布尔：不放行（同 API _voucher_kind_ok）。为 true 时的预演与 vouchers/arap_verify 规则
        // 由 ReadOnlyGate.Matches 判定（PreAuditKind）。
        static bool VoucherKindOk(Dictionary<string, object> body, string kind)
        {
            object flag = Requests.Field(body, ArapVoucherPreAudit.Field);
            if (flag != null && !(flag is bool))
            {
                return false;
            }
            if (!string.Equals(Requests.Field(body, "type") as string, kind, StringComparison.Ordinal))
            {
                return false;
            }
            object ids = Requests.Field(body, "ids");
            if (ids == null)
            {
                return true;
            }
            IList list = ids as IList;
            if (list == null)
            {
                return false;
            }
            for (int i = 0; i < list.Count; i++)
            {
                Dictionary<string, object> one = list[i] as Dictionary<string, object>;
                if (one == null || !string.Equals(Requests.Field(one, "type") as string, kind, StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
