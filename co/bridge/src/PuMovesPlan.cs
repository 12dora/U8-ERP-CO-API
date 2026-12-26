using System;
using System.Collections.Generic;

namespace U8Co
{
    // 回写计划的计算（不访问数据库）：每个（累计列，来源行）一个 Cell。
    internal sealed partial class PuMoves
    {
        const int ExactDigits = 6;

        internal List<Cell> Plan(int qtyDigits, int numDigits)
        {
            List<Cell> cells = new List<Cell>();
            foreach (Col col in Cols)
            {
                if (col.Kind != kind)
                {
                    continue;
                }
                Dictionary<int, Cell> byLine = new Dictionary<int, Cell>();
                foreach (PuMoveLine line in Lines)
                {
                    int id = col.Arrival ? line.Arr : line.Po;
                    if (id <= 0)
                    {
                        continue;
                    }
                    Cell cell;
                    if (!byLine.TryGetValue(id, out cell))
                    {
                        cell = new Cell(col, id, exact ? ExactDigits : col.Num ? numDigits : qtyDigits);
                        byLine[id] = cell;
                        cells.Add(cell);
                    }
                    if (line.Touched)
                    {
                        cell.Add(col.Num ? line.NumWas : line.QtyWas, col.Num ? line.NumNow : line.QtyNow);
                    }
                }
            }
            return cells;
        }

        // 上限核对用的各来源行（arrival：到货单行，否则订单行）单据数量净增加（带符号）：取回写计划里累计列保存后应有值与现值之差，
        // 与 U8 按账套小数位舍入后的回写同一口径。订单行按累计到货数量 iArrQTY。须先读 Before。
        internal static Dictionary<int, decimal> Net(List<Cell> cells, bool arrival)
        {
            Dictionary<int, decimal> net = new Dictionary<int, decimal>();
            foreach (Cell cell in cells)
            {
                Col col = cell.Col;
                if (!col.Num && col.Arrival == arrival && (arrival || col.Name == "iArrQTY") && cell.Touched)
                {
                    net[cell.Line] = col.Sign * (cell.After() - cell.Before);
                }
            }
            return net;
        }

        // 累计列：Arrival 在到货单行上（否则在采购订单行上），Num 是件数（否则是数量）。
        internal sealed class Col
        {
            public readonly string Kind;
            public readonly bool Arrival;
            public readonly bool Num;
            public readonly string Name;
            public readonly string Label;
            public readonly int Sign;

            internal Col(string kind, bool arrival, bool num, string name, string label, int sign)
            {
                Kind = kind;
                Arrival = arrival;
                Num = num;
                Name = name;
                Label = label;
                Sign = sign;
            }
        }

        internal sealed class Cell
        {
            public readonly Col Col;
            public readonly int Line;
            public decimal Before;
            public bool Touched;
            readonly int digits;
            decimal move;

            internal Cell(Col col, int line, int digits)
            {
                Col = col;
                Line = line;
                this.digits = digits;
            }

            internal void Add(decimal was, decimal now)
            {
                Touched = true;
                move += Col.Sign * (Round(now) - Round(was));
            }

            // 保存后应有的累计数；本次没有改动的来源行保持原值，不舍入。
            internal decimal After()
            {
                return Touched ? Round(Before + move) : Before;
            }

            decimal Round(decimal value)
            {
                return Math.Round(value, digits, MidpointRounding.AwayFromZero);
            }
        }
    }
}
