using System;
using System.Collections.Generic;

namespace U8Co
{
    // 凭证重做找凭证：平时按外部业务号（GL_accvouch.coutno_id = pz_id，同取消制单 ArapVoucherDrop.FindSql）。
    // 重做是「导入器原号修改（自己提交）→ 回写事务补回来源列」两步：导入器把凭证的来源列改成总账自己的（coutsysname 空、
    // coutno_id 换成新的 GL 外部业务号），两步之间中断时凭证按外部业务号找不到（Stripped）。这时按往来明细上的凭证号
    // （Ar_Detail / Ap_Detail 的 dPZDate、cGLSign、iGLno_id，导入器不动）找回凭证键，重做先补回来源列（ArapVoucherRedoNorm）。
    // 总账凭证也是 coutsysname 空、GL 外部业务号，所以另要导入器保留下来的制单标记（IsStripped）：每行 bvouchAddordele=1、
    // ioutperiod 有值、doutbilldate = 往来明细的 dPZDate。这些标记只排除在总账客户端录入的凭证；经导入器导入总账的凭证（外部导入、
    // 本桥的总账接口等）同样带着，标记分不开。认错的防线是标记之外的几道核对：往来明细记的凭证键上只能是这一张、按各发票的往来金额
    // 切分得开（借方、贷方合计都等于 iDAmount）、往来分录的科目和客户是该发票往来明细上的（ArapVoucherRedoNorm.Partition /
    // Receivables），以及补回前带行锁的凭证状态闸门；任何一项不符都不写。
    internal sealed class RedoTarget
    {
        public GlKey Key;
        // 凭证处在导入之后、补回之前（来源列被导入器改掉了）。
        public bool Stripped;
    }

    internal static class ArapVoucherRedoFind
    {
        internal const string PendingText = "凭证正在重做（上次重做没有完成），请再提交一次凭证重做补完后再操作";

        // 往来明细上记的凭证键（两张表合起来去重）：应正好一个。
        internal const string KeySql = "select convert(varchar(4), year(dPZDate)) as y, convert(varchar(10), dPZDate, 23) as d, "
            + "isnull(cGLSign,N'') as s, convert(varchar(12), isnull(iGLno_id,0)) as n from Ar_Detail where cPZid=? "
            + "union select convert(varchar(4), year(dPZDate)) as y, convert(varchar(10), dPZDate, 23) as d, "
            + "isnull(cGLSign,N'') as s, convert(varchar(12), isnull(iGLno_id,0)) as n from Ap_Detail where cPZid=?";

        // 该凭证键上的每一行（同年度、类别、凭证号、制单日期）：期间、制单系统、外部业务号和导入器保留的制单标记。
        internal const string StrippedSql = "select convert(varchar(4), iperiod) as p, isnull(coutsysname,N'') as sys, "
            + "isnull(coutno_id,N'') as outno, convert(varchar(4), isnull(bvouchAddordele,0)) as addord, "
            + "isnull(convert(varchar(4), ioutperiod),N'') as op, isnull(convert(varchar(10), doutbilldate, 23),N'') as obd "
            + "from GL_accvouch with (UPDLOCK, HOLDLOCK) where iyear=? and csign=? and ino_id=? "
            + "and dbill_date=cast(convert(date, ?, 23) as datetime)";

        public static RedoTarget Locate(object conn, string pzId)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, ArapVoucherDrop.FindSql, new object[] { pzId }, 3);
            if (rows.Count > 1)
            {
                throw ArapVoucherDoc.Refuse("外部业务号 " + pzId + " 对应多张凭证，请在 U8 客户端处理");
            }
            RedoTarget target = new RedoTarget();
            if (rows.Count == 1)
            {
                Dictionary<string, object> row = rows[0];
                target.Key = Key(CoRows.Col(row, "y"), CoRows.Col(row, "p"), CoRows.Col(row, "s"), CoRows.Col(row, "n"));
                return target;
            }
            target.Key = Stripped(conn, pzId);
            if (target.Key == null)
            {
                throw new BridgeException(404, "not_found", "凭证不存在：" + pzId);
            }
            target.Stripped = true;
            return target;
        }

        // 处在「导入之后、补回之前」的凭证键；不是这种状态返回 null。往来明细记的凭证键必须正好一个，
        // 该键上的凭证（同年度、类别、凭证号、制单日期）只在一个期间，且每一行都是导入器改过的样子（IsStripped）。
        public static GlKey Stripped(object conn, string pzId)
        {
            List<Dictionary<string, object>> keys = Rows.Query(conn, KeySql, new object[] { pzId, pzId }, 2);
            if (keys.Count != 1)
            {
                return null;
            }
            Dictionary<string, object> at = keys[0];
            string sign = CoRows.Col(at, "s");
            int no = CoRows.AsId(CoRows.Col(at, "n"));
            string date = CoRows.Col(at, "d");
            if (sign.Length == 0 || no <= 0 || date.Length != 10)
            {
                return null;
            }
            object[] args = new object[] { CoRows.AsId(CoRows.Col(at, "y")), sign, no, date };
            List<Dictionary<string, object>> rows = Rows.Query(conn, StrippedSql, args, ArapVoucherPlan.MaxEntries + 1);
            if (!IsStripped(rows, date))
            {
                return null;
            }
            return Key(CoRows.Col(at, "y"), CoRows.Col(rows[0], "p"), sign, CoRows.Col(at, "n"));
        }

        // rows：StrippedSql 的行；date：往来明细的 dPZDate。全部行在同一期间，每行 coutsysname 空、外部业务号 GL 开头、
        // bvouchAddordele=1、ioutperiod 有值、doutbilldate = date。总账客户端录入的凭证（bvouchAddordele=0 或 ioutperiod 空）
        // 不算；导入总账的凭证分不开，靠金额和往来分录核对挡住（见类注释）。
        internal static bool IsStripped(List<Dictionary<string, object>> rows, string date)
        {
            if (rows.Count == 0 || rows.Count > ArapVoucherPlan.MaxEntries)
            {
                return false;
            }
            string period = CoRows.Col(rows[0], "p");
            foreach (Dictionary<string, object> row in rows)
            {
                if (CoRows.Col(row, "p") != period || !ImporterRow(row, date))
                {
                    return false;
                }
            }
            return true;
        }

        static bool ImporterRow(Dictionary<string, object> row, string date)
        {
            if (CoRows.Col(row, "sys").Length != 0 || !CoRows.Col(row, "outno").StartsWith("GL", StringComparison.Ordinal))
            {
                return false;
            }
            return CoRows.Col(row, "addord") == "1" && CoRows.Col(row, "op").Length > 0 && CoRows.Col(row, "obd") == date;
        }

        static GlKey Key(string year, string period, string sign, string no)
        {
            GlKey key = new GlKey();
            key.Year = CoRows.AsId(year);
            key.Period = CoRows.AsId(period);
            key.Sign = sign;
            key.No = CoRows.AsId(no);
            return key;
        }
    }
}
