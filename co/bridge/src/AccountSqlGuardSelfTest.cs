using System;
using System.Collections.Generic;

namespace U8Co
{
    // 账套维护 SQL 词法守卫、版本化数据文件与行计数/来源证明的离线自检（由 AccountOpsSelfTest.Run 调用）。
    internal static class AccountSqlGuardSelfTest
    {
        public static void Run()
        {
            CheckDataFilePinned();
            CheckEveryCopiedTableColumnPassesGuard();
            CheckLexerQuotedIdentifiersAndWrapper();
            CheckSqlGuardRejectsUnsafeSql();
            CheckRowGuardAndProvenance();
            CheckErrorClassificationAndNullPredicates();
        }

        static void CheckDataFilePinned()
        {
            AccountCopyData data = AccountCopyData.LoadEmbedded();
            Assert(data.Version == 1, "data version 1");
            Assert(data.CoreTables.Length == 6, "6 core tables");
            Assert(data.CoreDeleteOrder.Length == 6, "6 delete order");
            Assert(data.RuntimeTables.Length == 7, "7 runtime tables");
            Assert(data.FindTable("UA_Log") != null && data.FindTable("UA_Log").Batched, "UA_Log batched (FK to UA_Account, large)");
            AccountTableSpec sub = data.FindTable("UA_Account_sub");
            Assert(sub != null && sub.ExcludeColumn == "cSub_Id" && sub.ExcludeValues.Length == 1 && sub.ExcludeValues[0] == "PP",
                "PP exclusion pinned");
            AccountTableSpec hold = data.FindTable("UA_HoldAuth");
            Assert(hold != null && hold.Batched && hold.UserColumn == "cUser_Id", "UA_HoldAuth batched");
            Assert(data.FormatDataDb("801", 2024) == "UFDATA_801_2024", "format data db");
            Assert(data.FormatMetaDb("801") == "UFMeta_801", "format meta db");
            Assert(data.Naming.DefaultNameTemplate == "{prefix}{target} {sourceName}", "default name tpl pinned");
            Assert(data.Naming.AccountNameMaxLength == 40, "cAcc_Name len pinned");
            Assert(data.ExtractDataDbAccount("UFDATA_801_2024") == "801", "extract acc");
            Assert(data.ExtractDataDbAccount("ufmodel") == null, "extract non-ufdata null");

            ExpectInvalid("bad version", delegate { AccountCopyData.Parse("{\"version\":99}"); });
            ExpectInvalid("unknown root key", delegate { AccountCopyData.Parse("{\"version\":1,\"extra\":1}"); });
            ExpectInvalid("invalid json", delegate { AccountCopyData.Parse("{bad"); });
        }

