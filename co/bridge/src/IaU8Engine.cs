using System;
using System.Collections.Generic;

namespace U8Co
{
    // 待暂存到 IA_AutoAccountVouch 的单据行（纯数据结构，--selftest 共用）。
    internal sealed class IaStageLine
    {
        public int Id;
        public string VouType;
        public string Wh;
        public string Inv;
        public string Batch;
        public bool HasPrice;
        public bool IsOut;
        public bool DirectSupply;
    }

    // 去重后的待暂存单据表头键（IA_AutoAccountVouch.IDUN / cVouTypeUN）。
    internal sealed class IaStageHeader
    {
        public int Id;
        public string VouType;
        public int Lines;
    }

    // ca_tmpresult2 解析结果：阻断错误（ErrLevel<=1）、告警（ErrLevel>1）与只进审计的原文摘要。
    internal sealed class IaTmpParsed
    {
        public string Error;
        public readonly List<string> Warnings = new List<string>();
        public string AuditRaw = "";
    }

    // 非五项设置存货核算组件的执行结果：诊断计数与非阻断告警（ErrLevel>1）。
    internal sealed class IaEngineOut
    {
        public Dictionary<string, object> Counts;
        public List<string> Warnings;
    }

    // 非五项核算设置的存货核算前向路径（ia/post action=post 与 ia/period_end action=run）：
    // - ia/post：预演在只读预检（选项、期间状态、无成本存货、共享表为空）之后停在 U8IAAutoAcc 之前（validate 模式，零写入）；
    //   正式执行在调用前补写幂等 claimed 行、校验 IA_AutoAccountVouch / ca_tmpresult2 为空，在 try 内暂存本请求表头并调用
    //   U8IAAutoAcc.clsCostCalculate（bPerdeal=false, bOnlyCheck=false, bCheckMutex=true），成功后记 nonatomic，finally 只删本请求队列键并整表清理 ca_tmpresult2。
    // - ia/period_end：绝不代为记账；本月仍有已审核未记账行时 409（50043）；预演做只读预检停在 U8IARollup 之前（validate 模式，零写入）；
    //   正式执行调用 U8IARollup.clsCostCalculate，调用前补写 claimed、成功后记 nonatomic。
    internal static class IaU8Engine
    {
        public const string AutoAccProgId = "U8IAAutoAcc.clsCostCalculate";
        public const string RollupProgId = "U8IARollup.clsCostCalculate";
        public const string MutexBusyText = "存货核算存在并发互斥操作，请稍后重试";
        const int AccMonthBegin = 1;

        const string CountSql = "SELECT"
            + " (SELECT COUNT(*) FROM IA_Subsidiary WHERE iYear=? AND iMonth=?) sub,"
            + " (SELECT COUNT(*) FROM IA_Summary WHERE iYear=? AND iMonth=?) sm,"
            + " (SELECT COUNT(*) FROM IA_Summary WHERE iYear=? AND iMonth=? AND ISNULL(iPeriod,0)=1) p1,"
            + " (SELECT COUNT(*) FROM IA_ValuationAss WHERE (dIKeepDate>=CONVERT(date,?,23) AND dIKeepDate<CONVERT(date,?,23))"
            + "   OR (dOKeepDate>=CONVERT(date,?,23) AND dOKeepDate<CONVERT(date,?,23))) va";

        public static IaEngineOut Run(WorkContext ctx, IaAsk ask)
        {
            if (ctx.Session == null || ctx.Session.Login == null)
            {
                throw new BridgeException(500, "internal", "存货核算组件需要有效的 U8 登录会话");
            }
            string accounter = IaRun.Accounter(ctx);
            Dictionary<string, object> opts = IaU8Stage.PreCheck(ctx.Conn, ask);
            bool includeSale = string.Equals(CoRows.Col(opts, "st").Trim(), "发出商品", StringComparison.Ordinal);
            List<IaStageLine> lines = IaU8Stage.LoadUnposted(
                ctx.Conn, ask.Year, ask.Period, CoRows.Col(opts, "fd").Trim(), includeSale);
            return ask.PeriodEnd
                ? RunPeriodEnd(ctx, ask, accounter, lines, opts)
                : RunPost(ctx, ask, accounter, lines, opts);
        }

