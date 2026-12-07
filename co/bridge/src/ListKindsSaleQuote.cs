namespace U8Co
{
    // 销售报价单（sale_quote，SaleQuoteRead）的列表行。列顺序同 ListKinds.cs 的说明。
    // 表头有 ufts，审核人 cVerifier、审核日期 dverifydate、关闭人 cCloser；表体没有 rowversion，增量只按表头 ufts。
    // APPLY 汇总表体行数、数量、价税合计和累计订货数量（fdhquantity）。red 不填：报价单没有红蓝字之分。
    internal static partial class ListKinds
    {
        const string QuoApply = " OUTER APPLY (SELECT COUNT(*) AS n, SUM(d.iQuantity) AS qty, SUM(d.iSum) AS amount, "
            + "SUM(ISNULL(d.fdhquantity, 0)) AS ordered FROM SA_QuoDetails d WHERE d.ID = h.ID) b";
        const string QuoExtra = "h.cSTCode AS sale_type, h.cBusType AS bus_type, h.iswfcontrolled AS wf, "
            + "h.iverifystate AS verify_state, h.cexch_name AS currency, h.cMemo AS memo, b.n AS line_count, "
            + "b.qty AS quantity, b.amount AS amount, b.ordered AS ordered_quantity, "
            + "h.dcreatesystime AS created_at, h.dmodifysystime AS modified_at";

        static string[][] SaleQuoteRows()
        {
            return new string[][]
            {
                new string[] { SaleQuoteRead.KindName, "SA_QuoMain", "ID", "h.cCode", "h.dDate",
                    "h.cCusCode", null, null, "h.cDepCode", "h.cPersonCode", "h.cMaker",
                    "h.cVerifier", "h.dverifydate", "h.cCloser", null, null, null,
                    "ufts", null, null, null, null, QuoExtra, QuoApply }
            };
        }
    }
}
