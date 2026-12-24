using System;
using System.Collections.Generic;

namespace U8Co
{
    // 组合写入的配置项（config.json 的 composeMaxSteps、composeMaxMs、composeSelfBlockMs）与运行时快照（meta.features.compose 用）。
    internal static class ComposeConfig
    {
        public const string MaxStepsKey = "composeMaxSteps";
        public const string MaxMsKey = "composeMaxMs";
        public const string SelfBlockMsKey = "composeSelfBlockMs";
        public const int DefaultMaxSteps = 10;
        public const int MinSteps = 1;
        public const int MaxStepsCap = 20;
        public const int DefaultMaxMs = 20000;
        public const int MinMs = 1000;
        public const int MaxMsCap = 30000;
        public const int DefaultSelfBlockMs = 3000;
        public const int MinSelfBlockMs = 1000;
        public const int MaxSelfBlockMsCap = 20000;

        static volatile int _maxSteps = DefaultMaxSteps;
        static volatile int _maxMs = DefaultMaxMs;
        static volatile int _selfBlockMs = DefaultSelfBlockMs;

        public static int MaxSteps
        {
            get { return _maxSteps; }
        }

        public static int MaxMs
        {
            get { return _maxMs; }
        }

        public static int SelfBlockMs
        {
            get { return _selfBlockMs; }
        }

        public static void Load(BridgeConfig cfg, Dictionary<string, object> map)
        {
            cfg.ComposeMaxSteps = BridgeConfig.OptionalInt(map, MaxStepsKey, DefaultMaxSteps, MinSteps, MaxStepsCap);
            cfg.ComposeMaxMs = BridgeConfig.OptionalInt(map, MaxMsKey, DefaultMaxMs, MinMs, MaxMsCap);
            cfg.ComposeSelfBlockMs = BridgeConfig.OptionalInt(
                map, SelfBlockMsKey, DefaultSelfBlockMs, MinSelfBlockMs, MaxSelfBlockMsCap);
        }

        public static void Configure(BridgeConfig cfg)
        {
            _maxSteps = cfg == null ? DefaultMaxSteps : cfg.ComposeMaxSteps;
            _maxMs = cfg == null ? DefaultMaxMs : cfg.ComposeMaxMs;
            _selfBlockMs = cfg == null ? DefaultSelfBlockMs : cfg.ComposeSelfBlockMs;
        }

        public static string Describe(BridgeConfig cfg)
        {
            int steps = cfg == null ? DefaultMaxSteps : cfg.ComposeMaxSteps;
            int ms = cfg == null ? DefaultMaxMs : cfg.ComposeMaxMs;
            int sb = cfg == null ? DefaultSelfBlockMs : cfg.ComposeSelfBlockMs;
            return "compose（组合写入上限）: composeMaxSteps=" + steps.ToString()
                + "（1–20），composeMaxMs=" + ms.ToString() + "（1000–30000 毫秒），composeSelfBlockMs="
                + sb.ToString() + "（1000–20000 毫秒）";
        }
    }

    // 组合请求里解析出的一步。无引用的步骤在入队前已经用单路由解析器建好 Item；带引用的步骤在运行时替换引用后再解析。
    internal sealed class ComposeStep
    {
        public int Index;
        public string ShortPath;
        public string FullPath;
        public string As;
        public bool IsTestStep;
        public bool HasRefs;
        public Dictionary<string, object> RawBody;
        public WorkItem Item;
        public WriteRequestInfo PreInfo;
        public string[] StaticLocks;
    }

    // 组合写入任务（WorkItem.Compose）的完整计划。PasswordEnc 仅用于在运行时为带引用的步骤复用单路由解析，任务结束即清除。
    internal sealed class ComposePlan
    {
        public readonly List<ComposeStep> Steps = new List<ComposeStep>();
        public string[] UnionLocks = new string[0];
        public string PasswordEnc;

        public void ClearSecret()
        {
            PasswordEnc = null;
        }
    }