        static IaEngineOut RunPost(
            WorkContext ctx, IaAsk ask, string accounter, List<IaStageLine> lines, Dictionary<string, object> opts)
        {
            if (IaU8Stage.HasDirectSupply(lines))
            {
                throw IaRun.Refusal(50060, "direct-supply material issues (直接供应) not supported yet", null);
            }
            bool includeSale = string.Equals(CoRows.Col(opts, "st").Trim(), "发出商品", StringComparison.Ordinal);
            HashSet<string> skipKeys;
            List<Dictionary<string, object>> uncosted = IaU8Stage.FindUncosted(
                ctx.Conn, ask.Year, ask.Period, lines, opts, out skipKeys);
            if (uncosted.Count > 0 && ask.OnUncosted == IaReq.Refuse)
            {
                throw IaRun.Refusal(50061, "outgoing cost undetermined", uncosted);
            }
            int stagedLines;
            List<IaStageHeader> headers = IaU8Stage.SelectHeaders(
                lines, ask.OnUncosted == IaReq.Skip ? skipKeys : null, out stagedLines);
            if (headers.Count == 0)
            {
                Dictionary<string, object> empty = ReadCounts(ctx.Conn, ask.Year, ask.Period, 0, "u8_com");
                if (DryRun.Active)
                {
                    IaU8Stage.RequireEmptyQueue(ctx.Conn);
                    IaU8Stage.RequireEmptyTmp(ctx.Conn);
                    StopDry(ctx, ask, empty, 0, AutoAccProgId + ".Calculate");
                }
                return Result(empty, null);
            }
            return CallAutoAcc(ctx, ask, accounter, headers, stagedLines, includeSale);
        }

        static IaEngineOut RunPeriodEnd(
            WorkContext ctx, IaAsk ask, string accounter, List<IaStageLine> lines, Dictionary<string, object> opts)
        {
            if (lines.Count > 0)
            {
                throw IaRun.Refusal(50043, "unposted verified costing lines: " + PeriodGate.N(lines.Count), null);
            }
            int unaudited = IaU8Stage.CountUnaudited(ctx.Conn, ask.Year, ask.Period, opts);
            if (unaudited > 0)
            {
                throw IaRun.Refusal(50044, "bcheckedpribooking: unaudited costing lines: " + PeriodGate.N(unaudited), null);
            }
            if (!IaU8Stage.HasPeriodData(ctx.Conn, ask.Year, ask.Period))
            {
                throw IaRun.Refusal(50021, "no IA data for this month", null);
            }
            IaU8Stage.RequireEmptyTmp(ctx.Conn);
            if (DryRun.Active)
            {
                Dictionary<string, object> snap = ReadCounts(ctx.Conn, ask.Year, ask.Period, 0, "u8_rollup");
                StopDry(ctx, ask, snap, 0, RollupProgId + ".Calculate");
            }
            return CallRollup(ctx, ask, accounter);
        }

        static IaEngineOut CallAutoAcc(
            WorkContext ctx, IaAsk ask, string accounter, List<IaStageHeader> headers, int stagedLines, bool includeSale)
        {
            int seconds = RequireBudget(ctx);
            IaU8Stage.RequireEmptyQueue(ctx.Conn);
            IaU8Stage.RequireEmptyTmp(ctx.Conn);
            if (DryRun.Active)
            {
                Dictionary<string, object> snap = ReadCounts(ctx.Conn, ask.Year, ask.Period, stagedLines, "u8_com");
                StopDry(ctx, ask, snap, headers.Count, AutoAccProgId + ".Calculate");
            }
            IdemMark.ClaimSelfCommit(ctx.Conn);
            object autoacc = null;
            List<IaStageHeader> staged = new List<IaStageHeader>();
            bool ownsTmp = false;
            bool ok = false;
            try
            {
                ownsTmp = true;
                IaU8Stage.SyncUnAccount(ctx.Conn, includeSale);
                IaU8Stage.StageHeaders(ctx.Conn, headers, staged);
                ctx.DropLogin();
                autoacc = CreateOrThrow(AutoAccProgId);
                Watchdog.Extend(IaReq.WatchTicks(seconds));
                InitAutoAcc(autoacc, ctx, ask, accounter);
                string mutexErr;
                bool ret = ExecAutoAcc(autoacc, out mutexErr);
                IdemMark.Touched();
                IaTmpParsed parsed = CheckResult(ctx, ask, ret, mutexErr, "u8_com", stagedLines);
                VerifyDrained(ctx.Conn, ask, staged, stagedLines);
                IdemMark.SelfCommitted(ctx.Conn);
                ok = true;
                return Result(ReadCounts(ctx.Conn, ask.Year, ask.Period, stagedLines, "u8_com"), parsed.Warnings);
            }
            finally
            {
                Watchdog.Restore();
                ComUtil.Final(autoacc);
                if (staged.Count > 0 && !ok)
                {
                    IaU8Stage.ClearHeaders(ctx.Conn, staged);
                }
                if (ownsTmp && !ok)
                {
                    IaU8Stage.ClearTmpResult(ctx.Conn);
                }
            }
        }

