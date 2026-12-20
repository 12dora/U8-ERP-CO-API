using System;
using System.Collections.Generic;

namespace U8Co
{
    // 销售单据改日期与税额拆分修正共用的销售管理结账检查（红冲蓝字发票 SaleGenBlueRed 保留独立检查）：
    // 发货单、退货单、销售发票的修改与变更改日期（SaleEditMore.Prepare），
    // 销售出库单复合修改连带的发货单改日期（StockEditSrc.TakeDispatchDate），以及销售发票行税额拆分修正（VoucherTaxFixSql.Apply）。
    // 涉及日期所在会计期间的销售管理都须未结账（GL_mend.bflag_SA）；日期为空、不在任何会计期间里、或该期间在 GL_mend 上没有行，
    // 一律按已结账拒绝（fail closed）。U8 对发货单改日期不查（测试账套实测：已审核发货单变更可以把日期改进、改出销售已结账的月份）；
    // 税额拆分修正不经 U8 组件，同样按有意控制拒绝。
    internal static class SalePeriodGate
    {
        // 加 HOLDLOCK, ROWLOCK 将该期间 GL_mend 行的共享锁保持到事务结束，避免检查后、提交前并发销售结账改掉标志。
        internal const string FlagSql = "select convert(varchar(10), isnull(bflag_SA,0)) from GL_mend WITH (HOLDLOCK, ROWLOCK) where iyear=? and iperiod=?";

        // 单据留在原月份的销售管理结账检查（如销售发票税额拆分修正）：date 为 yyyy-MM-dd，为空、不是有效日期、查不到会计期间或
        // 该期间销售管理已结账一律 409 period_closed，field 为调用方给的路径。
        internal static void RefuseClosed(object conn, string acc, string date, string field)
        {
            string day = DocMonthDates.Day(date);
            if (day == null || Closed(conn, acc, day))
            {
                throw new BridgeException(409, StockPosClear.PeriodCode, "发票日期所在月份销售管理已结账").WithField(field);
            }
        }

        // oldDate、newDate 是 yyyy-MM-dd；newDate 为 null 或等于 oldDate 时不查。不通过 409 period_closed，field 为调用方给的路径。
        internal static void RefuseMove(object conn, string acc, string oldDate, string newDate, string field)
        {
            if (newDate == null || newDate == oldDate)
            {
                return;
            }
            if (Closed(conn, acc, newDate))
            {
                throw new BridgeException(409, StockPosClear.PeriodCode, "新日期所在月份销售管理已结账").WithField(field);
            }
            if (string.IsNullOrEmpty(oldDate) || Closed(conn, acc, oldDate))
            {
                throw new BridgeException(409, StockPosClear.PeriodCode, "原日期所在月份销售管理已结账，不能改日期").WithField(field);
            }
        }

        // 修改、变更请求表头里的 ddate（键不分大小写）：规整成 yyyy-MM-dd；没给为 null；给了但不是日期 400（field head.<键>）。
        internal static string HeadDate(Dictionary<string, string> head)
        {
            if (head == null)
            {
                return null;
            }
            foreach (KeyValuePair<string, string> pair in head)
            {
                if (!string.Equals(pair.Key, "ddate", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string day = DocMonthDates.Day(pair.Value);
                if (day == null)
                {
                    throw BridgeException.BadField(FieldPath.Join("head", pair.Key), DocMonthDates.BadDate);
                }
                return day;
            }
            return null;
        }

        // 纯判断（自检覆盖）：期间查不到（null）或 GL_mend 没有行（flag null）按已结账；否则看标志是否非 0。
        internal static bool ClosedOf(int[] period, string flag)
        {
            return period == null || flag == null || flag.Trim() != "0";
        }

        static bool Closed(object conn, string acc, string date)
        {
            int[] period = WriteoffSql.PeriodOf(conn, acc, date);
            string flag = period == null ? null : Rows.Scalar(conn, FlagSql, new object[] { period[0], period[1] });
            return ClosedOf(period, flag);
        }
    }
}
