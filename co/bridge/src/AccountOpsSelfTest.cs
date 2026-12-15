using System;
using System.Collections.Generic;
using System.IO;

namespace U8Co
{
    // 账套维护离线自检：覆盖范围解析、配置校验、结构性保护、计划与磁盘空间、命名模板、专用密钥认证、
    // 通道快照识别、请求解析、持久化文件锁、产物记录与重启中断恢复。不连数据库，不触碰 U8 目录。
    internal static class AccountOpsSelfTest
    {
        public static void Run()
        {
            AccountSqlGuardSelfTest.Run();
            CheckRangeParsing();
            CheckProtectionLayers();
            CheckConfigValidation();
            AccountJobSelfTest.Run();
            CheckDedicatedAuthKey();
            CheckPlanDiskAndNaming();
            CheckLaneSnapshotDetection();
            CheckRequestParsers();
            CheckSameSqlHost();
        }

        static void CheckRangeParsing()
        {
            AccountSpan[] spans = AccountRange.ParseTargets("801-803,998", "targets");
            Assert(AccountRange.Contains(spans, "801") && AccountRange.Contains(spans, "802"), "range 801/802");
            Assert(AccountRange.Contains(spans, "803") && AccountRange.Contains(spans, "998"), "range 803/998");
            Assert(!AccountRange.Contains(spans, "999"), "range excludes 999");
            Assert(AccountRange.FormatTargets(spans) == "801-803,998", "format targets");

            AccountSpan[] fromList = AccountRange.ParseTargetsList(new string[] { "802", "998-999" }, "targets");
            Assert(AccountRange.Contains(fromList, "802") && AccountRange.Contains(fromList, "999"), "list targets");

            ExpectInvalid("empty", delegate { AccountRange.ParseTargets("", "targets"); });
            ExpectInvalid("inverted", delegate { AccountRange.ParseTargets("803-801", "targets"); });
            ExpectInvalid("two digits", delegate { AccountRange.ParseTargets("80", "targets"); });
            ExpectInvalid("four digits", delegate { AccountRange.ParseTargets("8010", "targets"); });
            ExpectInvalid("extra dash", delegate { AccountRange.ParseTargets("801-802-803", "targets"); });
        }

        static void CheckProtectionLayers()
        {
            BridgeConfig disabled = new BridgeConfig();
            ExpectBridge("disabled", 403, "feature_disabled", delegate { AccountRange.CheckTargetAllowed(disabled, "802"); });

            BridgeConfig cfg = SampleConfig();
            AccountRange.CheckTargetAllowed(cfg, "802");
            ExpectBridge("readonly target", 403, "account_protected", delegate { AccountRange.CheckTargetAllowed(cfg, "801"); });
            ExpectBridge("protect target", 403, "account_protected", delegate { AccountRange.CheckTargetAllowed(cfg, "803"); });
            ExpectBridge("out of range", 403, "account_protected", delegate { AccountRange.CheckTargetAllowed(cfg, "999"); });

            BridgeConfig prodCfg = SampleConfig();
            prodCfg.AllowedAccounts = new string[] { "802" };
            prodCfg.TestAccounts = new string[0];
            ExpectInvalid("config prod overlap", delegate { AccountRange.CheckNoProductionOverlap(prodCfg, prodCfg.AccountOps); });
            ExpectBridge("runtime prod target", 403, "account_protected", delegate { AccountRange.CheckTargetAllowed(prodCfg, "802"); });
            prodCfg.TestAccounts = new string[] { "802" };
            AccountRange.CheckNoProductionOverlap(prodCfg, prodCfg.AccountOps);
            AccountRange.CheckTargetAllowed(prodCfg, "802");
        }

