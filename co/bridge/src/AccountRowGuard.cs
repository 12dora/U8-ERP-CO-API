using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;

namespace U8Co
{
    // msdb.dbo.restorehistory 与 backupset 联查得到的还原来源记录。
    internal sealed class RestoreHistoryRecord
    {
        public long RestoreHistoryId;
        public DateTime RestoreDate;
        public string SourceDatabaseName;
        public DateTime? BackupFinishDate;
    }

    // 账套来源证明（存入目标库 dbo.u8co_test_account 标记表）。
    internal sealed class ProvenanceProof
    {
        public string Kind;
        public string Detail;
        public long RestoreHistoryId;
        public string SourceDatabaseName;
        public string RestoreDateUtc;

        public Dictionary<string, object> ToDict()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["kind"] = Kind ?? "";
            map["detail"] = Detail ?? "";
            if (RestoreHistoryId > 0)
            {
                map["restore_history_id"] = RestoreHistoryId;
            }
            if (!string.IsNullOrEmpty(SourceDatabaseName))
            {
                map["source_database"] = SourceDatabaseName;
            }
            if (!string.IsNullOrEmpty(RestoreDateUtc))
            {
                map["restore_date"] = RestoreDateUtc;
            }
            return map;
        }
    }

    // 第 4 层防护（行计数断言）、adopt 来源证明核验与 SQL 异常安全分类（纯函数，--selftest 直接覆盖）。
    internal static class AccountRowGuard
    {
        // 核对单次或累计 DML 的 @@ROWCOUNT 必须严格等于预期目标行数；不符即抛 409 rowcount_mismatch 触发事务回滚。
        public static void AssertRowCount(string table, string op, long expected, long actual)
        {
            if (expected == actual)
            {
                return;
            }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["table"] = table;
            detail["op"] = op;
            detail["expected"] = expected;
            detail["actual"] = actual;
            throw new BridgeException(
                409,
                "rowcount_mismatch",
                "UFSystem 表 " + table + " " + op + " 影响行数不符（预期 "
                    + expected.ToString(CultureInfo.InvariantCulture)
                    + "，实际 " + actual.ToString(CultureInfo.InvariantCulture) + "），事务已回滚")
                .WithDetail(detail);
        }

        // 分批删除的硬性批数上限：ceil(expected / batchSize) + 1（防止触发器或异常导致死循环）。
        public static long MaxBatchIterations(long expectedRows, int batchSize)
        {
            if (batchSize <= 0)
            {
                throw new InvalidOperationException("批量大小必须大于 0");
            }
            if (expectedRows <= 0)
            {
                return 1;
            }
            return ((expectedRows + batchSize - 1) / batchSize) + 1;
        }

        // 核对数据库创建证明（database_id + create_date 为权威依据；msdb 还原历史若仍在则须一致，已清理时不阻断）。
        public static bool MatchesDbProof(AccountDbProof recorded, AccountDbProof live)
        {
            if (recorded == null || live == null)
            {
                return false;
            }
            if (!string.Equals(recorded.Name, live.Name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (recorded.DatabaseId <= 0 || recorded.DatabaseId != live.DatabaseId)
            {
                return false;
            }
            if (string.IsNullOrEmpty(recorded.CreateDateUtc)
                || !string.Equals(recorded.CreateDateUtc, live.CreateDateUtc, StringComparison.Ordinal))
            {
                return false;
            }
            if (!RestoreHistoryMatches(recorded.RestoreHistoryId, live.RestoreHistoryId))
            {
                return false;
            }
            return true;
        }

        static bool RestoreHistoryMatches(long recordedId, long liveId)
        {
            if (recordedId <= 0 || liveId <= 0)
            {
                return true;
            }
            return recordedId == liveId;
        }

        // 记录中带 restore_history_id 但当前 msdb 已无该库还原历史（例行清理所致），供清理结果显式回报。
        public static bool IsRestoreHistoryPurged(AccountDbProof recorded, AccountDbProof live)
        {
            return recorded != null && live != null
                && recorded.RestoreHistoryId > 0
                && live.RestoreHistoryId <= 0;
        }

        // 收编（adopt）独立来源证明校验：必须由 msdb.restorehistory 证明目标 UFDATA 最近一次完整还原来自另一个不同数据库的备份，
        // 且该来源数据库对应的账套号与请求 source 一致；否则一律 409 adopt_unverified。
        public static ProvenanceProof VerifyAdoptProvenance(
            string targetDb, string targetAcc, string reqSourceAcc, RestoreHistoryRecord record)
        {
            if (record == null || string.IsNullOrEmpty(record.SourceDatabaseName))
            {
                throw new BridgeException(
                    409, "adopt_unverified", "目标账套数据库缺少 msdb 还原历史记录，无法证明其为其他账套的测试副本");
            }
            string srcDb = record.SourceDatabaseName.Trim();
            if (string.Equals(srcDb, targetDb, StringComparison.OrdinalIgnoreCase))
            {
                throw new BridgeException(
                    409, "adopt_unverified", "目标账套数据库最近一次还原来自同名数据库，不能证明其为其他账套的副本");
            }
            string histAcc = AccountCopyData.Current.ExtractDataDbAccount(srcDb);
            if (string.IsNullOrEmpty(histAcc))
            {
                throw new BridgeException(
                    409, "adopt_unverified", "目标库最近一次还原来源库不符合 U8 账套库命名，无法证明来源：" + srcDb);
            }
            if (string.Equals(histAcc, targetAcc, StringComparison.Ordinal))
            {
                throw new BridgeException(
                    409, "adopt_unverified", "目标库还原历史中的来源账套与目标账套相同");
            }
            if (!string.Equals(histAcc, reqSourceAcc, StringComparison.Ordinal))
            {
                throw new BridgeException(
                    409, "adopt_unverified",
                    "目标库最近一次还原来源为账套 " + histAcc + "，与请求的 source（" + reqSourceAcc + "）不一致");
            }
            return BuildAdoptProof(record, srcDb);
        }

        static ProvenanceProof BuildAdoptProof(RestoreHistoryRecord record, string srcDb)
        {
            string utc = record.RestoreDate.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            ProvenanceProof proof = new ProvenanceProof();
            proof.Kind = "adopt_restore_history";
            proof.RestoreHistoryId = record.RestoreHistoryId;
            proof.SourceDatabaseName = srcDb;
            proof.RestoreDateUtc = utc;
            proof.Detail = "restore_history_id=" + record.RestoreHistoryId.ToString(CultureInfo.InvariantCulture)
                + ";source_db=" + srcDb + ";restore_date=" + utc;
            return proof;
        }

        public static bool IsRetryableSqlErrorNumber(int number)
        {
            return number == 1222 || number == 1205;
        }

        // 事务内并发写入（547 外键冲突）转成与 @@ROWCOUNT 核对不符同一个 409 rowcount_mismatch；其他异常返回 null 原样抛出。
        public static BridgeException ConcurrentWriteError(Exception ex)
        {
            SqlException sqlEx = ex as SqlException;
            if (sqlEx == null || sqlEx.Number != 547)
            {
                return null;
            }
            string code;
            string message;
            ClassifySqlNumber(547, out code, out message);
            return new BridgeException(409, code, message);
        }

        public static bool IsRetryableLockException(Exception ex)
        {
            SqlException sqlEx = ex as SqlException;
            return sqlEx != null && IsRetryableSqlErrorNumber(sqlEx.Number);
        }

        // 将异常转换为可返回给调用方的安全中文错误码与短消息（绝不透传原始 SQL 或服务器异常堆栈）。
        public static void ClassifyUserError(Exception ex, out string code, out string message)
        {
            BridgeException bex = ex as BridgeException;
            if (bex != null)
            {
                code = bex.Code;
                message = bex.Message;
                return;
            }
            SqlException sqlEx = ex as SqlException;
            if (sqlEx != null)
            {
                ClassifySqlNumber(sqlEx.Number, out code, out message);
                return;
            }
            code = "internal";
            message = "账套维护执行失败，详情见审计日志";
        }

        internal static void ClassifySqlNumber(int number, out string code, out string message)
        {
            if (number == 1222)
            {
                code = "lock_timeout";
                message = "等待数据库锁超时，已回滚，请稍后重试";
                return;
            }
            if (number == 1205)
            {
                code = "deadlock";
                message = "数据库发生死锁，已回滚，请稍后重试";
                return;
            }
            if (number == -2)
            {
                code = "sql_timeout";
                message = "数据库命令执行超时，详情见审计日志";
                return;
            }
            ClassifySqlNumberMore(number, out code, out message);
        }

        static readonly Dictionary<int, string[]> SqlErrorMap = BuildSqlErrorMap();

        static Dictionary<int, string[]> BuildSqlErrorMap()
        {
            Dictionary<int, string[]> m = new Dictionary<int, string[]>();
            string[] br = new string[] { "backup_restore_failed", "数据库备份或还原失败，请检查目录权限与磁盘空间" };
            m[3201] = br;
            m[3202] = br;
            m[3203] = br;
            m[3013] = br;
            string[] ex = new string[] { "account_exists", "目标数据库或物理文件已存在" };
            m[1801] = ex;
            m[1802] = ex;
            m[5170] = ex;
            string[] dk = new string[] { "insufficient_disk", "数据库所在磁盘空间不足" };
            m[1105] = dk;
            m[112] = dk;
            string[] pm = new string[] { "no_permission", "维护数据库连接权限不足" };
            m[229] = pm;
            m[262] = pm;
            m[15151] = pm;
            // 547 外键冲突：删账套登记行期间 U8 为目标账套新写了引用行（如有人登录该测试账套写 UA_Log），按并发改动归类。
            m[547] = new string[] { "rowcount_mismatch", "维护期间目标账套有新的登记或日志写入（如有人登录了该测试账套），已整笔回滚，请稍后重试" };
            return m;
        }

        static void ClassifySqlNumberMore(int number, out string code, out string message)
        {
            string[] mapped;
            if (SqlErrorMap.TryGetValue(number, out mapped))
            {
                code = mapped[0];
                message = mapped[1];
                return;
            }
            code = "sql_error";
            message = "数据库执行失败（错误号 " + number.ToString(CultureInfo.InvariantCulture) + "），详情见审计日志";
        }
    }
}
