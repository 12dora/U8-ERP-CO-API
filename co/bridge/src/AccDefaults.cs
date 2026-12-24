namespace U8Co
{
    // 账套自己的缺省值，不写死某一账套的档案编码：本位币、默认采购类型、销售报价是否含税、
    // 采购缺省税率、存货单价小数位。请求内用 WorkContext 上的缓存
    // （HomeCurrency、DefaultPurchaseType、PurchaseTypeOr、SalePriceTaxed、PurchaseTaxRate、PriceDigits），一个请求只查一次。
    internal static class AccDefaults
    {
        // 档案缺省值表（ArcKind.Defaults）里代表「本位币」的占位值，ArcTpl.Defaults 换成 Home(conn)。
        internal const string HomeToken = "{home_currency}";
        const string HomeSql = "select top 1 cexch_name from foreigncurrency where iotherused=-1";
        const string PtSql = "select top 1 cPTCode from PurchaseType where bDefault=1 order by cPTCode";

        // 本位币：foreigncurrency.iotherused = -1（u8-notes.md「币种」）。U8 建账必设本位币；读不到时退回人民币，只防坏账套。
        public static string Home(object conn)
        {
            string name = Values.Text(Rows.Scalar(conn, HomeSql, new object[0])).Trim();
            return name.Length == 0 ? ArapReq.Rmb : name;
        }

        // 默认采购类型（PurchaseType.bDefault = 1）；没有返回空串，交给 U8 判断。
        public static string PurchaseType(object conn)
        {
            return Values.Text(Rows.Scalar(conn, PtSql, new object[0])).Trim();
        }

        // 销售选项「销售报价是否含税」（AccInformation SA.bSalePrice，True / False）：行上 bsaleprice 写 "1" / "0"；
        // 没有这一项或值认不出返回空串（不写，SaleTaxFlag）。
        public static string SalePriceTaxed(object conn)
        {
            string value = AccOption.Text(conn, "SA", "bSalePrice") ?? "";
            if (SaleTaxFlag.IsOn(value))
            {
                return "1";
            }
            return value == "0" || string.Equals(value, "false", System.StringComparison.OrdinalIgnoreCase) ? "0" : "";
        }

        // 采购缺省税率（调用方和存货档案都没给时用）：采购选项「专用发票默认税率」PU.iDefaultZHBVRate，没有时取
        // 「进项税率默认值」AA.iImpTaxRateDefault，再没有取 13。
        public static string PurchaseTaxRate(object conn)
        {
            return TaxRateOf(AccOption.Text(conn, "PU", "iDefaultZHBVRate"), AccOption.Text(conn, "AA", "iImpTaxRateDefault"));
        }

        // 依次取第一个 0 到 1000（不含）之间的数；0 是有效税率。
        internal static string TaxRateOf(params string[] options)
        {
            for (int i = 0; i < options.Length; i++)
            {
                decimal rate;
                if (PuCalc.TryDec(options[i], out rate) && rate >= 0m && rate < 1000m)
                {
                    return PuCalc.Text(rate);
                }
            }
            return "13";
        }

        // 存货单价小数位（AA.iStrsPriDecDgt）；没有这一项或不在 0 到 10 之间按 6 位。
        public static int PriceDigits(object conn)
        {
            return PriceDigitsOf(AccOption.Int(conn, "AA", "iStrsPriDecDgt", -1));
        }

        internal const int DefaultPriceDigits = 6;

        internal static int PriceDigitsOf(int option)
        {
            return option >= 0 && option <= 10 ? option : DefaultPriceDigits;
        }
    }
}
