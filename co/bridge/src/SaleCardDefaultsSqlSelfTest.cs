using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：元数据 SQL 严格语法、对象列校验、@@TRANCOUNT 漂移保护与元数据加载降级（由 SaleCardDefaultsSelfTest.Run 调用）。
    internal static class SaleCardDefaultsSqlSelfTest
    {
        public static void Run()
        {
            CheckRejectAttacks();
            CheckValidCardForms();
            CheckSchemaResolution();
            CheckTranGuard();
            CheckMetaLoadDegrade();
            CheckReservedAliases();
            CheckObjectAllowlist();
            CheckFirstRowOnly();
            CheckMetaTruncation();
            CheckMemoCaseSensitive();
            CheckLostTranLedger();
        }

        // 保留字不能作表别名或列名：否则尾部别名位置会被服务端解析成第二条语句。
        static void CheckReservedAliases()
        {
            string[] words = new string[] { "return", "revert", "break", "continue", "goto", "while", "if", "open", "close",
                "truncate", "merge", "grant", "deny", "revoke", "with", "option", "for", "holdlock", "tablesample", "percent" };
            for (int i = 0; i < words.Length; i++)
            {
                string reason;
                Expect("reserved alias " + words[i],
                    !SaleCardDefaultsExpr.IsSafeSelectSql("select top 1 cbcode from bank " + words[i], false, out reason));
                Expect("reserved column " + words[i],
                    !SaleCardDefaultsExpr.IsSafeSelectSql("select top 1 " + words[i] + " from bank", false, out reason));
            }
        }

        // 只允许读取白名单内的 U8 标准对象：即使对象与列真实存在（如用户表），也必须拒绝。
        static void CheckObjectAllowlist()
        {
            SaleCardDefaultsSelfTest.FakeDb db = new SaleCardDefaultsSelfTest.FakeDb();
            db.AddSchema("UA_User", new string[] { "cuser_id", "cpassword" });
            db.AddSchema("bank", new string[] { "cbcode" });
            db.AddSchema("SO_SODetails", new string[] { "autoid", "cinvcode" });
            string reason;
            CardSqlPlan user = SaleCardDefaultsExpr.ParseSelectSql("select top 1 cpassword from UA_User", false, null);
            Expect("allowlist rejects user table", user.Safe && !SaleCardDefaultsExpr.VerifySqlSchema(user, db, out reason));
            CardSqlPlan dbo = SaleCardDefaultsExpr.ParseSelectSql("select top 1 cpassword from dbo.UA_User", false, null);
            Expect("allowlist rejects dbo user table", dbo.Safe && !SaleCardDefaultsExpr.VerifySqlSchema(dbo, db, out reason));
            CardSqlPlan cross = SaleCardDefaultsExpr.ParseSelectSql(
                "select top 1 a.cinvcode from SO_SODetails a inner join SO_SODetails b on a.autoid<>b.autoid", false, null);
            Expect("allowlist rejects cross join", cross.Safe && !SaleCardDefaultsExpr.VerifySqlSchema(cross, db, out reason));
            CardSqlPlan joinBad = SaleCardDefaultsExpr.ParseSelectSql(
                "select top 1 b.cbcode from bank b inner join UA_User u on u.cuser_id=b.cbcode", false, null);
            Expect("allowlist rejects any non-listed join", joinBad.Safe && !SaleCardDefaultsExpr.VerifySqlSchema(joinBad, db, out reason));
            CardSqlPlan upper = SaleCardDefaultsExpr.ParseSelectSql("select top 1 cbcode from BANK", false, null);
            Expect("allowlist case-insensitive", upper.Safe && SaleCardDefaultsExpr.VerifySqlSchema(upper, db, out reason));
        }

        // 元数据 SQL 只取首行：缺 TOP 补 TOP 1，已有 TOP n / TOP (n) 改为 1，参数位置不受影响。
        static void CheckFirstRowOnly()
        {
            Func<string, string, string> look = delegate(string s, string c) { return "V"; };
            CardSqlPlan plan1 = SaleCardDefaultsExpr.ParseSelectSql("select * from bank where bbflag=0", false, null);
            Expect("first row add top", plan1.Safe && plan1.Sql == "select top 1 * from bank where bbflag=0");
            CardSqlPlan plan2 = SaleCardDefaultsExpr.ParseSelectSql("SELECT top 5 cbcode from bank", false, null);
            Expect("first row cap top", plan2.Safe && plan2.Sql == "SELECT top 1 cbcode from bank");
            CardSqlPlan plan3 = SaleCardDefaultsExpr.ParseSelectSql("select top (3) cbcode from bank", false, null);
            Expect("first row cap paren top", plan3.Safe && plan3.Sql == "select top (1) cbcode from bank");
            CardSqlPlan plan4 = SaleCardDefaultsExpr.PrepareReferSql(
                "select isnull(cbcode, N'[T,ccuscode]') as c from bank where cbname='[B,cinvcode]'", look);
            Expect("first row keeps params", plan4.Safe && plan4.Params.Count == 2
                && plan4.Sql == "select top 1 isnull(cbcode, ?) as c from bank where cbname=?");
        }

        // 元数据表超过读取上限：只用前 2000 行，并在结果与审计里留下记录。
        static void CheckMetaTruncation()
        {
            List<string> notes = new List<string>();
            CardMeta meta = SaleCardDefaults.LoadMetaWith(
                delegate(string table)
                {
                    List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
                    int n = table == "sa_voucherfieldconfig" ? 2001 : 1;
                    for (int i = 0; i < n; i++)
                    {
                        Dictionary<string, object> row = new Dictionary<string, object>();
                        row["cardsection"] = "T";
                        row["fieldname"] = "f" + i.ToString();
                        row["addnewdefaultvalue"] = "0:x";
                        rows.Add(row);
                    }
                    return rows;
                },
                delegate() { return "1"; },
                null,
                delegate(string text) { notes.Add(text); });
            Expect("meta truncated list", meta.Truncated.Count == 1 && meta.Truncated[0] == "sa_voucherfieldconfig");
            Expect("meta truncated rows", meta.Defaults.Count == 2000);
            Expect("meta truncated note", notes.Count == 1 && notes[0].IndexOf("truncated", StringComparison.Ordinal) >= 0);
        }

        // 请求内记忆化的键区分大小写：只差大小写的参数不能共用结果。
        static void CheckMemoCaseSensitive()
        {
            EchoDb inner = new EchoDb();
            CardMemoDb memo = new CardMemoDb(inner);
            string err;
            List<string> upper = new List<string> { "AbC" };
            List<string> lower = new List<string> { "abc" };
            Dictionary<string, string> r1 = memo.QueryOne("select echo", upper, out err);
            Dictionary<string, string> r2 = memo.QueryOne("select echo", lower, out err);
            Dictionary<string, string> r3 = memo.QueryOne("select echo", upper, out err);
            Expect("memo case rows", r1["v"] == "AbC" && r2["v"] == "abc" && r3["v"] == "AbC");
            Expect("memo case calls", inner.Calls == 2);
        }

        sealed class EchoDb : ICardDb
        {
            public int Calls;

            public Dictionary<string, string> QueryOne(string sql, List<string> args, out string error)
            {
                Calls++;
                error = "";
                Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                row["v"] = args[0];
                return row;
            }

            public HashSet<string> ResolveColumns(string objectName) { return null; }
        }

        // 元数据读取期间事务被结束（1 -> 0）：台账记 claimed（结果未知），不能记成已执行；事务未丢（0 -> 0）不动台账。
        static void CheckLostTranLedger()
        {
            IdemFakeLedger fake = new IdemFakeLedger();
            IdemMark.End();
            IdemMark.ResetTrack();
            IdemLedger.Use(fake, IdemLedger.DefaultName);
            try
            {
                object conn = IdemMarkSelfTest.Conn;
                fake.Tran = 0;
                IdemMarkState s = IdemMark.Start(conn, IdemMarkSelfTest.Item("cd-1", "sale_order", "create"));
                SaleCardDefaults.FixConnAfterDrift(conn, "1", "0");
                Expect("lost tran claimed", fake.StateOf("cd-1") == IdemMark.ClaimedState && s.Lost && !s.Wrote);
                IdemMark.After(conn, s, 504, "outcome_unknown", null);
                Expect("lost tran not executed", fake.StateOf("cd-1") == IdemMark.ClaimedState);
                IdemMark.End();
                s = IdemMark.Start(conn, IdemMarkSelfTest.Item("cd-2", "sale_order", "create"));
                SaleCardDefaults.FixConnAfterDrift(conn, "0", "0");
                Expect("no drift no ledger", fake.StateOf("cd-2") == null && !s.Lost);
                IdemMark.End();
            }
            finally
            {
                IdemMark.End();
                IdemMark.ResetTrack();
                IdemLedger.Reset();
            }
        }

        static void CheckRejectAttacks()
        {
            string[] attacks = new string[]
            {
                // P1-1(1)：无分号多语句。
                "select top 1 cbcode from bank where bbflag=0 waitfor delay '0:0:44'",
                "select top 1 cbcode from bank where bbflag=0 commit",
                "select top 1 cbcode from bank where bbflag=0 rollback",
                "select top 1 cbcode from bank where bbflag=0 set rowcount 1",
                "select top 1 cbcode from bank where bbflag=0 use UFSystem",
                "select top 1 cbcode from bank where bbflag=0 disable trigger t1 on bank",
                "select top 1 cbcode from bank where bbflag=0 backup database d to disk='x'",
                "select top 1 cbcode from bank where bbflag=0 kill 50",
                "select top 1 cbcode from bank where bbflag=0 shutdown",
                "select top 1 cbcode from bank where bbflag=0 dbcc checkdb",
                // P1-1(2)：方括号/双引号标识符藏关键字、注释、分号、变量、子查询、UNION/INTO。
                "select 1 as [x'] delete from bank select 1 as [']",
                "select 1 as \"x'\" delete from bank select 1 as \"'\"",
                "select top 1 cbcode from bank -- comment",
                "select top 1 cbcode /* c */ from bank",
                "select top 1 cbcode from bank; delete from bank",
                "select * from bank where cbcode=@v",
                "select @@trancount from bank",
                "select cbcode into tmp from bank",
                "select cbcode from bank union select cbcode from bank",
                "select (select top 1 cbcode from bank) from bank",
                "select cbcode from bank where cbcode=?",
                // P1-1(3)：跨库、三段名、系统视图、未允许函数。
                "select top 1 cbcode from OtherDb..Bank",
                "select top 1 name from master.sys.tables",
                "select top 1 name from sys.objects",
                "select * from openrowset('SQLNCLI','x','select 1')",
                "select * from openquery(LNK,'select 1')",
                "select suser_name() from bank",
                "select a.b.c from bank"
            };
            for (int i = 0; i < attacks.Length; i++)
            {
                string reason;
                Expect("reject attack #" + i.ToString(), !SaleCardDefaultsExpr.IsSafeSelectSql(attacks[i], true, out reason));
            }
        }

        static void CheckValidCardForms()
        {
            Func<string, string, string> look = delegate(string s, string c) { return "V_" + s + "_" + c; };
            // 覆盖卡片 17 全部句式：TOP、JOIN + 方括号别名、LEFT JOIN ON (...)、IS NOT NULL + !=、IN、ISNULL/UPPER/嵌套 CASE、ORDER BY。
            string[] sqls = new string[]
            {
                "select top 1 cbcode from bank where bbflag=0",
                "SELECT top 1 [CusInvContraposeEntity_CusInvContrapose].cinvcode,ccusinvcode,ccusinvname FROM CusInvContrapose [CusInvContraposeEntity_CusInvContrapose] inner join inventory [CusInvContraposeEntity_Inventory] on [CusInvContraposeEntity_CusInvContrapose].cinvcode=[CusInvContraposeEntity_Inventory].cinvcode where ccuscode='[T,ccuscode]' and [CusInvContraposeEntity_CusInvContrapose].cinvcode='[B,cinvcode]'",
                "SELECT *,case when binvtype=1 then 0 else '[B,bgift]' end as bbgift,case when ('[T,icustaxrate]'='') then isnull(iTaxRate,'[B,itaxrate]') else '[T,icustaxrate]' end as ibtaxrate,case when upper(isnull(csrpolicy,N'PE'))=N'LP' and isnull(bptomodel,0)=0 and binvmodel<>N'是' then (case when isnull(iRequireTrackStyle,0)=2 then N'[B,borderbom]' else N'否' end) else N'否' end as bborderbom,case when (case isnull(iRequireTrackStyle,0) when 1 then '5' when 2 then '1' when 3 then '4' when 0 then N'' end )='4' then N'[B,cdemandcode]' else N'' end as cbdemandcode FROM SA_InventoryForVoucher InventoryEntity_Inventory where cinvcode='[B,cinvcode]'",
                "select cusadd.cdeliveradd,cusadd.caddcode,crm.ccontactname as ccontactname from cusdeliveradd cusadd left join crm_contact crm on (crm.ccontactcode=cusadd.clinkperson) where cusadd.ccuscode='[T,ccuscode]' and cusadd.caddcode='[T,caddcode]'",
                "SELECT top 1 iflowid,cflowname,bmustbook FROM sa_sobizflow where iflowid is not null and iflowid != N'' and cbustype=N'[T,cbustype]' and cstcode=N'[T,cstcode]'",
                "select ccode,cname from gc_route where ccode in (N'003',N'004') and ccode='[T,cgcroutecode]'",
                "select isnull(iCusTaxRate,case when N'[T,itaxrate]'=N'' then NULL else N'[T,itaxrate]' end ) as itaxrate,* from SA_CustomerForVoucher where ccuscode='[T,ccuscode]'",
                "select * from person PersonEntity_Person left join department on PersonEntity_Person.cdepcode=department.cdepcode where isnull(dPInValidDate,'9999-12-31')>isnull('[T,ddate]','1900-1-1') and (cpersoncode='[T,cpersoncode]')",
                "SELECT ccuscode,ccusabbname FROM customer AS [CustomerEntity_Customer] where ccuscode=N'[T,cinvoicecompany]' order by ccuscode asc"
            };
            for (int i = 0; i < sqls.Length; i++)
            {
                CardSqlPlan p = SaleCardDefaultsExpr.PrepareReferSql(sqls[i], look);
                Expect("valid form #" + i.ToString(), p.Safe && p.Sql.IndexOf("[T,", StringComparison.OrdinalIgnoreCase) < 0);
            }
            CardSqlPlan badEmbed = SaleCardDefaultsExpr.PrepareReferSql("select cbcode from bank where cbcode like '%[T,ccuscode]%'", look);
            Expect("reject embed ref", !badEmbed.Safe);
        }

        static void CheckSchemaResolution()
        {
            SaleCardDefaultsSelfTest.FakeDb db = new SaleCardDefaultsSelfTest.FakeDb();
            db.AddSchema("bank", new string[] { "cbcode", "bbflag" });
            db.AddSchema("department", new string[] { "cdepcode", "cdepname" });
            string reason;
            CardSqlPlan ok = SaleCardDefaultsExpr.ParseSelectSql("select top 1 cbcode from bank where bbflag=0 order by cbcode desc", false, null);
            Expect("schema ok", ok.Safe && SaleCardDefaultsExpr.VerifySqlSchema(ok, db, out reason));
            CardSqlPlan badTable = SaleCardDefaultsExpr.ParseSelectSql("select top 1 x from unknown_tbl", false, null);
            Expect("schema bad table", badTable.Safe && !SaleCardDefaultsExpr.VerifySqlSchema(badTable, db, out reason));
            CardSqlPlan badCol = SaleCardDefaultsExpr.ParseSelectSql("select top 1 no_such_col from bank", false, null);
            Expect("schema bad col", badCol.Safe && !SaleCardDefaultsExpr.VerifySqlSchema(badCol, db, out reason));
            CardSqlPlan badQual = SaleCardDefaultsExpr.ParseSelectSql("select top 1 other.cbcode from bank b", false, null);
            Expect("schema bad qual", badQual.Safe && !SaleCardDefaultsExpr.VerifySqlSchema(badQual, db, out reason));
        }

        static void CheckTranGuard()
        {
            string err;
            // 事务完好成功。
            int v1 = CardTranGuard.Run<int>(delegate() { return "1"; }, delegate() { return 42; }, null, out err);
            Expect("tran intact ok", v1 == 42 && err == "");

            // 事务完好但 SQL 失败：返回错误并跳过，不抛异常。
            int v2 = CardTranGuard.Run<int>(delegate() { return "1"; },
                delegate() { throw new InvalidOperationException("bad sql"); }, null, out err);
            Expect("tran intact err", v2 == 0 && err.Length > 0);

            // 成功但事务丢失（1 -> 0）：报 504 outcome_unknown。
            CheckTranDriftThrows("1", "0", false, 504, "outcome_unknown");
            // 成功但新开了未关事务（0 -> 1）：报 409 state_mismatch。
            CheckTranDriftThrows("0", "1", false, 409, "state_mismatch");
            // SQL 异常且事务被回滚（1 -> 0，如死锁 1205）：绝不吞掉，报 504 outcome_unknown。
            CheckTranDriftThrows("1", "0", true, 504, "outcome_unknown");
            // SQL 异常且 @@TRANCOUNT 读不到（连接断）：报 504 outcome_unknown。
            CheckTranDriftThrows("1", "", true, 504, "outcome_unknown");
            // SQL 异常且事务计数漂移仍存活（1 -> 2）：报 409 state_mismatch。
            CheckTranDriftThrows("1", "2", true, 409, "state_mismatch");
        }

        static void CheckTranDriftThrows(string before, string after, bool failWork, int wantStatus, string wantCode)
        {
            int calls = 0;
            bool drifted = false;
            Func<string> readTran = delegate()
            {
                calls++;
                if (calls == 1) { return before; }
                if (after.Length == 0) { throw new InvalidOperationException("conn lost"); }
                return after;
            };
            try
            {
                string err;
                CardTranGuard.Run<int>(readTran,
                    delegate()
                    {
                        if (failWork) { throw new InvalidOperationException("deadlock"); }
                        return 1;
                    },
                    delegate(string b, string a, Exception ex) { drifted = true; },
                    out err);
                Expect("tran drift must throw " + before + "->" + after, false);
            }
            catch (BridgeException ex)
            {
                Expect("tran drift status " + before + "->" + after, ex.Status == wantStatus && ex.Code == wantCode && drifted);
            }
        }

        static void CheckMetaLoadDegrade()
        {
            // 事务完好时，缺列或无权限跳过该表并记录审计，其余元数据表照常加载，不中断下单。
            List<string> notes = new List<string>();
            CardMeta meta = SaleCardDefaults.LoadMetaWith(
                delegate(string table)
                {
                    if (table == "SA_ReferFillConfig") { throw new InvalidOperationException("Invalid column name 'bcellcheckfill'"); }
                    if (table == "SA_VoucherCellCheck") { throw new InvalidOperationException("SELECT permission was denied"); }
                    List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
                    Dictionary<string, object> row = new Dictionary<string, object>();
                    row["cardsection"] = "T";
                    row["fieldname"] = "cbustype";
                    row["addnewdefaultvalue"] = "0:普通销售";
                    rows.Add(row);
                    return rows;
                },
                delegate() { return "1"; },
                null,
                delegate(string text) { notes.Add(text); });
            Expect("meta loaded fieldcfg", meta.Defaults.Count == 1);
            Expect("meta load errors 2", meta.LoadErrors.Count == 2);
            Expect("meta notes 2", notes.Count == 2 && notes[0].IndexOf("SA_ReferFillConfig", StringComparison.Ordinal) >= 0);

            // 元数据加载期间事务丢失（1 -> 0）：必须中止 504。
            int calls = 0;
            try
            {
                SaleCardDefaults.LoadMetaWith(
                    delegate(string table) { throw new InvalidOperationException("deadlock"); },
                    delegate() { calls++; return calls == 1 ? "1" : "0"; },
                    null,
                    null);
                Expect("meta lost tran must throw", false);
            }
            catch (BridgeException ex)
            {
                Expect("meta lost tran 504", ex.Status == 504 && ex.Code == "outcome_unknown");
            }
        }

        static void Expect(string name, bool ok)
        {
            SaleCardDefaultsSelfTest.Expect(name, ok);
        }
    }
}
