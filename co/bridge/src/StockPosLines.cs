using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 要写入多货位的一行。Order 大于 0 表示本次第几个新增行，保存后由 StockNewRows 找回主键 Line。
    internal sealed class StockPosTarget
    {
        public string At;
        public int Line;
        public int Order;
        // 保存前已有货位记录：在 Update 之前改写。
        public bool Binned;
        public StockPosRec[] Recs;
        // 明细行（保存后）的数量和件数，带符号；件数为空串表示没有。
        public decimal Qty;
        public string Num;
    }

    // 明细行带 positions（StockPosReq）时的写入，新增、生单、修改共用。明细行自己的 cPosition 不写，货位记录和货位存量由
    // U8 组件 USERPCO.VoucherCO.SavePositionByTempTable 写，与单据保存在同一事务：
    //   已有的行在 Update 之前写（U8 拒绝把数量改到小于已指定货位的合计），新行在 Insert / Update 之后写。
    // 原来没有货位记录的行也在 Update 之后写，这时行上的存货、批号、单位都是改后的。
    // 权限和货位档案的核对在 StockPosCheck；写后按行回读 InvPosition，不符回滚。
    internal static class StockPosLines
    {
        const string Method = "SavePositionByTempTable";

        // 新增、生单：表体 DOM 的行与请求行同序。请求没带 positions 时原样返回 at。
        public static StockAt WrapNew(WorkContext ctx, object co, VoucherKind kind, StockAt at)
        {
            StockPosPlan plan = ctx.Item.Positions;
            if (plan == null)
            {
                return at;
            }
            StockPosEdit edit = new StockPosEdit(kind, 0, null);
            object body = at.Args[2];
            List<string> names = DomRows.Schema(body);
            List<object> rows = DomRows.RowsOf(body);
            try
            {
                if (rows.Count != plan.Lines.Length)
                {
                    throw new BridgeException(500, "internal", "表体行数与请求不符，不能指定多个货位");
                }
                for (int i = 0; i < rows.Count; i++)
                {
                    edit.Add(body, rows[i], names, plan.At(i), plan.Paths[i]);
                }
            }
            finally
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
            List<StockBodyLine> sent = StockNewRows.Sent(body, StockSn.Find(kind), false);
            StockCheck inner = at.After;
            at.After = delegate(object conn)
            {
                if (inner != null)
                {
                    inner(conn);
                }
                RequireTran(ctx, at.Method);
                edit.SaveNew(ctx, co, StockCall.NewId(ctx, at.Args[6]), sent, new HashSet<int>());
            };
            return at;
        }

        // 修改：edit 在改表体 DOM 时登记（StockEdit、StockEditSrc）。
        public static StockAt WrapEdit(WorkContext ctx, object co, StockPosEdit edit, StockAt at)
        {
            if (edit == null || edit.Targets.Count == 0)
            {
                return at;
            }
            StockCheck before = at.Before;
            StockCheck after = at.After;
            List<StockBodyLine> sent = StockNewRows.Sent(at.Args[2], StockSn.Find(edit.Kind), true);
            HashSet<int> had = null;
            at.Before = delegate(object conn)
            {
                had = edit.Keys(conn);
                edit.SaveOld(ctx, co);
                if (before != null)
                {
                    before(conn);
                }
            };
            at.After = delegate(object conn)
            {
                if (after != null)
                {
                    after(conn);
                }
                RequireTran(ctx, at.Method);
                edit.SaveLate(ctx, co);
                edit.SaveNew(ctx, co, edit.Id, sent, had);
                edit.ConfirmOld(conn);
            };
            return at;
        }

        // U8 的保存已把事务结束时不再写货位：504。
        static void RequireTran(WorkContext ctx, string method)
        {
            StockCall.RequireOpen(ctx, ctx.Conn, ctx.Item.TranBefore, true, method);
        }

        // 一批行一次写入。SavePositionByTempTable(conn, 临时表名, 1 修改 / 2 新增, err)，by-ref {3}；返回 false 或 err 非空即 409。
        internal static void Save(WorkContext ctx, object co, VoucherKind kind, int id, List<StockPosTarget> targets, bool fresh)
        {
            StockPosTemp.Fill(ctx.Conn, kind, id, targets, ctx.Session.OperatorName);
            Call(ctx, co, fresh ? 2 : 1, "U8 指定货位失败");
            for (int i = 0; i < targets.Count; i++)
            {
                StockPosTemp.Confirm(ctx.Conn, kind, id, targets[i]);
            }
        }

        // 取消一行的全部货位（StockPosClear）：临时表里只有要去掉的记录。
        internal static void ClearLine(WorkContext ctx, object co, VoucherKind kind, int id, int line, string refused)
        {
            StockPosTemp.FillOld(ctx.Conn, kind, id, line);
            Call(ctx, co, 1, refused);
        }

        internal static void Call(WorkContext ctx, object co, int state, string refused)
        {
            object[] args = new object[] { ctx.Conn, StockPosTemp.Table, state, "" };
            object ret = StockCall.CallWrite(ctx, co, Method, args, new int[] { 3 }, 3);
            string err = Values.Text(args[3]).Trim();
            if (!Values.Flag(ret) || err.Length > 0)
            {
                CoRows.Note(ctx.Item, Method + " " + err);
                throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : refused);
            }
            StockPosTemp.Drop(ctx.Conn);
        }

        // 各货位的件数，带明细行的符号：请求给了就用（合计须等于明细行件数），没给按数量累计比例分摊（逐项取累计数舍入后的差，合计不差、不变号）。
        internal static decimal?[] Nums(StockPosTarget target)
        {
            StockPosRec[] recs = target.Recs;
            decimal?[] nums = new decimal?[recs.Length];
            decimal line;
            if (!StockUnits.Dec(target.Num, out line) || line == 0m)
            {
                if (Array.Exists(recs, delegate(StockPosRec r) { return r.Num.HasValue; }))
                {
                    throw BridgeException.BadField(target.At, "明细行没有件数，不能填 inum");
                }
                return nums;
            }
            decimal[] parts = StockUnits.Shares(line, Array.ConvertAll<StockPosRec, decimal>(recs, delegate(StockPosRec r) { return r.Qty; }), Given(recs, line));
            decimal done = 0m;
            for (int i = 0; i < recs.Length; i++)
            {
                nums[i] = parts[i];
                done += parts[i];
            }
            if (!StockUnits.QtySame(done, line))
            {
                throw BridgeException.BadField(target.At, "各货位件数合计与明细行件数 " + StockUnits.Price(Math.Abs(line)) + " 不一致");
            }
            return nums;
        }

        // 请求给的件数，带明细行的符号。
        static decimal?[] Given(StockPosRec[] recs, decimal line)
        {
            return Array.ConvertAll<StockPosRec, decimal?>(recs, delegate(StockPosRec r)
            {
                return r.Num.HasValue ? Math.Sign(line) * Math.Abs(r.Num.Value) : (decimal?)null;
            });
        }

        internal static decimal Signed(StockPosTarget target, StockPosRec rec)
        {
            return Math.Sign(target.Qty) * Math.Abs(rec.Qty);
        }
    }

    // 一次保存里带 positions 的行。
    internal sealed class StockPosEdit
    {
        public readonly VoucherKind Kind;
        public readonly int Id;
        public readonly List<StockPosTarget> Targets = new List<StockPosTarget>();
        // 保存前已有货位记录的行；新增单据为 null。
        readonly HashSet<int> binned;
        int added;

        public StockPosEdit(VoucherKind kind, int id, HashSet<int> bins)
        {
            Kind = kind;
            Id = id;
            binned = bins;
        }

        // 本次新增的一行（带不带 positions 都要登记，用来核对行数）。
        public void Add(object dom, object row, List<string> names, StockPosRec[] recs, string at)
        {
            added++;
            if (recs != null)
            {
                Put(row, recs, at).Order = added;
                StockDom.SetCell(dom, row, "cPosition", "", names);
            }
        }

        // 已有的行，改好数量之后登记；没带 positions 的不动。
        public void Change(object dom, object row, List<string> names, StockPosRec[] recs, string at)
        {
            if (recs != null)
            {
                StockDom.SetCell(dom, row, "editprop", "M", names);
                StockPosTarget target = Put(row, recs, at);
                target.Line = DomRows.IntOf(row, Kind.LineIdColumn);
                if (target.Line <= 0)
                {
                    throw new BridgeException(500, "internal", "读不到明细行主键，货位没有保存");
                }
                target.Binned = binned != null && binned.Contains(target.Line);
                // 只有一个货位时 U8 把它写在明细行上，多个货位时明细行为空；Update 之前已写好货位的行，DOM 要与它一致。
                StockDom.SetCell(dom, row, "cPosition", target.Binned && recs.Length == 1 ? recs[0].Pos : "", names);
            }
        }

        // 第 index 行的 positions 和它的字段路径；没带的为 null。
        public static void Take(StockPosPlan plan, int index, out StockPosRec[] recs, out string at)
        {
            recs = plan == null ? null : plan.At(index);
            at = recs == null ? null : plan.Paths[index];
        }

        StockPosTarget Put(object row, StockPosRec[] recs, string at)
        {
            StockPosTarget target = new StockPosTarget();
            target.At = at;
            target.Recs = recs;
            if (!StockUnits.Dec(DomRows.Get(row, "iQuantity"), out target.Qty))
            {
                throw BridgeException.BadField(at, "明细行没有数量，不能指定货位");
            }
            target.Num = DomRows.Get(row, "iNum").Trim();
            StockPosReq.RequireSum(recs, target.Qty, at);
            StockPosReq.RequireSame(recs, delegate(string name) { return DomRows.Get(row, name).Trim(); }, at);
            Targets.Add(target);
            return target;
        }

        public void SaveOld(WorkContext ctx, object co)
        {
            Save(ctx, co, Id, Targets.FindAll(delegate(StockPosTarget t) { return t.Binned; }), false);
        }

        // 原来没有货位记录的行，Update 之后写。
        public void SaveLate(WorkContext ctx, object co)
        {
            Save(ctx, co, Id, Targets.FindAll(delegate(StockPosTarget t) { return t.Order == 0 && !t.Binned; }), false);
        }

        // Update 之前写的货位，在 Update 之后再核对一次。
        public void ConfirmOld(object conn)
        {
            foreach (StockPosTarget target in Targets.FindAll(delegate(StockPosTarget t) { return t.Binned; }))
            {
                StockPosTemp.Confirm(conn, Kind, Id, target);
            }
        }

        // 单据现有明细行的主键。
        public HashSet<int> Keys(object conn)
        {
            return new HashSet<int>(StockNewRows.Saved(conn, StockSn.Find(Kind), Id).ConvertAll(delegate(StockBodyLine l) { return l.Line; }));
        }

        // sent：待保存表体里新增的行，与登记次序相同；had：保存之前已有的行主键（新增单据为空集）。
        public void SaveNew(WorkContext ctx, object co, int id, List<StockBodyLine> sent, HashSet<int> had)
        {
            List<StockPosTarget> list = Targets.FindAll(delegate(StockPosTarget t) { return t.Order > 0; });
            if (list.Count == 0)
            {
                return;
            }
            if (id <= 0)
            {
                throw new BridgeException(409, "u8_rejected", "未能确定新单主键，货位没有保存");
            }
            Locate(list, added, sent, StockNewRows.Saved(ctx.Conn, StockSn.Find(Kind), id).FindAll(delegate(StockBodyLine l) { return !had.Contains(l.Line); }));
            Save(ctx, co, id, list, true);
        }

        // 新增行保存后的主键（StockNewRows）；added 是登记的新增行数，行数不符不保存。
        internal static void Locate(List<StockPosTarget> list, int added, List<StockBodyLine> sent, List<StockBodyLine> fresh)
        {
            if (sent.Count != added || fresh.Count != added)
            {
                throw new BridgeException(409, "state_mismatch", "保存后的明细行数与请求不符，货位没有保存");
            }
            foreach (StockPosTarget target in list)
            {
                target.Line = StockNewRows.KeyOf(sent, fresh, target.Order - 1, target.At);
            }
        }

        void Save(WorkContext ctx, object co, int id, List<StockPosTarget> list, bool fresh)
        {
            if (list.Count > 0)
            {
                StockPosLines.Save(ctx, co, Kind, id, list, fresh);
            }
        }
    }
}
