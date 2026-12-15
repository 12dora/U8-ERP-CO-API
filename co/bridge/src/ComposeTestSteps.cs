using System;
using System.Collections.Generic;

namespace U8Co
{
    // 组合写入测试专用步骤（DESIGN §6）：只能作为 /u8co/v1/transactions 的步骤调用，绝不注册为独立路由；
    // 且仅对测试账套开放（TestAccountGate，列入 WriteClassSelfTest.TestOnlySites）。
    internal static class ComposeTestSteps
    {
        public const string ProbeShort = "compose/probe";
        public const string FailShort = "compose/fail";
        public const string ProbePath = "/u8co/v1/" + ProbeShort;
        public const string FailPath = "/u8co/v1/" + FailShort;
        public const string AuditType = "compose";
        public const string ProbeText = "组合事务探针步骤 compose/probe 只对配置为测试账套的账套开放";
        public const string FailText = "组合事务失败测试步骤 compose/fail 只对配置为测试账套的账套开放";
        public const string FailCode = "compose_test_fail";

        const string ProbeSql =
            "IF OBJECT_ID('tempdb..#u8co_compose_probe') IS NOT NULL DROP TABLE #u8co_compose_probe; "
            + "SELECT 1 AS x INTO #u8co_compose_probe";

        public static bool IsTestStepShort(string shortPath)
        {
            return shortPath == ProbeShort || shortPath == FailShort;
        }

        public static bool IsTestStepPath(string fullPath)
        {
            return fullPath == ProbePath || fullPath == FailPath;
        }

        public static string OpOf(string shortPath)
        {
            return shortPath == ProbeShort ? "probe" : "fail";
        }

        public static string GateText(string shortPath)
        {
            return shortPath == ProbeShort ? ProbeText : FailText;
        }

        // 入队前检查：只读账套先于第二级写入检查（与 TestAccountRouteSelfTest 顺序一致），且步骤体只能为空对象。
        public static void PreCheck(BridgeConfig cfg, string acc, string shortPath, Dictionary<string, object> body)
        {
            if (BridgeConfig.IsReadOnlyAccount(cfg, acc))
            {
                throw new BridgeException(403, ReadOnlyGate.Code, ReadOnlyGate.Text).WithHint(ReadOnlyGate.Hint);
            }
            WorkItem probe = new WorkItem();
            probe.Config = cfg;
            probe.Acc = acc;
            TestAccountGate.Require(probe, GateText(shortPath));
            if (body != null && body.Count > 0)
            {
                throw new BridgeException(400, "bad_request", shortPath + " 不接受请求体字段");
            }
        }

        // STA 运行时再次确认账套开关与名单，然后执行探针写入或按预期抛 409 compose_test_fail。
        public static ApiResult Run(WorkContext ctx, string shortPath)
        {
            if (ctx == null || ctx.Item == null)
            {
                throw new BridgeException(500, "internal", "缺少组合测试步骤上下文");
            }
            if (BridgeConfig.IsReadOnlyAccount(ctx.Config, ctx.Item.Acc))
            {
                throw new BridgeException(403, ReadOnlyGate.Code, ReadOnlyGate.Text).WithHint(ReadOnlyGate.Hint);
            }
            TestAccountGate.Require(ctx.Item, GateText(shortPath));
            if (shortPath == FailShort)
            {
                throw new BridgeException(409, FailCode, "组合测试步骤按预期失败").WithDetail(FailDetail(ctx));
            }
            return RunProbe(ctx);
        }

        // 本事务持有排他意向以上锁的本库用户表（测试回滚证明用：e2e 取这些表的校验和前后比对）。
        // 通过 sys.tables / sys.schemas 按 bigint 关联，避免 OBJECT_NAME/OBJECTPROPERTY 在非 OBJECT 锁行的 hobt_id 上溢出 int。
        const string WrittenSql = "SELECT DISTINCT sc.name + N'.' + tb.name AS t"
            + " FROM sys.dm_tran_locks l"
            + " INNER JOIN sys.tables tb ON l.resource_type = N'OBJECT'"
            + " AND l.resource_associated_entity_id = CONVERT(bigint, tb.object_id)"
            + " INNER JOIN sys.schemas sc ON sc.schema_id = tb.schema_id"
            + " WHERE l.request_session_id = @@SPID AND l.resource_database_id = DB_ID()"
            + " AND l.request_mode IN (N'IX',N'SIX',N'X') ORDER BY t";

        // 读不到锁信息（无连接、无权限）时不带 written_tables，e2e 报告「未取得」，不影响按预期失败。
        static Dictionary<string, object> FailDetail(WorkContext ctx)
        {
            Dictionary<string, object> detail = new Dictionary<string, object>();
            try
            {
                if (ctx.ConnOpened)
                {
                    detail["written_tables"] = WrittenTables(ctx.Conn);
                }
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "written_tables_err=" + ex.GetType().Name);
            }
            return detail;
        }

        static object[] WrittenTables(object conn)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, WrittenSql, new object[0], 500);
            List<object> names = new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                object t;
                if (rows[i].TryGetValue("t", out t) && t != null)
                {
                    names.Add(Convert.ToString(t));
                }
            }
            return names.ToArray();
        }

        static ApiResult RunProbe(WorkContext ctx)
        {
            object rs = null;
            try
            {
                rs = ComUtil.Call(ctx.Conn, "Execute", new object[] { ProbeSql });
            }
            finally
            {
                ComUtil.Final(rs);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["probe"] = true;
            return ApiResult.Ok(body);
        }
    }
}
