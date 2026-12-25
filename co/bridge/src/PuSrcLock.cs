namespace U8Co
{
    // 采购写入前给上游行加锁的唯一入口（顺序规则见 SrcLock）：到货单、采购入库单、采购发票的生单、修改，来料报检生单和发票删除共用。
    // 表的顺序：入库行、来料检验单、到货行、订单行。
    internal sealed class PuSrcLock : SrcLock
    {
        internal const int Receipt = 0;
        internal const int Check = 1;
        internal const int Arrival = 2;
        internal const int Order = 3;

        // 下标同上面的常量。
        static readonly string[] Sql = new string[]
        {
            Read("rdrecords01", "AutoID"), Read("QMCHECKVOUCHER", "ID"), Read("PU_ArrivalVouchs", "Autoid"), Read("PO_Podetails", "ID")
        };

        internal PuSrcLock()
            : base(Sql)
        {
        }
    }
}
