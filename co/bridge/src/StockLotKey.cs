using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 保质期存货一条结存记录的键，与 U8 的唯一键一致：仓库、存货、自由项、批号、代管供应商、需求跟踪方式和跟踪号
    // （货位结存 InvPositionSum 是仓库、货位、存货、自由项、批号、代管供应商，没有跟踪列）。
    // 跟踪只对供需政策 LP 且「特殊订单」的存货、单据行没有勾「LP 件自由使用」时有效，其余按 0 和空。
    internal static class StockLotKey
    {
        const int FreeCount = 10;
        const string TrackedCase = " case when cSRPolicy='LP' and isnull(bSpecialOrder,0)=1 then '1' else '0' end";
        const string InvSql = "select convert(varchar(5), isnull(bInvQuality,0)) as quality,"
            + TrackedCase + " as tracked from Inventory where cInvCode=?";

        // 行上可能换掉结存记录的列；同一含义在不同单据上的列名各列一个。
        static readonly string[] KeyCols = BuildKeyCols();
        static readonly string[] DateCols = new string[] { "dMadeDate", "dMDate", "dVDate", "dDisDate" };
        static readonly string[] SoTypeCols = new string[] { "iSoType", "iSSoType", "iDemandType" };
        static readonly string[] SoIdCols = new string[] { "iSodid", "iSSodid", "cDemandId" };

        static readonly string StockSql = RecordSql("dMdate", "CurrentStock where cWhCode=?")
            + " and convert(varchar(20), isnull(iSoType,0))=? and isnull(iSodid,'')=?";
        static readonly string PosSql = RecordSql("dMadeDate", "InvPositionSum where cWhCode=? and cPosCode=?");

        static string[] BuildKeyCols()
        {
            List<string> keys = new List<string>(new string[]
            {
                "cBatch", "cTVBatch", "cBPosCode", "cVMIVenCode", "iSoType", "iSodid", "iSSoType", "iSSodid", "bLPUseFree"
            });
            for (int i = 1; i <= FreeCount; i++)
            {
                keys.Add("cFree" + i.ToString(CultureInfo.InvariantCulture));
            }
            return keys.ToArray();
        }

        // 存货档案（别名 alias）是否按需求跟踪管理库存的 SQL 表达式，'1' / '0'。
        internal static string TrackedExpr(string alias)
        {
            return TrackedCase.Replace("cSRPolicy", alias + ".cSRPolicy").Replace("bSpecialOrder", alias + ".bSpecialOrder");
        }

        // 存货的 quality、tracked 两个标志；存货为空或不存在时为 null。
        internal static Dictionary<string, object> InvOf(object conn, string inv)
        {
            return inv.Length == 0 ? null : Rows.One(conn, InvSql, new object[] { inv });
        }

        internal static bool Shelf(object conn, string inv)
        {
            Dictionary<string, object> row = InvOf(conn, inv);
            return row != null && CoRows.FlagOf(row, "quality");
        }

        // 请求是否换了结存记录或指明了别的日期。get 取行上现值。存货编码送空按没送。
        internal static bool Changed(Func<string, string> get, Dictionary<string, object> fields)
        {
            if (fields == null)
            {
                return false;
            }
            if (Swapped(get, fields))
            {
                return true;
            }
            return Array.Exists(KeyCols, delegate(string col) { return Moved(get, fields, col, false); })
                || Array.Exists(DateCols, delegate(string col) { return Moved(get, fields, col, true); });
        }

        internal static bool Swapped(Func<string, string> get, Dictionary<string, object> fields)
        {
            return CoRows.Col(fields, "cinvcode").Length > 0 && Moved(get, fields, "cInvCode", false);
        }

        static bool Moved(Func<string, string> get, Dictionary<string, object> fields, string col, bool date)
        {
            string low = col.ToLowerInvariant();
            if (!StockPurIn.Sent(fields, low))
            {
                return false;
            }
            string next = CoRows.Col(fields, low);
            string prev = col == "cBatch" ? Batch(get) : get(col).Trim();
            return !string.Equals(date ? Day(next) : next, date ? Day(prev) : prev, StringComparison.OrdinalIgnoreCase);
        }

        // 日期只比年月日（DOM 里可能带时间部分）。
        internal static string Day(string value)
        {
            return value.Length > 10 && value[4] == '-' && value[7] == '-' ? value.Substring(0, 10) : value;
        }

        // 调拨单表体的批号列叫 cTVBatch。
        internal static string Batch(Func<string, string> get)
        {
            return First(get, "cBatch", "cTVBatch");
        }

        internal static string First(Func<string, string> get, params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                string value = get(names[i]).Trim();
                if (value.Length > 0)
                {
                    return value;
                }
            }
            return "";
        }

        // 该行对应的结存记录：c0..c6 是日期和保质期各列，qty 是结存数量。
        internal static List<Dictionary<string, object>> Records(object conn, Func<string, string> get, string wh, bool byPos,
            bool tracked)
        {
            return LineCap.QueryAll(conn, byPos ? PosSql : StockSql, Args(get, wh, byPos, tracked));
        }

        // 查询参数，次序同 StockSql / PosSql。
        internal static object[] Args(Func<string, string> get, string wh, bool byPos, bool tracked)
        {
            List<object> args = new List<object>();
            args.Add(wh);
            if (byPos)
            {
                args.Add(get("cBPosCode").Trim());
            }
            args.Add(get("cInvCode").Trim());
            args.Add(Batch(get));
            args.Add(get("cVMIVenCode").Trim());
            for (int i = 1; i <= FreeCount; i++)
            {
                args.Add(get("cFree" + i.ToString(CultureInfo.InvariantCulture)).Trim());
            }
            if (!byPos)
            {
                bool track = tracked && !Values.Flag(get("bLPUseFree"));
                string type = track ? First(get, SoTypeCols) : "";
                args.Add(type.Length == 0 ? "0" : type);
                args.Add(track ? First(get, SoIdCols) : "");
            }
            return args.ToArray();
        }

        static string RecordSql(string madeCol, string from)
        {
            StringBuilder sql = new StringBuilder("select convert(varchar(10), ");
            sql.Append(madeCol).Append(", 23) as c0, convert(varchar(10), dVDate, 23) as c1,");
            sql.Append(" convert(varchar(20), iMassDate) as c2, convert(varchar(20), cMassUnit) as c3, cExpirationdate as c4,");
            sql.Append(" convert(varchar(10), dExpirationdate, 23) as c5, convert(varchar(20), iExpiratDateCalcu) as c6,");
            sql.Append(" convert(varchar(40), isnull(iQuantity,0)) as qty from ").Append(from);
            sql.Append(" and cInvCode=? and isnull(cBatch,'')=? and isnull(cVMIVenCode,'')=?");
            for (int i = 1; i <= FreeCount; i++)
            {
                sql.Append(" and isnull(cFree" + i.ToString(CultureInfo.InvariantCulture) + ",'')=?");
            }
            return sql.ToString();
        }
    }
}
