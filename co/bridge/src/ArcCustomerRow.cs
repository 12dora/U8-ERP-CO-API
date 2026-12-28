using System;
using System.Collections.Generic;

namespace U8Co
{
    // 客户档案受控 SQL 路由（customer_person、customer_fields、customer_address）共用的行级零件：权限、事务外壳、
    // UPDLOCK 读行 + pubufts 乐观锁更新、修改人 / 修改日期、回读失败的两种错误。
    // 这些路由都不走客户 EAI（客户 diffedit 会清银行账号、改最近收款日、补助记码，并拒无所属行业的客户）。
    internal static class ArcCustomerRow
    {
        const string TsColumn = "CONVERT(varchar(20), CONVERT(bigint, pubufts)) AS ts";
        const string StampSql = "cModifyPerson=?, dModifyDate=CONVERT(datetime, CONVERT(date, ?, 23))";
        const string KeySql = " WHERE cCusCode=? AND pubufts=CONVERT(binary(8), CONVERT(bigint, ?))";

        // 功能权限（规则键对应的 AS011 一族）+ 客户记录级权限。
        public static void Permit(WorkContext ctx, string ruleKey, string code)
        {
            PermContext p = PermCheck.Of(ctx);
            PermCheck.RequireRule(p, PermRegistry.ForKey(ruleKey));
            if (!PermCheck.Allow(p, PermObj.Customer, code))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
        }

        // 一个事务：开事务、跑 apply、提交；提交前异常经 CoRows.CatchTran 回滚并原样上抛，
        // 预演（DryRunDone）与幂等台账明确中止原样上抛，提交阶段不确定异常一律 504 outcome_unknown。
        public static ApiResult Transact(WorkContext ctx, string note, Func<object, ApiResult> apply)
        {
            return Transact(ctx, note, apply, null);
        }

        // 带提交后新连接回读确认（confirm）的事务：提交成功时照常执行 confirm；
        // 提交阶段抛不确定异常时先尽力清理事务并弃用登录缓存，再由 confirm 确认是否已落库（未确认或失败返回 504 outcome_unknown）。
        public static ApiResult Transact(WorkContext ctx, string note, Func<object, ApiResult> apply, Action confirm)
        {
            object conn = ctx.Conn;
            bool open = false;
            ApiResult result;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                result = apply(conn);
                ctx.Item.TranAfter = CoTrans.Count(conn);
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
            return FinishCommit(ctx, note, result,
                delegate { CoTrans.Commit(conn); },
                confirm,
                delegate { CoRows.CatchTran(conn, ctx.Item, true); });
        }

        internal static ApiResult FinishCommit(WorkContext ctx, string note, ApiResult result,
            Action commit, Action confirm, Action cleanup)
        {
            bool uncertain = false;
            try
            {
                commit();
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception ex)
            {
                HandleCommitError(ctx, note, ex, confirm, cleanup);
                uncertain = true;
            }
            if (confirm != null)
            {
                RunConfirm(confirm, uncertain);
            }
            if (ctx != null)
            {
                CoRows.Note(ctx.Item, note);
            }
            return result;
        }

        static void HandleCommitError(WorkContext ctx, string note, Exception ex, Action confirm, Action cleanup)
        {
            if (IsPreCommitAbort(ex))
            {
                cleanup();
                throw ex;
            }
            cleanup();
            if (ctx != null)
            {
                ctx.DropLogin();
                CoRows.Note(ctx.Item, "commit uncertain " + note + " " + ex.Message);
            }
            BridgeException be = ex as BridgeException;
            if (be != null && be.Code == "outcome_unknown")
            {
                throw be;
            }
            if (confirm == null)
            {
                throw new BridgeException(504, "outcome_unknown",
                    "提交写入时出错，结果未知，请先查询核对，不要直接重发");
            }
        }

        internal static bool IsPreCommitAbort(Exception ex)
        {
            if (DryRun.Active || Compose.Active)
            {
                return true;
            }
            BridgeException be = ex as BridgeException;
            return be != null && (be.Code == "key_fenced" || be.Code == "ledger_unavailable");
        }

