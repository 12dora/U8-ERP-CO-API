using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;

namespace U8Co
{
    // 账套维护配置（config.json 的 accountOps 对象）。缺省关闭，启动时全量校验。
    internal sealed class AccountOpsConfig
    {
        public const string Key = "accountOps";

        static readonly string[] Keys = new string[]
        {
            "enabled", "targets", "protect", "dataRoot", "backupRoot",
            "keepOperators", "excludeOperators", "systemBackup",
            "laneRoot", "secretFile", "allowedClients",
            "accPath", "namePrefix", "nameTemplate", "maxNameLength", "referenceAccount",
            "dbOwners", "laneSnapshotMarker", "laneDirPattern", "laneSessionFile",
            "laneRoots", "minDataDriveFreeGb", "minBackupDriveFreeGb",
            "shortTimeoutSeconds", "txnTimeoutSeconds", "backupTimeoutSeconds",
            "lockTimeoutMs", "holdAuthBatchSize", "txnRetries", "txnRetryDelayMs"
        };

        public bool Enabled;
        public AccountSpan[] Targets = new AccountSpan[0];
        public string[] Protect = new string[0];
        public string DataRoot = "";
        public string BackupRoot = "";
        public string[] KeepOperators = new string[0];
        public string[] ExcludeOperators = new string[0];
        public bool SystemBackup;
        public string LaneRoot = "";
        public string SecretFile = "";
        public string[] AllowedClients = new string[0];
        public string AccPath = "";
        public string NamePrefix = "";
        public string NameTemplate = "";
        public int MaxNameLength;
        public string ReferenceAccount = "";
        public Dictionary<string, string> DbOwners = new Dictionary<string, string>(StringComparer.Ordinal);
        public string LaneSnapshotMarker = "";
        public string LaneDirPattern = "";
        public string LaneSessionFile = "";
        public Dictionary<string, string> LaneRoots = new Dictionary<string, string>(StringComparer.Ordinal);
        public int MinDataDriveFreeGb = 15;
        public int MinBackupDriveFreeGb = 5;
        public int ShortTimeoutSeconds = 30;
        public int TxnTimeoutSeconds = 120;
        public int BackupTimeoutSeconds = 1800;
        public int LockTimeoutMs = 5000;
        public int HoldAuthBatchSize = 2000;
        public int TxnRetries = 3;
        public int TxnRetryDelayMs = 1000;

        // 仅存内存，绝不写日志和响应。
        public string SecretHex = "";
        public byte[] MacKey;

        public string EffectiveAccPath()
        {
            string baseDir = string.IsNullOrEmpty(AccPath) ? DataRoot : AccPath;
            return string.IsNullOrEmpty(baseDir) ? "" : (baseDir.TrimEnd('\\') + "\\");
        }

        public string EffectiveLaneSnapshotMarker()
        {
            return string.IsNullOrEmpty(LaneSnapshotMarker)
                ? AccountCopyData.Current.Naming.DefaultLaneSnapshotMarker
                : LaneSnapshotMarker;
        }

        public string EffectiveLaneDirPattern()
        {
            return string.IsNullOrEmpty(LaneDirPattern)
                ? AccountCopyData.Current.Naming.DefaultLaneDirPattern
                : LaneDirPattern;
        }

        public string EffectiveLaneSessionFile()
        {
            return string.IsNullOrEmpty(LaneSessionFile)
                ? AccountCopyData.Current.Naming.DefaultLaneSessionFile
                : LaneSessionFile;
        }

        public static AccountOpsConfig Load(BridgeConfig cfg, Dictionary<string, object> map)
        {
            object raw;
            if (map == null || !map.TryGetValue(Key, out raw))
            {
                return new AccountOpsConfig();
            }
            AccountOpsConfig ops = Parse(raw, cfg == null ? Paths.DefaultU8Home : cfg.U8Home, Paths.Root);
            if (ops.Enabled)
            {
                AccountRange.CheckNoProductionOverlap(cfg, ops);
                AccountOpsConfigExtra.LoadSecretFile(ops);
            }
            return ops;
        }