        // 用 res/account-copy.json 中全部 6 张复制表的完整列清单（含 UA_Period.bIsDelete、UA_Account_sub.bIsDelete）验证守卫。
        static void CheckEveryCopiedTableColumnPassesGuard()
        {
            AccountCopyData data = AccountCopyData.Current;
            string[] accCols = data.FindTable("UA_Account").Columns;
            string[] periodCols = data.FindTable("UA_Period").Columns;
            string[] subCols = data.FindTable("UA_Account_sub").Columns;
            string[] holdCols = data.FindTable("UA_HoldAuth").Columns;

            Assert(Array.IndexOf(periodCols, "bIsDelete") >= 0, "UA_Period has bIsDelete");
            Assert(Array.IndexOf(subCols, "bIsDelete") >= 0, "UA_Account_sub has bIsDelete");

            AccountSql.BuildInsertAccountSql(accCols, "801", "802");
            AccountSql.BuildUpdateAccountNameSql("802");
            AccountSql.BuildInsertAccountDbSql("802");
            AccountSql.BuildInsertPeriodSql(periodCols, "801", "802");
            string subSql = AccountSql.BuildInsertAccountSubSql(subCols, "801", "802");
            Assert(subSql.IndexOf("IS NULL OR", StringComparison.Ordinal) >= 0, "sub null-safe");
            Assert(subSql.IndexOf("N'PP'", StringComparison.Ordinal) >= 0, "sub excludes PP");
            AccountSql.BuildInsertIdentityRowSql("802");
            AccountSql.BuildInsertHoldAuthSql(holdCols, "801", "802", new string[] { "op001", "op002" });
            AccountSql.BuildInsertHoldAuthBatchSql(holdCols, "802", "#u8co_hold_final");

            // 非方括号写法的 bIsDelete 也必须通过词法守卫。
            AccountSql.AssertTargetFiltered(
                "INSERT INTO UFSystem.dbo.UA_Period (cAcc_Id, iYear, bIsDelete) SELECT N'802', iYear, bIsDelete FROM UFSystem.dbo.UA_Period WHERE cAcc_Id = N'801';",
                "802");

            for (int i = 0; i < data.CoreTables.Length; i++)
            {
                AccountSql.BuildDeleteTargetSql(data.CoreTables[i], "802");
            }
            for (int i = 0; i < data.RuntimeTables.Length; i++)
            {
                AccountSql.BuildDeleteTargetSql(data.RuntimeTables[i], "802");
            }
            string batchDel = AccountSql.BuildDeleteTargetBatchSql(data.FindTable("UA_HoldAuth"), "802", 2000);
            Assert(batchDel.IndexOf("TOP (2000)", StringComparison.Ordinal) >= 0, "batched delete");

            string[] filtered = AccountCopySchema.FilterWritableColumns(
                data.FindTable("UA_Identity"),
                new string[] { "cAcc_Id", "cVouchType", "iFatherId", "iChildId", "extra_unknown" });
            Assert(filtered.Length == 4 && Array.IndexOf(filtered, "extra_unknown") < 0, "columns allowlist enforced");
            ExpectInvalid("missing required role col", delegate
            {
                AccountCopySchema.FilterWritableColumns(data.FindTable("UA_Identity"), new string[] { "cAcc_Id", "cVouchType" });
            });
        }

        static void CheckLexerQuotedIdentifiersAndWrapper()
        {
            List<SqlTok> toks;
            string reason;
            Assert(SqlLexer.Tokenize("SELECT \"a\"\"b'\", [c]]d]", SqlLexOptions.ForAccountGuard(), out toks, out reason),
                "lex quoted idents");
            Assert(toks.Count == 5 && toks[1].Kind == SqlTokKind.Ident && toks[1].Text == "a\"b'", "double quoted ident escape");
            Assert(toks[3].Kind == SqlTokKind.Ident && toks[3].Text == "c]d", "bracket ident escape");

            string del = AccountSql.BuildDeleteTargetSql(AccountCopyData.Current.FindTable("UA_Period"), "802");
            string wrapped = AccountSql.WrapDmlRowCount(del, "802");
            Assert(wrapped.StartsWith("SET NOCOUNT ON; ", StringComparison.Ordinal)
                && wrapped.EndsWith("SELECT CAST(@@ROWCOUNT AS bigint);", StringComparison.Ordinal), "wrap dml rowcount");
            ExpectInvalid("wrap rejects unsafe sql", delegate
            {
                AccountSql.WrapDmlRowCount("DELETE FROM UFSystem.dbo.[UA_Period];", "802");
            });
        }

