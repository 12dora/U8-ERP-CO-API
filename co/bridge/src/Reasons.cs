using System;
using System.Collections.Generic;

namespace U8Co
{
    // 错误体 detail.reason 常量与 detail.reason / detail.current 构造的唯一属主。
    // 调用方按 code / detail.reason / detail.current 判定，不解析中文 message。
    internal static class Reasons
    {
        // detail.reason 的稳定取值（须与 docs/guide/errors.md 的原因码表一致，由测试核对）。
        public const string ByLineUnsupported = "by_line_unsupported";
        public const string ZeroTotal = "zero_total";
        public const string PeriodClosed = "period_closed";
        public const string YearMissing = "year_missing";
        public const string ArchiveMissing = "archive_missing";
        public const string RouteMissing = "route_missing";
        public const string DocumentMissing = "document_missing";
        public const string DocumentUnreadable = "document_unreadable";
        public const string NoConnection = "no_connection";

        internal const string ReasonKey = "reason";
        internal const string CurrentKey = "current";

        // 409 state_mismatch 并附带 detail.reason。
        public static BridgeException State(string message, string reason)
        {
            return WithReason(new BridgeException(409, "state_mismatch", message), reason);
        }

        // 404 not_found 并附带 detail.reason = archive_missing。
        public static BridgeException ArchiveNotFound(string message)
        {
            return WithReason(new BridgeException(404, "not_found", message), ArchiveMissing);
        }

        // 404 not_found（档案不存在）并附带 detail.reason = archive_missing。
        public static BridgeException ArchiveNotFound()
        {
            return ArchiveNotFound("档案不存在");
        }

        // 404 not_found（未知路径）并附带 detail.reason = route_missing。
        public static BridgeException RouteNotFound()
        {
            return WithReason(new BridgeException(404, "not_found", "未知路径"), RouteMissing);
        }

        // 404 not_found（单据、凭证或票据不存在）并附带 detail.reason = document_missing。
        public static BridgeException DocumentNotFound(string message)
        {
            return WithReason(new BridgeException(404, "not_found", message), DocumentMissing);
        }

        // 404 not_found（表头行仍存在，但组件或视图未返回单据）并附带 detail.reason = document_unreadable。
        public static BridgeException DocumentUnreadableError(string message)
        {
            return WithReason(new BridgeException(404, "not_found", message), DocumentUnreadable);
        }

        // 表头行不存在时返回 document_missing，仍存在时返回 document_unreadable。
        public static BridgeException DocumentOrUnreadable(bool headExists, string message)
        {
            return headExists ? DocumentUnreadableError(message) : DocumentNotFound(message);
        }

        // 视图或组件读取返回未分类 404 not_found 时，回查表头行区分 document_missing 与 document_unreadable；其他异常原样返回。
        public static BridgeException ClassifyEmptyLoad(BridgeException ex, Func<bool> headExists)
        {
            if (ex == null || ex.Status != 404 || ex.Code != "not_found" || HasReason(ex))
            {
                return ex;
            }
            return WithReason(ex, headExists != null && headExists() ? DocumentUnreadable : DocumentMissing);
        }

        // 异常是否已带 detail.reason。
        public static bool HasReason(BridgeException ex)
        {
            return ex != null && ex.Detail != null && ex.Detail.ContainsKey(ReasonKey);
        }

        // 条件不成立时抛出带 detail.reason 的 409 state_mismatch。
        public static void Require(bool ok, string message, string reason)
        {
            if (!ok)
            {
                throw State(message, reason);
            }
        }

        // 在已有异常上补充 detail.reason，保留原有 HTTP 状态码、code、message 及已有 detail 键。
        public static BridgeException WithReason(BridgeException ex, string reason)
        {
            if (ex == null || string.IsNullOrEmpty(reason))
            {
                return ex;
            }
            Dictionary<string, object> detail = ex.Detail != null
                ? new Dictionary<string, object>(ex.Detail)
                : new Dictionary<string, object>();
            detail[ReasonKey] = reason;
            return ex.WithDetail(detail);
        }

        // 409 state_mismatch 并附带 detail.current（当前值字典）。
        public static BridgeException Current(string message, Dictionary<string, object> current)
        {
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail[CurrentKey] = current;
            return new BridgeException(409, "state_mismatch", message).WithDetail(detail);
        }

        // 409 state_mismatch 并附带单字段 detail.current = { key: value }。
        public static BridgeException Current(string message, string key, object value)
        {
            Dictionary<string, object> current = new Dictionary<string, object>();
            current[key] = value;
            return Current(message, current);
        }
    }
}
