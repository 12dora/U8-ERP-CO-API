namespace U8Co
{
    // 采购入库单行「未开票 / 未结算」的唯一定义：reports/unbilled_receipts 与 ia_anomalies 的 unbilled 共用。
    // 取哪些单据由调用方选（docs）；都不含库存期初（bIsSTQc）。采购期初入库单（bpufirst=1）没有审核人。
    // 列出的是入库数量不等于已开票数量（iSumBillQuantity）或已结算数量（iSQuantity）。
    // 估价 = 未开票（未结算）数量 × 入库单无税单价（iUnitCost）；红字入库数量为负，未开红字发票时未开数量、估价为负。
    internal static class ReportsPuUnbilledSql
    {
        internal const string BilledQty = "ISNULL(r.iSumBillQuantity,0)";
        internal const string SettledQty = "ISNULL(r.iSQuantity,0)";

        // 已审核（cHandler 非空）的；另加采购期初入库单；已审核且不含期初。
        internal const string Audited = "ISNULL(h.cHandler,N'')<>N''";
        internal const string AuditedOrOpening = "(" + Audited + " OR ISNULL(h.bpufirst,0)=1)";
        internal const string AuditedNotOpening = Audited + " AND " + ReportsPuSql.NotOpening;

        // 派生表内容（外层别名 x）。docs 是上面三个单据条件之一，done 是两个数量列之一，filter 是加在表头 h、表体 r 上的
        // 条件（占位符和参数由调用方配对）。
        internal static string Lines(string docs, string done, string filter)
        {
            return "SELECT h.ID head_id, h.cCode code, h.dDate dt, h.cVenCode cVenCode, h.cWhCode cWhCode, r.cInvCode cInvCode,"
                + " v.cVenName vname, w.cWhName wname, i.cInvName iname, cu.cComUnitName unit, r.iQuantity qty,"
                + " " + BilledQty + " billed, " + SettledQty + " settled, (r.iQuantity-" + done + ")*ISNULL(r.iUnitCost,0) est,"
                + " r.AutoID aid, CASE WHEN h.bpufirst=1 THEN 1 ELSE 0 END opening"
                + " FROM RdRecord01 h JOIN rdrecords01 r ON r.ID=h.ID"
                + " LEFT JOIN Vendor v ON v.cVenCode=h.cVenCode LEFT JOIN Warehouse w ON w.cWhCode=h.cWhCode"
                + " LEFT JOIN Inventory i ON i.cInvCode=r.cInvCode"
                + " LEFT JOIN ComputationUnit cu ON cu.cComUnitCode=i.cComUnitCode"
                + " WHERE " + docs + " AND ISNULL(h.bIsSTQc,0)=0" + filter
                + " AND r.iQuantity-" + done + "<>0";
        }
    }
}
