using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 采购价格历史 purchase_price_history：按 source 取采购订单、采购入库单或采购发票的表体行，列出日期、数量、金额和
    // 折算单价，新的在前（items）；另给每个（存货、供应商）区间内最近一次价格（last，只认数量大于 0 且金额不为 0 的行，
    // 不受 items 的 limit 影响，自身同样最多 limit 条）。金额是本币，currency 是单据币种；单价 = 金额 ÷ 数量（六位小数）。
    // 缺省只含已审核单据（订单、发票 cVerifier，入库单 cHandler），include_unverified 时不限；不含期初发票、期初入库单。
    // 数据权限（供应商、存货）挂在派生表的同名列上。功能权限按来源单据分三条（report:purchase_price_history:<source>）。
    internal static class ReportsPuPrice
    {
        const string Order = "SELECT h.POID id, h.cPOID code, h.dPODate d0, h.cVenCode cVenCode, d.cInvCode cInvCode, d.ID lid,"
            + " d.iQuantity qty, d.iNatMoney amt, d.iNatSum amt_tax, h.cexch_name cur"
            + " FROM PO_Pomain h JOIN PO_Podetails d ON d.POID=h.POID WHERE 1=1";
        const string Receipt = "SELECT h.ID id, h.cCode code, h.dDate d0, h.cVenCode cVenCode, d.cInvCode cInvCode, d.AutoID lid,"
            + " d.iQuantity qty, d.iPrice amt, d.iSum amt_tax, h.cExch_Name cur, h.cWhCode cWhCode"
            + " FROM RdRecord01 h JOIN rdrecords01 d ON d.ID=h.ID WHERE " + ReportsPuSql.NotOpening;
        const string Invoice = "SELECT h.PBVID id, h.cPBVCode code, h.dPBVDate d0, h.cVenCode cVenCode, d.cInvCode cInvCode,"
            + " d.ID lid, d.iPBVQuantity qty, d.iMoney amt, d.iSum amt_tax, h.cexch_name cur"
            + " FROM PurBillVouch h JOIN PurBillVouchs d ON d.PBVID=h.PBVID WHERE ISNULL(h.bFirst, 0)=0";
        const string Verified = " AND NULLIF(LTRIM(RTRIM(h.cVerifier)), N'') IS NOT NULL";

        const string Columns = " CONVERT(varchar(10), q.d0, 23) dt, q.id, q.code, q.lid, q.cVenCode, v.cVenName vname,"
            + " q.cInvCode, i.cInvName iname, u.cComUnitName unit, q.qty, q.amt, q.amt_tax, q.cur";
        const string Joins = " LEFT JOIN Vendor v ON v.cVenCode=q.cVenCode LEFT JOIN Inventory i ON i.cInvCode=q.cInvCode"
            + " LEFT JOIN ComputationUnit u ON u.cComunitCode=i.cComUnitCode";

        public static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            PuListArgs a = ReportsPuListReq.History(ctx.Item.Body);
            string to = ReportsStockSql.DateOr(ctx, a.DateTo);
            SaArgs.Order(a.DateFrom, to);
            List<object> ps = new List<object>();
            ps.Add(a.Limit + 1);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, ItemsSql(ctx, a, to, ps), ps.ToArray(), a.Limit + 1);
            bool truncated = SaCalc.Cut(rows, a.Limit);
            // last 按金额不为 0 挑行：看不到金额的操作员不给，免得从挑出的行推出金额。
            List<Dictionary<string, object>> last = null;
            bool more = false;
            if (!PermMask.WillMaskAmounts(ctx))
            {
                List<object> lp = new List<object>();
                lp.Add(a.Limit + 1);
                last = Rows.Query(ctx.Conn, LastSql(ctx, a, to, lp), lp.ToArray(), a.Limit + 1);
                more = SaCalc.Cut(last, a.Limit);
            }
            Dictionary<string, object> body = SaCalc.Body(Items(rows), truncated);
            body["source"] = a.Source;
            body["date_from"] = a.DateFrom;
            body["date_to"] = to;
            body["last"] = last == null ? null : Items(last);
            body["last_truncated"] = last == null ? null : (object)more;
            return ApiResult.Ok(body);
        }

        // 来源单据行的派生表内容（带过滤条件），参数按条件顺序追加到 ps。
        internal static string Lines(PuListArgs a, string to, List<object> ps)
        {
            StringBuilder sql = new StringBuilder(a.Source == "order" ? Order : (a.Source == "receipt" ? Receipt : Invoice));
            string date = a.Source == "order" ? "h.dPODate" : (a.Source == "receipt" ? "h.dDate" : "h.dPBVDate");
            SaCalc.In(sql, ps, "h.cVenCode", a.Vendor);
            SaCalc.In(sql, ps, "d.cInvCode", a.Inv);
            SaCalc.Between(sql, ps, date, a.DateFrom, to);
            if (!a.Unverified)
            {
                sql.Append(a.Source == "receipt" ? " AND " + ReportsPuSql.Handled : Verified);
            }
            return sql.ToString();
        }

        // 参数：（limit+1 由调用方先放）来源行条件…、数据权限。
        static string ItemsSql(WorkContext ctx, PuListArgs a, string to, List<object> ps)
        {
            StringBuilder sql = new StringBuilder("SELECT TOP (?)").Append(Columns).Append(" FROM (")
                .Append(Lines(a, to, ps)).Append(") q").Append(Joins).Append(" WHERE 1=1");
            PermHook.Where(sql, ps, ctx, "q");
            return sql.Append(" ORDER BY q.d0 DESC, q.code DESC, q.lid DESC").ToString();
        }

        static string LastSql(WorkContext ctx, PuListArgs a, string to, List<object> ps)
        {
            StringBuilder sql = new StringBuilder("SELECT TOP (?)").Append(Columns)
                .Append(" FROM (SELECT q.*, ROW_NUMBER() OVER (PARTITION BY q.cInvCode, q.cVenCode")
                .Append(" ORDER BY q.d0 DESC, q.code DESC, q.lid DESC) rn FROM (").Append(Lines(a, to, ps))
                .Append(") q WHERE q.qty>0 AND q.amt<>0");
            PermHook.Where(sql, ps, ctx, "q");
            return sql.Append(") q").Append(Joins).Append(" WHERE q.rn=1 ORDER BY q.cInvCode, q.cVenCode").ToString();
        }

        static List<object> Items(List<Dictionary<string, object>> rows)
        {
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                items.Add(Item(rows[i]));
            }
            return items;
        }

        // 纯函数，--selftest 用。没有计价的行金额、单价为 null。
        internal static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["date"] = GlSql.Col(row, "dt");
            item["id"] = GlSql.Int(row, "id");
            item["line_id"] = GlSql.Int(row, "lid");
            item["code"] = GlSql.Col(row, "code");
            item["vendor_code"] = Reports.Text(row, "cVenCode");
            item["vendor_name"] = Reports.Text(row, "vname");
            item["inv_code"] = GlSql.Col(row, "cInvCode");
            item["inv_name"] = Reports.Text(row, "iname");
            item["unit"] = Reports.Text(row, "unit");
            item["qty"] = Reports.Qty(row, "qty");
            Price(item, row, "amt", "amount", "unit_price");
            Price(item, row, "amt_tax", "amount_tax", "unit_price_tax");
            item["currency"] = Reports.Text(row, "cur");
            return item;
        }

        static void Price(Dictionary<string, object> item, Dictionary<string, object> row, string column, string amount,
            string unit)
        {
            bool none = GlSql.Col(row, column).Length == 0;
            decimal value = SaCalc.Dec(row, column);
            item[amount] = none ? null : (object)SaCalc.Money(value);
            item[unit] = none ? null : SaCalc.Ratio(value, SaCalc.Dec(row, "qty"));
        }
    }
}
