using System.Collections.Generic;

namespace U8Co
{
    // 只读列表路由（vouchers/list、stock/current、stock/position_moves）在 Requests 里的登记：路径、登录子系统、审计 action。
    internal static partial class Requests
    {
        internal const string StockMovesPath = "/u8co/v1/stock/position_moves";

        internal static bool IsList(string path)
        {
            return path == ListPath || IsStockList(path);
        }

        // 不带单据类型的库存列表。
        static bool IsStockList(string path)
        {
            return path == StockPath || path == StockMovesPath;
        }

        // 审计 action：list、stock_current、stock_position_moves。
        static string ListAction(string path)
        {
            if (path == ListPath)
            {
                return "list";
            }
            return path == StockPath ? "stock_current" : "stock_position_moves";
        }

        // 单据列表按单据类型的登录子系统（与读取一致），库存列表用库存 ST。
        static string ListSub(string path, Dictionary<string, object> body)
        {
            if (IsStockList(path))
            {
                return "ST";
            }
            string type = Requests.Field(body, "type") as string;
            VoucherKind kind = Kinds.Find(type);
            if (kind == null || string.IsNullOrEmpty(kind.SubId))
            {
                // 票据列表（ar_note / ap_note）按应收 / 应付登录，其余缺省 SA。
                return NotesReadReq.FlagOf(type) ?? "SA";
            }
            return kind.SubId;
        }
    }
}
