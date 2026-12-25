namespace U8Co
{
    // 采购写入前给上游行加锁的唯一入口（顺序规则见 SrcLock）：到货单、采购入库单、采购发票的生单、修改，来料报检生单和发票删除共用。
    // 表的顺序：入库行、合并检验来源、来料检验单、到货行、订单行、来料不良品处理单行。
    internal sealed class PuSrcLock : SrcLock
    {
        internal const int Receipt = 0;
        internal const int Merge = 1;
        internal const int Check = 2;
        internal const int Arrival = 3;
        internal const int Order = 4;
        internal const int Reject = 5;

        // 下标同上面的常量。
        static readonly string[] Sql = new string[]
        {
            Read("rdrecords01", "AutoID"), Read("QMMergeCheckDetail", "AUTOID"), Read("QMCHECKVOUCHER", "ID"),
            Read("PU_ArrivalVouchs", "Autoid"), Read("PO_Podetails", "ID"),
            Read("QMREJECTVOUCHERS", "AUTOID")
        };

        internal PuSrcLock()
            : base(Sql)
        {
        }

        // 采购入库表体上指向来源行的列所在的表。
        internal static int TableOf(string link)
        {
            switch (link)
            {
                case "imergecheckautoid":
                    return Merge;
                case "iCheckIdBaks":
                    return Check;
                case "iArrsId":
                    return Arrival;
                case "iRejectIds":
                    return Reject;
                default:
                    return Order;
            }
        }
    }
}
