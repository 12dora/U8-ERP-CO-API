using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一次带幂等键的写请求在写线程上的台账状态（[ThreadStatic]，IdemMark.Run 设、结束清）。
    internal sealed class IdemMarkState
    {
        public string Caller;
        public string Acc;
        public string Key;
        public string Route;
        public string BodySha;
        // 写入在桥的事务里（AtomicRoute）：台账行随提交一起写（CoTrans → AtCommit）。
        public bool Atomic;
        // 本请求插了 claimed 行（自提交路由执行前，或事务被 U8 结束时）；确定没有执行时放掉。
        public bool Claimed;
        // 执行前台账里已有这个键的行（以前的请求留下的）：不属于本请求，不放掉。
        public bool HadRow;
        // 本请求已写过 executed / nonatomic 行。
        public bool Wrote;
        // 写台账失败或撞上封存，已回滚：CatchTran 不再按「事务不见了」记 claimed。
        public bool Aborted;
        // 本请求经 CoTrans 提交过几次（预演除外）。提交过就不再是「提交之前的拒绝」：claimed 不放掉；
        // 原子路由提交了不止一次且最后不是成功时，executed 改回 claimed。
        public int Commits;
        // CatchTran 发现事务被 U8 结束了（提交还是回滚不知道）：claimed 不放掉。
        public bool Lost;
        // 自提交路由的多步写入（复制凭证的每一份、经 U8 应用服务的每个总账期间、存货核算的每张凭证）已有几步在 U8 提交
        // （IdemMark.Touched）。不经 CoTrans，Commits 数不到；之后哪一步再报 4xx 也不能当成「提交之前的拒绝」。
        public int SelfCommits;
        public string DocKind;
        public string DocId;
        public string DocCode;
    }

    // 幂等台账的写入（判定「键 K 执行过没有」）。状态：
    // executed  — 和 U8 单据在同一个事务里提交（原子）；
    // nonatomic — U8 自己提交、或请求成功但没有经过桥的事务：执行过，但不是原子证明；
    // claimed   — 自提交路由执行前占的行（结果不明时留下，status 报 indeterminate）；
    // fenced    — idempotency/status 判定没有执行后封存：之后带这个键的请求一律 409 key_fenced，不执行。
    // 只对带键、非预演的写请求生效；台账关闭（idemLedger 为空串）时什么都不做。
    internal static partial class IdemMark
    {
        public const string Executed = "executed";
        public const string NonAtomic = "nonatomic";
        public const string ClaimedState = "claimed";
        public const string Fenced = "fenced";

        [ThreadStatic]
        static IdemMarkState _cur;

        internal static IdemMarkState Current
        {
            get { return _cur; }
        }

        // 写线程的处理入口（StaExec.Write）：包住 DryRunRun.Run。执行前查封存（自提交路由另占 claimed 行），执行后按结果收尾。
        public static ApiResult Run(WorkContext ctx)
        {
            if (!Applies(ctx == null ? null : ctx.Item))
            {
                return DryRunRun.Run(ctx);
            }
            // 连接按需打开（LazyConn）：打不开时在 Start / After 的异常处理里，按台账不可用报，不当成结果未知。
            LazyConn conn = new LazyConn(ctx);
            IdemMarkState s = Start(conn, ctx.Item);
            try
            {
                ApiResult result = DryRunRun.Run(ctx);
                After(conn, s, result == null ? 500 : result.Status, result == null ? "internal" : result.Code,
                    result == null ? null : result.Body, IsRolledBack(result));
                return result;
            }
            catch (BridgeException ex)
            {
                After(conn, s, ex.Status, ex.Code, null, IsRolledBack(ex));
                throw;
            }
            catch (Exception)
            {
                After(conn, s, 500, "internal", null, false);
                throw;
            }
            finally
            {
                End();
            }
        }

        static bool IsRolledBack(ApiResult result)
        {
            return result != null && result.RolledBack;
        }

        static bool IsRolledBack(BridgeException ex)
        {
            return ex != null && ex.RolledBack.HasValue && ex.RolledBack.Value;
        }

        // 每个请求结束都清掉（写线程会被下一个任务复用）。
        internal static void End()
        {
            _cur = null;
        }

        internal static bool Applies(WorkItem item)
        {
            return item != null && item.Idem != null && !item.DryRun && !DryRun.Active && IdemLedger.Enabled;
        }

        // 执行之前：建库（首次）、查封存；自提交路由插 claimed。台账不可用时 503，不执行（记审计事件，不含键以外的业务内容）。
        internal static IdemMarkState Start(object lazy, WorkItem item)
        {
            IdemMarkState s = NewState(item);
            IIdemLedger store = IdemLedger.Store;
            try
            {
                object conn = LazyConn.Of(lazy);
                IdemLedger.Ensure(conn);
                IdemMarkRow before = store.Find(conn, s.Caller, s.Acc, s.Key);
                if (before != null && before.State == Fenced)
                {
                    throw FencedError();
                }
                s.HadRow = before != null;
                if (!s.Atomic && before == null)
                {
                    string got = store.Put(conn, Row(s, ClaimedState));
                    if (got == Fenced)
                    {
                        throw FencedError();
                    }
                    s.Claimed = got == ClaimedState;
                }
            }
            catch (BridgeException ex)
            {
                if (ex.Code == "key_fenced")
                {
                    throw;
                }
                Note(s, "idem_ledger_unavailable", ex);
                throw Unavailable();
            }
            catch (Exception ex)
            {
                Note(s, "idem_ledger_unavailable", ex);
                throw Unavailable();
            }
            _cur = s;
            return s;
        }

        static IdemMarkState NewState(WorkItem item)
        {
            IdemMarkState s = new IdemMarkState();
            s.Caller = item.Idem.Caller ?? IdemReq.DirectCaller;
            s.Acc = item.Acc ?? "";
            s.Key = item.Idem.Key;
            s.Route = item.Path ?? "";
            s.BodySha = item.Idem.BodySha;
            s.Atomic = AtomicRoute(item);
            s.DocKind = KindOf(item);
            // 生单时 Id 是来源单据，不是新单：新单主键等处理函数登记（DocMark.Created → Result）。
            bool own = item.HasId && item.Id > 0 && !s.Route.EndsWith("/generate", StringComparison.Ordinal);
            s.DocId = own ? item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            return s;
        }

        // 预演登记为 validate / plan、实际是桥的一个事务的路由：受控 SQL（ArcCustomerRow.Transact）预演在写入前停、
        // 真写照常经 CoTrans 提交；自动核销（ArapAutoWriteoff.Tran）的预演是自己的试算，真写是一个 CoTrans 事务。
        static readonly string[] OneTran = new string[]
        {
            "/u8co/v1/vouchers/head_fix", "/u8co/v1/vouchers/so_defines", "/u8co/v1/vouchers/tax_fix",
            Requests.WriteoffAutoPath
        };

        // 写入在桥的事务里（台账行能随 U8 单据一起提交）：
        // 预演模式表登记为 rollback 的组合，两条旧版审核路由（SalesVerify 自己 BeginTrans），上面 OneTran 的路由，
        // 客户档案专用路由（ArcCustomerOps）；但不含 ServiceCommits 的（预演走 SQL、真写经 U8 应用服务自行提交）。
        // 其余（validate：EAI、凭证导入、U8API、U8 应用服务等自提交；表里没有的组合、以后新加的路由）一律按自提交处理（先占 claimed）。
        internal static bool AtomicRoute(WorkItem item)
        {
            string path = item.Path ?? "";
            if (ServiceCommits(path))
            {
                return false;
            }
            if (OwnTran(path))
            {
                return true;
            }
            try
            {
                return DryRunModes.ModeOf(item, item.Body ?? new Dictionary<string, object>()) == DryRunModes.Rollback;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // 两条旧版审核路由、OneTran 的路由、客户档案专用路由：桥自己开事务。
        static bool OwnTran(string path)
        {
            if (path == "/u8co/v1/sale-orders/verify" || path == "/u8co/v1/dispatches/verify" || Array.IndexOf(OneTran, path) >= 0)
            {
                return true;
            }
            return path.StartsWith(Requests.ArcRoot, StringComparison.Ordinal) && ArcCustomerOps.Is(path.Substring(Requests.ArcRoot.Length));
        }

        // 按真写怎样提交判断（不按缺省配置）：
        // 总账凭证的作废、取消作废、审核、弃审、签字、取消签字、删除在 glStateViaService=true 时经 U8 应用服务自行提交；
        // periods/close 的总账步骤经 U8 应用服务、through 时各模块分开提交，一律按自提交。
        internal static bool ServiceCommits(string path)
        {
            if (path == PeriodCloseReq.Path)
            {
                return true;
            }
            return path.StartsWith(Requests.GlRoot, StringComparison.Ordinal)
                && GlOps.Known(path.Substring(Requests.GlRoot.Length)) && GlStateConfig.ViaService;
        }

        // 自提交路由的多步写入里，一步在 U8 提交之后调用（GlCopy、PeriodGlRun、IaVoucher）：本请求的 claimed 之后不再放掉。
        // 组合事务激活时同样计入 SelfCommits 并标记组合已作废（绝不静默吞掉自提交）。没有幂等请求且非组合时什么都不做。
        public static void Touched()
        {
            if (Compose.Active)
            {
                Compose.MarkSelfCommit();
            }
            IdemMarkState s = _cur;
            if (s != null)
            {
                s.SelfCommits++;
            }
        }

        // 单据种类缺省取请求的类型；旧版审核路由没有类型，按 Kind 补。
        static string KindOf(WorkItem item)
        {
            if (item.Type != null && item.Type.Name != null && item.Type.Name.Length > 0)
            {
                return item.Type.Name;
            }
            if (item.Kind == WorkItem.SaleKind)
            {
                return "sale_order";
            }
            return item.Kind == WorkItem.DispatchKind ? "dispatch" : (item.Kind == "sale_return" ? "sale_return" : null);
        }

        internal static IdemMarkRow Row(IdemMarkState s, string state)
        {
            IdemMarkRow row = new IdemMarkRow();
            row.Caller = s.Caller;
            row.Acc = s.Acc;
            row.Key = s.Key;
            row.State = state;
            row.Route = s.Route;
            row.BodySha = s.BodySha;
            row.DocKind = s.DocKind;
            row.DocId = s.DocId;
            row.DocCode = s.DocCode;
            return row;
        }

        // 处理函数在提交前知道新单（或核销号等）时登记；台账行随提交写入。没有幂等请求时什么都不做。
        public static void Result(string kind, int id, string code)
        {
            Result(kind, id > 0 ? id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null, code);
        }

        public static void Result(string kind, string id, string code)
        {
            IdemMarkState s = _cur;
            if (s == null || Compose.Active)
            {
                return;
            }
            if (kind != null && kind.Length > 0)
            {
                s.DocKind = kind;
            }
            if (id != null && id.Length > 0)
            {
                s.DocId = id;
            }
            if (code != null && code.Trim().Length > 0)
            {
                s.DocCode = code.Trim();
            }
        }

        internal static BridgeException FencedError()
        {
            return new BridgeException(409, "key_fenced", "该幂等键已核对为未执行并已封存，请求没有执行；请换新键");
        }

        internal static BridgeException Unavailable()
        {
            return new BridgeException(503, "ledger_unavailable", "幂等台账不可用，请求没有执行，请稍后重试");
        }

        // U8 已经提交、台账却没写上（或撞上封存）：不能答成功，按结果未知 504（文件记录随之记 outcome_unknown）。
        internal static BridgeException MarkLost()
        {
            return new BridgeException(504, "outcome_unknown", "U8 已提交，但幂等台账没有写上，结果按未知处理；请先读取单据核对");
        }
    }
}
