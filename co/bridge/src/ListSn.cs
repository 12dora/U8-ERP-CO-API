using System;
using System.Collections.Generic;

namespace U8Co
{
    // 序列号只读路由 stock/serials（ListSnState）和 stock/serial_history（ListSnHistory）的路径、请求字段和分派。
    internal static class ListSn
    {
        public const string StatePath = "/u8co/v1/stock/serials";
        public const string HistoryPath = "/u8co/v1/stock/serial_history";
        public const string StateOp = "stock/serials";
        public const string HistoryOp = "stock/serial_history";

        public static readonly string[] StateSpec = new string[]
        {
            StatePath, "sn", "sn_prefix", "inv", "wh", "position", "batch", "state", "after", "limit"
        };

        public static readonly string[] HistorySpec = new string[] { HistoryPath, "sn", "inv", "after", "limit" };

        public static bool IsPath(string path)
        {
            return path == StatePath || path == HistoryPath;
        }

        public static bool Owns(string op)
        {
            return op == StateOp || op == HistoryOp;
        }

        public static void Check(string op, Dictionary<string, object> body)
        {
            if (op == StateOp)
            {
                State(body);
                return;
            }
            History(body);
        }

        public static ApiResult Handle(WorkContext ctx, string op)
        {
            Dictionary<string, object> body = ctx.Item == null ? null : ctx.Item.Body;
            if (op == StateOp)
            {
                return ListSnState.Run(ctx, State(body));
            }
            return ListSnHistory.Run(ctx, History(body));
        }

        internal static SnArgs State(Dictionary<string, object> body)
        {
            SnArgs args = new SnArgs();
            args.Page = ListArgs.Stock(body);
            args.Sn = ListArgs.OptText(body, "sn", "sn");
            args.SnPrefix = ListArgs.OptText(body, "sn_prefix", "sn_prefix");
            if (args.Sn != null && args.SnPrefix != null)
            {
                throw new BridgeException(400, "bad_request", "sn 和 sn_prefix 只能给一个");
            }
            args.Position = ReportsStockReq.OptPosition(body);
            args.State = ReportsStockReq.OptInt(body, "state", -1, 0, ListSnState.StateNames.Length - 1);
            return args;
        }

        internal static SnArgs History(Dictionary<string, object> body)
        {
            SnArgs args = new SnArgs();
            args.Sn = ListArgs.OptText(body, "sn", "sn");
            if (args.Sn == null)
            {
                throw new BridgeException(400, "bad_request", "sn 必填");
            }
            // 历史的 after 是游标串，不能用按整数主键翻页的 ListArgs.Stock。
            args.Page = new ListArgs();
            args.Page.Inv = ListArgs.OptText(body, "inv", "inv");
            args.Page.Limit = ReportsStockReq.OptInt(body, "limit", ListArgs.DefaultLimit, 1, ListArgs.MaxLimit);
            args.Cursor = Cursor(body);
            return args;
        }

        // 上一页响应的 next。
        static string Cursor(Dictionary<string, object> body)
        {
            string text = ListArgs.OptText(body, "after", "after");
            if (text != null && (text.Length != ListSnHistory.CursorLength || !ListArgs.AllDigits(text)))
            {
                throw new BridgeException(400, "bad_request", "after 必须是上一页响应的 next");
            }
            return text;
        }
    }

    internal sealed class SnArgs
    {
        // 仓库、存货、批号、after、limit；单据历史只用存货、limit。
        public ListArgs Page;
        // 单据历史的游标；第一页为 null。
        public string Cursor;
        public string Sn;
        public string SnPrefix;
        public string Position;
        // -1 表示不按状态过滤。
        public int State;
    }
}
