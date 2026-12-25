using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // stock/serials：序列号状态表 ST_SNState 按 AutoID 分页，一行是一个存货的一个序列号的当前状态。
    // 表上没有 ufts，不支持 changed_since，响应没有 watermark。账套没启用序列号管理或没有该表时返回空列表。
    internal static class ListSnState
    {
        const string Table = "ST_SNState";

        // ST_SNState.iSNState 的名称，下标即状态值（U8 序列号组件 UFSTSNSet.xml 的 statedefines）。只在这里定义。
        internal static readonly string[] StateNames = new string[]
        {
            "不存在", "待入库", "在库", "待出库", "出库", "待报废", "已报废", "待处理", "已处理", "销售出库",
            "未知", "销售发货", "销售退货", "在制", "改制", "返工"
        };

        const string Select = "SELECT TOP (?) s.AutoID AS id, s.cInvSN AS sn, s.cInvCode AS inv_code, "
            + "i.cInvName AS inv_name, i.cInvStd AS inv_std, s.cWhCode AS wh_code, w.cWhName AS wh_name, "
            + "s.cPosition AS position, s.cBatch AS batch, s.cFree1 AS free1, s.cFree2 AS free2, s.cFree3 AS free3, "
            + "s.cFree4 AS free4, s.cFree5 AS free5, s.cFree6 AS free6, s.cFree7 AS free7, s.cFree8 AS free8, "
            + "s.cFree9 AS free9, s.cFree10 AS free10, s.cSNDefine1 AS sn_define1, s.cSNDefine2 AS sn_define2, "
            + "s.cSNDefine3 AS sn_define3, s.cSNDefine4 AS sn_define4, s.cSNDefine5 AS sn_define5, "
            + "s.cSNDefine6 AS sn_define6, s.cSNDefine7 AS sn_define7, s.cSNDefine8 AS sn_define8, "
            + "s.cSNDefine9 AS sn_define9, s.cSNDefine10 AS sn_define10, s.iSNState AS state, "
            + "s.cinvouchtype AS in_vouch_type, s.cInCode AS in_code, s.cVenCode AS ven_code, "
            + "s.dmdate AS made_date, s.dvdate AS valid_until, s.imassdate AS mass_days, s.imassunit AS mass_unit "
            + "FROM ST_SNState s LEFT JOIN Warehouse w ON w.cWhCode = s.cWhCode "
            + "LEFT JOIN Inventory i ON i.cInvCode = s.cInvCode WHERE s.AutoID > ?";

        internal static readonly string[] Keys = new string[]
        {
            "id", "sn", "inv_code", "inv_name", "inv_std", "wh_code", "wh_name", "position", "batch",
            "free1", "free2", "free3", "free4", "free5", "free6", "free7", "free8", "free9", "free10",
            "sn_define1", "sn_define2", "sn_define3", "sn_define4", "sn_define5", "sn_define6", "sn_define7",
            "sn_define8", "sn_define9", "sn_define10", "state", "state_name", "in_vouch_type", "in_code",
            "ven_code", "made_date", "valid_until", "mass_days", "mass_unit"
        };

        public static ApiResult Run(WorkContext ctx, SnArgs args)
        {
            object conn = ctx.Conn;
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            if (StockSnCheck.Enabled(conn) && SaleExtraRead.Exists(conn, Table))
            {
                List<object> ps = new List<object>();
                string sql = Build(args, ps, ctx);
                rows = Rows.Query(conn, sql, ps.ToArray(), args.Page.Limit + 1);
            }
            Name(rows);
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["ok"] = true;
            ApiResult page = ListRoutes.Page(result, rows, Keys, args.Page.Limit, null);
            result.Remove("watermark");
            return page;
        }

        internal static string Build(SnArgs args, List<object> ps, WorkContext ctx)
        {
            ps.Add(args.Page.Limit + 1);
            ps.Add(args.Page.After);
            StringBuilder sb = new StringBuilder(Select);
            ListStock.Equal(sb, "s.cInvSN", args.Sn, ps);
            ReportsStockSql.Under(sb, ps, "s.cInvSN", args.SnPrefix);
            ListStock.Equal(sb, "s.cInvCode", args.Page.Inv, ps);
            ListStock.Equal(sb, "s.cWhCode", args.Page.Wh, ps);
            ReportsStockSql.Under(sb, ps, "s.cPosition", args.Position);
            ListStock.Equal(sb, "s.cBatch", args.Page.Batch, ps);
            if (args.State >= 0)
            {
                sb.Append(" AND s.iSNState = ?");
                ps.Add(args.State);
            }
            // 数据权限：仓库、存货。
            PermHook.Where(sb, ps, ctx, "s");
            sb.Append(" ORDER BY s.AutoID");
            return sb.ToString();
        }

        // 状态值 → 名称；不在名单里或为空时为 null。
        internal static string NameOf(string state)
        {
            int code;
            bool known = int.TryParse((state ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out code)
                && code < StateNames.Length;
            return known ? StateNames[code] : null;
        }

        static void Name(List<Dictionary<string, object>> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                object state;
                rows[i].TryGetValue("state", out state);
                rows[i]["state_name"] = NameOf(state as string);
            }
        }
    }
}