        static void RunConfirm(Action confirm, bool uncertain)
        {
            try
            {
                confirm();
            }
            catch (BridgeException ex)
            {
                if (!uncertain || ex.Code == "outcome_unknown")
                {
                    throw;
                }
                throw new BridgeException(504, "outcome_unknown",
                    "提交写入时出错且回读确认失败，结果未知，请先查询核对，不要直接重发");
            }
            catch (Exception)
            {
                if (!uncertain)
                {
                    throw;
                }
                throw new BridgeException(504, "outcome_unknown",
                    "提交写入时出错且回读确认失败，结果未知，请先查询核对，不要直接重发");
            }
        }

        // 加行锁读客户：columns 是要读的列表达式（别名自定），另带 ts（pubufts 的十进制串）。
        public static string LockSql(string columns)
        {
            return "SELECT " + columns + ", " + TsColumn
                + " FROM Customer WITH (UPDLOCK, ROWLOCK) WHERE cCusCode=?";
        }

        // 读不到返回 null（回读用）。
        public static Dictionary<string, object> Lock(object conn, string lockSql, string code)
        {
            return Rows.One(conn, lockSql, new object[] { code });
        }

        // 读不到抛 404。
        public static Dictionary<string, object> Need(object conn, string lockSql, string code)
        {
            Dictionary<string, object> row = Lock(conn, lockSql, code);
            if (row == null)
            {
                throw Reasons.ArchiveNotFound();
            }
            return row;
        }

        // 只改 setList 里的列（"列=?" 或 "列=NULL"，用 setArgs 依次绑定 ?），同时写修改人、修改日期；
        // 仅当 pubufts 仍是读到的 ts 时才改。
        public static void Update(object conn, WorkContext ctx, string setList, object[] setArgs, string code, string ts)
        {
            object[] args = new object[setArgs.Length + 4];
            Array.Copy(setArgs, args, setArgs.Length);
            args[setArgs.Length] = Modifier(ctx);
            args[setArgs.Length + 1] = ctx.Item.Date;
            args[setArgs.Length + 2] = code;
            args[setArgs.Length + 3] = ts;
            GlSql.Exec(conn, UpdateSql(setList), args);
        }

        public static string UpdateSql(string setList)
        {
            return "UPDATE Customer SET " + setList + ", " + StampSql + KeySql;
        }

        // 修改人写操作员姓名；没有姓名时退回操作员编码。
        public static string Modifier(WorkContext ctx)
        {
            string name = ctx.OperatorName;
            if (name != null && name.Trim().Length > 0)
            {
                return name.Trim();
            }
            string code = ctx.Item == null ? null : ctx.Item.Operator;
            return code ?? "";
        }

        public static string Cell(Dictionary<string, object> row, string name)
        {
            return (GlSql.Col(row, name) ?? "").Trim();
        }

        // 不区分大小写的比较（U8 编码、人员编码查找不分大小写）。
        public static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // expect 与当前值不符：409 state_mismatch，消息照旧，另在错误体 detail.current 里给结构化的当前值
        // （customer_fields 是请求 fields 的各键，customer_person 是 person；空值是空串），调用方不必解析中文消息。
        public static BridgeException Mismatch(string message, Dictionary<string, object> current)
        {
            return Reasons.Current(message, current);
        }

        // 回读与写入不一致、pubufts 没变：按 pubufts 的 UPDATE 没命中（别人改过），409。
        public static BridgeException Concurrent(string code)
        {
            return new BridgeException(409, "state_mismatch", "客户 " + code + " 已被他人修改");
        }

        // 回读与写入不一致、pubufts 已变：写入落下了但回读不符，结果未知，504。
        public static BridgeException Unknown(string code, string what)
        {
            return new BridgeException(504, "outcome_unknown",
                "客户 " + code + " 已写入" + what + "，但回读与写入不一致，结果未知");
        }

        public static string Text(Dictionary<string, object> body, string key)
        {
            object value = Requests.Field(body, key);
            if (value == null)
            {
                return null;
            }
            string text = value as string;
            if (text == null)
            {
                throw ArcReq.Bad(key + " 必须是字符串", key);
            }
            return text;
        }
    }
}