        static IaEngineOut CallRollup(WorkContext ctx, IaAsk ask, string accounter)
        {
            int seconds = RequireBudget(ctx);
            IdemMark.ClaimSelfCommit(ctx.Conn);
            object rollup = null;
            bool ownsTmp = false;
            try
            {
                ownsTmp = true;
                ctx.DropLogin();
                rollup = CreateOrThrow(RollupProgId);
                Watchdog.Extend(IaReq.WatchTicks(seconds));
                InitRollup(rollup, ctx, ask, accounter);
                string mutexErr;
                bool ret = ExecRollup(rollup, out mutexErr);
                IdemMark.Touched();
                IaTmpParsed parsed = CheckResult(ctx, ask, ret, mutexErr, "u8_rollup", 0);
                IdemMark.SelfCommitted(ctx.Conn);
                return Result(ReadCounts(ctx.Conn, ask.Year, ask.Period, 0, "u8_rollup"), parsed.Warnings);
            }
            finally
            {
                Watchdog.Restore();
                ComUtil.Final(rollup);
                if (ownsTmp)
                {
                    IaU8Stage.ClearTmpResult(ctx.Conn);
                }
            }
        }

        static void InitAutoAcc(object autoacc, WorkContext ctx, IaAsk ask, string accounter)
        {
            string first = PeriodCloseChecks.Day(ask.Year, ask.Period);
            string last = PeriodStock.LastDay(ask.Year, ask.Period);
            object[] args = new object[]
            {
                ctx.Session.Login, (short)ask.Period, ctx.Conn, first, last, (byte)AccMonthBegin, accounter, last
            };
            ComUtil.CallRef(autoacc, "Initialize", args, new int[] { 0, 1, 2, 3, 4, 5 });
        }

        static bool ExecAutoAcc(object autoacc, out string mutexErr)
        {
            // bPerdeal=false（只记账），bOnlyCheck=false（预演已在调用前停下），bCheckMutex=true（启用 U8 并发互斥检查）。
            object[] args = new object[] { false, false, true, "", "", true };
            object ret = ComUtil.CallRef(autoacc, "Calculate", args, new int[] { 3 });
            mutexErr = Values.Text(args[3]).Trim();
            return Values.Flag(ret);
        }

        static void InitRollup(object rollup, WorkContext ctx, IaAsk ask, string accounter)
        {
            string first = PeriodCloseChecks.Day(ask.Year, ask.Period);
            string last = PeriodStock.LastDay(ask.Year, ask.Period);
            string connStr = AdoXml.ConnectionString(ctx.Session.Login, ctx.Config);
            object[] args = new object[]
            {
                ctx.Session.Login, (short)ask.Period, connStr, first, last, (byte)AccMonthBegin, "", accounter, last
            };
            ComUtil.CallRef(rollup, "Initialize", args, new int[] { 0, 1, 3, 4, 5 });
        }

        static bool ExecRollup(object rollup, out string mutexErr)
        {
            object[] args = new object[] { true, false, true, "" };
            object ret = ComUtil.CallRef(rollup, "Calculate", args, new int[] { 3 });
            mutexErr = Values.Text(args[3]).Trim();
            return Values.Flag(ret);
        }

        static IaTmpParsed CheckResult(
            WorkContext ctx, IaAsk ask, bool ret, string mutexErr, string engine, int stagedLines)
        {
            string progId = engine == "u8_rollup" ? RollupProgId : AutoAccProgId;
            IaTmpParsed parsed = IaU8Stage.ReadAndClearTmp(ctx.Conn);
            if (parsed.AuditRaw.Length > 0)
            {
                CoRows.Note(ctx.Item, "IA tmpresult: " + parsed.AuditRaw);
            }
            if ((mutexErr ?? "").Trim().Length > 0)
            {
                CoRows.Note(ctx.Item, "IA mutex: " + mutexErr.Trim());
            }
            string message = CombineError(parsed.Error, mutexErr, ret, progId);
            if (message != null)
            {
                BridgeException ex = new BridgeException(409, "u8_rejected", "U8 拒绝：" + message);
                if (!DryRun.Active)
                {
                    Dictionary<string, object> detail = new Dictionary<string, object>();
                    detail["counts"] = ReadCounts(ctx.Conn, ask.Year, ask.Period, stagedLines, engine);
                    ex.WithDetail(detail);
                }
                throw ex;
            }
            return parsed;
        }

