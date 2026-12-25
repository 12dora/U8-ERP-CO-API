namespace U8Co
{
    // ListKinds 的供应商存货调价单行。列顺序同 ListKinds.cs 的说明。供应商在表体上；表体没有 rowversion 列。
    internal static partial class ListKinds
    {
        const string PuPriceExtra = "h.iSupplyType AS supply_type, h.bTaxCost AS tax_included, h.iswfcontrolled AS wf, "
            + "h.cmainmemo AS memo, h.cMakeTime AS created_at, h.cModifyTime AS modified_at";

        static string[][] PuPriceRows()
        {
            return new string[][]
            {
                new string[] { PuPriceReq.KindName, "PU_PriceJustMain", "id", "h.ccode", "h.ddate",
                    null, null, null, "h.cdepcode", "h.cpersoncode", "h.cmaker",
                    "h.cverifier", "h.dverifydate", null, null, null, null,
                    "ufts", null, null, null, null, PuPriceExtra, null }
            };
        }
    }
}