        // 纯配置解析与校验（不读磁盘密钥文件，供 --selftest 直接测试）。
        internal static AccountOpsConfig Parse(object raw, string u8Home, string bridgeRoot)
        {
            Dictionary<string, object> sec = raw as Dictionary<string, object>;
            if (sec == null)
            {
                throw new InvalidOperationException(Key + " 必须是对象");
            }
            CheckKeys(sec);
            AccountOpsConfig ops = new AccountOpsConfig();
            ops.Enabled = ConfigRules.OptionalBool(sec, "enabled", false);
            ops.Targets = ReadTargets(sec, ops.Enabled);
            ops.Protect = ReadAccountList(sec, "protect");
            ops.DataRoot = ReadDir(sec, "dataRoot", ops.Enabled);
            ops.BackupRoot = ReadDir(sec, "backupRoot", ops.Enabled);
            ops.KeepOperators = ReadOperators(sec, "keepOperators");
            ops.ExcludeOperators = ReadOperators(sec, "excludeOperators");
            ops.SystemBackup = ConfigRules.OptionalBool(sec, "systemBackup", false);
            ops.LaneRoot = ReadDir(sec, "laneRoot", false);
            AccountOpsConfigExtra.ParseExtras(ops, sec, bridgeRoot);
            CheckPaths(ops, u8Home, bridgeRoot);
            CheckOperatorDisjoint(ops);
            return ops;
        }

        static void CheckKeys(Dictionary<string, object> sec)
        {
            foreach (string k in sec.Keys)
            {
                if (Array.IndexOf(Keys, k) < 0)
                {
                    throw new InvalidOperationException(Key + " 含未知字段 " + k);
                }
            }
        }

        static AccountSpan[] ReadTargets(Dictionary<string, object> sec, bool required)
        {
            object raw;
            if (!sec.TryGetValue("targets", out raw) || raw == null)
            {
                if (required)
                {
                    throw new InvalidOperationException("accountOps.enabled 为 true 时必须配置 accountOps.targets");
                }
                return new AccountSpan[0];
            }
            string text = raw as string;
            if (text != null)
            {
                return AccountRange.ParseTargets(text, Key + ".targets");
            }
            IList list = raw as IList;
            if (list == null)
            {
                throw new InvalidOperationException(Key + ".targets 必须是字符串或字符串数组");
            }
            string[] items = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                string one = list[i] as string;
                if (one == null)
                {
                    throw new InvalidOperationException(Key + ".targets 含非字符串项");
                }
                items[i] = one;
            }
            return AccountRange.ParseTargetsList(items, Key + ".targets");
        }

        static string[] ReadAccountList(Dictionary<string, object> sec, string field)
        {
            string[] items = ReadStringList(sec, field);
            ConfigRules.CheckCodes(items, Key + "." + field);
            return items;
        }

        static string[] ReadOperators(Dictionary<string, object> sec, string field)
        {
            string[] items = ReadStringList(sec, field);
            for (int i = 0; i < items.Length; i++)
            {
                if (!ConfigRules.OperatorCode(items[i]))
                {
                    throw new InvalidOperationException(Key + "." + field + " 含无效操作员编码：" + items[i]);
                }
            }
            return items;
        }