        // 组合 ca_tmpresult2、互斥错误与返回值（互斥原文只进审计，响应返回固定文案），无错返回 null。纯函数，--selftest 用。
        internal static string CombineError(string tmpErr, string mutexErr, bool ret, string progId)
        {
            string m = (mutexErr ?? "").Trim().Length > 0 ? MutexBusyText : "";
            string t = (tmpErr ?? "").Trim();
            if (t.Length > 0 && m.Length > 0)
            {
                return t + "；" + m;
            }
            if (t.Length > 0)
            {
                return t;
            }
            if (m.Length > 0)
            {
                return m;
            }
            return ret ? null : progId + " 返回失败";
        }

        static void VerifyDrained(object conn, IaAsk ask, List<IaStageHeader> staged, int stagedLines)
        {
            int left = IaU8Stage.RemainingHeaders(conn, staged);
            if (left > 0)
            {
                IaU8Stage.ClearHeaders(conn, staged);
                staged.Clear();
                Dictionary<string, object> detail = new Dictionary<string, object>();
                detail["counts"] = ReadCounts(conn, ask.Year, ask.Period, stagedLines, "u8_com");
                detail["remaining_vouchers"] = left;
                throw new BridgeException(409, "u8_rejected",
                    "U8 拒绝：存货核算组件未完成全部单据记账（剩余 " + PeriodGate.N(left) + " 张未处理），请检查单据状态与核算选项")
                    .WithDetail(detail);
            }
        }

        static Dictionary<string, object> ReadCounts(object conn, int year, int period, int stagedLines, string engine)
        {
            string from = PeriodCloseChecks.Day(year, period);
            string to = PeriodCloseChecks.NextDay(year, period);
            Dictionary<string, object> row = Rows.One(
                conn, CountSql, new object[] { year, period, year, period, year, period, from, to, from, to });
            Dictionary<string, object> counts = new Dictionary<string, object>();
            counts["area"] = (long)stagedLines;
            counts["subsidiary_month"] = (long)GlSql.Int(row, "sub");
            counts["summary_month"] = (long)GlSql.Int(row, "sm");
            counts["summary_iPeriod1"] = (long)GlSql.Int(row, "p1");
            long va = GlSql.Int(row, "va");
            if (va > 0)
            {
                counts["valuation_ass"] = va;
            }
            counts["engine"] = engine;
            return counts;
        }

        static void StopDry(WorkContext ctx, IaAsk ask, Dictionary<string, object> counts, int stagedVouchers, string what)
        {
            string engine = counts != null && counts.ContainsKey("engine") ? Convert.ToString(counts["engine"]) : "u8_com";
            DryRun.Set("action", ask.ActionText());
            DryRun.Set("engine", engine);
            DryRun.Set("staged_vouchers", stagedVouchers);
            DryRun.Set("counts", counts);
            string note = IaRun.Nothing(ask, counts);
            if (note != null)
            {
                DryRun.Set("message", note);
            }
            DryRun.Stop(ctx, what);
        }

        internal static Dictionary<string, object> AttachWarnings(Dictionary<string, object> body, IaEngineOut res)
        {
            if (body != null && res != null && res.Warnings != null && res.Warnings.Count > 0)
            {
                body["warnings"] = new List<string>(res.Warnings);
            }
            return body;
        }

        static IaEngineOut Result(Dictionary<string, object> counts, List<string> warnings)
        {
            IaEngineOut res = new IaEngineOut();
            res.Counts = counts;
            res.Warnings = warnings;
            return res;
        }

        static int RequireBudget(WorkContext ctx)
        {
            int seconds = IaReq.ScriptSeconds(ctx.Item);
            if (seconds == 0)
            {
                throw new BridgeException(409, "state_mismatch", "本次请求剩余时间不足以执行存货核算组件，请稍后重试");
            }
            return seconds;
        }

        static object CreateOrThrow(string progId)
        {
            object obj = ComUtil.Create(progId);
            if (obj == null)
            {
                throw new BridgeException(503, "com_unavailable", "组件无法创建 " + progId);
            }
            return obj;
        }
    }
}
