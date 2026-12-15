namespace U8Co
{
    // 销售单据表头的本单位开户银行 cBCode 属主（供销售发票、退货单、红字发票、蓝冲红及无来源销售单据复用）：
    // 来源有值照抄，来源为空时按 U8 客户端同款语句（select top 1 cBCode from Bank where bBFlag=0）取首个未停用银行。
    // Bank 无聚集索引，不加 order by；空表或全部停用时不填。发货单参照订单照抄来源（来源为空保持空）；
    // 销售订单新增由 SaleCardDefaults 按元数据执行。
    internal static class SaleBank
    {
        internal const string ActiveSql = "select top 1 cBCode from Bank where bBFlag=0";

        // 纯决策（--selftest 用）：来源有值就用来源的（去掉首尾空格），否则用首个未停用银行，也没有就返回空串。
        internal static string Pick(string source, string firstActive)
        {
            string own = source == null ? "" : source.Trim();
            if (own.Length > 0)
            {
                return own;
            }
            return firstActive == null ? "" : firstActive.Trim();
        }

        // 本账套首个未停用的 Bank.cBCode（同 U8 客户端，沿用原方法名 Lowest 以保持接口不变），没有行返回空串。
        internal static string Lowest(object conn)
        {
            string code = Rows.Scalar(conn, ActiveSql, new object[0]);
            return code == null ? "" : code.Trim();
        }

        // 表头行上 cBCode 为空时补上；已有值不动。
        internal static void Fill(object conn, object dom, object row)
        {
            string current = DomRows.Get(row, "cbcode").Trim();
            if (current.Length > 0)
            {
                return;
            }
            string code = Pick(current, Lowest(conn));
            if (code.Length > 0)
            {
                DomRows.Set(dom, row, "cbcode", code);
            }
        }
    }
}
