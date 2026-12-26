using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 限额领料单的一轮领料：领料（Update，写本次出库数量）和分单（Verify，U8 生成未审核的材料出库单并累计已出库数量）
    // 在请求连接的一个外层事务里完成，全部成功或全部回滚；上一轮的材料出库单都已审核时，先在同一事务里审核（VouchCheck）结束上一轮。
    // 没有外层事务时，U8 失败的调用会留下部分写入。Load 走 U8 自己的连接，单据在开事务之前装载，
    // 开事务后先锁来源行、再核对时间戳，装载之后被改过就 409。组合写入里前面的步骤改过同一张单据时，实测 Load 不等锁、读到改后的内容。
    // 是否超限额由 U8 按库存选项 ST.bOverMatchOut 和存货的出库超额上限判断；组件不查的（关闭、上一轮未结束、退料超过已领）在这里拒绝。
    internal static partial class LimitIssueOut
    {
        const string TextStale = "限额领料单已被其他人修改，请重试";
        const string LineSql = "select convert(varchar(20), AutoID) as line, convert(varchar(40), isnull(iActiQuantity,0)) as acti,"
            + " convert(varchar(40), isnull(iSumActiQuantity,0)) as total, cCode, irowno, cInvCode, cWhCode, cBatch from MatchVouchs with (updlock, holdlock) where ID=? order by AutoID";
        // 本轮生成的明细：行上的出库单号是本轮的，按来源行 iTrIds 汇总；wrong 是仓库与来源行不同的明细条数。
        const string MadeSql = "select convert(varchar(20), m.AutoID) as line, convert(varchar(40), sum(isnull(b.iQuantity,0))) as qty,"
            + " sum(case when r.cWhCode=m.cWhCode then 0 else 1 end) as wrong"
            + " from MatchVouchs m join rdrecords11 b on b.iTrIds=m.AutoID join rdrecord11 r on r.ID=b.ID"
            + " where m.ID=? and r.cSource=N'" + StockLimit.Source + "' and r.cCode=m.cCode group by m.AutoID";
        const string OwnerSql = "select m.ID from rdrecord11 r join MatchVouch m on m.cVouchCode=r.cBusCode where r.ID=? and r.cSource=N'" + StockLimit.Source + "'";

        internal static ApiResult Generate(WorkContext ctx, int id, object[] lines)
        {
            Round round = Open(ctx, id);
            round.Asks = LimitIssueReq.Parse(lines);
            round.Split = LimitIssueReq.SplitBy(ctx.Item);
            Run(round, delegate { Issue(round); });
            try
            {
                ApiResult saved = EditMsg.Saved(ctx, round.Out, round.Made[0], round.Kind, id);
                if (round.Made.Count > 1)
                {
                    saved.Body["ids"] = round.Made.ToArray();
                }
                return saved;
            }
            catch (Exception ex)
            {
                throw EditMsg.Lost(ctx, ex, "已保存但未能回读单据，标识 " + round.Made[0].ToString(CultureInfo.InvariantCulture));
            }
        }

        // 撤回刚生成的一轮：UnVerify 会删除本单全部未审核的材料出库单但不退回累计数量，所以再把本次出库数量改成 0，然后结束本轮。
        // 只有它是本单唯一的材料出库单时才能完整撤回；其余情况用负数数量再生成一轮退料。
        internal static void Withdraw(WorkContext ctx, int outId)
        {
            Round round = Open(ctx, OwnerOf(ctx.Conn, outId));
            Run(round, delegate { Undo(round, outId); });
        }

        static Round Open(WorkContext ctx, int id)
        {
            Round round = new Round();
            round.Ctx = ctx;
            round.Id = id;
            round.Kind = Kinds.Find(StockLimit.KindName);
            round.Out = Kinds.Find("material_out");
            round.Head = StockMisc.Head(ctx.Conn, round.Kind, id);
            if (round.Head == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            StockLimit.Permit(ctx, round.Kind, id);
            StockLimit.RefuseClosed(round.Head);
            return round;
        }

        static int OwnerOf(object conn, int outId)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, OwnerSql, new object[] { outId }, 2);
            if (rows == null || rows.Count != 1)
            {
                throw new BridgeException(409, "state_mismatch", "找不到生成该材料出库单的限额领料单");
            }
            return CoRows.AsId(CoRows.Col(rows[0], "ID"));
        }

        static void Run(Round round, Action step)
        {
            WorkContext ctx = round.Ctx;
            bool open = false;
            round.Loaded = new StockLoaded();
            try
            {
                round.Co = StockCall.OpenCo(ctx);
                round.Msg = Rows.NewDom();
                round.Loaded.Head = Rows.NewDom();
                round.Loaded.Body = Rows.NewDom();
                round.Loaded.Pos = Rows.NewDom();
                round.Ufts = StockCall.Ufts(ctx.Conn, round.Kind, round.Id);
                StockCall.CallLoad(ctx, round.Co, round.Kind, round.Id, round.Loaded);
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                Lock(round);
                step();
                ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw StockCall.FailIn(ctx, ex, open, round.Wrote);
            }
            finally
            {
                ComUtil.Final(round.Msg);
                ComUtil.Final(round.Loaded.Pos);
                ComUtil.Final(round.Loaded.Body);
                ComUtil.Final(round.Loaded.Head);
                ComUtil.Final(round.Co);
            }
        }

        // 先锁表头和全部来源行，再核对装载之后没有被改过；状态和累计数量以锁住之后读到的为准。
        static void Lock(Round round)
        {
            object conn = round.Ctx.Conn;
            round.Code = StockLimit.LockSource(conn, round.Id);
            round.Lines = LinesOf(conn, round.Id);
            if (StockCall.Ufts(conn, round.Kind, round.Id).Trim() != round.Ufts.Trim())
            {
                throw new BridgeException(409, "state_mismatch", TextStale);
            }
            round.Head = StockMisc.Head(conn, round.Kind, round.Id);
            StockLimit.RefuseClosed(round.Head);
            DryRun.Touched(round.Kind, round.Id);
        }

        static Dictionary<int, LimitLine> LinesOf(object conn, int id)
        {
            Dictionary<int, LimitLine> map = new Dictionary<int, LimitLine>();
            foreach (Dictionary<string, object> row in LineCap.QueryLines(conn, LineSql, new object[] { id }))
            {
                LimitLine line = new LimitLine();
                line.Acti = Dec(row, "acti");
                line.Total = Dec(row, "total");
                line.Code = CoRows.Col(row, "cCode");
                line.RowNo = CoRows.Col(row, "irowno");
                line.Inv = CoRows.Col(row, "cInvCode");
                line.Wh = CoRows.Col(row, "cWhCode");
                line.Batch = CoRows.Col(row, "cBatch");
                map[CoRows.AsId(CoRows.Col(row, "line"))] = line;
            }
            return map;
        }

        static void Issue(Round round)
        {
            CheckAsks(round.Asks, round.Lines);
            RefuseTwins(round.Asks, round.Lines);
            bool ended = StockLimit.RoundOpen(round.Head);
            if (ended)
            {
                List<Dictionary<string, object>> open = StockLimit.Outs(round.Ctx.Conn, round.Id, round.Code, true);
                PermCheck.Reload(round.Ctx);
                StockLimit.RequireRoundDone(open,
                    delegate(Dictionary<string, object> row) { return StockLimit.SeenCode(round.Ctx, row); });
                Call(round, "VouchCheck");
            }
            else
            {
                RefusePending(round.Lines);
            }
            FillIssue(round, ended);
            Save(round);
            Split(round);
            List<Dictionary<string, object>> outs = StockLimit.Outs(round.Ctx.Conn, round.Id, round.Code, true);
            CheckMade(round.Asks, round.Lines, LinesOf(round.Ctx.Conn, round.Id),
                LineCap.QueryAll(round.Ctx.Conn, MadeSql, new object[] { round.Id }));
            round.Made = outs.ConvertAll<int>(StockLimit.IdOf);
            if (round.Made.Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有生成材料出库单");
            }
            IdemMark.Result(round.Out.Name, round.Made[0], CoRows.Col(outs[0], "cCode"));
            round.Made.ForEach(delegate(int made) { DryRun.Created(round.Out, made); });
        }

        static void Undo(Round round, int outId)
        {
            WorkContext ctx = round.Ctx;
            object conn = ctx.Conn;
            List<Dictionary<string, object>> outs = StockLimit.Outs(conn, round.Id, round.Code, false);
            PermCheck.Reload(ctx);
            RequireOnly(outs, round.Lines, outId);
            StockLimit.ClearOuts(ctx, round.Co, outs, delegate { round.Wrote = true; });
            Call(round, "UnVerify");
            EachLine(round, delegate(object row, List<string> schema)
            {
                bool issued = DomRows.Get(row, "ccode").Trim().Length > 0;
                Put(round, row, "editprop", issued ? "M" : "", schema);
                if (issued)
                {
                    Put(round, row, "iactiquantity", "0", schema);
                    Put(round, row, "iactinum", "0", schema);
                }
            });
            Save(round);
            Call(round, "VouchCheck");
            CheckUndone(round.Lines, LinesOf(conn, round.Id));
            StockLimit.RequireGone(conn, round.Id, round.Code, outs);
        }

        // 领料的 DOM：请求的行写本次数量、批号和件数，其余行不动。结束过上一轮时，装载到的本次数量和单号已过期，先清掉。
        static void FillIssue(Round round, bool ended)
        {
            EachLine(round, delegate(object row, List<string> schema)
            {
                if (ended)
                {
                    foreach (string stale in new string[] { "iactiquantity", "iactinum", "cdivisioncode", "ccode", "rdsid" })
                    {
                        Put(round, row, stale, null, schema);
                    }
                }
                int id = CoRows.AsId(DomRows.Get(row, "autoid"));
                LimitAsk ask = round.Asks.Find(delegate(LimitAsk one) { return one.Id == id; });
                Put(round, row, "editprop", ask == null ? "" : "M", schema);
                if (ask == null)
                {
                    return;
                }
                Put(round, row, "iactiquantity", ask.Qty.ToString("0.######", CultureInfo.InvariantCulture), schema);
                if (ask.Batch.Length > 0)
                {
                    Put(round, row, "cbatch", ask.Batch, schema);
                }
                StockUnits.ApplyDom(round.Ctx.Conn, round.Loaded.Body, row, UnitOf(row, schema));
            });
        }

        // 件数由计量单位的统一口径算；浮动换算按计划数量与计划件数折算。
        static StockUnits.UnitJob UnitOf(object row, List<string> schema)
        {
            StockUnits.UnitJob job = new StockUnits.UnitJob();
            job.QtyName = "iActiQuantity";
            job.NumName = "iActiNum";
            job.Force = true;
            job.Schema = schema;
            job.Before = StockUnits.Before(row);
            job.Before[job.QtyName] = DomRows.Get(row, StockLimit.QtyCol).Trim();
            job.Before[job.NumName] = DomRows.Get(row, StockLimit.NumCol).Trim();
            return job;
        }

        delegate void RowStep(object row, List<string> schema);

        static void EachLine(Round round, RowStep step)
        {
            List<string> schema = DomRows.Schema(round.Loaded.Body);
            List<object> rows = DomRows.RowsOf(round.Loaded.Body);
            try
            {
                foreach (object row in rows)
                {
                    step(row, schema);
                }
            }
            finally
            {
                rows.ForEach(ComUtil.ReleaseOne);
            }
        }

        static void Put(Round round, object row, string name, string value, List<string> schema)
        {
            StockDom.SetCell(round.Loaded.Body, row, name, value, schema);
        }

        // 领料：Update 的状态 OUTQUANTITY。表头带上事务里最新的时间戳（结束上一轮、撤回分单会改它）。
        static void Save(Round round)
        {
            object conn = round.Ctx.Conn;
            object dom = round.Loaded.Head;
            List<object> heads = DomRows.RowsOf(dom);
            try
            {
                List<string> schema = DomRows.Schema(dom);
                StockDom.SetCell(dom, heads[0], "editprop", "M", schema);
                StockDom.SetCell(dom, heads[0], "ufts", StockCall.Ufts(conn, round.Kind, round.Id), schema);
            }
            finally
            {
                heads.ForEach(ComUtil.ReleaseOne);
            }
            int[] refs;
            object[] args = StockCall.UpdateArgs(round.Kind,
                StockCall.Forms(dom, round.Loaded.Body, round.Loaded.Pos, conn, round.Msg), StockLimit.StateOut, out refs);
            RunIn(round, StockCall.AtFor("Update", args, refs, null));
        }

        // 分单：12 参 Verify。
        static void Split(Round round)
        {
            object conn = round.Ctx.Conn;
            string ufts = StockCall.Ufts(conn, round.Kind, round.Id);
            int[] refs;
            object[] args = StockCall.SplitArgs(round.Kind, round.Id, StockCall.Forms(null, null, null, conn, round.Msg), ufts,
                round.Split, out refs);
            try
            {
                RunIn(round, StockCall.AtFor("Verify", args, refs, ufts));
            }
            finally
            {
                StockCall.ReleaseSlot(args[9], conn);
                ComUtil.Final(args[11]);
            }
        }

        // 9 个参数的调用：VouchCheck（结束本轮）、UnVerify（撤回分单）。
        static void Call(Round round, string method)
        {
            object conn = round.Ctx.Conn;
            string ufts = StockCall.Ufts(conn, round.Kind, round.Id);
            int[] refs;
            object[] args = StockCall.VerifyArgs(round.Kind, round.Id, conn, ufts, round.Msg, out refs);
            RunIn(round, StockCall.AtFor(method, args, refs, ufts));
        }

        static void RunIn(Round round, StockAt at)
        {
            round.Wrote = true;
            StockCall.RunIn(round.Ctx, round.Co, at);
        }

        static decimal Dec(Dictionary<string, object> row, string name)
        {
            decimal value;
            return StockUnits.Dec(CoRows.Col(row, name), out value) ? value : 0m;
        }

        // 限额领料单的一行：本次出库数量、累计已出库数量、本轮的出库单号，以及认行用的行号、存货、仓库、批号。
        internal sealed class LimitLine
        {
            public decimal Acti;
            public decimal Total;
            public string Code;
            public string RowNo;
            public string Inv = "";
            public string Wh = "";
            public string Batch = "";
        }

        // 一次生成或撤回的全部上下文。
        sealed class Round
        {
            public WorkContext Ctx;
            public int Id;
            public VoucherKind Kind;
            public VoucherKind Out;
            public Dictionary<string, object> Head;
            public string Ufts;
            public string Code;
            public object Co;
            public object Msg;
            public StockLoaded Loaded;
            public Dictionary<int, LimitLine> Lines;
            public List<LimitAsk> Asks;
            public string[] Split;
            public List<int> Made;
            // 已开始写（清货位、清序列号或调用组件）：之后失败而事务已不在时结果未知（504）。
            public bool Wrote;
        }
    }
}