        static void CheckSqlGuardRejectsUnsafeSql()
        {
            ExpectInvalid("unfiltered delete", delegate
            {
                AccountSql.AssertTargetFiltered("DELETE FROM UFSystem.dbo.[UA_HoldAuth];", "802");
            });
            ExpectInvalid("wrong target delete", delegate
            {
                AccountSql.AssertTargetFiltered("DELETE FROM UFSystem.dbo.[UA_HoldAuth] WHERE [cAcc_Id] = N'801';", "802");
            });
            ExpectInvalid("wrong col delete", delegate
            {
                AccountSql.AssertTargetFiltered("DELETE FROM UFSystem.dbo.[UA_HoldAuth] WHERE [cUser_Id] = N'802';", "802");
            });
            ExpectInvalid("or 1=1 delete", delegate
            {
                AccountSql.AssertTargetFiltered("DELETE FROM UFSystem.dbo.[UA_HoldAuth] WHERE [cAcc_Id] = N'802' OR 1=1;", "802");
            });
            ExpectInvalid("multi stmt delete", delegate
            {
                AccountSql.AssertTargetFiltered("DELETE FROM UFSystem.dbo.[UA_Account] WHERE [cAcc_Id] = N'802'; DROP TABLE x;", "802");
            });
            ExpectInvalid("comment injection", delegate
            {
                AccountSql.AssertTargetFiltered("DELETE FROM UFSystem.dbo.[UA_Account] WHERE [cAcc_Id] = N'802' -- x", "802");
            });
            ExpectInvalid("tablock hint", delegate
            {
                AccountSql.AssertTargetFiltered("DELETE FROM UFSystem.dbo.[UA_HoldAuth] WITH (TABLOCK) WHERE [cAcc_Id] = N'802';", "802");
            });
            ExpectInvalid("update literal forbidden", delegate
            {
                AccountSql.AssertTargetFiltered("UPDATE UFSystem.dbo.[UA_Account] WITH (ROWLOCK) SET [cAcc_Name] = N'x' WHERE [cAcc_Id] = N'802';", "802");
            });
            ExpectInvalid("update wrong table", delegate
            {
                AccountSql.AssertTargetFiltered("UPDATE UFSystem.dbo.[UA_HoldAuth] WITH (ROWLOCK) SET [cAcc_Name] = @accName WHERE [cAcc_Id] = N'802';", "802");
            });
            ExpectInvalid("update wrong column", delegate
            {
                AccountSql.AssertTargetFiltered("UPDATE UFSystem.dbo.[UA_Account] WITH (ROWLOCK) SET [cAcc_Path] = @accName WHERE [cAcc_Id] = N'802';", "802");
            });
            ExpectInvalid("update or 1=1", delegate
            {
                AccountSql.AssertTargetFiltered("UPDATE UFSystem.dbo.[UA_Account] WITH (ROWLOCK) SET [cAcc_Name] = @accName WHERE [cAcc_Id] = N'802' OR 1=1;", "802");
            });
            CheckSetRuleRejects();
            CheckInsertRejects();
        }

