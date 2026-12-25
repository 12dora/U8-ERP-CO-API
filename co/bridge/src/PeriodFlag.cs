namespace U8Co
{
    // 某模块某会计期间的结账状态。Missing：GL_mend 没有该期间的行，按已结账还是未结账由调用方定。
    internal enum PeriodState
    {
        Open,
        Closed,
        Missing
    }

    // 「某模块某年度、期间是否已结账」的读取处（GL_mend 的一个结账标志）。日期怎么换成期间、没有该期间时放行还是拒绝、
    // 拒绝的说明，各调用方自己定。
    internal static class PeriodFlag
    {
        internal const string Sale = "bflag_SA";
        internal const string Stock = "bflag_ST";
        internal const string FixedAsset = "bflag_FA";
        internal const string Purchase = "bflag_PU";
        internal const string Inventory = "bflag_IA";
        internal const string Ledger = "bflag";

        // column 只能是上面的常量。held 为真时把该行的共享锁保持到事务结束，避免检查后、提交前并发结账改掉标志；
        // 为假时只读当时的值，不持锁。
        internal static PeriodState Read(object conn, string column, int year, int period, bool held)
        {
            return ReadBy(conn, Sql(column, held), year, period);
        }

        // sql 只能来自 Sql。调用方把语句存成常量供自检核对锁提示时用。
        internal static PeriodState ReadBy(object conn, string sql, int year, int period)
        {
            return Of(Rows.Scalar(conn, sql, new object[] { year, period }));
        }

        internal static string Sql(string column, bool held)
        {
            return "select convert(varchar(10), isnull(" + column + ",0)) from GL_mend" + (held ? " WITH (HOLDLOCK, ROWLOCK)" : "")
                + " where iyear=? and iperiod=?";
        }

        // 纯判断（自检覆盖）：flag 是 Sql 读出的文本，没有行为 null。标志列是 bit，非 0 即已结账。
        internal static PeriodState Of(string flag)
        {
            if (flag == null)
            {
                return PeriodState.Missing;
            }
            return flag.Trim() == "0" ? PeriodState.Open : PeriodState.Closed;
        }
    }
}