        internal static string[] ReadStringList(Dictionary<string, object> sec, string field)
        {
            object raw;
            if (!sec.TryGetValue(field, out raw) || raw == null)
            {
                return new string[0];
            }
            IList list = raw as IList;
            if (list == null)
            {
                throw new InvalidOperationException(Key + "." + field + " 必须是字符串数组");
            }
            string[] values = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                string one = list[i] as string;
                if (one == null)
                {
                    throw new InvalidOperationException(Key + "." + field + " 含非字符串项");
                }
                values[i] = one;
            }
            return values;
        }

        static string ReadDir(Dictionary<string, object> sec, string field, bool required)
        {
            object raw;
            if (!sec.TryGetValue(field, out raw) || raw == null)
            {
                if (required)
                {
                    throw new InvalidOperationException("accountOps.enabled 为 true 时必须配置 " + Key + "." + field);
                }
                return "";
            }
            string text = raw as string;
            if (text == null || text.Trim().Length == 0)
            {
                throw new InvalidOperationException(Key + "." + field + " 必须是非空目录路径");
            }
            return Paths.CheckDir(text, Key + "." + field);
        }

        internal static string ResolveUnderRoot(string clean, string bridgeRoot, string field)
        {
            if (HasDotDot(clean))
            {
                throw new InvalidOperationException(Key + "." + field + " 不能包含上级目录引用");
            }
            string rootPrefix = bridgeRoot.TrimEnd('\\') + "\\";
            string full = IsDriveRooted(clean) ? clean : (rootPrefix + clean.TrimStart('\\'));
            if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(Key + "." + field + " 必须位于运行目录之下：" + rootPrefix);
            }
            return full;
        }

        static bool IsDriveRooted(string path)
        {
            return path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';
        }

        static bool HasDotDot(string path)
        {
            string[] parts = path.Split('\\');
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == "..")
                {
                    return true;
                }
            }
            return false;
        }

        static void CheckPaths(AccountOpsConfig ops, string u8Home, string bridgeRoot)
        {
            CheckNotOverlap(ops.DataRoot, u8Home, "accountOps.dataRoot", "u8Home");
            CheckNotOverlap(ops.DataRoot, bridgeRoot, "accountOps.dataRoot", "运行目录");
            CheckNotOverlap(ops.BackupRoot, u8Home, "accountOps.backupRoot", "u8Home");
            CheckNotOverlap(ops.BackupRoot, bridgeRoot, "accountOps.backupRoot", "运行目录");
            CheckNotOverlap(ops.DataRoot, ops.BackupRoot, "accountOps.dataRoot", "accountOps.backupRoot");
        }

        static void CheckNotOverlap(string a, string b, string nameA, string nameB)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return;
            }
            if (Paths.Overlaps(a, b))
            {
                throw new InvalidOperationException(nameA + " 与 " + nameB + " 不能相同或互相包含");
            }
        }

        static void CheckOperatorDisjoint(AccountOpsConfig ops)
        {
            for (int i = 0; i < ops.KeepOperators.Length; i++)
            {
                for (int j = 0; j < ops.ExcludeOperators.Length; j++)
                {
                    if (string.Equals(ops.KeepOperators[i], ops.ExcludeOperators[j], StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            "accountOps.keepOperators 与 excludeOperators 不能包含同一操作员：" + ops.KeepOperators[i]);
                    }
                }
            }
        }

        public static string Describe(BridgeConfig cfg)
        {
            AccountOpsConfig ops = cfg == null ? null : cfg.AccountOps;
            if (ops == null || !ops.Enabled)
            {
                return "accountOps（账套维护）: 未启用";
            }
            string sqlSource = (cfg != null && !string.IsNullOrEmpty(cfg.SqlUser))
                ? ("sql.json 的专用登录 " + cfg.SqlUser + "（须为 sysadmin）")
                : "U8 登录连接（需先有一次 U8 登录）";
            string keyInfo = "独立密钥";
            return "accountOps（账套维护）: enabled=true, targets=" + AccountRange.FormatTargets(ops.Targets)
                + ", protect=[" + string.Join(",", ops.Protect) + "]"
                + ", dataRoot=" + ops.DataRoot
                + ", backupRoot=" + ops.BackupRoot
                + ", accPath=" + ops.EffectiveAccPath()
                + ", namePrefix=" + ops.NamePrefix
                + ", nameTemplate=" + AccountNamePolicy.EffectiveTemplate(ops)
                + ", keepOperators=[" + string.Join(",", ops.KeepOperators) + "]"
                + ", excludeOperators=[" + string.Join(",", ops.ExcludeOperators) + "]"
                + ", systemBackup=" + (ops.SystemBackup ? "true" : "false")
                + ", auth=" + keyInfo
                + ", minDiskGb=" + ops.MinDataDriveFreeGb + "/" + ops.MinBackupDriveFreeGb
                + ", holdAuthBatch=" + ops.HoldAuthBatchSize
                + ", lockTimeoutMs=" + ops.LockTimeoutMs
                + ", sqlSource=" + sqlSource;
        }

        public static void Warn(BridgeConfig cfg, List<string> warnings)
        {
            AccountOpsConfig ops = cfg == null ? null : cfg.AccountOps;
            if (ops == null || !ops.Enabled)
            {
                return;
            }
            if (!string.IsNullOrEmpty(cfg.SqlUser))
            {
                warnings.Add("已配置 sql.json（" + cfg.SqlUser + "）：U8 登录给出的连接也换成这个登录，账套维护没有别的连接可用，"
                    + "该登录不是 sysadmin 时账套维护返回 503");
            }
            WarnLocalDirs(cfg.U8Server, ops, warnings);
        }

        static void WarnLocalDirs(string u8Server, AccountOpsConfig ops, List<string> warnings)
        {
            if (!AccountOpsConfigExtra.IsLocalSqlServer(u8Server))
            {
                return;
            }
            if (!Directory.Exists(ops.DataRoot))
            {
                warnings.Add("accountOps.dataRoot 目录尚不存在：" + ops.DataRoot);
            }
            if (!Directory.Exists(ops.BackupRoot))
            {
                warnings.Add("accountOps.backupRoot 目录尚不存在：" + ops.BackupRoot);
            }
        }
    }
}
