using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // stock/position_moves：货位台账 InvPosition 按 AutoID 分页，一行是一条货位收发记录；分页、watermark、changed_since 同 vouchers/list。
    // InvPosition 的行会被删除（删单、取消货位、改货位），删掉的行不出现在增量里。
    internal static class ListPositionMoves
    {
        internal static readonly string[] Spec = new string[]
        {
            Requests.StockMovesPath, "wh", "position", "inv", "batch", "doc_type", "doc_id", "date_from", "date_to",
            "changed_since", "after", "limit"
        };

        const string Select = "SELECT TOP (?) p.AutoID AS id, p.cvouchtype AS vouch_type, p.RdID AS doc_id, p.RdsID AS line_id, "
            + "CONVERT(varchar(10), p.dDate, 23) AS date, CASE p.bRdFlag WHEN 1 THEN 'in' WHEN 0 THEN 'out' END AS direction, "
            + "p.cWhCode AS wh_code, p.cPosCode AS position, p.cInvCode AS inv_code, p.cBatch AS batch, "
            + "p.cFree1 AS free1, p.cFree2 AS free2, p.cFree3 AS free3, p.cFree4 AS free4, p.cFree5 AS free5, "
            + "p.cFree6 AS free6, p.cFree7 AS free7, p.cFree8 AS free8, p.cFree9 AS free9, p.cFree10 AS free10, "
            + "p.iQuantity AS qty, p.iNum AS qty_aux, p.cHandler AS handler, "
            + "CONVERT(varchar(20), CONVERT(bigint, p.ufts)) AS ufts FROM InvPosition p WHERE p.AutoID > ?";

        internal static readonly string[] Keys = new string[]
        {
            "id", "doc_type", "vouch_type", "doc_id", "line_id", "date", "direction", "wh_code", "position", "inv_code",
            "batch", "free1", "free2", "free3", "free4", "free5", "free6", "free7", "free8", "free9", "free10",
            "qty", "qty_aux", "handler", "ufts"
        };

        public static ApiResult Run(WorkContext ctx, ListArgs args)
        {
            object conn = ctx.Conn;
            string watermark = ListRoutes.Watermark(conn);
            List<object> ps = new List<object>();
            string sql = Build(args, ps, ctx);
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, ps.ToArray(), args.Limit + 1);
            for (int i = 0; i < rows.Count; i++)
            {
                object vouch;
                rows[i].TryGetValue("vouch_type", out vouch);
                rows[i]["doc_type"] = DocType(vouch as string);
            }
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["ok"] = true;
            return ListRoutes.Page(result, rows, Keys, args.Limit, watermark);
        }

        internal static string Build(ListArgs args, List<object> ps, WorkContext ctx)
        {
            ps.Add(args.Limit + 1);
            ps.Add(args.After);
            StringBuilder sb = new StringBuilder(Select);
            ListStock.Equal(sb, "p.cWhCode", args.Wh, ps);
            ListStock.Equal(sb, "p.cInvCode", args.Inv, ps);
            ListStock.Equal(sb, "p.cBatch", args.Batch, ps);
            ReportsStockSql.Under(sb, ps, "p.cPosCode", args.Position);
            ListStock.Equal(sb, "p.cvouchtype", args.VouchType, ps);
            if (args.DocId > 0)
            {
                sb.Append(" AND p.RdID = ?");
                ps.Add(args.DocId);
            }
            Dated(sb, ps, args.DateFrom, ListSql.DateOps[0]);
            Dated(sb, ps, args.DateTo, ListSql.DateOps[1]);
            if (args.Since != null)
            {
                sb.Append(" AND p.ufts").Append(ListSql.Newer);
                ps.Add(args.Since);
            }
            // 数据权限：仓库、存货。
            PermHook.Where(sb, ps, ctx, "p");
            sb.Append(" ORDER BY p.AutoID");
            return sb.ToString();
        }

        static void Dated(StringBuilder sb, List<object> ps, string day, string op)
        {
            if (day != null)
            {
                sb.Append(" AND p.dDate").Append(op);
                ps.Add(day);
            }
        }

        // cvouchtype → 单据类型名；本项目不认识的短码为 null。
        internal static string DocType(string vouchType)
        {
            string code = (vouchType ?? "").Trim();
            foreach (VoucherKind kind in Kinds.All())
            {
                if (kind.Family == "st" && kind.StType == code)
                {
                    return kind.Name;
                }
            }
            return null;
        }
    }
}
