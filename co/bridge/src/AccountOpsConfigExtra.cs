using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace U8Co
{
    // AccountOpsConfig 扩展字段解析、密钥文件加载与本机 SQL 判断（拆出以保持单文件 <= 500 行、单函数低复杂度）。
    internal static class AccountOpsConfigExtra
    {
        public static void ParseExtras(AccountOpsConfig ops, Dictionary<string, object> sec, string bridgeRoot)
        {
            ops.SecretFile = ReadOptionalUnderRoot(sec, "secretFile", bridgeRoot);
            if (ops.Enabled && string.IsNullOrEmpty(ops.SecretFile))
            {
                throw new InvalidOperationException("accountOps.enabled 为 true 时必须配置 accountOps.secretFile");
            }
            ops.AllowedClients = ReadClients(sec);
            ops.AccPath = ReadOptionalAccPath(sec);
            ops.NamePrefix = ReadOptionalText(sec, "namePrefix", 20);
            ops.NameTemplate = ReadOptionalText(sec, "nameTemplate", 80);
            ops.MaxNameLength = ReadInt(sec, "maxNameLength", 0, 10, 120);
            AccountNamePolicy.ValidateConfig(ops);
            ops.ReferenceAccount = ReadOptionalAccount(sec, "referenceAccount");
            ops.DbOwners = ReadAccountStringMap(sec, "dbOwners", false);
            ops.LaneSnapshotMarker = ReadOptionalText(sec, "laneSnapshotMarker", 64);
            ops.LaneDirPattern = ReadOptionalLaneDir(sec);
            ops.LaneSessionFile = ReadOptionalText(sec, "laneSessionFile", 64);
            ops.LaneRoots = ReadAccountStringMap(sec, "laneRoots", true);
            ParseThresholds(ops, sec);
        }

        static void ParseThresholds(AccountOpsConfig ops, Dictionary<string, object> sec)
        {
            ops.MinDataDriveFreeGb = ReadInt(sec, "minDataDriveFreeGb", 15, 0, 10000);
            ops.MinBackupDriveFreeGb = ReadInt(sec, "minBackupDriveFreeGb", 5, 0, 10000);
            ops.ShortTimeoutSeconds = ReadInt(sec, "shortTimeoutSeconds", 30, 5, 600);
            ops.TxnTimeoutSeconds = ReadInt(sec, "txnTimeoutSeconds", 120, 10, 1800);
            ops.BackupTimeoutSeconds = ReadInt(sec, "backupTimeoutSeconds", 1800, 60, 14400);
            ops.LockTimeoutMs = ReadInt(sec, "lockTimeoutMs", 5000, 1000, 60000);
            ops.HoldAuthBatchSize = ReadInt(sec, "holdAuthBatchSize", 2000, 100, 4000);
            ops.TxnRetries = ReadInt(sec, "txnRetries", 3, 0, 10);
            ops.TxnRetryDelayMs = ReadInt(sec, "txnRetryDelayMs", 1000, 100, 30000);
        }

        public static void LoadSecretFile(AccountOpsConfig ops)
        {
            if (string.IsNullOrEmpty(ops.SecretFile))
            {
                throw new InvalidOperationException("accountOps.enabled 为 true 时必须配置 accountOps.secretFile");
            }
            if (!File.Exists(ops.SecretFile))
            {
                throw new InvalidOperationException("缺少账套维护专用密钥文件：" + ops.SecretFile);
            }
            FileAcl.RefuseExtraReaders(ops.SecretFile);
            string text = File.ReadAllText(ops.SecretFile, Encoding.UTF8);
            ParseSecretText(ops, text);
        }

        internal static void ParseSecretText(AccountOpsConfig ops, string rawText)
        {
            string text = (rawText ?? "").Trim();
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text.Substring(1).Trim();
            }
            byte[] raw = Crypto.ParseHexLower(text);
            if (raw == null || raw.Length != 32)
            {
                throw new InvalidOperationException("accountOps.secretFile 必须是 64 位小写十六进制");
            }
            ops.SecretHex = text;
            ops.MacKey = Crypto.MacKey(raw);
        }

        public static bool IsLocalSqlServer(string server)
        {
            if (string.IsNullOrEmpty(server))
            {
                return false;
            }
            string host = ExtractServerHost(server);
            if (host == "." || host == "(local)"
                || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                || host == "127.0.0.1" || host == "::1")
            {
                return true;
            }
            return string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        }

        internal static string ExtractServerHost(string server)
        {
            string s = (server ?? "").Trim();
            if (s.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(4).Trim();
            }
            int slash = s.IndexOf('\\');
            if (slash >= 0)
            {
                s = s.Substring(0, slash);
            }
            int comma = s.IndexOf(',');
            if (comma >= 0)
            {
                s = s.Substring(0, comma);
            }
            return s.Trim();
        }

        static string ReadOptionalUnderRoot(Dictionary<string, object> sec, string field, string bridgeRoot)
        {
            object raw;
            if (!sec.TryGetValue(field, out raw) || raw == null)
            {
                return "";
            }
            string text = raw as string;
            if (string.IsNullOrEmpty(text) || text.Trim().Length == 0)
            {
                throw new InvalidOperationException(AccountOpsConfig.Key + "." + field + " 必须是非空文件路径");
            }
            return AccountOpsConfig.ResolveUnderRoot(text.Trim().Replace('/', '\\'), bridgeRoot, field);
        }

        static string[] ReadClients(Dictionary<string, object> sec)
        {
            string[] items = AccountOpsConfig.ReadStringList(sec, "allowedClients");
            if (items.Length > 0)
            {
                ConfigRules.CheckClients(items);
            }
            return items;
        }

        static string ReadOptionalAccPath(Dictionary<string, object> sec)
        {
            object raw;
            if (!sec.TryGetValue("accPath", out raw) || raw == null)
            {
                return "";
            }
            string text = raw as string;
            if (string.IsNullOrEmpty(text) || text.Trim().Length == 0)
            {
                throw new InvalidOperationException("accountOps.accPath 必须是非空目录路径");
            }
            return Paths.CheckDir(text, "accountOps.accPath");
        }

        static string ReadOptionalLaneDir(Dictionary<string, object> sec)
        {
            string text = ReadOptionalText(sec, "laneDirPattern", 80);
            if (text.Length > 0 && text.IndexOf("{acc}", StringComparison.Ordinal) < 0)
            {
                throw new InvalidOperationException("accountOps.laneDirPattern 必须包含 {acc} 占位符");
            }
            return text;
        }

        static string ReadOptionalAccount(Dictionary<string, object> sec, string field)
        {
            object raw;
            if (!sec.TryGetValue(field, out raw) || raw == null)
            {
                return "";
            }
            string text = raw as string;
            if (!AccountRange.IsAccountCode(text))
            {
                throw new InvalidOperationException(AccountOpsConfig.Key + "." + field + " 必须是 3 位数字账套号");
            }
            return text;
        }

        static string ReadOptionalText(Dictionary<string, object> sec, string field, int maxLen)
        {
            object raw;
            if (!sec.TryGetValue(field, out raw) || raw == null)
            {
                return "";
            }
            string text = raw as string;
            if (text == null || text.Trim().Length == 0 || text.Trim().Length > maxLen)
            {
                throw new InvalidOperationException(AccountOpsConfig.Key + "." + field + " 格式无效");
            }
            return text.Trim();
        }

        static Dictionary<string, string> ReadAccountStringMap(Dictionary<string, object> sec, string field, bool asDir)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            object raw;
            if (!sec.TryGetValue(field, out raw) || raw == null)
            {
                return result;
            }
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw new InvalidOperationException(AccountOpsConfig.Key + "." + field + " 必须是对象");
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (!AccountRange.IsAccountCode(pair.Key))
                {
                    throw new InvalidOperationException(AccountOpsConfig.Key + "." + field + " 的键必须是 3 位账套号：" + pair.Key);
                }
                string val = pair.Value as string;
                if (string.IsNullOrEmpty(val) || val.Trim().Length == 0)
                {
                    throw new InvalidOperationException(AccountOpsConfig.Key + "." + field + "[" + pair.Key + "] 不能为空");
                }
                result[pair.Key] = asDir ? Paths.CheckDir(val, AccountOpsConfig.Key + "." + field) : val.Trim();
            }
            return result;
        }

        static int ReadInt(Dictionary<string, object> sec, string field, int fallback, int min, int max)
        {
            object raw;
            if (!sec.TryGetValue(field, out raw) || raw == null)
            {
                return fallback;
            }
            if (raw is bool || !(raw is int || raw is long))
            {
                throw new InvalidOperationException(AccountOpsConfig.Key + "." + field + " 必须是整数");
            }
            int val = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            if (val < min || val > max)
            {
                throw new InvalidOperationException(
                    AccountOpsConfig.Key + "." + field + " 必须在 " + min + " 到 " + max + " 之间");
            }
            return val;
        }
    }
}
