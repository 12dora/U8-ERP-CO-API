using System;
using System.Collections.Generic;

namespace U8Co
{
    // 修改（vouchers/update）时的序列号，所有库存单据修改路径在调用 Update 时经 Run 包一次，整个过程在 Update 的事务里：
    //   Before：先锁住表头、表体、序列号明细（StockSnRead.Lock），再读现有的行、仓库和序列号；单据有序列号时整单清掉（StockSnSave.DropAll），再执行原来的 Before（货位、来源累计数）。
    //   After：原来的 After 做完后按保存后的行算出每行最终的序列号（StockSnEditPlan），用 StockSnSave.Write 写回并核对。
    // 请求没带 serials、单据也没有序列号时什么也不做。没改的行按原样写回，备注和序列号自定义项一起写回。
    internal sealed class StockSnEdit
    {
        WorkContext ctx;
        VoucherKind kind;
        StockSnSpec spec;
        StockAt at;
        int id;
        StockCheck innerBefore;
        StockCheck innerAfter;
        string warehouse;
        List<StockBodyLine> lines;
        List<StockSnOld> old;
        List<StockBodyLine> added;
        // 原有的序列号已在事务里清掉。
        bool dropped;

        // run 在一个事务里执行 at（StockCall.RunAt，或复合修改 RunJoint），失败时已回滚。
        public static void Run(WorkContext ctx, VoucherKind kind, int id, StockAt at, Action<StockAt> run)
        {
            StockSnSpec spec = StockSn.Find(kind);
            if (spec == null)
            {
                run(at);
                return;
            }
            StockSnEdit edit = Wrap(ctx, kind, spec, id, at);
            StockSnSave.Guard(ctx, delegate { return edit.dropped; }, delegate { run(at); });
        }

        static StockSnEdit Wrap(WorkContext ctx, VoucherKind kind, StockSnSpec spec, int id, StockAt at)
        {
            StockSnEdit edit = new StockSnEdit();
            edit.ctx = ctx;
            edit.kind = kind;
            edit.spec = spec;
            edit.id = id;
            edit.at = at;
            edit.innerBefore = at.Before;
            edit.innerAfter = at.After;
            edit.added = ctx.Item.Serials == null ? null : StockNewRows.Sent(at.Args[2], spec, true);
            at.Before = edit.Before;
            at.After = edit.After;
            return edit;
        }

        // 由来源单据审核生成的其他出入库单（maker 非空）：序列号随来源单据，不在这张单据上改。
        public static void RefuseMade(WorkContext ctx, VoucherKind kind, int id, string maker)
        {
            if (maker.Length > 0 && (ctx.Item.Serials != null || StockSnRead.Count(ctx.Conn, StockSn.Find(kind), id) > 0))
            {
                throw new BridgeException(409, "state_mismatch", maker + "生成的单据带序列号，不能修改；请弃审" + maker + "后修改" + maker);
            }
        }

        void Before(object conn)
        {
            StockSnRead.Lock(conn, kind, spec, id);
            old = StockSnRead.Old(conn, spec, id);
            if (old.Count == 0)
            {
                ZeroCounts(at.Args[2], true);
            }
            if (Idle())
            {
                Inner(innerBefore, conn);
                return;
            }
            lines = StockNewRows.Saved(conn, spec, id);
            warehouse = StockSnRead.Warehouse(conn, kind, spec, id);
            if (old.Count > 0)
            {
                StockSnSave.DropAll(ctx, conn, spec, id, StockCall.Ufts(conn, kind, id));
                dropped = true;
                if (StockSnRead.Count(conn, spec, id) > 0)
                {
                    throw new BridgeException(409, "state_mismatch", "U8 没有清掉单据原有的序列号，单据没有保存");
                }
                ZeroCounts(at.Args[2], false);
            }
            Inner(innerBefore, conn);
        }

        // 表体 DOM 是加锁之前读的，行上的已录个数 iInvSNCount 可能是旧值（刚清掉，或加锁前别的会话清掉了）：Update 会把它写回，
        // U8 据此拒绝删行、判断审核时录没录够。staleOnly：只改不为 0 的行，没有序列号的单据不多写列。
        static void ZeroCounts(object body, bool staleOnly)
        {
            List<string> names = DomRows.Schema(body);
            List<object> rows = DomRows.RowsOf(body);
            try
            {
                foreach (object row in rows)
                {
                    if (!staleOnly || Stale(DomRows.Get(row, "iInvSNCount")))
                    {
                        StockDom.SetCell(body, row, "iInvSNCount", "0", names);
                    }
                }
            }
            finally
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
        }

        internal static bool Stale(string count)
        {
            decimal have;
            return StockUnits.Dec(count.Trim(), out have) && have != 0m;
        }

        void After(object conn)
        {
            Inner(innerAfter, conn);
            if (Idle())
            {
                return;
            }
            StockCall.RequireOpen(ctx, conn, ctx.Item.TranBefore, true, at.Method);
            if (old.Count > 0 && warehouse != StockSnRead.Warehouse(conn, kind, spec, id))
            {
                throw new BridgeException(409, "state_mismatch", "单据已录入序列号，不能改仓库；请先用 serials: [] 清空各行的序列号");
            }
            StockSnEditPlan plan = new StockSnEditPlan();
            plan.Before = lines;
            plan.After = StockNewRows.Saved(conn, spec, id);
            plan.Added = added;
            plan.Old = old;
            plan.Asks = StockSnEditPlan.AsksOf(ctx.Item);
            List<StockSnTarget> targets = plan.Targets();
            Check(conn, plan, targets);
            if (targets.Count > 0)
            {
                StockSnSave.Write(ctx, conn, kind, id, targets);
            }
            else if (StockSnRead.Count(conn, spec, id) > 0)
            {
                throw new BridgeException(409, "state_mismatch", "清空后单据上仍有序列号，单据没有保存");
            }
        }

        bool Idle()
        {
            return old.Count == 0 && ctx.Item.Serials == null;
        }

        // 请求给出序列号的行：账套选项、存货档案；一行有多条货位记录时分不清哪个序列号在哪个货位。
        void Check(object conn, StockSnEditPlan plan, List<StockSnTarget> targets)
        {
            List<StockSnTarget> asked = targets.FindAll(delegate(StockSnTarget t) { return !t.Kept; });
            if (asked.Count == 0)
            {
                return;
            }
            StockSnCheck.RequireEnabled(conn);
            foreach (StockSnTarget target in asked)
            {
                StockSnCheck.RequireManaged(conn, plan.InvOf(target.Line), target.At);
                if (!spec.Transfer && StockPosGuard.LinePosCount(conn, id, kind.StType, target.Line) > 1)
                {
                    throw new BridgeException(409, "state_mismatch", "该行有多条货位记录，不能指定序列号；请先改为一个货位")
                        .WithField(target.At);
                }
            }
        }

        static void Inner(StockCheck check, object conn)
        {
            if (check != null)
            {
                check(conn);
            }
        }
    }
}
