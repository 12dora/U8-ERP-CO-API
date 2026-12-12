namespace U8Co
{
    // 提交之后在新连接上回读、目标状态没到：事务已经提交，结果按未知报 504（同应收应付审核），不再报 409。
    // CO 的约定是 4xx 都发生在提交之前（IdemSettle 据此删掉幂等记录），提交之后的不符不能用 4xx。
    internal static class CommitReadback
    {
        public static BridgeException Mismatch(string what)
        {
            return new BridgeException(504, "outcome_unknown", "已提交，但回读" + what + "，结果未知；请先读取单据核对，不要直接重发");
        }
    }
}
