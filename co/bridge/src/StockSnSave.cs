using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 要写序列号的一条明细行：表体主键、序列号、请求里的字段路径。
    internal sealed class StockSnTarget
    {
        public int Line;
        public string[] Serials;
        public string At;
        // 修改时没改的行：序列号原样写回，可以少于数量（在 U8 客户端只录了一部分）。
        public bool Kept;
        // 修改时与 Serials 一一对应：原有序列号要写回的列；没有为 null。
        public Dictionary<string, string>[] Cells;
    }

    // 一张单据的一次序列号写入（StockSnSave.Write）。
    internal sealed class StockSnJob
    {
        public WorkContext Ctx;
        public StockSnSpec Spec;
        public int Id;
        public List<StockSnTarget> Targets;
        // 组件和 U8 视图取出的表头、表体 DOM。
        public object Sn;
        public object Head;
        public object Body;
    }

    // 库存单据的序列号写入，新增、生单、修改（StockSnEdit）共用。
    // Precheck（StockCall.NewCode 取单号之前，被拒的请求不占单号）：账套选项、存货档案（StockSnCheck）。
    // WrapNew 包住 Insert 的 StockAt，After（Insert 之后、提交之前，同一事务）里对应新单的明细行（StockNewRows）后 Write；销售出库生单由 StockGenSaleSn 调 Write。
    // Write 用 U8 序列号组件 UFSTSNCO.clsUFSTSNCO（Init → Load 取 U8 自己按数量排好的空行 → 填 cinvsn → Save，
    // bSelfTran=false 不自行提交），再核对每行和整单的明细行数。单据类型只传基础短码：红字（01R、11R 等）和来源不同的类型由组件按表头、
    // 表体自己判断。不直接写 ST_SNDetail_* / ST_SNState；审核、弃审时序列号状态由 U8 自己改（见 u8-notes「序列号」）。
    internal static class StockSnSave
    {
        internal const string ProgId = "UFSTSNCO.clsUFSTSNCO";

        // body：待保存的表体 DOM，行与请求行同序；请求没带 serials 时什么也不做。
        public static void Precheck(WorkContext ctx, VoucherKind kind, object body)
        {
            StockSnPlan plan = PlanOf(ctx, kind);
            if (plan == null)
            {
                return;
            }
            List<object> rows = DomRows.RowsOf(body);
            try
            {
                if (rows.Count != plan.Lines.Length)
                {
                    throw new BridgeException(500, "internal", "表体行数与请求不符，不能指定序列号");
                }
                StockSnCheck.Run(ctx.Conn, plan, rows.ConvertAll(delegate(object row) { return DomRows.Get(row, "cinvcode").Trim(); }).ToArray());
            }
            finally
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
        }

        // 请求没带 serials 时原样返回 at。
        public static StockAt WrapNew(WorkContext ctx, VoucherKind kind, StockAt at)
        {
            StockSnPlan plan = PlanOf(ctx, kind);
            if (plan == null)
            {
                return at;
            }
            StockSnSpec spec = StockSn.Find(kind);
            List<StockBodyLine> sent = StockNewRows.Sent(at.Args[2], spec, false);
            StockCheck inner = at.After;
            at.After = delegate(object conn)
            {
                if (inner != null)
                {
                    inner(conn);
                }
                int id = StockCall.NewId(ctx, at.Args[6]);
                if (id <= 0)
                {
                    throw new BridgeException(409, "u8_rejected", "未能确定新单主键，序列号没有保存");
                }
                Write(ctx, conn, kind, id, NewTargets(sent, StockNewRows.Saved(conn, spec, id), plan));
            };
            return at;
        }

        static StockSnPlan PlanOf(WorkContext ctx, VoucherKind kind)
        {
            StockSnPlan plan = ctx == null || ctx.Item == null ? null : ctx.Item.Serials;
            if (plan != null && StockSn.Find(kind) == null)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不能填 serials");
            }
            return plan;
        }

        // sent：待保存表体的行，与请求明细行一一对应；按行号、存货、来源行找保存后的行（StockNewRows）。行数不符不保存。
        internal static List<StockSnTarget> NewTargets(List<StockBodyLine> sent, List<StockBodyLine> saved, StockSnPlan plan)
        {
            if (sent.Count != plan.Lines.Length || saved.Count != plan.Lines.Length)
            {
                throw new BridgeException(409, "state_mismatch", "新单表体行数与请求不符，序列号没有保存");
            }
            List<StockSnTarget> targets = new List<StockSnTarget>();
            for (int i = 0; i < sent.Count; i++)
            {
                if (plan.Lines[i] != null)
                {
                    targets.Add(Target(StockNewRows.KeyOf(sent, saved, i, plan.Paths[i]), plan, i));
                }
            }
            return targets;
        }

        // 请求第 index 行的序列号写到主键为 line 的明细行。
        internal static StockSnTarget Target(int line, StockSnPlan plan, int index)
        {
            StockSnTarget target = new StockSnTarget();
            target.Line = line;
            target.Serials = plan.Lines[index];
            target.At = plan.Paths[index];
            return target;
        }

        // 在调用方的事务里给一张单据的各行写序列号；单据原来没有序列号明细。U8 在写之前或写的过程中结束了事务时 504。
        internal static void Write(WorkContext ctx, object conn, VoucherKind kind, int id, List<StockSnTarget> targets)
        {
            StockSnJob job = new StockSnJob();
            job.Ctx = ctx;
            job.Spec = StockSn.Find(kind);
            job.Id = id;
            job.Targets = targets;
            object snDom = null;
            try
            {
                job.Sn = Open(ctx, conn);
                job.Head = AdoXml.LoadDom(conn, "select * from " + job.Spec.HeadView + " where id=?", id);
                job.Body = AdoXml.LoadDom(conn, BodySql(job.Spec, targets), id);
                snDom = StockSnDom.Build(job, conn);
                RequireOpen(ctx, conn, "序列号保存之前的步骤");
                Call(job, conn, snDom);
                RequireOpen(ctx, conn, "序列号保存");
            }
            finally
            {
                ComUtil.Final(snDom);
                ComUtil.Final(job.Body);
                ComUtil.Final(job.Head);
                ComUtil.Final(job.Sn);
            }
            Confirm(conn, job);
        }

        static void RequireOpen(WorkContext ctx, object conn, string step)
        {
            StockCall.RequireOpen(ctx, conn, ctx.Item.TranBefore, true, step);
        }

        // 只取要写序列号的明细行：组件按表体每行的数量逐件给空行，其余行（数量可能很大）不装载。
        internal static string BodySql(StockSnSpec spec, List<StockSnTarget> targets)
        {
            string[] ids = targets.ConvertAll(delegate(StockSnTarget t) { return t.Line.ToString(CultureInfo.InvariantCulture); }).ToArray();
            return "select * from " + spec.BodyView + " where id=? and autoid in (" + string.Join(",", ids) + ")";
        }

        // Init(login, cn, err)，by-ref {0,1,2}。U8 换了登录对象时本次登录不再复用（LoginBack）。
        static object Open(WorkContext ctx, object conn)
        {
            object sn = ComUtil.Create(ProgId);
            if (sn == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 序列号组件未注册");
            }
            object[] args = new object[] { ctx.Session.Login, conn, "" };
            try
            {
                object ret = ComUtil.CallRef(sn, "Init", args, new int[] { 0, 1, 2 });
                string err = Values.Text(args[2]).Trim();
                if (!Values.Flag(ret) || err.Length > 0)
                {
                    StockCall.AddDetail(ctx, "SN Init " + err);
                    throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "初始化序列号组件失败");
                }
                object keep = sn;
                sn = null;
                return keep;
            }
            finally
            {
                CoRows.LoginBack(ctx, ctx.Session.Login, args[0]);
                StockCall.SeenConn(ctx, conn, args, 1);
                ComUtil.Final(sn);
            }
        }

        // Save(cn, 单据类型, 操作, 表头, 表体, 序列号, err, bSelfTran=false)，by-ref {0..7}。操作串实测不影响结果，按 editprop 增删。
        static void Call(StockSnJob job, object conn, object snDom)
        {
            WorkContext ctx = job.Ctx;
            object[] args = new object[] { conn, job.Spec.StType, "add", job.Head, job.Body, snDom, "", false };
            try
            {
                object ret = ComUtil.CallRef(job.Sn, "Save", args, new int[] { 0, 1, 2, 3, 4, 5, 6, 7 });
                string err = Values.Text(args[6]).Trim();
                if (!Values.Flag(ret) || err.Length > 0)
                {
                    StockCall.AddDetail(ctx, "SN Save " + err);
                    throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "U8 拒绝保存序列号");
                }
            }
            finally
            {
                StockCall.SeenConn(ctx, conn, args, 0);
                Release(args, 3, job.Head);
                Release(args, 4, job.Body);
                Release(args, 5, snDom);
            }
        }

        // 删除单据前（StockSnDel）、修改单据前（StockSnEdit）清掉它的序列号：Save_Batch(cn, 短码, "del", 主键, ufts, err, false)，by-ref {0..6}。
        internal static void DropAll(WorkContext ctx, object conn, StockSnSpec spec, int id, string ufts)
        {
            object sn = Open(ctx, conn);
            object[] args = new object[] { conn, spec.StType, "del", id.ToString(CultureInfo.InvariantCulture), ufts, "", false };
            try
            {
                object ret = ComUtil.CallRef(sn, "Save_Batch", args, new int[] { 0, 1, 2, 3, 4, 5, 6 });
                string err = Values.Text(args[5]).Trim();
                if (!Values.Flag(ret) || err.Length > 0)
                {
                    StockCall.AddDetail(ctx, "SN del " + err);
                    throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "U8 删除序列号失败");
                }
            }
            catch (Exception ex)
            {
                // 失败时事务已不在：序列号可能已删掉并提交，回滚不了。调用前读出的层数不作依据，它可能因 ADO 延迟开事务而为 0。
                BridgeException lost = StockCall.LostOf(ex, StockCall.TranGone(conn));
                if (lost == null)
                {
                    throw;
                }
                NoteLost(ctx, conn, ex);
                throw lost;
            }
            finally
            {
                StockCall.SeenConn(ctx, conn, args, 0);
                ComUtil.Final(sn);
            }
            RequireOpen(ctx, conn, "序列号删除");
        }

        // 执行一次先清序列号的修改或删除（StockSnEdit、StockSnDel）。run 失败时已回滚；dropped：原有的序列号已在该事务里清掉。
        internal static void Guard(WorkContext ctx, Func<bool> dropped, Action run)
        {
            try
            {
                run();
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception ex)
            {
                BridgeException lost = LostOf(ex, dropped(), ctx.Item.TranAfter);
                if (lost == null)
                {
                    throw;
                }
                NoteLost(ctx, ctx.Conn, ex);
                throw lost;
            }
        }

        // 序列号清掉之后才失败、回滚前 @@TRANCOUNT（tranAfter）为 0 或读不出：清掉的序列号可能已提交，504；其余为 null，原样抛出。
        internal static BridgeException LostOf(Exception ex, bool dropped, string tranAfter)
        {
            return StockCall.LostOf(ex, dropped && (tranAfter == null || tranAfter == "0"));
        }

        // 清掉序列号之后事务已不在：留说明，幂等键不放行。
        static void NoteLost(WorkContext ctx, object conn, Exception ex)
        {
            CoRows.Note(ctx.Item, "清掉序列号时或之后事务已不在：" + ex.Message);
            IdemMark.SelfCommitted(conn);
        }

        // 回读整张单据每行的序列号个数。
        static void Confirm(object conn, StockSnJob job)
        {
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, "select iVouchsID as k, count(*) as n from "
                + job.Spec.Detail + " where iVouchID=? group by iVouchsID", new object[] { job.Id });
            Dictionary<int, int> have = new Dictionary<int, int>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                have[CoRows.AsId(CoRows.Col(rows[i], "k"))] = CoRows.AsId(CoRows.Col(rows[i], "n"));
            }
            Settled(have, job.Targets);
        }

        // 每行的个数等于要写的个数，其他行没有序列号，否则回滚。have：明细行主键 → 个数。
        internal static void Settled(Dictionary<int, int> have, List<StockSnTarget> targets)
        {
            int left = 0;
            foreach (int count in have.Values)
            {
                left += count;
            }
            foreach (StockSnTarget target in targets)
            {
                int n;
                have.TryGetValue(target.Line, out n);
                if (n != target.Serials.Length)
                {
                    throw new BridgeException(409, "state_mismatch", "序列号保存后回读个数不符（应为 "
                        + target.Serials.Length.ToString(CultureInfo.InvariantCulture) + "，实为 "
                        + n.ToString(CultureInfo.InvariantCulture) + "）").WithField(target.At);
                }
                left -= n;
            }
            if (left != 0)
            {
                throw new BridgeException(409, "state_mismatch", "没有指定序列号的明细行上出现了序列号，单据没有保存");
            }
        }

        internal static void Release(object[] args, int at, object original)
        {
            object seen = args[at];
            if (seen != null && !object.ReferenceEquals(seen, original))
            {
                ComUtil.Final(seen);
                args[at] = original;
            }
        }
    }
}
