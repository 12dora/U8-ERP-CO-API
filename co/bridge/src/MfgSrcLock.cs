namespace U8Co
{
    // 材料出库、产成品入库、产品报检写入前给来源行加锁的唯一入口（顺序规则见 SrcLock）：生单、修改、删除共用。
    // 表的顺序：领料申请单、领料申请单行、限额领料单行、不良品处理单行、合并检验来源、产品检验单、生产订单行、生产订单子件。
    internal sealed class MfgSrcLock : SrcLock
    {
        internal const int App = 0;
        internal const int AppLine = 1;
        internal const int Limit = 2;
        internal const int Reject = 3;
        internal const int Merge = 4;
        internal const int Check = 5;
        internal const int Order = 6;
        internal const int Component = 7;

        // 下标同上面的常量。
        static readonly string[] Sql = new string[]
        {
            Read("MaterialAppVouch", "ID"), Read("MaterialAppVouchs", "AutoID"), Read("MatchVouchs", "AutoID"), Read("QMREJECTVOUCHERS", "AUTOID"),
            Read("QMMergeCheckDetail", "AUTOID"), Read("QMCHECKVOUCHER", "ID"), Read("mom_orderdetail", "MoDId"),
            Read("mom_moallocate", "AllocateId")
        };

        internal MfgSrcLock()
            : base(Sql)
        {
        }

        // 单据表体上指向来源行的列所在的表：iMPoIds 在材料出库是子件，在产成品入库是订单行。
        internal static int TableOf(string kind, string link)
        {
            if (link == "iMPoIds")
            {
                return kind == "material_out" ? Component : Order;
            }
            if (link == "iTrIds")
            {
                return Limit;
            }
            return link == "imergecheckautoid" ? Merge : Check;
        }
    }
}
