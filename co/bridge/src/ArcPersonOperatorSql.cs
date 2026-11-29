using System;
using System.Collections.Generic;

namespace U8Co
{
    // archives/person_operator 的 SQL：一个事务里先锁后判再写，写后在同一事务里回读，提交后在新连接上再回读。
    // 锁的顺序固定：人员行、按人员和按操作员的 UserHrPersonContro 键范围（UPDLOCK, HOLDLOCK，防并发插入）。
    // 系统库 UFSYSTEM 的行一律不加锁（它们管着 U8 登录），操作员行在事务里普通读取。
    // 该表没有行版本列，乐观检查靠这些锁和事务内重读。cGUID 取列缺省值 newid()（U8 自己写入时也是新 GUID），只写 cPsn_Num、cUser_Id。
    // 所有调用方文本只进 ? 参数；UFSYSTEM 只读（不写、不加锁）。
    internal static class ArcPersonOperatorSql
    {
        const int MaxRows = 10;
        const string Lock = " WITH (UPDLOCK, HOLDLOCK)";
        // 活动标志：状态码以 10 开头为在职，与 U8 人员档案保存时的判断一致。
        internal const string PersonSql = "SELECT LTRIM(RTRIM(cPsn_Num)) AS code, LTRIM(RTRIM(ISNULL(cDept_num, N''))) AS dept,"
            + " CASE WHEN rEmployState LIKE N'10%' THEN '1' ELSE '0' END AS active FROM hr_hi_person" + Lock + " WHERE cPsn_Num=?";
        // 与 ArcUa 同一张视图口径：系统管理员（iAdmin=1）不列、不能对应；nState 非 0 一律当停用。
        internal const string OperatorSql = "SELECT RTRIM(u.cUser_Id) AS code, CONVERT(varchar(6), ISNULL(u.nState, 0)) AS state"
            + " FROM UFSYSTEM..UA_User u WHERE u.cUser_Id=? AND ISNULL(u.iAdmin, 0)=0";
        internal const string LogoutSql = "SELECT CONVERT(varchar(10), COUNT(paraKey)) AS n FROM hr_sys_params"
            + " WHERE paraKey=N'HM_IsLogoutCpsnNum' AND paraValue=N'1'";
        internal const string InsertSql = "INSERT INTO UserHrPersonContro (cPsn_Num, cUser_Id) VALUES (?, ?)";
        internal const string DeleteSql = "DELETE FROM UserHrPersonContro WHERE cPsn_Num=? AND cUser_Id=?";
        const string ByPerson = "SELECT RTRIM(cUser_Id) AS operator FROM UserHrPersonContro";
        const string ByOperator = "SELECT RTRIM(cPsn_Num) AS person FROM UserHrPersonContro";

        internal static ApiResult Apply(object conn, PermContext perm, ArcPersonOperatorAsk ask)
        {
            bool active = LockPerson(conn, perm, ask);
            if (ask.Linked)
            {
                CheckLink(conn, ask, active);
            }
            else
            {
                CheckUnlink(conn, ask);
            }
            GlSql.Exec(conn, ask.Linked ? InsertSql : DeleteSql, new object[] { ask.Person, ask.Operator });
            if (!Landed(conn, ask, Lock))
            {
                throw new BridgeException(500, "internal", "人员 " + ask.Person + " 的对应操作员写入后核对不一致，已回滚");
            }
            Dictionary<string, object> body = ArcPersonOperator.Body(ask);
            ArcDryRun.Set("person", ask.Person, ask.Linked ? ArcPersonOperator.Link : ArcPersonOperator.Unlink, body);
            return ApiResult.Ok(body);
        }