        static void CheckSetRuleRejects()
        {
            ExpectInvalid("second SET in rename update", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "UPDATE UFSystem.dbo.[UA_Account] WITH (ROWLOCK) SET [cAcc_Name] = @accName WHERE [cAcc_Id] = N'802' SET NOCOUNT ON;",
                    "802");
            });
            ExpectInvalid("SET inside delete", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "DELETE FROM UFSystem.dbo.[UA_Period] WHERE [cAcc_Id] = N'802' SET NOCOUNT ON;",
                    "802");
            });
            ExpectInvalid("SET inside insert", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_Period] ([cAcc_Id]) VALUES (N'802') SET NOCOUNT ON;",
                    "802");
            });
        }

        static void CheckInsertRejects()
        {
            ExpectInvalid("insert non-literal acc", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_Period] ([cAcc_Id], [bIsDelete]) SELECT [cAcc_Id], [bIsDelete] FROM UFSystem.dbo.[UA_Period] WHERE [cAcc_Id] = N'802';",
                    "802");
            });
            ExpectInvalid("insert wrong literal", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_Period] ([cAcc_Id], [bIsDelete]) VALUES (N'801', 0);", "802");
            });
            ExpectInvalid("insert runtime table", delegate
            {
                AccountSql.AssertTargetFiltered("INSERT INTO UFSystem.dbo.[UA_Message] ([Account]) VALUES (N'802');", "802");
            });
            ExpectInvalid("insert union", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_HoldAuth] ([cAcc_Id]) SELECT N'802' FROM #a UNION SELECT N'801' FROM #b;", "802");
            });
            ExpectInvalid("insert tablockx", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_HoldAuth] WITH (TABLOCKX) ([cAcc_Id]) VALUES (N'802');", "802");
            });
            CheckBypassRejects();
        }

        // 专项覆盖审阅发现的两类绕过：双引号标识符夹带单引号隐藏注释/第二条 DELETE，以及 INSERT…SELECT 尾部拼接第二条 INSERT。
        static void CheckBypassRejects()
        {
            ExpectInvalid("double-quoted ident bypass with comment", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_Period] ([cAcc_Id]) SELECT N'802' FROM UFSystem.dbo.[UA_Period] AS \"x'\" WHERE 1=0 DELETE FROM UFSystem.dbo.UA_Period --'",
                    "802");
            });
            ExpectInvalid("double-quoted ident escape bypass", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_Period] ([cAcc_Id]) SELECT N'802' FROM UFSystem.dbo.[UA_Period] AS \"a\"\"b'\" WHERE [cAcc_Id] = N'801' DELETE FROM UFSystem.dbo.[UA_Period]",
                    "802");
            });
            ExpectInvalid("second insert in select tail without semicolon", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_Period] ([cAcc_Id]) SELECT N'802' FROM UFSystem.dbo.[UA_Period] WHERE [cAcc_Id] = N'801' INSERT INTO UFSystem.dbo.[UA_Identity] ([cAcc_Id], [cVouchType], [iFatherId], [iChildId]) VALUES (N'801', N'01', 1, 1)",
                    "802");
            });
            ExpectInvalid("multi statement insert with semicolon", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_Period] ([cAcc_Id]) VALUES (N'802'); INSERT INTO UFSystem.dbo.[UA_Period] ([cAcc_Id]) VALUES (N'801');",
                    "802");
            });
            ExpectInvalid("insert select wrong source table", delegate
            {
                AccountSql.AssertTargetFiltered(
                    "INSERT INTO UFSystem.dbo.[UA_Period] ([cAcc_Id]) SELECT N'802' FROM UFSystem.dbo.[UA_Account] WHERE [cAcc_Id] = N'801';",
                    "802");
            });
        }

        static void CheckRowGuardAndProvenance()
        {
            AccountRowGuard.AssertRowCount("UA_Period", "INSERT", 36, 36);
            ExpectBridge("rowcount mismatch", 409, "rowcount_mismatch", delegate
            {
                AccountRowGuard.AssertRowCount("UA_Period", "DELETE", 36, 37);
            });
            Assert(AccountRowGuard.MaxBatchIterations(0, 2000) == 1, "iter cap 0");
            Assert(AccountRowGuard.MaxBatchIterations(1, 2000) == 2, "iter cap 1");
            Assert(AccountRowGuard.MaxBatchIterations(4000, 2000) == 3, "iter cap exact");
            Assert(AccountRowGuard.MaxBatchIterations(4001, 2000) == 4, "iter cap plus 1");
            ExpectInvalid("iter cap zero batch", delegate { AccountRowGuard.MaxBatchIterations(10, 0); });
            CheckDbProofMatching();

            RestoreHistoryRecord okRec = new RestoreHistoryRecord();
            okRec.RestoreHistoryId = 1001;
            okRec.RestoreDate = new DateTime(2026, 9, 29, 8, 57, 13, DateTimeKind.Utc);
            okRec.SourceDatabaseName = "UFDATA_801_2024";
            ProvenanceProof proof = AccountRowGuard.VerifyAdoptProvenance("UFDATA_802_2024", "802", "801", okRec);
            Assert(proof.Kind == "adopt_restore_history" && proof.RestoreHistoryId == 1001, "adopt proof ok");
            Assert(proof.Detail.IndexOf("UFDATA_801_2024", StringComparison.Ordinal) >= 0, "adopt detail");

            ExpectBridge("no history", 409, "adopt_unverified", delegate
            {
                AccountRowGuard.VerifyAdoptProvenance("UFDATA_802_2024", "802", "801", null);
            });
            RestoreHistoryRecord sameDb = new RestoreHistoryRecord();
            sameDb.SourceDatabaseName = "UFDATA_802_2024";
            ExpectBridge("same db restore", 409, "adopt_unverified", delegate
            {
                AccountRowGuard.VerifyAdoptProvenance("UFDATA_802_2024", "802", "801", sameDb);
            });
            RestoreHistoryRecord otherAcc = new RestoreHistoryRecord();
            otherAcc.SourceDatabaseName = "UFDATA_803_2024";
            ExpectBridge("source mismatch", 409, "adopt_unverified", delegate
            {
                AccountRowGuard.VerifyAdoptProvenance("UFDATA_802_2024", "802", "801", otherAcc);
            });
            RestoreHistoryRecord templateDb = new RestoreHistoryRecord();
            templateDb.SourceDatabaseName = "ufmodel";
            ExpectBridge("non-ufdata source", 409, "adopt_unverified", delegate
            {
                AccountRowGuard.VerifyAdoptProvenance("UFDATA_802_2024", "802", "801", templateDb);
            });
        }

        static void CheckDbProofMatching()
        {
            AccountDbProof rec = new AccountDbProof();
            rec.Name = "UFDATA_802_2024";
            rec.DatabaseId = 12;
            rec.CreateDateUtc = "2026-12-15T01:02:03.456";
            rec.RestoreHistoryId = 500;
            AccountDbProof live = new AccountDbProof();
            live.Name = "UFDATA_802_2024";
            live.DatabaseId = 12;
            live.CreateDateUtc = "2026-12-15T01:02:03.456";
            live.RestoreHistoryId = 500;
            Assert(AccountRowGuard.MatchesDbProof(rec, live), "proof exact match");
            live.CreateDateUtc = "2026-12-15T09:00:00.000";
            Assert(!AccountRowGuard.MatchesDbProof(rec, live), "proof create_date mismatch");
            live.CreateDateUtc = rec.CreateDateUtc;
            live.RestoreHistoryId = 501;
            Assert(!AccountRowGuard.MatchesDbProof(rec, live), "proof restore_history_id mismatch");
            live.RestoreHistoryId = 500;
            live.DatabaseId = 13;
            Assert(!AccountRowGuard.MatchesDbProof(rec, live), "proof db_id mismatch");

            // msdb 还原历史被例行清理后（live.RestoreHistoryId == 0），按 database_id + create_date 仍应判定匹配并回报缺失。
            live.DatabaseId = 12;
            live.RestoreHistoryId = 0;
            Assert(AccountRowGuard.MatchesDbProof(rec, live), "proof matches when msdb history purged");
            Assert(AccountRowGuard.IsRestoreHistoryPurged(rec, live), "purged msdb history flagged");
            live.CreateDateUtc = "2026-12-15T09:00:00.000";
            Assert(!AccountRowGuard.MatchesDbProof(rec, live), "purged history still requires create_date match");

            AccountPlan plan = new AccountPlan();
            plan.Action = "cleanup";
            plan.Target = "802";
            plan.MissingRestoreHistoryDbs = new string[] { "UFDATA_802_2024" };
            Dictionary<string, object> planDict = plan.ToDict();
            Assert(planDict.ContainsKey("msdb_restore_history_missing"), "plan reports missing msdb history");
        }

        static void CheckErrorClassificationAndNullPredicates()
        {
            string code;
            string msg;
            AccountRowGuard.ClassifySqlNumber(1222, out code, out msg);
            Assert(code == "lock_timeout", "1222 lock_timeout");
            AccountRowGuard.ClassifySqlNumber(1205, out code, out msg);
            Assert(code == "deadlock", "1205 deadlock");
            AccountRowGuard.ClassifySqlNumber(1105, out code, out msg);
            Assert(code == "insufficient_disk", "1105 disk");
            AccountRowGuard.ClassifySqlNumber(99999, out code, out msg);
            Assert(code == "sql_error" && msg.IndexOf("SELECT", StringComparison.OrdinalIgnoreCase) < 0, "safe sql error");
            Assert(AccountRowGuard.IsRetryableSqlErrorNumber(1222) && AccountRowGuard.IsRetryableSqlErrorNumber(1205), "retryable");
            Assert(!AccountRowGuard.IsRetryableSqlErrorNumber(547), "non-retryable");
            AccountRowGuard.ClassifySqlNumber(547, out code, out msg);
            Assert(code == "rowcount_mismatch", "547 concurrent write -> rowcount_mismatch");
            Assert(AccountRowGuard.ConcurrentWriteError(new InvalidOperationException("x")) == null, "non-sql not mapped");

            AccountTableSpec sup = AccountCopyData.Current.FindTable("UA_SupAuths");
            string pred = AccountSql.BuildNonTargetPredicate(sup, "802");
            Assert(pred == "([cAcc_ID] IS NULL OR [cAcc_ID] <> N'802')", "null-safe non-target predicate");
        }

        static void Assert(bool cond, string label)
        {
            if (!cond)
            {
                throw new InvalidOperationException("AccountSqlGuardSelfTest: " + label);
            }
        }

        static void ExpectInvalid(string label, Action act)
        {
            try
            {
                act();
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("AccountSqlGuardSelfTest expected InvalidOperationException: " + label);
        }

        static void ExpectBridge(string label, int status, string code, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                if (ex.Status == status && ex.Code == code)
                {
                    return;
                }
                throw new InvalidOperationException("AccountSqlGuardSelfTest " + label + " got " + ex.Status + "/" + ex.Code);
            }
            throw new InvalidOperationException("AccountSqlGuardSelfTest expected BridgeException: " + label);
        }
    }
}
