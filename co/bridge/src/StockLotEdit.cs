using System;
using System.Collections.Generic;

namespace U8Co
{
    // 修改一张单据时，哪些行要重新带批次日期：换了结存记录或指明了日期的行（Rekey、Mark 登记主键）、新增行，
    // 以及表头换了出库仓库之后留下的所有行。装载之后、改写表头之前建，全部改写完再调 Fill。
    internal sealed class StockLotEdit
    {
        readonly object conn;
        readonly VoucherKind kind;
        readonly bool red;
        readonly string oldWh;
        readonly string lineCol;
        readonly HashSet<string> marked = new HashSet<string>();

        internal StockLotEdit(object conn, VoucherKind kind, bool red, object domH, string lineCol)
        {
            this.conn = conn;
            this.kind = kind;
            this.red = red;
            this.lineCol = lineCol;
            oldWh = StockLotDates.HeadWh(domH, kind);
        }

        // 在把请求写进行之前调：保质期存货的行换了结存记录或日期时登记，出库方向同时清掉原批次的日期列。
        internal void Rekey(object dom, object row, Dictionary<string, object> fields, List<string> schema)
        {
            bool outbound = StockLotDates.Outbound(kind, red);
            Func<string, string> get = StockLotDates.Reader(row);
            bool changed = outbound ? StockLotKey.Changed(get, fields)
                : StockLotDates.Inbound(kind) && StockLotKey.Swapped(get, fields);
            if (!changed)
            {
                return;
            }
            string next = CoRows.Col(fields, "cinvcode");
            if (!StockLotKey.Shelf(conn, next.Length > 0 ? next : get("cInvCode").Trim()))
            {
                return;
            }
            Mark(row);
            if (outbound)
            {
                StockLotDates.Clear(dom, row, schema);
            }
        }

        internal void Mark(object row)
        {
            marked.Add(DomRows.Get(row, lineCol).Trim());
        }

        internal void Fill(object domH, object domB)
        {
            bool moved = !string.Equals(oldWh, StockLotDates.HeadWh(domH, kind), StringComparison.OrdinalIgnoreCase);
            StockLotDates.Rows(conn, kind, red, domH, domB, delegate(object row)
            {
                string prop = DomRows.Get(row, "editprop").Trim();
                return Mode(prop, marked.Contains(DomRows.Get(row, lineCol).Trim()), moved);
            });
        }

        // 换仓库留下的行，日期是原仓库结存的，不是请求指明的：按新仓库的结存换，没有记录就保留。
        internal static LotFill Mode(string prop, bool marked, bool moved)
        {
            if (prop == "D")
            {
                return LotFill.Skip;
            }
            if (prop == "A" || (prop == "M" && marked))
            {
                return LotFill.Stated;
            }
            return moved ? LotFill.Carried : LotFill.Skip;
        }
    }
}