        // 锁人员行：不存在 404；部门不在操作员的部门数据权限内 403。回写库里的人员编码，返回是否在职。
        static bool LockPerson(object conn, PermContext perm, ArcPersonOperatorAsk ask)
        {
            Dictionary<string, object> row = Rows.One(conn, PersonSql, new object[] { ask.Person });
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "人员不存在");
            }
            string dept = ArcCustomerRow.Cell(row, "dept");
            if (dept.Length > 0 && !PermCheck.Allow(perm, PermObj.Department, dept))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
            ask.Person = ArcCustomerRow.Cell(row, "code");
            return ArcCustomerRow.Cell(row, "active") == "1";
        }

        // 建立对应：操作员存在且未停用，人员和操作员都还没有对应，离职人员在启用「注销人员编码」参数的账套上不对应。
        static void CheckLink(object conn, ArcPersonOperatorAsk ask, bool active)
        {
            Dictionary<string, object> user = Rows.One(conn, OperatorSql, new object[] { ask.Operator });
            if (user == null)
            {
                throw new BridgeException(404, "not_found", "操作员不存在：" + ask.Operator);
            }
            ask.Operator = ArcCustomerRow.Cell(user, "code");
            if (ArcCustomerRow.Cell(user, "state") != "0")
            {
                throw new BridgeException(409, "state_mismatch", "操作员 " + ask.Operator + " 已停用，不能对应人员");
            }
            List<Dictionary<string, object>> mine = Rows.Query(
                conn, ByPerson + Lock + " WHERE cPsn_Num=?", new object[] { ask.Person }, MaxRows);
            if (mine.Count > 0)
            {
                string other = ArcCustomerRow.Cell(mine[0], "operator");
                throw ArcPersonOperator.Mismatch("人员 " + ask.Person + " 已对应操作员 " + other + "，请先解除", "user", other);
            }
            List<Dictionary<string, object>> taken = Rows.Query(
                conn, ByOperator + Lock + " WHERE cUser_Id=?", new object[] { ask.Operator }, MaxRows);
            if (taken.Count > 0)
            {
                string other = ArcCustomerRow.Cell(taken[0], "person");
                throw ArcPersonOperator.Mismatch("操作员 " + ask.Operator + " 已对应人员 " + other + "，请先解除", "person", other);
            }
            if (!active && Rows.Scalar(conn, LogoutSql, new object[0]) != "0")
            {
                throw new BridgeException(409, "state_mismatch",
                    "人员 " + ask.Person + " 不是在职状态，账套启用了离职停用操作员，桥不能对应（U8 会同时停用操作员）");
            }
        }

        // 解除对应：这个人员正好对应这个操作员；操作员即使已从系统库删除也能解除。
        static void CheckUnlink(object conn, ArcPersonOperatorAsk ask)
        {
            List<Dictionary<string, object>> mine = Rows.Query(
                conn, ByPerson + Lock + " WHERE cPsn_Num=?", new object[] { ask.Person }, MaxRows);
            if (mine.Count == 0)
            {
                throw ArcPersonOperator.Mismatch("人员 " + ask.Person + " 没有对应操作员", "user", "");
            }
            for (int i = 0; i < mine.Count; i++)
            {
                if (ArcCustomerRow.Same(ArcCustomerRow.Cell(mine[i], "operator"), ask.Operator))
                {
                    ask.Operator = ArcCustomerRow.Cell(mine[i], "operator");
                    return;
                }
            }
            string other = ArcCustomerRow.Cell(mine[0], "operator");
            throw ArcPersonOperator.Mismatch("人员 " + ask.Person + " 对应的是操作员 " + other + "，不是 " + ask.Operator, "user", other);
        }

        // 写后状态：link 时这个人员、这个操作员各自恰好一条且互为对方；unlink 时这一对已没有。hint 是表提示（事务内带锁，提交后为空）。
        internal static bool Landed(object conn, ArcPersonOperatorAsk ask, string hint)
        {
            List<Dictionary<string, object>> mine = Rows.Query(
                conn, ByPerson + hint + " WHERE cPsn_Num=?", new object[] { ask.Person }, MaxRows);
            List<Dictionary<string, object>> taken = Rows.Query(
                conn, ByOperator + hint + " WHERE cUser_Id=?", new object[] { ask.Operator }, MaxRows);
            if (!ask.Linked)
            {
                return !Has(mine, "operator", ask.Operator);
            }
            return mine.Count == 1 && ArcCustomerRow.Same(ArcCustomerRow.Cell(mine[0], "operator"), ask.Operator)
                && taken.Count == 1 && ArcCustomerRow.Same(ArcCustomerRow.Cell(taken[0], "person"), ask.Person);
        }

        static bool Has(List<Dictionary<string, object>> rows, string column, string value)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (ArcCustomerRow.Same(ArcCustomerRow.Cell(rows[i], column), value))
                {
                    return true;
                }
            }
            return false;
        }

        // 提交后在新连接上回读；读失败或与请求不符都是 504 outcome_unknown（事务已提交，先查对应再决定是否重发）。
        internal static void Confirm(WorkContext ctx, ArcPersonOperatorAsk ask)
        {
            object conn = null;
            bool landed;
            try
            {
                conn = ctx.OpenFresh();
                landed = Landed(conn, ask, "");
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "person_operator readback " + ex.Message);
                throw Unknown(ask);
            }
            finally
            {
                AdoXml.Close(conn);
            }
            if (!landed)
            {
                throw Unknown(ask);
            }
        }

        static BridgeException Unknown(ArcPersonOperatorAsk ask)
        {
            return new BridgeException(504, "outcome_unknown",
                "人员 " + ask.Person + " 与操作员 " + ask.Operator + " 的对应已提交，但回读与请求不一致，结果未知");
        }
    }
}
