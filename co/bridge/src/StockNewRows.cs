using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一条明细行：保存前后从表里读的（Saved），或本次新增、待保存的（Sent，只有行号、存货、来源）。
    internal sealed class StockBodyLine
    {
        public int Line;
        public string Inv;
        public string Qty;
        // 行上的货位；空表示没有货位或有多条货位记录。
        public string Pos;
        public int RowNo;
        // 与 StockSnSpec.Sources 一一对应的来源行主键，没有为空串。
        public string[] Sources;
    }

    // 本次新增的明细行与保存后表体行的对应，新增、生单、修改时增行共用，序列号（StockSnSave、StockSnEditPlan）和多货位（StockPosEdit）都用它。发送前从表体 DOM 取行号 irowno、存货和来源行主键，
    // 保存后按这三项找唯一的一行；不按主键次序推断（U8 分配表体主键的次序没有依据）。对不上或不唯一时 409。
    internal static class StockNewRows
    {
        // body：待保存的表体 DOM，行与请求行同序。added 为真时只取新增的行（修改单据，editprop=A）。
        internal static List<StockBodyLine> Sent(object body, StockSnSpec spec, bool added)
        {
            List<StockBodyLine> lines = new List<StockBodyLine>();
            List<object> rows = DomRows.RowsOf(body);
            try
            {
                foreach (object row in rows)
                {
                    if (added && DomRows.Get(row, "editprop").Trim() != "A")
                    {
                        continue;
                    }
                    StockBodyLine line = new StockBodyLine();
                    line.RowNo = DomRows.IntOf(row, "irowno");
                    line.Inv = DomRows.Get(row, "cinvcode").Trim();
                    line.Sources = Array.ConvertAll(spec.Sources, delegate(string name) { return DomRows.Get(row, name).Trim(); });
                    lines.Add(line);
                }
            }
            finally
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
            return lines;
        }

        // sent 第 index 行保存后的主键。at 是该行 serials 或 positions 的字段路径。
        internal static int KeyOf(List<StockBodyLine> sent, List<StockBodyLine> saved, int index, string at)
        {
            StockBodyLine want = sent[index];
            List<StockBodyLine> found = saved.FindAll(delegate(StockBodyLine line) { return Fits(want, line); });
            if (found.Count != 1 || sent.FindAll(delegate(StockBodyLine line) { return Fits(line, found[0]); }).Count != 1)
            {
                throw new BridgeException(409, "state_mismatch",
                    "按行号、存货和来源行找不到唯一对应的保存后明细行，单据没有保存").WithField(at);
            }
            return found[0].Line;
        }

        // 新增后、修改前后的明细行，按主键排序。
        internal static List<StockBodyLine> Saved(object conn, StockSnSpec spec, int id)
        {
            string sources = string.Join("", Array.ConvertAll(spec.Sources, delegate(string name) { return ", " + name; }));
            string sql = "SELECT " + spec.BodyKey + " AS k, irowno AS rowno, cInvCode AS inv, convert(varchar(40), "
                + (spec.Transfer ? "iTVQuantity" : "iQuantity") + ") AS qty, "
                + (spec.Transfer ? "isnull(coutposcode,N'')+isnull(cinposcode,N'')" : "cPosition") + " AS pos" + sources + " FROM " + spec.BodyTable
                + " WHERE " + spec.BodyFk + "=? ORDER BY " + spec.BodyKey;
            return LineCap.QueryLines(conn, sql, new object[] { id }).ConvertAll(delegate(Dictionary<string, object> row)
            {
                StockBodyLine line = new StockBodyLine();
                line.Line = CoRows.AsId(CoRows.Col(row, "k"));
                line.Inv = CoRows.Col(row, "inv");
                line.Qty = CoRows.Col(row, "qty");
                line.Pos = CoRows.Col(row, "pos");
                line.RowNo = CoRows.AsId(CoRows.Col(row, "rowno"));
                line.Sources = Array.ConvertAll(spec.Sources, delegate(string name) { return CoRows.Col(row, name); });
                return line;
            });
        }

        static bool Fits(StockBodyLine sent, StockBodyLine saved)
        {
            if (sent.RowNo <= 0 || sent.RowNo != saved.RowNo || !string.Equals(sent.Inv, saved.Inv, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            for (int i = 0; i < sent.Sources.Length; i++)
            {
                decimal a;
                decimal b;
                if (Carried(sent.Sources[i], out a) && Carried(saved.Sources[i], out b) && a != b)
                {
                    return false;
                }
            }
            return true;
        }

        // 行上带了这种来源（主键非 0）；没带的来源不参与核对。
        static bool Carried(string text, out decimal key)
        {
            return StockUnits.Dec(text, out key) && key != 0m;
        }
    }
}
