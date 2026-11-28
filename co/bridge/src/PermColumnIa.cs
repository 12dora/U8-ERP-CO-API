namespace U8Co
{
    // 存货核算账表（ReportsIa）的字段权限范围。U8 按报表视图登记字段权限对象（对象 id 是 UAP 视图 id）；
    // 账表金额另从严并上出入库单列表（同收发存汇总表）。报表对象上的任何拒绝都按金额组处理。
    internal static class PermColumnIa
    {
        static readonly string[] Journal = new string[] { "IA[__]流水账" };
        static readonly string[] Ledger = new string[]
        {
            "5a981275-adff-473e-b77a-a42f22cad8fb", "e41f8866-3cc5-4b4c-aec6-80e1f3cc2485",
            "IA[__]700718ac-fdb4-4e13-bf96-b4d030b5db96"
        };
        static readonly string[] EnSummary = new string[]
        {
            "463aeba9-82f2-4631-8266-a7c591efefb6", "IA[__]发出商品汇总表"
        };

        // 该报表要遮的范围；不是这些报表返回 null。
        internal static ColScope ScopeOf(string name)
        {
            switch (name)
            {
                case ReportsIaReq.JournalName:
                    return Scope(Journal);
                case ReportsIaReq.LedgerName:
                    return Scope(Ledger);
                case ReportsIaReq.EnName:
                    return Scope(EnSummary);
                default:
                    return null;
            }
        }

        static ColScope Scope(string[] own)
        {
            string[] all = new string[own.Length + PermColumnMap.RdUnion.Length];
            own.CopyTo(all, 0);
            PermColumnMap.RdUnion.CopyTo(all, own.Length);
            return new ColScope("", all, own);
        }
    }
}
