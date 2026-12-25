using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 取消货位的只读 SQL：事务里读单据（表头加更新锁）、前提判断、调用组件之后的回读核对。
    // 表名、列名只来自 VoucherKind，调用方的值只进 ADO 参数。货位台账按 RdID + 单据类型短码（同 StockPosGuard）。
    internal static class StockPosClearSql
    {
        const string LineCountSql = "select convert(varchar(20), count(*)) as n from InvPosition"
            + " where RdID=? and RdsID=? and cvouchtype=?";

        // 单据不存在 404；line 大于 0 时须是本单表体行（400）。Inventory 是本次涉及行的存货，Rows 是要清的货位记录行数。
        public static PosClearDoc Load(object conn, VoucherKind kind, int id, int line)
        {
            Dictionary<string, object> head = Rows.One(conn, HeadSql(kind), new object[] { id });
            if (head == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            PosClearDoc doc = new PosClearDoc();
            doc.Id = id;
            doc.Line = line;
            doc.Code = CoRows.Col(head, "code");
            doc.Date = CoRows.Col(head, "ddate");
            doc.Warehouse = CoRows.Col(head, "cwhcode");
            doc.BinWarehouse = Values.Flag(CoRows.Col(head, "whpos"));
            List<Dictionary<string, object>> lines = Rows.Query(conn, LinesSql(kind), new object[] { id }, int.MaxValue);
            Pick(doc, lines);
            doc.Rows = Ledger(conn, kind, doc);
            doc.All = StockPosGuard.Count(conn, kind, id);
            return doc;
        }

        // 纯判断（自检覆盖）：把本次涉及行的存货记进 doc；给了行号却不在本单里 400。
        internal static void Pick(PosClearDoc doc, List<Dictionary<string, object>> lines)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (doc.Line == 0 || CoRows.AsId(CoRows.Col(lines[i], "line")) == doc.Line)
                {
                    doc.Inventory.Add(CoRows.Col(lines[i], "cinvcode"));
                }
            }
            if (doc.Line > 0 && doc.Inventory.Count == 0)
            {
                throw new BridgeException(400, "bad_request", StockPosClear.BadLine, StockPosClear.LineKey);
            }
        }

        // 仓库启用货位管理且本单（本行）有货位记录；单据日期所在期间库存未结账。
        public static void Require(object conn, string acc, VoucherKind kind, PosClearDoc doc)
        {
            RequireBins(doc);
            if (Closed(conn, acc, doc.Date))
            {
                throw new BridgeException(409, StockPosClear.PeriodCode, StockPosClear.ClosedText);
            }
        }

        // date（yyyy-MM-dd）所在会计期间库存已结账（GL_mend.bflag_ST）。销售出库单改日期（StockEditSrc）也用它。
        // GL_mend 没有该期间的行（Missing）按未结账。
        internal static bool Closed(object conn, string acc, string date)
        {
            int[] period = Period(conn, acc, date);
            return PeriodFlag.Read(conn, PeriodFlag.Stock, period[0], period[1], true) == PeriodState.Closed;
        }

        // 纯判断（自检覆盖）。
        internal static void RequireBins(PosClearDoc doc)
        {
            if (!doc.BinWarehouse || doc.Rows == 0)
            {
                throw new BridgeException(409, "state_mismatch", StockPosClear.NoBins);
            }
        }

        // 单据日期所在的会计期间（UA_Period）；查不到按自然年月。
        static int[] Period(object conn, string acc, string date)
        {
            int[] found = WriteoffSql.PeriodOf(conn, acc, date);
            if (found != null)
            {
                return found;
            }
            DateTime day;
            if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw new BridgeException(409, "state_mismatch", "单据日期无效");
            }
            return new int[] { day.Year, day.Month };
        }

        // 组件返回之后、提交之前：涉及行的货位记录已清零、cPosition 已清空，其他行的货位记录还在。
        public static void Confirm(object conn, VoucherKind kind, PosClearDoc doc)
        {
            List<object> args = new List<object>();
            args.Add(doc.Id);
            if (doc.Line > 0)
            {
                args.Add(doc.Line);
            }
            string left = Rows.Scalar(conn, FilledSql(kind, doc.Line > 0), args.ToArray());
            if (Ledger(conn, kind, doc) != 0 || left != "0" || StockPosGuard.Count(conn, kind, doc.Id) != doc.All - doc.Rows)
            {
                throw new BridgeException(409, "u8_rejected", StockPosClear.Mismatch);
            }
        }

        static int Ledger(object conn, VoucherKind kind, PosClearDoc doc)
        {
            if (doc.Line == 0)
            {
                return StockPosGuard.Count(conn, kind, doc.Id);
            }
            Dictionary<string, object> row = Rows.One(conn, LineCountSql, new object[] { doc.Id, doc.Line, kind.StType });
            return row == null ? 0 : CoRows.AsId(CoRows.Col(row, "n"));
        }

        internal static string HeadSql(VoucherKind kind)
        {
            return "select h." + kind.CodeColumn + " as code, convert(varchar(10), h.dDate, 23) as ddate,"
                + " h.cWhCode as cwhcode, convert(varchar(5), isnull(w.bWhPos,0)) as whpos from " + kind.HeadTable
                + " h with (updlock, rowlock) left join Warehouse w on w.cWhCode=h.cWhCode where h." + kind.IdColumn + "=?";
        }

        internal static string LinesSql(VoucherKind kind)
        {
            return "select convert(varchar(20), b." + kind.LineIdColumn + ") as line, b.cInvCode as cinvcode from "
                + kind.BodyTable + " b where b." + kind.BodyFk + "=?";
        }

        // 涉及行里货位非空的行数（调用后应为 0）。
        internal static string FilledSql(VoucherKind kind, bool oneLine)
        {
            string sql = "select convert(varchar(20), count(*)) as n from " + kind.BodyTable + " b where b."
                + kind.BodyFk + "=? and isnull(b.cPosition,'')<>''";
            return oneLine ? sql + " and b." + kind.LineIdColumn + "=?" : sql;
        }
    }
}
