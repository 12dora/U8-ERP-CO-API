using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 库存展望 stock_forecast 的 SQL（只读）。现存量取 CurrentStock；预计收发取下面六类未结的单据行，按各自的日期落到 dt 上：
    // 入：po 采购订单未到货（PoLeft，到货日期 dArriveDate，没有仓库）、
    // arrival 到货单未入库（ArrivalLeft；采购退货单未做红字入库的部分按负数计）、mo 生产订单未入库（Qty 减 QualifiedInQty，完工日期 DueDate）；
    // 出：so 销售订单未发货（iQuantity 减 iFHQuantity，预发货日期 dPreDate，没有仓库）、dispatch 发货单未出库
    // （iQuantity 减 fOutQuantity，发货日期）、mo_alloc 生产订单子件未领（Qty 减 IssQty，开始需求日期，副产品不算）。
    // 订单行（到货、发货）累计数分别在到货单、发货单上继续往下走，所以每一段数量只落在一类里，不重复计。
    // 单据表头未关闭、行未关闭；采购订单、到货单、发货单还要已审核；销售订单、生产订单按库存选项
    // bCheckSaleOrderForKcView（是否包含未审核销售订单）/ bCheckMoOrderStateForKcView（是否检查生产订单状态）：
    // 前者为假（缺省）时销售订单只算已审核，为真时连未审核的也算；后者为真时生产订单只算已审核（Status=3），
    // 为假时只排除已关闭（Status=4）。表名、列名都是这里的常量，编码、日期只进 ? 参数。
    // 数据权限（仓库、存货）挂在现存量表和预计收发的来源上，先过滤再按 by_wh 合并仓库；合并后仓库为空，不能再按仓库过滤。
    internal static class ReportsStockForecastSql
    {
        // 库存选项 bCheckSaleOrderForKcView（为 1 表示包含未审核销售订单）、bCheckMoOrderStateForKcView；没有记录时两项都为 0（即缺省）。
        internal const string OptionsSql = "SELECT"
            + " MAX(CASE WHEN cName = N'bCheckSaleOrderForKcView' AND LOWER(cValue) = N'true' THEN 1 ELSE 0 END) AS so,"
            + " MAX(CASE WHEN cName = N'bCheckMoOrderStateForKcView' AND LOWER(cValue) = N'true' THEN 1 ELSE 0 END) AS mo"
            + " FROM AccInformation WHERE cSysID = N'ST'";

        // 生产订单行算未结的条件（未入库、子件未领同一口径）：库存选项要求查状态时只算已审核，否则只排除已关闭。
        internal static string MoOpen(bool checkState)
        {
            return checkState ? "ISNULL(d.Status, 0) = 3" : "ISNULL(d.Status, 0) <> 4";
        }

        // 子件的需求日期（d、a、m、o 分别是订单行、子件、开工完工日期、订单）。
        internal const string AllocDate = "COALESCE(a.StartDemDate, m.StartDate, o.CreateDate)";

        // 订单行还没到货的数量 = 订单数量 − 直接入库 iReceivedQTY − 到货净额。直接入库不写 iArrQTY。到货净额取累计到货
        // iArrQTY（U8 已减去退货）与「经到货入库 freceivedqty − 累计退货」中较大的：超收时入库多于到货。
        // --selftest 按列名求值这两个表达式，只能用 ISNULL、加减、比较和一层 CASE。
        internal const string PoLeft = "ISNULL(d.iQuantity, 0) - ISNULL(d.iReceivedQTY, 0)"
            + " - CASE WHEN ISNULL(d.iArrQTY, 0) > ISNULL(d.freceivedqty, 0) - ISNULL(d.fPoRetQuantity, 0)"
            + " THEN ISNULL(d.iArrQTY, 0) ELSE ISNULL(d.freceivedqty, 0) - ISNULL(d.fPoRetQuantity, 0) END";

        // 到货单行、采购退货单行还没入库的数量（退货行为负）。两者分别列、正负相抵同 U8 待入库视图
        // pu_v_preparestockbyarrforst；该视图另扣质检损耗，这里不扣。
        internal const string ArrivalLeft = "ISNULL(s.iQuantity, 0) - ISNULL(s.fRefuseQuantity, 0)"
            + " - ISNULL(s.fValidInQuan, 0) - ISNULL(s.fInValidInQuan, 0)";

        const string ArrivalVerified = "NULLIF(LTRIM(RTRIM(h.cverifier)), N'') IS NOT NULL";

        // 蓝字到货单要已审核。采购退货单（iBillType=1）保存时订单行累计到货就已扣减，来自订单的退货行不要求审核；
        // 到货拒收单（iBillType=2）不计，拒收数量已从到货单行扣除。
        const string ArrivalCounted = "((ISNULL(h.bNegative, 0) = 0 AND x.q > 0 AND " + ArrivalVerified + ")"
            + " OR (h.iBillType = 1 AND x.q < 0 AND (ISNULL(s.iPOsID, 0) > 0 OR " + ArrivalVerified + ")))";

        const string Verified = " AND NULLIF(LTRIM(RTRIM({C})), N'') IS NOT NULL";

        // cInvCode、cWhCode（没有仓库为空串；列名与数据权限登记一致）、dt、kind、qin（入）、qout（出）、rid（子件行 AllocateId，
        // 其余来源为 0）；{SO}、{MO} 由库存选项换上。
        const string Events = "e0 AS ("
            + "SELECT d.cInvCode AS cInvCode, N'' AS cWhCode, COALESCE(d.dArriveDate, m.dPODate) AS dt, 'po' AS kind,"
            + " CONVERT(decimal(28,6), x.q) AS qin, CONVERT(decimal(28,6), 0) AS qout, 0 AS rid"
            + " FROM PO_Pomain m JOIN PO_Podetails d ON d.POID = m.POID"
            + " CROSS APPLY (SELECT " + PoLeft + " AS q) x"
            + " WHERE NULLIF(LTRIM(RTRIM(m.cVerifier)), N'') IS NOT NULL AND NULLIF(LTRIM(RTRIM(m.cCloser)), N'') IS NULL"
            + " AND NULLIF(LTRIM(RTRIM(d.cbCloser)), N'') IS NULL AND x.q > 0"
            + " UNION ALL "
            + "SELECT s.cInvCode, ISNULL(s.cWhCode, N''), h.dDate, 'arrival', CONVERT(decimal(28,6), x.q), CONVERT(decimal(28,6), 0), 0"
            + " FROM PU_ArrivalVouch h JOIN PU_ArrivalVouchs s ON s.ID = h.ID"
            + " CROSS APPLY (SELECT " + ArrivalLeft + " AS q) x"
            + " WHERE NULLIF(LTRIM(RTRIM(h.ccloser)), N'') IS NULL AND NULLIF(LTRIM(RTRIM(s.cbcloser)), N'') IS NULL"
            + " AND " + ArrivalCounted
            + " UNION ALL "
            + "SELECT d.InvCode, ISNULL(d.WhCode, N''), COALESCE(m.DueDate, m.StartDate, o.CreateDate), 'mo',"
            + " CONVERT(decimal(28,6), x.q), CONVERT(decimal(28,6), 0), 0"
            + " FROM mom_order o JOIN mom_orderdetail d ON d.MoId = o.MoId LEFT JOIN mom_morder m ON m.MoDId = d.MoDId"
            + " CROSS APPLY (SELECT ISNULL(d.Qty, 0) - ISNULL(d.QualifiedInQty, 0) AS q) x"
            + " WHERE {MO} AND x.q > 0"
            + " UNION ALL "
            + "SELECT d.cInvCode, N'', COALESCE(d.dPreDate, h.dDate), 'so', CONVERT(decimal(28,6), 0), CONVERT(decimal(28,6), x.q), 0"
            + " FROM SO_SOMain h JOIN SO_SODetails d ON d.ID = h.ID"
            + " CROSS APPLY (SELECT ISNULL(d.iQuantity, 0) - ISNULL(d.iFHQuantity, 0) AS q) x"
            + " WHERE NULLIF(LTRIM(RTRIM(h.cCloser)), N'') IS NULL AND NULLIF(LTRIM(RTRIM(d.cSCloser)), N'') IS NULL"
            + " AND ISNULL(h.bReturnFlag, 0) = 0 AND x.q > 0{SO}"
            + " UNION ALL "
            + "SELECT l.cInvCode, ISNULL(l.cWhCode, N''), h.dDate, 'dispatch', CONVERT(decimal(28,6), 0), CONVERT(decimal(28,6), x.q), 0"
            + " FROM DispatchList h JOIN DispatchLists l ON l.DLID = h.DLID"
            + " CROSS APPLY (SELECT ISNULL(l.iQuantity, 0) - ISNULL(l.fOutQuantity, 0) AS q) x"
            + " WHERE NULLIF(LTRIM(RTRIM(h.cVerifier)), N'') IS NOT NULL AND NULLIF(LTRIM(RTRIM(h.cCloser)), N'') IS NULL"
            + " AND NULLIF(LTRIM(RTRIM(l.cSCloser)), N'') IS NULL AND ISNULL(h.bReturnFlag, 0) = 0 AND x.q > 0"
            + " UNION ALL "
            + "SELECT a.InvCode, ISNULL(a.WhCode, N''), " + AllocDate + ", 'mo_alloc',"
            + " CONVERT(decimal(28,6), 0), CONVERT(decimal(28,6), x.q), a.AllocateId"
            + " FROM mom_order o JOIN mom_orderdetail d ON d.MoId = o.MoId JOIN mom_moallocate a ON a.MoDId = d.MoDId"
            + " LEFT JOIN mom_morder m ON m.MoDId = d.MoDId"
            + " CROSS APPLY (SELECT ISNULL(a.Qty, 0) - ISNULL(a.IssQty, 0) AS q) x"
            + " WHERE {MO} AND ISNULL(a.ByproductFlag, 0) = 0 AND x.q > 0)";

        const string Frozen = "(CASE WHEN ISNULL(c.bStopFlag, 0) = 1 OR ISNULL(c.bGSPStop, 0) = 1 THEN 0"
            + " ELSE ISNULL(c.iQuantity, 0) - ISNULL(c.fStopQuantity, 0) END)";

        // 参数：现存量的过滤 | 截止日、预计收发的过滤 | [TOP] | 分类前缀、游标、数据权限。
        const string Main = ";WITH {EVENTS}, s AS (SELECT c.cInvCode AS inv, {SWH} AS wh, SUM({QTY}) AS qty FROM CurrentStock c"
            + " WHERE 1=1{SF} GROUP BY c.cInvCode{SWHG}),"
            + " g AS (SELECT x.cInvCode AS inv, {EWH} AS wh,"
            + " SUM(CASE WHEN x.kind = 'po' THEN x.qin ELSE 0 END) AS in_po,"
            + " SUM(CASE WHEN x.kind = 'arrival' THEN x.qin ELSE 0 END) AS in_arrival,"
            + " SUM(CASE WHEN x.kind = 'mo' THEN x.qin ELSE 0 END) AS in_mo,"
            + " SUM(CASE WHEN x.kind = 'so' THEN x.qout ELSE 0 END) AS out_so,"
            + " SUM(CASE WHEN x.kind = 'dispatch' THEN x.qout ELSE 0 END) AS out_dispatch,"
            + " SUM(CASE WHEN x.kind = 'mo_alloc' THEN x.qout ELSE 0 END) AS out_mo_alloc"
            + " FROM e0 x WHERE x.dt < DATEADD(day, 1, CONVERT(date, ?, 23)){EF} GROUP BY x.cInvCode{EWHG}),"
            + " k AS (SELECT inv, wh FROM s UNION SELECT inv, wh FROM g)"
            + " {SELECT} FROM (SELECT k.inv AS cInvCode, k.wh AS cWhCode, CONVERT(decimal(28,6), ISNULL(s.qty, 0)) AS on_hand,"
            + " CONVERT(decimal(28,6), ISNULL(g.in_po, 0)) AS in_po, CONVERT(decimal(28,6), ISNULL(g.in_arrival, 0)) AS in_arrival,"
            + " CONVERT(decimal(28,6), ISNULL(g.in_mo, 0)) AS in_mo, CONVERT(decimal(28,6), ISNULL(g.out_so, 0)) AS out_so,"
            + " CONVERT(decimal(28,6), ISNULL(g.out_dispatch, 0)) AS out_dispatch,"
            + " CONVERT(decimal(28,6), ISNULL(g.out_mo_alloc, 0)) AS out_mo_alloc"
            + " FROM k LEFT JOIN s ON s.inv = k.inv AND s.wh = k.wh LEFT JOIN g ON g.inv = k.inv AND g.wh = k.wh) t"
            + " LEFT JOIN Inventory i ON i.cInvCode = t.cInvCode"
            + " LEFT JOIN ComputationUnit u ON u.cComunitCode = i.cComUnitCode LEFT JOIN Warehouse w ON w.cWhCode = t.cWhCode"
            + " WHERE ISNULL(i.bService, 0) = 0";

        const string PageSelect = "SELECT TOP (?) t.cInvCode AS inv, t.cWhCode AS wh, i.cInvName AS inv_name, i.cInvStd AS inv_std,"
            + " i.cInvCCode AS inv_class, u.cComUnitName AS unit, w.cWhName AS wh_name, t.on_hand, t.in_po, t.in_arrival, t.in_mo,"
            + " t.out_so, t.out_dispatch, t.out_mo_alloc";

        const string TotalSelect = "SELECT COUNT(*) AS n, SUM(t.on_hand) AS on_hand, SUM(t.in_po) AS in_po,"
            + " SUM(t.in_arrival) AS in_arrival, SUM(t.in_mo) AS in_mo, SUM(t.out_so) AS out_so,"
            + " SUM(t.out_dispatch) AS out_dispatch, SUM(t.out_mo_alloc) AS out_mo_alloc";

        const string NonZero = " AND (ROUND(t.on_hand, 6) <> 0 OR ROUND(t.in_po + t.in_arrival + t.in_mo, 6) <> 0"
            + " OR ROUND(t.out_so + t.out_dispatch + t.out_mo_alloc, 6) <> 0)";

        const string AfterSql = " AND (t.cInvCode > ? OR (t.cInvCode = ? AND t.cWhCode > ?))";

        // 取回一页行的预计收发明细：只含这些存货。参数：截止日、过滤 | 存货编码。
        const string TimelineSql = ";WITH {EVENTS} SELECT x.cInvCode AS inv, {EWH} AS wh, CONVERT(varchar(10), x.dt, 23) AS d, x.kind AS kind,"
            + " SUM(x.qin) AS qin, SUM(x.qout) AS qout FROM e0 x WHERE x.dt < DATEADD(day, 1, CONVERT(date, ?, 23)){EF}"
            + " GROUP BY x.cInvCode{EWHG}, CONVERT(varchar(10), x.dt, 23), x.kind";

        // 子件供需（ReportsStockSupply 用）：同 Timeline，子件未领另按子件行分开。
        const string LedgerSql = ";WITH {EVENTS} SELECT x.cInvCode AS inv, x.kind AS kind, CONVERT(varchar(10), x.dt, 23) AS d, x.rid AS rid,"
            + " SUM(x.qin) AS qin, SUM(x.qout) AS qout FROM e0 x WHERE x.dt < DATEADD(day, 1, CONVERT(date, ?, 23)){EF}"
            + " GROUP BY x.cInvCode, CONVERT(varchar(10), x.dt, 23), x.kind, x.rid";

        // 现存量按存货合计（不含冻结，同 include_frozen 缺省）。
        const string OnHandSql = "SELECT c.cInvCode AS inv, CONVERT(decimal(28,6), SUM({QTY})) AS qty FROM CurrentStock c"
            + " WHERE 1=1{SF} GROUP BY c.cInvCode";

        // 一批存货的现存量。仓库过滤和数据权限同本报表。
        internal static string OnHand(WorkContext ctx, StockForecastArgs a, List<object> ps)
        {
            StringBuilder stock = new StringBuilder();
            In(stock, ps, "c.cWhCode", a.Wh);
            In(stock, ps, "c.cInvCode", a.Inv);
            PermHook.Where(stock, ps, ctx, "c");
            return OnHandSql.Replace("{QTY}", Frozen).Replace("{SF}", stock.ToString());
        }

        // 一批存货的预计收发，截至 to。参数顺序：截止日、过滤。
        internal static string Ledger(WorkContext ctx, StockForecastArgs a, string to, bool[] options, List<object> ps)
        {
            ps.Add(to);
            StringBuilder events = new StringBuilder();
            Filter(events, ps, ctx, a);
            return Fill(LedgerSql, a, options, events.ToString());
        }

        // 一页行（limit + 1 行）。options 是 { 销售订单查审核, 生产订单查状态 }。
        internal static string Page(WorkContext ctx, StockForecastArgs a, string to, bool[] options, List<object> ps)
        {
            return Compose(ctx, a, to, options, ps, true);
        }

        // 整个范围的合计（不分页）。
        internal static string Totals(WorkContext ctx, StockForecastArgs a, string to, bool[] options, List<object> ps)
        {
            return Compose(ctx, a, to, options, ps, false);
        }

        static string Compose(WorkContext ctx, StockForecastArgs a, string to, bool[] options, List<object> ps, bool paged)
        {
            StringBuilder stock = new StringBuilder();
            In(stock, ps, "c.cWhCode", a.Wh);
            In(stock, ps, "c.cInvCode", a.Inv);
            // 数据权限：仓库（现存量都有仓库）、存货，先过滤再按 by_wh 合并仓库。
            PermHook.Where(stock, ps, ctx, "c");
            ps.Add(to);
            StringBuilder events = new StringBuilder();
            Filter(events, ps, ctx, a);
            if (paged)
            {
                ps.Add(a.Limit + 1);
            }
            string tail = Tail(a, paged, ps);
            string text = Main.Replace("{SWH}", a.ByWh ? "c.cWhCode" : "N''").Replace("{SWHG}", a.ByWh ? ", c.cWhCode" : "")
                .Replace("{SF}", stock.ToString()).Replace("{QTY}", a.IncludeFrozen ? "ISNULL(c.iQuantity, 0)" : Frozen)
                .Replace("{SELECT}", paged ? PageSelect : TotalSelect);
            return Fill(text, a, options, events.ToString()) + tail;
        }

        // 结果行的过滤：分类前缀、非零、游标，分页时再加排序。数据权限已在现存量、预计收发两处过滤。
        static string Tail(StockForecastArgs a, bool paged, List<object> ps)
        {
            StringBuilder tail = new StringBuilder();
            if (a.InvClass.Length > 0)
            {
                tail.Append(" AND i.cInvCCode LIKE ?");
                ps.Add(a.InvClass + "%");
            }
            if (a.NonZero)
            {
                tail.Append(NonZero);
            }
            if (paged)
            {
                Cursor(tail, ps, a.After);
            }
            if (paged)
            {
                tail.Append(" ORDER BY t.cInvCode, t.cWhCode");
            }
            return tail.ToString();
        }

        // 预计收发明细：事件按（存货、仓库、日期、类别）合计。参数顺序：截止日、过滤 | 存货编码。
        internal static string Timeline(WorkContext ctx, StockForecastArgs a, string to, bool[] options, string[] invs, List<object> ps)
        {
            ps.Add(to);
            StringBuilder events = new StringBuilder();
            Filter(events, ps, ctx, a);
            In(events, ps, "x.cInvCode", invs);
            return Fill(TimelineSql, a, options, events.ToString()) + " ORDER BY x.cInvCode, wh, d, x.kind";
        }

        // 预计收发的存货、仓库过滤和数据权限（列在 e0 的别名 x 上；没有仓库的预计收发仓库权限放行）。
        static void Filter(StringBuilder sb, List<object> ps, WorkContext ctx, StockForecastArgs a)
        {
            In(sb, ps, "x.cWhCode", a.Wh);
            In(sb, ps, "x.cInvCode", a.Inv);
            PermHook.Where(sb, ps, ctx, "x");
        }

        static string Fill(string text, StockForecastArgs a, bool[] options, string eventFilter)
        {
            string events = Events.Replace("{MO}", MoOpen(options[1]))
                .Replace("{SO}", options[0] ? Verified.Replace("{C}", "h.cVerifier") : "");
            return text.Replace("{EVENTS}", events).Replace("{EWH}", a.ByWh ? "x.cWhCode" : "N''")
                .Replace("{EWHG}", a.ByWh ? ", x.cWhCode" : "").Replace("{EF}", eventFilter);
        }

        static void Cursor(StringBuilder sb, List<object> ps, string[] after)
        {
            if (after != null)
            {
                sb.Append(AfterSql);
                ps.AddRange(new object[] { after[0], after[0], after[1] });
            }
        }

        // " AND col IN (?, ?)"：只按个数拼占位符，编码本身只进参数。
        static void In(StringBuilder sb, List<object> ps, string column, string[] codes)
        {
            if (codes.Length == 0)
            {
                return;
            }
            sb.Append(" AND ").Append(column).Append(" IN (");
            for (int i = 0; i < codes.Length; i++)
            {
                sb.Append(i == 0 ? "?" : ", ?");
                ps.Add(codes[i]);
            }
            sb.Append(")");
        }
    }
}
