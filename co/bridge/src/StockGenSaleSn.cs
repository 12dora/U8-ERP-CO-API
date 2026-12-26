using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库按行生单的序列号：取号之前核对，单据保存之后在同一事务里按出库行写（StockSnSave.Write）。
    // 请求没给 serials 而发货行录过序列号的，剩余数量一次出完时带上还没出库的那些（MakeOutVouch 整单生成时由 U8 自己带），
    // 其余情形要求请求给出；给出的序列号在发货行上录过的，带上原来的备注和自定义项。
    internal static partial class StockGen
    {
        static readonly string[] SourceSnCols = new string[]
        {
            "cPosition", "csnmemo", "cSNDefine1", "cSNDefine2", "cSNDefine3", "cSNDefine4", "cSNDefine5",
            "cSNDefine6", "cSNDefine7", "cSNDefine8", "cSNDefine9", "cSNDefine10"
        };
        static readonly string SourceSnSql = "SELECT s.idlsid AS line_id, s.cInvSN AS sn, s." + string.Join(", s.", SourceSnCols)
            + " FROM SA_SNDetail_Disp s INNER JOIN DispatchLists d ON d.iDLsID=s.idlsid WHERE d.DLID=? AND isnull(s.bused,0)=0 ORDER BY s.Seedid";

        static void CheckOutSerials(OutPart job)
        {
            StockSnPlan plan = job.Whole ? null : job.Ctx.Item.Serials;
            if (plan != null)
            {
                string[] invs = new string[plan.Lines.Length];
                foreach (OutSpec spec in job.Ask.All)
                {
                    invs[spec.At] = CoRows.Col(NeedOutLine(job.Info, spec.Line, spec.At), "inv");
                }
                StockSnCheck.Run(job.Ctx.Conn, plan, invs);
            }
            job.Serials = SourceSerials(job.Ctx.Conn, job.DlId);
            foreach (OutSpec spec in job.Ask.All)
            {
                if (job.Serials.ContainsKey(spec.Line) && NamedSerials(job, spec) == null)
                {
                    RequireAllSerials(spec, job.Ask.ByLine[spec.Line].Count, job.Before[spec.Line].Rest);
                }
            }
        }

        // 请求这一行给出的序列号，没给为 null。
        static string[] NamedSerials(OutPart job, OutSpec spec)
        {
            StockSnPlan plan = job.Whole ? null : job.Ctx.Item.Serials;
            return plan == null ? null : plan.Lines[spec.At];
        }

        // 各发货行上还没出库的序列号，连同要带到出库单上的列。
        static Dictionary<int, List<StockSnOld>> SourceSerials(object conn, int dlid)
        {
            List<string> cols = new List<string>(SourceSnCols);
            Dictionary<int, List<StockSnOld>> map = new Dictionary<int, List<StockSnOld>>();
            foreach (Dictionary<string, object> row in LineCap.QueryAll(conn, SourceSnSql, new object[] { dlid }))
            {
                StockSnOld one = StockSnRead.OldOf(row, cols);
                if (!map.ContainsKey(one.Line))
                {
                    map[one.Line] = new List<StockSnOld>();
                }
                map[one.Line].Add(one);
            }
            return map;
        }

        // 发货行录过序列号、请求没给：拆成多行或只出一部分分不清是哪些，换了仓库原来的序列号不在新仓库，都要请求给出。
        // 序列号自己记货位，一行多个货位时分不清哪个在哪里，拒绝（同 StockSnEditPlan.Kept）。
        // rest 是发货行还没出库的数量；只录了一部分序列号的行按数量比，不按个数。
        static void RequireAllSerials(OutSpec spec, int rows, decimal rest)
        {
            string line = "发货单行 " + spec.Line.ToString(CultureInfo.InvariantCulture);
            if (spec.Bins != null && spec.Bins.Length > 1)
            {
                throw BridgeException.BadField(FieldPath.Join(FieldPath.Item("lines", spec.At), "positions"),
                    line + " 已录入序列号，只能给一个货位");
            }
            if (spec.Moved || rows > 1 || !StockUnits.QtySame(spec.Qty, rest))
            {
                throw new BridgeException(409, "state_mismatch", line
                    + " 已录入序列号，拆成多行、只出一部分或从别的仓库出库时每一行都要用 serials 给出序列号");
            }
            if (spec.Qty > StockSnReq.QtyMax)
            {
                throw new BridgeException(409, "state_mismatch", line + " 已录入序列号，一行的数量不能超过 "
                    + StockSnReq.QtyMax.ToString(CultureInfo.InvariantCulture));
            }
        }

        static void SaveSerials(OutPart job)
        {
            Dictionary<int, List<OutPair>> byDoc = new Dictionary<int, List<OutPair>>();
            foreach (OutPair pair in job.Pairs)
            {
                if (!byDoc.ContainsKey(pair.Row.Id))
                {
                    byDoc[pair.Row.Id] = new List<OutPair>();
                }
                byDoc[pair.Row.Id].Add(pair);
            }
            foreach (KeyValuePair<int, List<OutPair>> kv in byDoc)
            {
                List<StockSnTarget> targets = SerialPlan(job, kv.Key, kv.Value).Targets();
                if (targets.Count > 0)
                {
                    StockSnSave.Write(job.Ctx, job.Ctx.Conn, job.Kind, kv.Key, targets);
                }
            }
        }

        // 与修改单据同一算法（StockSnEditPlan）：发货行上还没出库的当作行上原有的序列号。
        static StockSnEditPlan SerialPlan(OutPart job, int id, List<OutPair> pairs)
        {
            StockSnEditPlan plan = new StockSnEditPlan();
            plan.Before = new List<StockBodyLine>();
            plan.After = StockNewRows.Saved(job.Ctx.Conn, StockSn.Find(job.Kind), id);
            plan.Old = new List<StockSnOld>();
            plan.Asks = new List<StockSnAsk>();
            foreach (OutPair pair in pairs)
            {
                int line = CoRows.AsId(pair.Row.Auto);
                string[] named = NamedSerials(job, pair.Spec);
                if (named != null)
                {
                    StockSnAsk ask = new StockSnAsk();
                    ask.Line = line;
                    ask.Serials = named;
                    ask.At = job.Ctx.Item.Serials.Paths[pair.Spec.At];
                    plan.Asks.Add(ask);
                }
                List<StockSnOld> all;
                if (job.Serials.TryGetValue(pair.Spec.Line, out all))
                {
                    plan.Old.AddRange(CarrySerials(all, named, line, pair.Spec.Moved));
                    plan.Before.Add(SerialLine(plan.After, line, OutQty(job.Before[pair.Spec.Line].Rest, job.Sign)));
                }
            }
            return plan;
        }

        // 发货行的序列号改挂到出库行 line 上；请求给了 named 时只取其中的，换了仓库的不带原来的货位。
        internal static List<StockSnOld> CarrySerials(List<StockSnOld> all, string[] named, int line, bool moved)
        {
            HashSet<string> want = named == null ? null : new HashSet<string>(named, StringComparer.OrdinalIgnoreCase);
            List<StockSnOld> list = new List<StockSnOld>();
            foreach (StockSnOld one in all)
            {
                if (want != null && !want.Contains(one.Sn.Trim()))
                {
                    continue;
                }
                StockSnOld mine = new StockSnOld();
                mine.Line = line;
                mine.Sn = one.Sn;
                mine.Cells = new Dictionary<string, string>(one.Cells);
                if (moved)
                {
                    mine.Cells.Remove("cPosition");
                }
                list.Add(mine);
            }
            return list;
        }

        // 行上原有的样子：数量是发货行还没出库的数量，其余同保存后的行。
        static StockBodyLine SerialLine(List<StockBodyLine> saved, int line, decimal rest)
        {
            StockBodyLine now = saved.Find(delegate(StockBodyLine one) { return one.Line == line; });
            StockBodyLine was = new StockBodyLine();
            was.Line = line;
            was.Inv = now.Inv;
            was.Pos = now.Pos;
            was.RowNo = now.RowNo;
            was.Sources = now.Sources;
            was.Qty = StockUnits.Price(rest);
            return was;
        }
    }
}
