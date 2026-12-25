using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 修改前已有的一个序列号。Cells 是 U8 不会从明细行带出来的列（备注、自定义项、货位），列名 → 值，NULL 不在里面。
    internal sealed class StockSnOld
    {
        public int Line;
        public string Sn;
        public Dictionary<string, string> Cells;
    }

    // 请求里新增、修改的一行。Line 为 0 表示新增；Serials 为 null 表示没带 serials。
    internal sealed class StockSnAsk
    {
        public int Line;
        public string[] Serials;
        public string At;
        // positions 给了多个货位。
        public bool Bins;
    }

    // 修改后每行最终的序列号（纯计算，--selftest 用）：请求带 serials 的行按请求（空数组为清空），其余行保留原有的；
    // 保留的行数量或存货变了时原来的序列号不再对得上，400 要求给出全部。
    internal sealed class StockSnEditPlan
    {
        public List<StockBodyLine> Before;
        public List<StockBodyLine> After;
        // 表体 DOM 里新增的行，与请求里新增的行同序；请求没带 serials 时为 null。
        public List<StockBodyLine> Added;
        public List<StockSnOld> Old;
        public List<StockSnAsk> Asks;
        // 按主键、按存货加序列号的索引，Targets 开头建。
        Dictionary<int, StockBodyLine> was;
        Dictionary<int, StockBodyLine> now;
        Dictionary<int, List<StockSnOld>> oldByLine;
        Dictionary<string, StockSnOld> oldBySn;

        internal static List<StockSnAsk> AsksOf(WorkItem item)
        {
            List<StockSnAsk> asks = new List<StockSnAsk>();
            for (int i = 0; item.Lines != null && i < item.Lines.Length; i++)
            {
                Dictionary<string, object> row = item.Lines[i] as Dictionary<string, object>;
                string op = StockSnReq.OpOf(row);
                if (row == null || op == "delete")
                {
                    continue;
                }
                StockSnAsk ask = new StockSnAsk();
                ask.Line = op == "add" ? 0 : LineId(MfgReq.Raw(row, "line_id"));
                ask.Serials = item.Serials == null ? null : item.Serials.Lines[i];
                ask.At = FieldPath.Join(FieldPath.Item("lines", i), StockSn.Key);
                StockPosRec[] bins = item.Positions == null ? null : item.Positions.At(i);
                ask.Bins = bins != null && bins.Length > 1;
                asks.Add(ask);
            }
            return asks;
        }

        // 整数或整数值的数字、文本；其余为 -1（不对应任何行）。
        static int LineId(object raw)
        {
            decimal id;
            return StockUnits.Dec(Values.Text(raw), out id) && id == decimal.Truncate(id) && id > 0m && id <= int.MaxValue ? (int)id : -1;
        }

        public List<StockSnTarget> Targets()
        {
            Index();
            Dictionary<int, StockSnAsk> byLine = ByLine();
            List<StockSnTarget> targets = new List<StockSnTarget>();
            foreach (StockBodyLine line in After)
            {
                StockSnAsk ask;
                byLine.TryGetValue(line.Line, out ask);
                StockSnTarget target = ask != null && ask.Serials != null ? Asked(line, ask) : Kept(line, ask);
                if (target != null)
                {
                    targets.Add(target);
                }
            }
            Unique(targets);
            return targets;
        }

        // 生单时一条带有序列号的来源行拆成了多行：拆出来的行没有原来的序列号，请求没有给出（Asks）时分不清归哪一行，不能悄悄丢掉。
        internal void RequireSplit()
        {
            HashSet<string> recorded = new HashSet<string>();
            foreach (StockBodyLine line in Before)
            {
                if (Old.Exists(delegate(StockSnOld o) { return o.Line == line.Line; }))
                {
                    recorded.Add(string.Join("/", line.Sources));
                }
            }
            foreach (StockBodyLine line in After)
            {
                if (recorded.Contains(string.Join("/", line.Sources))
                    && !Before.Exists(delegate(StockBodyLine b) { return b.Line == line.Line; })
                    && !Asks.Exists(delegate(StockSnAsk a) { return a.Line == line.Line && HasSerials(a); }))
                {
                    throw new BridgeException(409, "state_mismatch", "来源行 " + string.Join("/", line.Sources)
                        + " 已录入序列号，拆成多行时每一行都要用 serials 给出序列号");
                }
            }
        }

        internal string InvOf(int line)
        {
            return now[line].Inv;
        }

        void Index()
        {
            was = ById(Before);
            now = ById(After);
            oldByLine = new Dictionary<int, List<StockSnOld>>();
            oldBySn = new Dictionary<string, StockSnOld>(StringComparer.OrdinalIgnoreCase);
            foreach (StockSnOld one in Old)
            {
                List<StockSnOld> list;
                if (!oldByLine.TryGetValue(one.Line, out list))
                {
                    list = new List<StockSnOld>();
                    oldByLine[one.Line] = list;
                }
                list.Add(one);
                StockBodyLine line;
                if (was.TryGetValue(one.Line, out line))
                {
                    oldBySn[StockSnReq.Mark(line.Inv, one.Sn.Trim())] = one;
                }
            }
        }

        static Dictionary<int, StockBodyLine> ById(List<StockBodyLine> lines)
        {
            Dictionary<int, StockBodyLine> map = new Dictionary<int, StockBodyLine>();
            lines.ForEach(delegate(StockBodyLine l) { map[l.Line] = l; });
            return map;
        }

        // 带 serials 的新增行对应的保存后主键（StockNewRows）。
        Dictionary<int, StockSnAsk> AddedByLine()
        {
            Dictionary<int, StockSnAsk> map = new Dictionary<int, StockSnAsk>();
            List<StockSnAsk> adds = Asks.FindAll(delegate(StockSnAsk a) { return a.Line == 0; });
            List<StockBodyLine> fresh = After.FindAll(delegate(StockBodyLine l) { return !was.ContainsKey(l.Line); });
            if (adds.Exists(HasSerials) && (adds.Count != fresh.Count || adds.Count != Added.Count))
            {
                throw new BridgeException(409, "state_mismatch", "保存后新增的行数与请求不符，序列号没有保存");
            }
            for (int i = 0; i < adds.Count; i++)
            {
                if (HasSerials(adds[i]))
                {
                    map[StockNewRows.KeyOf(Added, fresh, i, adds[i].At)] = adds[i];
                }
            }
            return map;
        }

        // 请求行对应的保存后主键。带 serials 的行必须对得上，不能悄悄丢掉。
        Dictionary<int, StockSnAsk> ByLine()
        {
            Dictionary<int, StockSnAsk> map = AddedByLine();
            foreach (StockSnAsk ask in Asks)
            {
                if (ask.Line == 0)
                {
                    continue;
                }
                if (HasSerials(ask) && (map.ContainsKey(ask.Line) || !now.ContainsKey(ask.Line)))
                {
                    throw BridgeException.BadField(ask.At, "明细行不存在或重复，序列号没有保存");
                }
                map[ask.Line] = ask;
            }
            return map;
        }

        static bool HasSerials(StockSnAsk ask)
        {
            return ask.Serials != null;
        }

        StockSnTarget Asked(StockBodyLine line, StockSnAsk ask)
        {
            if (ask.Serials.Length == 0)
            {
                return null;
            }
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["iquantity"] = line.Qty;
            StockSnReq.CheckQty("iquantity", row, ask.Serials.Length, ask.At);
            return Make(line, ask.Serials, ask.At);
        }

        StockSnTarget Kept(StockBodyLine line, StockSnAsk ask)
        {
            List<StockSnOld> had;
            if (!oldByLine.TryGetValue(line.Line, out had))
            {
                return null;
            }
            StockBodyLine prev;
            if (!was.TryGetValue(line.Line, out prev) || !Same(prev, line) || (ask != null && ask.Bins))
            {
                const string Message = "该行已录入序列号，改数量、存货或分到多个货位时要用 serials 给出保存后的全部序列号（[] 为清空）";
                throw ask == null ? new BridgeException(409, "state_mismatch", Message) : BridgeException.BadField(ask.At, Message);
            }
            RequireLoadable(line, ask == null ? null : ask.At);
            StockSnTarget target = Make(line, had.ConvertAll(delegate(StockSnOld o) { return o.Sn; }).ToArray(), ask == null ? null : ask.At);
            target.Kept = true;
            return target;
        }

        // 序列号组件按数量逐件给空行，只录了一部分的行也一样：数量超过一行的上限时不装载。
        static void RequireLoadable(StockBodyLine line, string at)
        {
            decimal qty;
            if (StockUnits.Dec(line.Qty, out qty) && Math.Abs(qty) > StockSnReq.QtyMax)
            {
                throw new BridgeException(409, "state_mismatch", "已录入序列号的行数量超过 "
                    + StockSnReq.QtyMax.ToString(CultureInfo.InvariantCulture) + "，不能修改这张单据；请先用 serials: [] 清空该行").WithField(at);
            }
        }

        static bool Same(StockBodyLine prev, StockBodyLine line)
        {
            decimal a;
            decimal b;
            return string.Equals(prev.Inv, line.Inv, StringComparison.OrdinalIgnoreCase)
                && StockUnits.Dec(prev.Qty, out a) && StockUnits.Dec(line.Qty, out b) && a == b;
        }

        // 同一存货原来就在单据上的序列号（可能从别的行移过来）带上原来的备注和自定义项；货位只在原行原来没有单个货位时带。
        StockSnTarget Make(StockBodyLine line, string[] serials, string at)
        {
            StockSnTarget target = new StockSnTarget();
            target.Line = line.Line;
            target.Serials = serials;
            target.At = at;
            target.Cells = new Dictionary<string, string>[serials.Length];
            for (int i = 0; i < serials.Length; i++)
            {
                StockSnOld old;
                target.Cells[i] = oldBySn.TryGetValue(StockSnReq.Mark(line.Inv, serials[i].Trim()), out old) ? CellsOf(old, line) : null;
            }
            return target;
        }

        Dictionary<string, string> CellsOf(StockSnOld old, StockBodyLine line)
        {
            bool position = old.Line == line.Line && was[old.Line].Pos.Length == 0 && line.Pos.Length == 0;
            Dictionary<string, string> cells = new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> kv in old.Cells)
            {
                if (position || kv.Key.IndexOf("position", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    cells[kv.Key] = kv.Value;
                }
            }
            return cells;
        }

        // 同一存货的序列号在整张单据里不重复；报错指到请求给出的行。
        void Unique(List<StockSnTarget> targets)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (StockSnTarget target in targets.FindAll(delegate(StockSnTarget t) { return t.Kept; }))
            {
                StockSnReq.Seen(seen, InvOf(target.Line), target.Serials);
            }
            foreach (StockSnTarget target in targets.FindAll(delegate(StockSnTarget t) { return !t.Kept; }))
            {
                StockSnReq.Unique(seen, InvOf(target.Line), target.Serials, target.At);
            }
        }
    }
}
