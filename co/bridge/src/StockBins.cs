using System;
using System.Collections.Generic;

namespace U8Co
{
    // 调拨、调拨申请、形态转换、组装、拆卸、盘点单行上的货位：每个货位列属于哪个仓库，以及货位核对。
    // 台账由 U8 写：调拨单保存时按调出货位写并扣货位存量，其余几类保存时不写；
    // 审核生成的其他出入库单按行上货位写 InvPosition。
    // 不要求货位仓库的行必须有货位（U8 允许审核生成后再在其他出入库单上指定）；填了就按 StockPurInPos.CheckCode 核对。
    // 修改时只核对新增行、货位或仓库有变化的行，其余行保持原样。
    internal sealed class StockBins
    {
        // 一个货位列：列名、仓库列名、仓库是否在表头。
        internal sealed class Side
        {
            public readonly string Field;
            public readonly string WhColumn;
            public readonly bool OnHead;

            public Side(string field, string whColumn, bool onHead)
            {
                Field = field;
                WhColumn = whColumn;
                OnHead = onHead;
            }
        }

        static readonly Side[] None = new Side[0];
        static readonly Side[] Transfer = new Side[]
        {
            new Side("coutposcode", "cOWhCode", true), new Side("cinposcode", "cIWhCode", true)
        };
        static readonly Side[] Request = new Side[]
        {
            new Side("coposcode", "cOWhCode", true), new Side("ciposcode", "cIWhCode", true)
        };
        static readonly Side[] Check = new Side[] { new Side("cposition", "cWhCode", true) };
        static readonly Side[] Assem = new Side[] { new Side("cposition", "cWhCode", false) };

        readonly object _conn;
        readonly Side[] _sides;
        readonly string _lineCol;
        readonly HashSet<string> _kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _passed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, bool> _managed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        StockBins(object conn, VoucherKind kind)
        {
            _conn = conn;
            _sides = SidesOf(kind);
            _lineCol = string.IsNullOrEmpty(kind.LineIdColumn) ? "AutoID" : kind.LineIdColumn;
        }

        internal static Side[] SidesOf(VoucherKind kind)
        {
            string st = kind == null ? "" : kind.StType;
            if (StockMisc.Assem(st))
            {
                return Assem;
            }
            switch (st)
            {
                case "12":
                    return Transfer;
                case "62":
                    return Request;
                case "18":
                    return Check;
            }
            return None;
        }

        // 新增、参照生单：核对全部行。
        internal static void CheckNew(object conn, VoucherKind kind, object domH, object domB)
        {
            new StockBins(conn, kind).CheckRows(domH, domB);
        }

        // 修改：记下各行原有的货位与仓库，执行 apply 写入请求，再核对有变化的行。
        internal static void Around(object conn, VoucherKind kind, object domH, object domB, Action apply)
        {
            StockBins bins = new StockBins(conn, kind);
            bins.Each(domH, domB, delegate(string line, Side side, string wh, string pos)
            {
                bins._kept.Add(Key(line, side.Field, wh, pos));
            });
            apply();
            bins.CheckRows(domH, domB);
        }

        void CheckRows(object domH, object domB)
        {
            Each(domH, domB, delegate(string line, Side side, string wh, string pos)
            {
                if (pos.Length == 0 || (line.Length > 0 && _kept.Contains(Key(line, side.Field, wh, pos))))
                {
                    return;
                }
                CheckOne(side.Field, wh, pos);
            });
        }

        void CheckOne(string field, string wh, string pos)
        {
            if (!_passed.Add(Key("", field, wh, pos)))
            {
                return;
            }
            bool managed;
            if (!_managed.TryGetValue(wh, out managed))
            {
                managed = StockPurInPos.WhPos(_conn, wh);
                _managed[wh] = managed;
            }
            StockPurInPos.CheckCode(_conn, wh, managed, pos, field);
        }

        static string Key(string line, string field, string wh, string pos)
        {
            return line + "\u0001" + field + "\u0001" + wh + "\u0001" + pos;
        }

        delegate void Visit(string line, Side side, string wh, string pos);

        // 逐行（跳过 editprop=D）、逐货位列访问。
        void Each(object domH, object domB, Visit visit)
        {
            if (_sides.Length == 0)
            {
                return;
            }
            List<object> heads = DomRows.RowsOf(domH);
            List<object> rows = DomRows.RowsOf(domB);
            try
            {
                for (int i = 0; heads.Count > 0 && i < rows.Count; i++)
                {
                    if (Text(rows[i], "editprop") == "D")
                    {
                        continue;
                    }
                    for (int s = 0; s < _sides.Length; s++)
                    {
                        Side side = _sides[s];
                        string wh = Text(side.OnHead ? heads[0] : rows[i], side.WhColumn);
                        visit(Text(rows[i], _lineCol), side, wh, Text(rows[i], side.Field));
                    }
                }
            }
            finally
            {
                Release(heads);
                Release(rows);
            }
        }

        static string Text(object row, string name)
        {
            return DomRows.Get(row, name).Trim();
        }

        static void Release(List<object> nodes)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                ComUtil.ReleaseOne(nodes[i]);
            }
        }
    }
}
