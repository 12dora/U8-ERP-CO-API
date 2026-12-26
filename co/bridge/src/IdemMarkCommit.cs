using System;
using System.Collections.Generic;

namespace U8Co
{
    // 台账的提交钩子与收尾。所有走桥事务的写入都在 CoTrans.Commit / CommitSeen 提交，这里是唯一的写 executed 的地方。
    internal static partial class IdemMark
    {
        // CoTrans 提交之前（预演检查之后）：记下提交次数；原子路由事务还开着就在同一连接、同一事务里写 executed，
        // 随 U8 单据一起提交或回滚；撞上封存回滚并 409 key_fenced；写不进去回滚并 503 ledger_unavailable（都没有提交）。
        // @@TRANCOUNT 已是 0（U8 组件自己提交了）：另写 nonatomic；写不上（台账失败或已封存）就不能答成功，504 outcome_unknown。
        public static void AtCommit(object conn)
        {
            IdemMarkState s = _cur;
            if (s == null || DryRun.Active || Compose.Active)
            {
                return;
            }
            s.Commits++;
            if (!s.Atomic || s.Wrote)
            {
                return;
            }
            IIdemLedger store = IdemLedger.Store;
            int open;
            try
            {
                open = OpenCount(store, conn);
            }
            catch (Exception)
            {
                throw Abort(conn, s, Unavailable());
            }
            if (open <= 0)
            {
                SelfCommittedAtCommit(conn, s);
                return;
            }
            string got;
            try
            {
                got = store.MarkInTran(conn, Row(s, Executed));
            }
            catch (Exception)
            {
                throw Abort(conn, s, Unavailable());
            }
            if (got == Fenced)
            {
                throw Abort(conn, s, FencedError());
            }
            s.Wrote = true;
        }

        // ADO 的 BeginTrans 到第一条语句才真正开事务（见 IaRun.TranIntact）：第一次读到 0 时再读一次，
        // 读到 1 说明事务（现在）开着，台账行照样随 CommitTrans 提交。
        static int OpenCount(IIdemLedger store, object conn)
        {
            int open = store.TranCount(conn);
            return open > 0 ? open : store.TranCount(conn);
        }

        static void SelfCommittedAtCommit(object conn, IdemMarkState s)
        {
            string got = Put(conn, s, NonAtomic);
            if (got == NonAtomic || got == Executed)
            {
                s.Wrote = true;
                return;
            }
            // 没有可回滚的事务：标记为已处理，CatchTran 不再补 claimed（台账多半也写不进去），文件记录记 outcome_unknown。
            s.Aborted = true;
            Note(s, "idem_mark_lost", null);
            throw MarkLost();
        }

        static BridgeException Abort(object conn, IdemMarkState s, BridgeException ex)
        {
            s.Aborted = true;
            IdemLedger.Store.Rollback(conn);
            return ex;
        }

        // 原子路由在运行时改走 U8 自行提交组件（如非五项存货核算）：调用组件前补写 claimed 行并转为非原子；
        // 撞上封存 409 key_fenced、台账不可用 503 ledger_unavailable（均在调用组件之前拒绝）。
        public static void ClaimSelfCommit(object conn)
        {
            IdemMarkState s = _cur;
            if (s == null || s.Wrote || DryRun.Active || Compose.Active)
            {
                return;
            }
            s.Atomic = false;
            if (!s.Claimed && !s.HadRow)
            {
                s.Claimed = PutClaim(conn, s) == ClaimedState;
            }
        }

