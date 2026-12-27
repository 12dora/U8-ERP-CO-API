using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 同一张表头表分成几个单据类型（发货单 / 退货单，到货单 / 采购退货单 / 到货拒收单）时，vouchers/load 只认本类型的单据：
    // 单据属于另一个类型（或都不属于）时 400，detail.reason 是 type_mismatch，属于另一个类型时 detail.type 给出它。
    // 判断用列表同一条类型条件（ListKinds 的 Cond），列表、搜索、读取因此口径一致；事件服务靠 detail.reason 把「离开本类型」和「被删除」分开。
    internal static class VoucherScope
    {
        public const string Reason = "type_mismatch";

        // 类型、同表的另一个类型、本类型的说明、另一个类型的说明。同一类型有几个同表类型时按顺序列几行。
        static readonly string[][] Pairs = new string[][]
        {
            new string[] { "dispatch", "sale_return", "发货单（蓝字）", "退货单（红字发货单）" },
            new string[] { "sale_return", "dispatch", "退货单（红字发货单）", "发货单（蓝字）" },
            new string[] { "arrival", "purchase_return", "到货单（蓝字）", "采购退货单（红字到货单）" },
            new string[] { "arrival", PuRet.RejectKind, "到货单（蓝字）", "到货拒收单" },
            new string[] { "purchase_return", "arrival", "采购退货单（红字到货单）", "到货单（蓝字）" },
            new string[] { "purchase_return", PuRet.RejectKind, "采购退货单（红字到货单）", "到货拒收单" },
            new string[] { PuRet.RejectKind, "arrival", "到货拒收单", "到货单（蓝字）" },
            new string[] { PuRet.RejectKind, "purchase_return", "到货拒收单", "采购退货单（红字到货单）" }
        };

        // 单据不属于本类型时返回要抛的 400；属于本类型、不存在（读取自己回 404）或本类型没有同表的另一个类型时返回 null。
        public static BridgeException Check(object conn, VoucherKind kind, int id)
        {
            List<string[]> rows = Find(kind);
            if (rows.Count == 0)
            {
                return null;
            }
            Dictionary<string, object> row = Rows.One(conn, Sql(rows), new object[] { id });
            if (row == null || CoRows.Col(row, "own") == "1")
            {
                return null;
            }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["reason"] = Reason;
            for (int i = 0; i < rows.Count; i++)
            {
                if (CoRows.Col(row, OtherCol(i)) == "1")
                {
                    detail["type"] = rows[i][1];
                    return new BridgeException(400, "bad_request", "该单据是" + rows[i][3] + "，请用 type=" + rows[i][1]).WithDetail(detail);
                }
            }
            return new BridgeException(400, "bad_request", "该单据不是" + rows[0][2]).WithDetail(detail);
        }

        // 按类型读不到时的 404：该主键的行仍在（属于同表的别的类型，或组件、视图没有返回）为 document_unreadable，
        // 确实没有行才是 document_missing。不说明是哪个类型，也不必另核对权限；只在 404 路径上多查一次。
        internal static BridgeException NotFound(object conn, string type, int id, string message)
        {
            return Reasons.DocumentOrUnreadable(HasRow(conn, type, id, false), message);
        }

        // 该主键的行是否在表头表里；own 为 true 时还要符合本类型的条件。没有列表定义的类型返回 false。
        internal static bool HasRow(object conn, string type, int id, bool own)
        {
            string sql = RowSql(type, own);
            return sql != null && Rows.One(conn, sql, new object[] { id }) != null;
        }

        internal static string RowSql(string type, bool own)
        {
            ListKind kind = ListKinds.Find(type);
            return kind == null ? null : "SELECT TOP 1 1 AS x FROM " + kind[ListKind.Head] + " h WHERE h." + kind[ListKind.Id] + "=?"
                + (own ? " AND (" + kind[ListKind.Cond] + ")" : "");
        }

        // 一行：本类型条件、各个同表类型的条件各算一列（other、other2…）；表头表、主键、条件都来自 ListKinds 的常量表。
        internal static string Sql(List<string[]> rows)
        {
            ListKind own = ListKinds.Find(rows[0][0]);
            string sql = "SELECT CASE WHEN " + own[ListKind.Cond] + " THEN 1 ELSE 0 END AS own";
            for (int i = 0; i < rows.Count; i++)
            {
                ListKind other = ListKinds.Find(rows[i][1]);
                sql = sql + ", CASE WHEN " + other[ListKind.Cond] + " THEN 1 ELSE 0 END AS " + OtherCol(i);
            }
            return sql + " FROM " + own[ListKind.Head] + " h WHERE h." + own[ListKind.Id] + "=?";
        }

        static string OtherCol(int index)
        {
            return index == 0 ? "other" : "other" + (index + 1).ToString(CultureInfo.InvariantCulture);
        }

        // 自检用：每个类型一条查询，按 Pairs 里首次出现的次序。
        internal static List<string> AllSql()
        {
            List<string> all = new List<string>();
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < Pairs.Length; i++)
            {
                if (seen.Add(Pairs[i][0]))
                {
                    all.Add(Sql(Find(Kinds.Find(Pairs[i][0]))));
                }
            }
            return all;
        }

        static List<string[]> Find(VoucherKind kind)
        {
            List<string[]> rows = new List<string[]>();
            for (int i = 0; i < Pairs.Length; i++)
            {
                if (kind != null && Pairs[i][0] == kind.Name)
                {
                    rows.Add(Pairs[i]);
                }
            }
            return rows;
        }
    }
}