    // 组合写入各步骤写入策略 / 只读例外的合并状态（取 AND）与入队后复核入口。
    internal sealed class ComposeGateMerge
    {
        public string Policy = "";
        public string ReadOnlyMatch = "";

        // 被拒步骤的判定记为整笔的判定（审计）；只读判定本身拒绝时不保留之前步骤的命中种类。
        public void Refuse(string stepPolicy, string stepMatch)
        {
            if (!string.IsNullOrEmpty(stepPolicy))
            {
                Policy = stepPolicy;
            }
            if (stepPolicy == ReadOnlyGate.Code)
            {
                ReadOnlyMatch = "";
            }
            else if (!string.IsNullOrEmpty(stepMatch) && string.IsNullOrEmpty(ReadOnlyMatch))
            {
                ReadOnlyMatch = stepMatch;
            }
        }

        public void Merge(string stepPolicy, string stepMatch)
        {
            if (stepPolicy == ReadOnlyGate.ExceptionCode)
            {
                Policy = ReadOnlyGate.ExceptionCode;
            }
            else if (string.IsNullOrEmpty(Policy) && !string.IsNullOrEmpty(stepPolicy))
            {
                Policy = stepPolicy;
            }
            if (!string.IsNullOrEmpty(stepMatch) && string.IsNullOrEmpty(ReadOnlyMatch))
            {
                ReadOnlyMatch = stepMatch;
            }
        }

        // STA 入队后（WorkRun.RequireAccount → WriteClassGate.Post）：对每一步做入队后只读例外与写入策略复核（AND）。
        public static void PostGate(WorkItem outer)
        {
            if (outer == null || outer.Compose == null)
            {
                return;
            }
            ComposeGateMerge gate = new ComposeGateMerge();
            try
            {
                for (int i = 0; i < outer.Compose.Steps.Count; i++)
                {
                    PostGateStep(outer, outer.Compose.Steps[i], gate);
                }
            }
            finally
            {
                outer.Policy = gate.Policy;
                outer.ReadOnlyMatch = gate.ReadOnlyMatch;
            }
        }

        static void PostGateStep(WorkItem outer, ComposeStep step, ComposeGateMerge gate)
        {
            try
            {
                if (step.IsTestStep)
                {
                    ComposeTestSteps.PreCheck(outer.Config, outer.Acc, step.ShortPath, step.RawBody);
                    return;
                }
                WorkItem target = step.Item ?? SyntheticStepItem(outer, step);
                try
                {
                    WriteClassGate.Post(target);
                }
                catch (BridgeException)
                {
                    gate.Refuse(target.Policy, target.ReadOnlyMatch);
                    throw;
                }
                gate.Merge(target.Policy, target.ReadOnlyMatch);
            }
            catch (BridgeException ex)
            {
                throw ex.WithCompose(step.Index, step.ShortPath, null);
            }
        }

        static WorkItem SyntheticStepItem(WorkItem outer, ComposeStep step)
        {
            WorkItem item = new WorkItem();
            item.Config = outer.Config;
            item.Acc = outer.Acc;
            item.Year = outer.Year;
            item.Operator = outer.Operator;
            item.Date = outer.Date;
            item.Path = step.FullPath;
            item.Route = step.FullPath;
            item.Caller = outer.Caller;
            item.Trust = outer.Trust;
            item.DryRun = outer.DryRun;
            item.Body = ComposeRef.StripForGate(step.RawBody);
            item.WriteInfo = step.PreInfo;
            return item;
        }
    }

    // 组合写入在 STA 写线程上的环境状态（唯一属主）。非组合请求时 Active 为 false，所有钩子都是空操作。
    internal sealed class ComposeSession
    {
        public object Conn;
        public bool SeenTran;
        public string TranId;
        public bool StepCommitted;
        public bool StepRolledBack;
        public bool Doomed;
        public bool TouchedSelfCommit;
        public bool TranLost;
    }

