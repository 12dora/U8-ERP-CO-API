using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // RESTORE WITH MOVE 的单个文件映射。
    internal sealed class FileMove
    {
        public string LogicalName;
        public string TargetPath;
        public string Kind;
        public long SizeMb;

        public FileMove(string logicalName, string targetPath, string kind, long sizeMb)
        {
            LogicalName = logicalName;
            TargetPath = targetPath;
            Kind = kind;
            SizeMb = sizeMb;
        }

        public Dictionary<string, object> ToDict()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["logical_name"] = LogicalName;
            map["path"] = TargetPath;
            map["kind"] = Kind;
            map["size_mb"] = SizeMb;
            return map;
        }
    }

    // 数据库文件元信息（来自 RESTORE FILELISTONLY 或 dry_run 时的 sys.master_files）。
    internal sealed class DbFileMeta
    {
        public string LogicalName;
        public string PhysicalName;
        public int TypeCode;
        public long SizeMb;

        public DbFileMeta(string logicalName, string physicalName, int typeCode, long sizeMb)
        {
            LogicalName = logicalName;
            PhysicalName = physicalName;
            TypeCode = typeCode;
            SizeMb = sizeMb;
        }
    }

    // 账套维护执行计划（纯数据结构，用于 dry_run 展示及执行阶段驱动）。
    internal sealed class AccountPlan
    {
        public string Action;
        public string Source;
        public string Target;
        public string SourceJobId;
        public string AccountName;
        public int BeginYear;
        public string SourceDataDb;
        public string SourceMetaDb;
        public string TargetDataDb;
        public string TargetMetaDb;
        public string TargetDir;
        public string AccPath;
        public string DataBakPath;
        public string MetaBakPath;
        public string SystemBakPath;
        public FileMove[] DataMoves = new FileMove[0];
        public FileMove[] MetaMoves = new FileMove[0];
        public string[] KeepOperators = new string[0];
        public string[] ExcludeOperators = new string[0];
        public string[] DropDatabases = new string[0];
        public string[] DropFiles = new string[0];
        public string[] CleanupBackupFiles = new string[0];
        public string[] MissingRestoreHistoryDbs = new string[0];
        public bool CleanUfsystem;
        public bool UfsystemCommitAttempted;
        public Dictionary<string, int> RowCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        public Dictionary<string, object> DiskCheck;
        public int KeptHoldAuthRows;

        public Dictionary<string, object> ToDict()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["action"] = Action;
            if (!string.IsNullOrEmpty(Source))
            {
                map["source"] = Source;
            }
            if (!string.IsNullOrEmpty(SourceJobId))
            {
                map["source_job_id"] = SourceJobId;
            }
            map["target"] = Target;
            if (!string.IsNullOrEmpty(AccountName))
            {
                map["name"] = AccountName;
            }
            if (BeginYear > 0)
            {
                map["begin_year"] = BeginYear;
            }
            AddDatabasesAndFiles(map);
            map["ufsystem_rows"] = RowCounts;
            if (DiskCheck != null)
            {
                map["disk_check"] = DiskCheck;
            }
            if (Action == "refresh")
            {
                map["kept_hold_auth_rows"] = KeptHoldAuthRows;
            }
            if (KeepOperators.Length > 0)
            {
                map["keep_operators"] = KeepOperators;
            }
            if (ExcludeOperators.Length > 0)
            {
                map["exclude_operators"] = ExcludeOperators;
            }
            return map;
        }

        void AddDatabasesAndFiles(Dictionary<string, object> map)
        {
            if (Action == "delete" || Action == "cleanup")
            {
                map["drop_databases"] = DropDatabases;
                map["drop_files"] = DropFiles;
                if (CleanupBackupFiles.Length > 0)
                {
                    map["cleanup_backup_files"] = CleanupBackupFiles;
                }
                if (MissingRestoreHistoryDbs.Length > 0)
                {
                    map["msdb_restore_history_missing"] = MissingRestoreHistoryDbs;
                }
                return;
            }
            Dictionary<string, object> dbs = new Dictionary<string, object>();
            dbs["source_data"] = SourceDataDb;
            dbs["source_meta"] = SourceMetaDb;
            dbs["target_data"] = TargetDataDb;
            dbs["target_meta"] = TargetMetaDb;
            map["databases"] = dbs;
            map["target_dir"] = TargetDir;
            if (!string.IsNullOrEmpty(AccPath))
            {
                map["acc_path"] = AccPath;
            }
            map["files"] = CombineMoves();
            List<string> baks = new List<string>();
            if (!string.IsNullOrEmpty(SystemBakPath))
            {
                baks.Add(SystemBakPath);
            }
            baks.Add(DataBakPath);
            baks.Add(MetaBakPath);
            map["backup_files"] = baks;
            map["marker_table"] = TargetDataDb + ".dbo." + AccountSql.MarkerTable;
        }

        List<object> CombineMoves()
        {
            List<object> items = new List<object>(DataMoves.Length + MetaMoves.Length);
            for (int i = 0; i < DataMoves.Length; i++)
            {
                items.Add(DataMoves[i].ToDict());
            }
            for (int i = 0; i < MetaMoves.Length; i++)
            {
                items.Add(MetaMoves[i].ToDict());
            }
            return items;
        }
    }

    // 计划构造、命名模板、磁盘空间与路径冲突校验（纯函数，--selftest 直接覆盖）。
    internal static class AccountPlanBuilder
    {
        public static string TargetDir(string dataRoot, string target, int beginYear)
        {
            return AccountCopyData.Current.FormatDataDir(dataRoot, target, beginYear);
        }

        public static string DefaultAccountName(AccountOpsConfig ops, string source, string sourceName, string target)
        {
            return AccountNamePolicy.RenderTemplate(ops, source, sourceName, target, 0);
        }

        public static FileMove[] BuildMoves(DbFileMeta[] sourceFiles, string targetDir, string baseName)
        {
            if (sourceFiles == null || sourceFiles.Length == 0)
            {
                throw new InvalidOperationException("来源数据库没有文件定义");
            }
            AccountNamingSpec naming = AccountCopyData.Current.Naming;
            List<FileMove> moves = new List<FileMove>(sourceFiles.Length);
            int dataIdx = 0;
            int logIdx = 0;
            for (int i = 0; i < sourceFiles.Length; i++)
            {
                DbFileMeta f = sourceFiles[i];
                if (f.TypeCode != 0 && f.TypeCode != 1)
                {
                    throw new BridgeException(409, "state_mismatch", "来源库包含暂不支持自动迁移的文件类型：" + f.LogicalName);
                }
                bool isLog = f.TypeCode == 1;
                string fileName = MoveFileName(naming, baseName, isLog, isLog ? logIdx++ : dataIdx++);
                string kind = isLog ? "log" : "data";
                moves.Add(new FileMove(f.LogicalName, targetDir.TrimEnd('\\') + "\\" + fileName, kind, f.SizeMb));
            }
            return moves.ToArray();
        }

        static string MoveFileName(AccountNamingSpec naming, string baseName, bool isLog, int index)
        {
            if (isLog)
            {
                return index == 0
                    ? (baseName + naming.LogExt)
                    : (baseName + "_" + index.ToString(CultureInfo.InvariantCulture) + naming.LogExt);
            }
            return index == 0
                ? (baseName + naming.PrimaryDataExt)
                : (baseName + "_" + index.ToString(CultureInfo.InvariantCulture) + naming.SecondaryDataExt);
        }

        public static void AssertNoFileCollision(FileMove[] moves, string[] existingPaths, string[] allowedSelfPaths)
        {
            HashSet<string> allowed = PathSet(allowedSelfPaths);
            HashSet<string> occupied = PathSet(existingPaths);
            for (int i = 0; i < moves.Length; i++)
            {
                string full = NormPath(moves[i].TargetPath);
                if (occupied.Contains(full) && !allowed.Contains(full))
                {
                    throw new BridgeException(409, "state_mismatch", "目标文件路径已被其他数据库占用：" + moves[i].TargetPath);
                }
            }
        }

        // 核对数据盘与备份盘可用空间（纯逻辑，--selftest 直接测）。
        public static Dictionary<string, object> CheckDiskSpace(
            Dictionary<string, long> freeMbByDrive,
            AccountOpsConfig ops,
            long estimatedDataMb)
        {
            string dataDrive = DriveLetter(ops.DataRoot);
            string bakDrive = DriveLetter(ops.BackupRoot);
            long minDataMb = Math.Max((long)ops.MinDataDriveFreeGb * 1024L, estimatedDataMb + 1024L);
            long minBakMb = (long)ops.MinBackupDriveFreeGb * 1024L;
            long dataFree = LookupDrive(freeMbByDrive, dataDrive);
            long bakFree = LookupDrive(freeMbByDrive, bakDrive);
            if (string.Equals(dataDrive, bakDrive, StringComparison.OrdinalIgnoreCase))
            {
                long combinedNeed = minDataMb + minBakMb;
                AssertEnoughSpace(dataDrive, dataFree, combinedNeed);
            }
            else
            {
                AssertEnoughSpace(dataDrive, dataFree, minDataMb);
                AssertEnoughSpace(bakDrive, bakFree, minBakMb);
            }
            Dictionary<string, object> info = new Dictionary<string, object>();
            info["data_drive"] = dataDrive;
            info["data_free_mb"] = dataFree;
            info["data_required_mb"] = minDataMb;
            info["backup_drive"] = bakDrive;
            info["backup_free_mb"] = bakFree;
            info["backup_required_mb"] = minBakMb;
            return info;
        }

        static void AssertEnoughSpace(string drive, long freeMb, long needMb)
        {
            if (needMb <= 0 || freeMb >= needMb)
            {
                return;
            }
            throw new BridgeException(
                409,
                "insufficient_disk",
                "磁盘 " + drive + ": 可用空间不足（剩余约 " + (freeMb / 1024L) + " GB，至少需要 " + ((needMb + 1023L) / 1024L) + " GB）");
        }

        static long LookupDrive(Dictionary<string, long> map, string drive)
        {
            long val;
            if (map == null || string.IsNullOrEmpty(drive) || !map.TryGetValue(drive, out val))
            {
                throw new BridgeException(409, "insufficient_disk", "无法查询磁盘 " + drive + ": 的可用空间");
            }
            return val;
        }

        internal static string DriveLetter(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 2 || path[1] != ':')
            {
                return "";
            }
            return path.Substring(0, 1).ToUpperInvariant();
        }

        static HashSet<string> PathSet(string[] items)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (items == null)
            {
                return set;
            }
            for (int i = 0; i < items.Length; i++)
            {
                if (!string.IsNullOrEmpty(items[i]))
                {
                    set.Add(NormPath(items[i]));
                }
            }
            return set;
        }

        static string NormPath(string path)
        {
            return (path ?? "").Trim().Replace('/', '\\').TrimEnd('\\');
        }

        public static string[] MergeOperators(string[] fromConfig, string[] fromRequest)
        {
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AppendUnique(result, seen, fromConfig);
            AppendUnique(result, seen, fromRequest);
            return result.ToArray();
        }

        static void AppendUnique(List<string> list, HashSet<string> seen, string[] items)
        {
            if (items == null)
            {
                return;
            }
            for (int i = 0; i < items.Length; i++)
            {
                string code = (items[i] ?? "").Trim();
                if (code.Length > 0 && seen.Add(code))
                {
                    list.Add(code);
                }
            }
        }

        public static long TotalSizeMb(DbFileMeta[] a, DbFileMeta[] b)
        {
            long sum = 0;
            for (int i = 0; a != null && i < a.Length; i++)
            {
                sum += Math.Max(0, a[i].SizeMb);
            }
            for (int i = 0; b != null && i < b.Length; i++)
            {
                sum += Math.Max(0, b[i].SizeMb);
            }
            return sum;
        }

        public static AccountPlan BuildCopyOrRefresh(
            AccountOpsConfig ops,
            string action,
            AccountSourceInfo srcInfo,
            string target,
            string accountName)
        {
            string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            AccountPlan plan = new AccountPlan();
            plan.Action = action;
            plan.Source = srcInfo.Acc;
            plan.Target = target;
            plan.AccountName = accountName;
            plan.BeginYear = srcInfo.BeginYear;
            plan.SourceDataDb = string.IsNullOrEmpty(srcInfo.DataDb)
                ? AccountSql.DataDbName(srcInfo.Acc, srcInfo.BeginYear)
                : srcInfo.DataDb;
            plan.SourceMetaDb = string.IsNullOrEmpty(srcInfo.MetaDb)
                ? AccountSql.MetaDbName(srcInfo.Acc)
                : srcInfo.MetaDb;
            plan.TargetDataDb = AccountSql.DataDbName(target, srcInfo.BeginYear);
            plan.TargetMetaDb = AccountSql.MetaDbName(target);
            plan.TargetDir = TargetDir(ops.DataRoot, target, srcInfo.BeginYear);
            plan.AccPath = ops.EffectiveAccPath();
            string bakRoot = ops.BackupRoot.TrimEnd('\\');
            plan.DataBakPath = bakRoot + "\\" + plan.SourceDataDb + "_copyonly_" + target + "_" + stamp + ".bak";
            plan.MetaBakPath = bakRoot + "\\" + plan.SourceMetaDb + "_copyonly_" + target + "_" + stamp + ".bak";
            if (ops.SystemBackup)
            {
                plan.SystemBakPath = bakRoot + "\\UFSystem_copyonly_" + target + "_" + stamp + ".bak";
            }
            plan.ExcludeOperators = ops.ExcludeOperators ?? new string[0];
            return plan;
        }
    }
}