        static void CheckConfigValidation()
        {
            Dictionary<string, object> raw = ValidRawConfig();
            raw["accPath"] = @"D:\U8Lanes";
            raw["namePrefix"] = "【测试】";
            raw["nameTemplate"] = "{prefix}{target}-{sourceName}";
            raw["maxNameLength"] = 36;
            raw["referenceAccount"] = "803";
            raw["holdAuthBatchSize"] = 1500;
            raw["lockTimeoutMs"] = 4000;
            raw["minDataDriveFreeGb"] = 20;
            raw["minBackupDriveFreeGb"] = 8;
            raw["secretFile"] = "account-ops.hex";
            AccountOpsConfig ops = AccountOpsConfig.Parse(raw, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            Assert(ops.Enabled && ops.HoldAuthBatchSize == 1500 && ops.LockTimeoutMs == 4000, "parsed thresholds");
            Assert(ops.EffectiveAccPath() == "D:\\U8Lanes\\", "accPath trailing backslash");
            Assert(ops.NamePrefix == "【测试】" && ops.NameTemplate == "{prefix}{target}-{sourceName}", "name prefix and template");
            Assert(ops.ReferenceAccount == "803" && ops.MaxNameLength == 36, "ref acc and max name");
            Assert(AccountOpsConfigExtra.IsLocalSqlServer("localhost"), "local sql");
            Assert(!AccountOpsConfigExtra.IsLocalSqlServer("198.51.100.10"), "remote sql");

            CheckConfigRejects();
        }

        static void CheckConfigRejects()
        {
            ExpectInvalid("unknown key", delegate
            {
                Dictionary<string, object> bad = ValidRawConfig();
                bad["nope"] = true;
                AccountOpsConfig.Parse(bad, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            });
            ExpectInvalid("overlap u8Home", delegate
            {
                Dictionary<string, object> bad = ValidRawConfig();
                bad["dataRoot"] = @"C:\U8SOFT\Lanes";
                AccountOpsConfig.Parse(bad, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            });
            ExpectInvalid("batch >= 5000", delegate
            {
                Dictionary<string, object> bad = ValidRawConfig();
                bad["holdAuthBatchSize"] = 5000;
                AccountOpsConfig.Parse(bad, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            });
            ExpectInvalid("keep exclude overlap", delegate
            {
                Dictionary<string, object> bad = ValidRawConfig();
                bad["keepOperators"] = new object[] { "op001" };
                bad["excludeOperators"] = new object[] { "OP001" };
                AccountOpsConfig.Parse(bad, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            });
            ExpectInvalid("removed maintenanceSqlFile rejected", delegate
            {
                Dictionary<string, object> bad = ValidRawConfig();
                bad["maintenanceSqlFile"] = "maintenance-sql.json";
                AccountOpsConfig.Parse(bad, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            });
            ExpectInvalid("secret file outside root", delegate
            {
                Dictionary<string, object> bad = ValidRawConfig();
                bad["secretFile"] = @"D:\other\secret.hex";
                AccountOpsConfig.Parse(bad, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            });
            ExpectInvalid("missing secretFile when enabled", delegate
            {
                Dictionary<string, object> bad = ValidRawConfig();
                bad.Remove("secretFile");
                AccountOpsConfig.Parse(bad, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            });
            ExpectInvalid("missing namePrefix when enabled", delegate
            {
                Dictionary<string, object> bad = ValidRawConfig();
                bad.Remove("namePrefix");
                AccountOpsConfig.Parse(bad, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            });
            ExpectInvalid("nameTemplate without prefix token", delegate
            {
                Dictionary<string, object> bad = ValidRawConfig();
                bad["nameTemplate"] = "{target} {sourceName}";
                AccountOpsConfig.Parse(bad, @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            });
        }

        static void CheckDedicatedAuthKey()
        {
            AccountOpsConfig ops = new AccountOpsConfig();
            string acctHex = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
            string otherHex = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
            AccountOpsConfigExtra.ParseSecretText(ops, acctHex);
            byte[] otherMac = Crypto.MacKey(Crypto.ParseHexLower(otherHex));

            long now = Auth.UnixNow();
            string ts = now.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string nonce1 = "aabbccddeeff00112233445566778899";
            string nonce2 = "aabbccddeeff001122334455667788aa";
            byte[] body = new byte[0];

            AuthAttempt good = new AuthAttempt();
            good.Method = "GET";
            good.Path = "/u8co/v1/accounts/list";
            good.Ts = ts;
            good.Nonce = nonce1;
            good.Body = body;
            good.Ip = "192.0.2.20";
            good.Now = now;
            good.Sig = Auth.Sign(ops.MacKey, good.Method, good.Path, good.Ts, good.Nonce, body);
            Assert(Auth.AllowWith(ops.MacKey, new string[] { "192.0.2.20" }, good), "dedicated key accepted");

            AuthAttempt wrongKey = new AuthAttempt();
            wrongKey.Method = "GET";
            wrongKey.Path = "/u8co/v1/accounts/list";
            wrongKey.Ts = ts;
            wrongKey.Nonce = nonce2;
            wrongKey.Body = body;
            wrongKey.Ip = "192.0.2.20";
            wrongKey.Now = now;
            wrongKey.Sig = Auth.Sign(otherMac, wrongKey.Method, wrongKey.Path, wrongKey.Ts, wrongKey.Nonce, body);
            Assert(!Auth.AllowWith(ops.MacKey, new string[] { "192.0.2.20" }, wrongKey), "bridge key rejected");
        }

        static void CheckPlanDiskAndNaming()
        {
            AccountOpsConfig ops = AccountOpsConfig.Parse(ValidRawConfig(), @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            CheckNamingPolicy(ops);

            AccountSourceInfo srcInfo = new AccountSourceInfo();
            srcInfo.Acc = "801";
            srcInfo.Name = "示例公司";
            srcInfo.BeginYear = 2024;
            srcInfo.DataDb = "UFDATA_801_CUSTOM";
            srcInfo.MetaDb = "UFMeta_801";
            AccountPlan plan = AccountPlanBuilder.BuildCopyOrRefresh(ops, "copy", srcInfo, "802", "【测试】802 示例公司");
            Assert(plan.SourceDataDb == "UFDATA_801_CUSTOM", "uses registered source DataDb");
            Assert(plan.AccPath == "D:\\U8Lanes\\", "cAcc_Path parent dir");
            Assert(plan.TargetDir == @"D:\U8Lanes\ZT802\2024", "target dir");

            DbFileMeta[] srcFiles = new DbFileMeta[]
            {
                new DbFileMeta("Ufmodel", @"D:\Data\ufdata.mdf", 0, 500),
                new DbFileMeta("Ufmodel_LOG", @"D:\Data\ufdata.ldf", 1, 100)
            };
            FileMove[] moves = AccountPlanBuilder.BuildMoves(srcFiles, plan.TargetDir, "ufdata");
            Assert(moves.Length == 2 && moves[0].TargetPath.EndsWith("ufdata.mdf", StringComparison.OrdinalIgnoreCase), "move mdf");
            ExpectBridge("unsupported file type", 409, "state_mismatch", delegate
            {
                AccountPlanBuilder.BuildMoves(new DbFileMeta[] { new DbFileMeta("fs", @"D:\fs", 2, 10) }, plan.TargetDir, "ufdata");
            });

            Dictionary<string, long> drives = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            drives["D"] = 30 * 1024L;
            AccountPlanBuilder.CheckDiskSpace(drives, ops, 5000);
            drives["D"] = 10 * 1024L;
            ExpectBridge("disk low", 409, "insufficient_disk", delegate
            {
                AccountPlanBuilder.CheckDiskSpace(drives, ops, 5000);
            });
        }

        static void CheckNamingPolicy(AccountOpsConfig ops)
        {
            Assert(AccountPlanBuilder.DefaultAccountName(ops, "801", "示例公司", "802") == "【测试】802 示例公司", "default template");
            Assert(AccountPlanBuilder.DefaultAccountName(ops, "801", "", "802") == "【测试】802", "empty sourceName trimmed");
            string longSrc = new string('甲', 60);
            string trunc40 = AccountNamePolicy.RenderTemplate(ops, "801", longSrc, "802", 40);
            Assert(trunc40.Length == 40 && trunc40.StartsWith("【测试】802 ", StringComparison.Ordinal), "catalog 40 truncate");
            string trunc12 = AccountNamePolicy.RenderTemplate(ops, "801", longSrc, "802", 12);
            Assert(trunc12.Length == 12 && trunc12.StartsWith("【测试】", StringComparison.Ordinal), "custom truncate keeps prefix");

            Assert(AccountNamePolicy.ValidateRequestName(ops, "【测试】802 自定义", 40) == "【测试】802 自定义", "prefixed request ok");
            ExpectBridge("missing prefix 400", 400, "bad_request", delegate
            {
                AccountNamePolicy.ValidateRequestName(ops, "802 示例公司", 40);
            });
            ExpectBridge("too long 400", 400, "bad_request", delegate
            {
                AccountNamePolicy.ValidateRequestName(ops, "【测试】" + new string('乙', 40), 40);
            });

            Assert(AccountNamePolicy.ResolveForRefresh(ops, "【测试】保留名", "801", "示例公司", "802", 40) == "【测试】保留名", "refresh keeps prefixed");
            Assert(AccountNamePolicy.ResolveForRefresh(ops, "旧名无前缀", "801", "示例公司", "802", 40) == "【测试】802 示例公司", "refresh upgrades unprefixed");
            Assert(AccountNamePolicy.ResolveForAdopt(ops, "801", "示例公司", "802", 40) == "【测试】802 示例公司", "adopt uses template");

            AccountNamePolicy.VerifyStoredName("【测试】802 示例公司", "【测试】", "【测试】802 示例公司");
            ExpectBridge("stored without prefix", 409, "name_prefix_mismatch", delegate
            {
                AccountNamePolicy.VerifyStoredName("802 示例公司", "【测试】", "【测试】802 示例公司");
            });
            ExpectBridge("stored mismatch", 409, "name_prefix_mismatch", delegate
            {
                AccountNamePolicy.VerifyStoredName("【测试】别的名字", "【测试】", "【测试】802 示例公司");
            });
        }

        static void CheckLaneSnapshotDetection()
        {
            Assert(AccountSql.IsLaneSnapshotName("UFDATA_802_2024_u8co_e2e_802_snap", "802", null), "snap data");
            Assert(AccountSql.IsLaneSnapshotName("UFMeta_802_u8co_e2e_snap", "802", null), "snap meta");
            Assert(AccountSql.IsLaneSnapshotName("UFDATA_802_2024_custom_snap", "802", "_custom_snap"), "custom marker");
            Assert(!AccountSql.IsLaneSnapshotName("UFDATA_801_2024_u8co_e2e_801_snap", "802", null), "other acc snap");
            Assert(!AccountSql.IsLaneSnapshotName("UFDATA_802_2024", "802", null), "normal db");
        }

        static void CheckRequestParsers()
        {
            AccountOpsConfig ops = AccountOpsConfig.Parse(ValidRawConfig(), @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            Dictionary<string, object> copyBody = new Dictionary<string, object>();
            copyBody["source"] = "801";
            copyBody["target"] = "802";
            copyBody["name"] = "【测试】802 示例";
            copyBody["dry_run"] = true;
            AccountOpRequest req = AccountOpsRoute.ParsePost(AccountOpsRoute.CopyPath, copyBody, ops);
            Assert(req.Action == "copy" && req.DryRun && req.Name == "【测试】802 示例", "parse copy");

            ExpectBridge("copy name without prefix", 400, "bad_request", delegate
            {
                Dictionary<string, object> bad = new Dictionary<string, object>();
                bad["source"] = "801";
                bad["target"] = "802";
                bad["name"] = "示例公司802";
                AccountOpsRoute.ParsePost(AccountOpsRoute.CopyPath, bad, ops);
            });

            Dictionary<string, object> cleanBody = new Dictionary<string, object>();
            cleanBody["job_id"] = "copy_802_20261215120000_abcd1234";
            cleanBody["dry_run"] = true;
            AccountOpRequest creq = AccountOpsRoute.ParsePost(AccountOpsRoute.CleanupPath, cleanBody);
            Assert(creq.Action == "cleanup" && creq.JobId == "copy_802_20261215120000_abcd1234" && creq.DryRun, "parse cleanup");

            ExpectBridge("bad cleanup job id", 400, "bad_request", delegate
            {
                Dictionary<string, object> bad = new Dictionary<string, object>();
                bad["job_id"] = "../bad";
                AccountOpsRoute.ParsePost(AccountOpsRoute.CleanupPath, bad);
            });
            ExpectBridge("adopt confirm mismatch", 400, "bad_request", delegate
            {
                Dictionary<string, object> bad = new Dictionary<string, object>();
                bad["target"] = "802";
                bad["source"] = "801";
                bad["confirm"] = "803";
                AccountOpsRoute.ParsePost(AccountOpsRoute.AdoptPath, bad);
            });
            Assert(AccountOpsCleanup.IsSafeBackupPath(@"D:\U8Backups", @"D:\U8Backups\a.bak"), "safe bak path");
            Assert(!AccountOpsCleanup.IsSafeBackupPath(@"D:\U8Backups", @"D:\Other\a.bak"), "outside bak path");
            Assert(!AccountOpsCleanup.IsSafeBackupPath(@"D:\U8Backups", @"D:\U8Backups\..\a.bak"), "dotdot bak path");
        }

        static void CheckSameSqlHost()
        {
            Assert(AccountOpsCleanup.IsSameSqlHost("U8HOST01", "U8HOST01"), "same sql host exact");
            Assert(AccountOpsCleanup.IsSameSqlHost("U8HOST01", "u8host01"), "same sql host ignore case");
            Assert(AccountOpsCleanup.IsSameSqlHost(" U8HOST01 ", "u8host01"), "same sql host trimmed");
            Assert(!AccountOpsCleanup.IsSameSqlHost("SQLHOST02", "U8HOST01"), "different sql host");
            Assert(!AccountOpsCleanup.IsSameSqlHost(null, "U8HOST01"), "null sql host");
            Assert(!AccountOpsCleanup.IsSameSqlHost("", "U8HOST01"), "empty sql host");
            Assert(!AccountOpsCleanup.IsSameSqlHost("   ", "U8HOST01"), "blank sql host");
            Assert(!AccountOpsCleanup.IsSameSqlHost("U8HOST01", null), "null bridge host");
            Assert(!AccountOpsCleanup.IsSameSqlHost("U8HOST01", ""), "empty bridge host");
            Assert(!AccountOpsCleanup.IsSameSqlHost("", ""), "both hosts empty");
            Assert(!AccountOpsCleanup.IsSqlHostSameMachine(null, null), "null conn fail-closed");
        }

        static BridgeConfig SampleConfig()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.ReadOnlyAccounts = new string[] { "801" };
            cfg.AccountOps = AccountOpsConfig.Parse(ValidRawConfig(), @"C:\U8SOFT", @"C:\ProgramData\U8Co\u8co");
            return cfg;
        }

        static Dictionary<string, object> ValidRawConfig()
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["enabled"] = true;
            m["targets"] = "801-803";
            m["protect"] = new object[] { "803" };
            m["dataRoot"] = @"D:\U8Lanes";
            m["backupRoot"] = @"D:\U8Backups";
            m["namePrefix"] = "【测试】";
            m["secretFile"] = "account-ops.hex";
            m["keepOperators"] = new object[] { "op001" };
            m["excludeOperators"] = new object[] { "op002" };
            m["systemBackup"] = false;
            return m;
        }

        static void Assert(bool cond, string label)
        {
            if (!cond)
            {
                throw new InvalidOperationException("AccountOpsSelfTest: " + label);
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
            throw new InvalidOperationException("AccountOpsSelfTest expected InvalidOperationException: " + label);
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
                throw new InvalidOperationException("AccountOpsSelfTest " + label + " got " + ex.Status + "/" + ex.Code);
            }
            throw new InvalidOperationException("AccountOpsSelfTest expected BridgeException: " + label);
        }
    }
}