    // 组合会话在 SQL Server 里的身份快照：SPID、会话 login_time（防 SPID 复用）、本机 host_name 与哨兵 transaction_id。
    internal sealed class ComposeSessionInfo
    {
        public int Spid;
        public string LoginTime;
        public string HostName;
        public string TranId;
    }

    // 组合写入的环境事务钩子：由 CoTrans、WorkContext.OpenFresh、AdoXml.Close、IdemMark、DryRun 统一查询。
    internal static class Compose
    {
        const string ForceOpenSql =
            "IF OBJECT_ID('tempdb..#u8co_compose_tx') IS NOT NULL DROP TABLE #u8co_compose_tx; "
            + "CREATE TABLE #u8co_compose_tx(x int)";
        const string TranIdSql =
            "SELECT CONVERT(varchar(30), transaction_id) AS tid FROM sys.dm_tran_current_transaction";
        static readonly string SessionInfoSql =
            "SELECT @@SPID AS spid, " + LoginTimeExpr("s") + " AS login_time, "
            + "ISNULL(s.host_name, N'') AS host_name FROM sys.dm_exec_sessions s WHERE s.session_id = @@SPID";

        // 组合会话 login_time 转换表达式唯一属主（供 SessionInfoSql、ComposeWatchSql 共用）。
        internal static string LoginTimeExpr(string alias)
        {
            string prefix = string.IsNullOrEmpty(alias) ? "" : alias + ".";
            return "CONVERT(varchar(30), " + prefix + "login_time, 121)";
        }

        [ThreadStatic]
        static ComposeSession _cur;

        // 自检用：代替查 @@TRANCOUNT、transaction_id、@@SPID、会话身份与强制开事务语句。用完设回 null。
        internal static Func<object, int> TranCountHook;
        internal static Func<object, string> TranIdHook;
        internal static Func<object, int> SpidHook;
        internal static Func<object, ComposeSessionInfo> SessionInfoHook;
        internal static Action<object> ForceOpenHook;

        public static bool Active
        {
            get { return _cur != null; }
        }

        internal static ComposeSession Current
        {
            get { return _cur; }
        }

        public static ComposeSession Begin(object conn)
        {
            return Begin(conn, null);
        }

        public static ComposeSession Begin(object conn, string tranId)
        {
            ComposeSession s = new ComposeSession();
            s.Conn = conn;
            s.SeenTran = true;
            s.TranId = tranId ?? "";
            _cur = s;
            return s;
        }

        public static void End()
        {
            _cur = null;
        }

        public static void StartStep()
        {
            ComposeSession s = _cur;
            if (s == null)
            {
                return;
            }
            s.StepCommitted = false;
            s.StepRolledBack = false;
        }

        // IdemMark.Touched 在组合激活时调用：步骤触及自提交路径，必须作废本组合并保留幂等键。
        public static void MarkSelfCommit()
        {
            ComposeSession s = _cur;
            if (s == null)
            {
                return;
            }
            s.Doomed = true;
            s.TouchedSelfCommit = true;
        }

        // 本连接就是外层组合事务的请求连接：OpenFresh 返回它、AdoXml.Close 跳过它、CoTrans.LockWait 跳过它。
        public static object SharedConn()
        {
            ComposeSession s = _cur;
            return s == null ? null : s.Conn;
        }

        public static bool IsSharedConn(object conn)
        {
            ComposeSession s = _cur;
            return s != null && conn != null && object.ReferenceEquals(s.Conn, conn);
        }

        // CoTrans.Begin：组合激活时不再开嵌套事务，也不重复调 DryRun.BeforeBegin。
        public static bool OnBegin(object conn)
        {
            return _cur != null;
        }

        // CoTrans.Commit / CommitSeen：组合激活时不提交、不写幂等台账；记下步骤到达提交点，
        // 若事务已归零或 transaction_id 已变化则标 claimed 并抛 504。
        public static bool OnCommit(object conn)
        {
            ComposeSession s = _cur;
            if (s == null)
            {
                return false;
            }
            s.StepCommitted = true;
            int tc = ReadTranCount(conn);
            if (tc != 1 || !TranIdMatches(conn, s))
            {
                s.TranLost = true;
                if (tc == 0)
                {
                    IdemMark.ClaimLost(conn);
                }
                throw new BridgeException(504, "outcome_unknown", "组合步骤执行期间事务已断开或变化，U8 组件可能已自行提交，结果未知");
            }
            s.SeenTran = true;
            return true;
        }