        static string PutClaim(object conn, IdemMarkState s)
        {
            try
            {
                string got = IdemLedger.Store.Put(conn, Row(s, ClaimedState));
                if (got == Fenced)
                {
                    throw FencedError();
                }
                return got;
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
        }

        // 确认 U8 组件已自行提交（如非五项存货核算组件返回成功）：单据已在库里，记 nonatomic（尽力，失败记审计）。
        // 只是事务不见了、提交还是回滚不知道的，用 ClaimLost。
        // 组合事务激活期间某步骤自行结束事务时整笔结果无法判定为全部已写，改为 ClaimLost（claimed / indeterminate）。
        public static void SelfCommitted(object conn)
        {
            if (Compose.Active)
            {
                ClaimLost(conn);
                return;
            }
            IdemMarkState s = _cur;
            if (s == null || s.Wrote || DryRun.Active)
            {
                return;
            }
            s.Lost = true;
            Mark(conn, s, NonAtomic);
        }

        // 事务不见了（StockCall.Lost 等），或组合事务意外断开、transaction_id 变化、回滚失败：记 claimed（indeterminate，绝不记 nonatomic），此后不放键。
        public static void ClaimLost(object conn)
        {
            IdemMarkState s = _cur;
            if (s == null || s.Wrote || s.Aborted || DryRun.Active)
            {
                return;
            }
            s.Lost = true;
            string got = Put(conn, s, ClaimedState);
            s.Claimed = got == ClaimedState && !s.HadRow;
        }

        // CoRows.CatchTran（事务没有正常结束、还没回滚）：@@TRANCOUNT 已是 0（或读不出来）说明事务被 U8 结束了，
        // 提交还是回滚不知道：记 claimed（status 报 indeterminate），之后不论结果怎样都不放掉。
        public static void LostTran(object conn)
        {
            IdemMarkState s = _cur;
            if (s == null || s.Wrote || s.Aborted || DryRun.Active || Compose.Active)
            {
                return;
            }
            try
            {
                if (IdemLedger.Store.TranCount(conn) != 0)
                {
                    return;
                }
            }
            catch (Exception)
            {
                // 读不出来：同样当成事务不见了。
            }
            s.Lost = true;
            string got = Put(conn, s, ClaimedState);
            s.Claimed = got == ClaimedState && !s.HadRow;
        }

        // 写 nonatomic / claimed（自己一条语句，尽力）。
        static void Mark(object conn, IdemMarkState s, string state)
        {
            string got = Put(conn, s, state);
            if (got == NonAtomic || got == Executed)
            {
                s.Wrote = true;
            }
        }

        // 失败记审计 idem_mark_failed 并返回 null；已封存时记 idem_fence_broken：封存之后 U8 仍自行提交了（需要人工核对）。
        static string Put(object conn, IdemMarkState s, string state)
        {
            try
            {
                string got = IdemLedger.Store.Put(conn, Row(s, state));
                if (got == Fenced && state == NonAtomic)
                {
                    Note(s, "idem_fence_broken", null);
                }
                return got;
            }
            catch (Exception ex)
            {
                Note(s, "idem_mark_failed", ex);
                return null;
            }
        }

        // 请求结束（处理函数返回或抛出之后、连接关闭之前）。从不抛出。
        // 2xx：没写过行的补 nonatomic（claimed 升级），再用响应里的 type / id / code 补单据字段。
        // 原子路由提交了不止一次、最后不是成功：executed 改回 claimed（中间提交过、后面又补偿或失败，结果不能当作已执行）。
        // 确定没有执行（Releasable）：放掉本请求占的 claimed。其余：台账照旧，status 据此判断。
        internal static void After(object lazy, IdemMarkState s, int status, string code, Dictionary<string, object> body)
        {
            After(lazy, s, status, code, body, false);
        }

        internal static void After(
            object lazy, IdemMarkState s, int status, string code, Dictionary<string, object> body, bool rolledBack)
        {
            try
            {
                object conn = LazyConn.Of(lazy);
                if (status >= 200 && status < 300)
                {
                    Succeeded(conn, s, body);
                    return;
                }
                if (s.Atomic && s.Wrote && s.Commits > 1)
                {
                    IdemLedger.Store.Reclaim(conn, Row(s, ClaimedState));
                    Note(s, "idem_reclaimed", null);
                    return;
                }
                if (Releasable(s, status, code, rolledBack))
                {
                    IdemLedger.Store.Drop(conn, Row(s, ClaimedState), ClaimedState);
                }
            }
            catch (Exception ex)
            {
                Note(s, "idem_mark_failed", ex);
            }
        }

        // 能证明没有执行、而且以后也不会执行，才放掉本请求占的 claimed：
        // 错误码表示提交之前的拒绝（4xx、不占键的 5xx，或组合确认已回滚，同 IdemFlow.StateOf 为 null），本请求没有经 CoTrans 提交过，
        // 多步自提交写入没有已提交的步骤（Touched），事务也没有被 U8 结束（LostTran / SelfCommitted）。提交之后的回读不符一律是 504（CommitReadback），不在其中。
        internal static bool Releasable(IdemMarkState s, int status, string code)
        {
            return Releasable(s, status, code, false);
        }

        internal static bool Releasable(IdemMarkState s, int status, string code, bool rolledBack)
        {
            return s.Claimed && !s.Wrote && s.Commits == 0 && s.SelfCommits == 0 && !s.Lost
                && IdemFlow.StateOf(status, code, rolledBack) == null;
        }

        static void Succeeded(object conn, IdemMarkState s, Dictionary<string, object> body)
        {
            bool filled = FillFromBody(s, body);
            if (!s.Wrote)
            {
                // claimed 升级（单据字段只补空的）或插入 nonatomic；写不上时 Put 已记审计，claimed 留着（indeterminate）。
                Mark(conn, s, NonAtomic);
                return;
            }
            if (filled)
            {
                IdemLedger.Store.FillDoc(conn, Row(s, NonAtomic));
            }
        }

        // 用成功响应里的 type / id / code 补还空着的单据字段；补上了任何一个返回 true。
        internal static bool FillFromBody(IdemMarkState s, Dictionary<string, object> body)
        {
            string kind = s.DocKind ?? Text(body, "type");
            string id = s.DocId ?? Text(body, "id");
            string code = s.DocCode ?? Text(body, "code");
            bool filled = kind != s.DocKind || id != s.DocId || code != s.DocCode;
            s.DocKind = kind;
            s.DocId = id;
            s.DocCode = code;
            return filled;
        }

        static string Text(Dictionary<string, object> body, string key)
        {
            object value;
            if (body == null || !body.TryGetValue(key, out value) || value == null || value is bool)
            {
                return null;
            }
            string text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture).Trim();
            return text.Length == 0 ? null : text;
        }

        static void Note(IdemMarkState s, string name, Exception ex)
        {
            try
            {
                Dictionary<string, object> fields = new Dictionary<string, object>();
                fields["acc"] = s.Acc;
                fields["route"] = s.Route;
                fields["key"] = s.Key;
                fields["error"] = ex == null ? "" : ex.GetType().Name;
                AuditEvent.Write(name, fields);
            }
            catch (Exception)
            {
            }
        }
    }
}
