namespace U8Co
{
    // 写入前给销售订单和订单行加锁（顺序规则见 SrcLock）：请购单按订单行做需求跟踪时的重查用。
    // 表的顺序：订单表头、订单行（与销售订单表头自定义项写入相同，VoucherSoDefines）。
    internal sealed class SoSrcLock : SrcLock
    {
        internal const int Order = 0;
        internal const int Line = 1;

        // 下标同上面的常量。
        static readonly string[] Sql = new string[] { Read("SO_SOMain", "ID"), Read("SO_SODetails", "iSOsID") };

        internal SoSrcLock()
            : base(Sql)
        {
        }
    }
}