        // CoTrans.Rollback：组合激活时不直接回滚连接，而是标记事务已作废，交由组合引擎统一回滚。
        public static bool OnRollback(object conn)
        {
            ComposeSession s = _cur;
            if (s == null)
            {
                return false;
            }
            s.StepRolledBack = true;
            s.Doomed = true;
            return true;
        }

        // 外层 CoTrans.Begin 之后立刻执行一条 DDL 强制开启 SQL 事务（消除 ADO 延迟开事务盲区）。
        internal static void ForceOpenTran(object conn)
        {
            Action<object> hook = ForceOpenHook;
            if (hook != null)
            {
                hook(conn);
                return;
            }
            object rs = null;
            try
            {
                rs = ComUtil.Call(conn, "Execute", new object[] { ForceOpenSql });
            }
            finally
            {
                ComUtil.Final(rs);
            }
        }

        // 要求 @@TRANCOUNT 严格为 1 且 transaction_id 未变化；归零或 >= 2（残留嵌套事务）一律视为失守。
        internal static bool IsTranIntact(object conn, ComposeSession s)
        {
            return ReadTranCount(conn) == 1 && TranIdMatches(conn, s);
        }

        static bool TranIdMatches(object conn, ComposeSession s)
        {
            if (s == null || string.IsNullOrEmpty(s.TranId))
            {
                return true;
            }
            return string.Equals(ReadTranId(conn), s.TranId, StringComparison.Ordinal);
        }

        internal static int ReadTranCount(object conn)
        {
            Func<object, int> hook = TranCountHook;
            if (hook != null)
            {
                return hook(conn);
            }
            return AdoXml.QueryInt(conn, "SELECT @@TRANCOUNT");
        }

        internal static string ReadTranId(object conn)
        {
            Func<object, string> hook = TranIdHook;
            if (hook != null)
            {
                return hook(conn) ?? "";
            }
            string text = Rows.Scalar(conn, TranIdSql, new object[0]);
            return text == null ? "" : text.Trim();
        }

        internal static int ReadSpid(object conn)
        {
            Func<object, int> hook = SpidHook;
            if (hook != null)
            {
                return hook(conn);
            }
            return AdoXml.QueryInt(conn, "SELECT @@SPID");
        }

        internal static ComposeSessionInfo ReadSessionInfo(object conn)
        {
            Func<object, ComposeSessionInfo> hook = SessionInfoHook;
            if (hook != null)
            {
                return hook(conn);
            }
            Func<object, int> spidHook = SpidHook;
            if (spidHook != null)
            {
                int spid = spidHook(conn);
                if (spid <= 0)
                {
                    return null;
                }
                ComposeSessionInfo stub = new ComposeSessionInfo();
                stub.Spid = spid;
                stub.LoginTime = "2026-12-14 00:00:00.000";
                stub.HostName = Environment.MachineName ?? "";
                return stub;
            }
            Dictionary<string, object> row = Rows.One(conn, SessionInfoSql, new object[0]);
            return ParseSessionInfo(row);
        }

        static ComposeSessionInfo ParseSessionInfo(Dictionary<string, object> row)
        {
            if (row == null)
            {
                return null;
            }
            int spid = CoRows.AsId(Requests.Field(row, "spid"));
            string login = (Requests.Field(row, "login_time") as string ?? "").Trim();
            string host = (Requests.Field(row, "host_name") as string ?? "").Trim();
            if (spid <= 0 || login.Length == 0 || host.Length == 0)
            {
                return null;
            }
            ComposeSessionInfo info = new ComposeSessionInfo();
            info.Spid = spid;
            info.LoginTime = login;
            info.HostName = host;
            return info;
        }
    }
}
