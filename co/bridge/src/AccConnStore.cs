using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Data.SqlClient;
using System.Globalization;

namespace U8Co
{
    // 账套 SQL 连接串缓存（仅存内存，绝不写日志、审计和响应）：
    // 1) 供无操作员登录的只读元信息路由（如 GET meta/settings_fingerprint?acc=…）获取目标账套库的 SqlClient 连接串；
    // 2) 供账套维护（accounts/*）经 ResolveServerConn 获取指向 master 库的维护用 SqlClient 连接串（与 U8 系统管理同源）。
    // 种子连接串优先级：① sql.json 配置的桥专用登录 + BridgeConfig.SqlAddress；② 本账套最近一次成功登录记录的连接串；
    // ③ 进程内任一已登录账套（或 LicenseState）的连接串。ResolveSqlClient 每次经 UFSYSTEM..UA_AccountDatabase 解析当前年度库
    // （带时限缓存）并替换库名；ResolveServerConn 始终将库名切换为 master（SQL 内显式写 UFSystem / 目标库名）。
    internal static class AccConnStore
    {
        public const string NoMaintenanceSeedHint = "需先有一次 U8 登录";
        public const string NoSysAdminSeedHint = "请确认 U8 应用服务器数据库登录具备 sysadmin 权限";
        public const string NeedLoginForSysAdminHint = "账套维护需要 sysadmin，配置了 sql.json 时仅使用其登录；需使用账套维护时请删除 sql.json";
        internal const int ProbeTimeoutSeconds = 10;
        const int MaintenanceConnectTimeoutSeconds = 15;
        // 同一账套的年度库里排在最前的是当前年度库。
        const string YearOrder = "CASE WHEN d.iEndYear IS NULL THEN 1 ELSE 0 END DESC, d.iBeginYear DESC";
        const string DbYearSql = "SELECT TOP 1 CONVERT(varchar(10), d.iBeginYear) FROM UFSYSTEM..UA_AccountDatabase d "
            + "WHERE d.cAcc_Id=@acc ORDER BY " + YearOrder;
        const string AllYearsSql = "SELECT RTRIM(d.cAcc_Id), CONVERT(varchar(10), d.iBeginYear) FROM UFSYSTEM..UA_AccountDatabase d "
            + "ORDER BY d.cAcc_Id, " + YearOrder;

        static readonly object Gate = new object();
        static readonly Dictionary<string, string> ByAcc = new Dictionary<string, string>(StringComparer.Ordinal);
        static readonly Dictionary<string, DbEntry> DbByAcc = new Dictionary<string, DbEntry>(StringComparer.Ordinal);
        const int DbTtlSeconds = 300;

        sealed class DbEntry
        {
            public string Db;
            public DateTime At;
        }

        // 登录成功后记下该账套的 OLE DB 连接串（不抛异常、不做 I/O）。
        public static void Note(string acc, string oledbConn)
        {
            if (string.IsNullOrEmpty(acc) || string.IsNullOrEmpty(oledbConn))
            {
                return;
            }
            lock (Gate)
            {
                ByAcc[acc] = oledbConn;
            }
        }

        // 仅供自检清理状态。
        internal static void Clear()
        {
            lock (Gate)
            {
                ByAcc.Clear();
                DbByAcc.Clear();
            }
        }

        internal static string Cached(string acc)
        {
            if (string.IsNullOrEmpty(acc))
            {
                return null;
            }
            lock (Gate)
            {
                string conn;
                return ByAcc.TryGetValue(acc, out conn) ? conn : null;
            }
        }

        internal static string AnyCached()
        {
            lock (Gate)
            {
                foreach (KeyValuePair<string, string> pair in ByAcc)
                {
                    if (!string.IsNullOrEmpty(pair.Value))
                    {
                        return pair.Value;
                    }
                }
            }
            return LicenseState.ConnString;
        }

        // 为指定账套解析 SqlClient 只读连接串：按优先级逐个种子连接串，经 UA_AccountDatabase 取当前年度库（结果缓存 DbTtlSeconds），
        // 把种子的库名换成该库；都不行时退回本账套最近一次登录的连接串；仍没有抛 503 unavailable。
        public static string ResolveSqlClient(BridgeConfig cfg, string acc)
        {
            string own = Cached(acc);
            List<string> seeds = Seeds(SqlFallbackSeed(cfg), own, AnyCached());
            for (int i = 0; i < seeds.Count; i++)
            {
                string db = YearDatabase(seeds[i], acc);
                if (!string.IsNullOrEmpty(db))
                {
                    return ToSqlClient(seeds[i], db);
                }
            }
            if (!string.IsNullOrEmpty(own))
            {
                return ToSqlClient(own, null);
            }
            throw Reasons.WithReason(
                new BridgeException(503, "unavailable", "该账套尚无可用数据库连接，请先登录该账套或配置 sql.json"),
                Reasons.NoConnection);
        }

        internal static List<string> AllCached()
        {
            List<string> list = new List<string>();
            lock (Gate)
            {
                foreach (KeyValuePair<string, string> pair in ByAcc)
                {
                    if (!string.IsNullOrEmpty(pair.Value) && !list.Contains(pair.Value))
                    {
                        list.Add(pair.Value);
                    }
                }
            }
            string lic = LicenseState.ConnString;
            if (!string.IsNullOrEmpty(lic) && !list.Contains(lic))
            {
                list.Add(lic);
            }
            return list;
        }

        // 为账套维护解析指向 master 库且具备 sysadmin 权限的 SqlClient 连接串（唯一属主；仅存内存，绝不写日志、审计或响应）。
        // 同步探测 IS_SRVROLEMEMBER('sysadmin')：跳过低权限 sql.json 种子，找不到可用 sysadmin 种子时直接抛 503。
        public static string ResolveServerConn(BridgeConfig cfg, string preferredAcc)
        {
            return ResolveSysAdminServerConn(cfg, preferredAcc, ProbeIsSysAdmin);
        }

        internal static List<string> ServerConnCandidates(BridgeConfig cfg, string preferredAcc)
        {
            List<string> raw = new List<string>();
            AddUnique(raw, SqlFallbackSeed(cfg));
            AddUnique(raw, Cached(preferredAcc));
            List<string> others = AllCached();
            for (int i = 0; i < others.Count; i++)
            {
                AddUnique(raw, others[i]);
            }
            List<string> conns = new List<string>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                conns.Add(ToServerSqlClient(raw[i]));
            }
            return conns;
        }

        internal static string ResolveSysAdminServerConn(
            BridgeConfig cfg, string preferredAcc, Func<string, bool> probeSysAdmin)
        {
            List<string> candidates = ServerConnCandidates(cfg, preferredAcc);
            if (candidates.Count == 0)
            {
                throw new BridgeException(503, "unavailable", "尚未获取 U8 数据库连接，无法执行账套维护")
                    .WithHint(NoMaintenanceSeedHint);
            }
            for (int i = 0; i < candidates.Count; i++)
            {
                if (probeSysAdmin(candidates[i]))
                {
                    return candidates[i];
                }
            }
            bool onlySqlFallback = !string.IsNullOrEmpty(SqlFallbackSeed(cfg)) && AllCached().Count == 0;
            throw new BridgeException(503, "unavailable", "账套维护所用的数据库连接缺少 sysadmin 权限")
                .WithHint(onlySqlFallback ? NeedLoginForSysAdminHint : NoSysAdminSeedHint);
        }

        static bool ProbeIsSysAdmin(string connStr)
        {
            try
            {
                using (SqlConnection conn = new SqlConnection(connStr))
                {
                    conn.Open();
                    using (SqlCommand cmd = new SqlCommand("SELECT IS_SRVROLEMEMBER(N'sysadmin');", conn))
                    {
                        cmd.CommandTimeout = ProbeTimeoutSeconds;
                        object val = cmd.ExecuteScalar();
                        return val != null && !(val is DBNull)
                            && Convert.ToInt32(val, CultureInfo.InvariantCulture) == 1;
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        static void AddUnique(List<string> list, string item)
        {
            if (!string.IsNullOrEmpty(item) && !list.Contains(item))
            {
                list.Add(item);
            }
        }

        // 将种子 OLE DB 连接串切换为 master 库并转为维护用 SqlClient 连接串（禁用池化与自动登记事务；纯函数，--selftest 直接测）。
        internal static string ToServerSqlClient(string seedOledb)
        {
            string master = WithDatabase(seedOledb, "master");
            SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(GlPostSql.Text(master));
            builder.Enlist = false;
            builder.Pooling = false;
            builder.ConnectTimeout = MaintenanceConnectTimeoutSeconds;
            return builder.ConnectionString;
        }

        // 种子连接串的优先顺序（纯函数）：sql.json 桥专用登录 > 本账套最近登录 > 任一已登录账套；去空去重。
        internal static List<string> Seeds(string fallback, string own, string any)
        {
            List<string> list = new List<string>();
            string[] order = new string[] { fallback, own, any };
            for (int i = 0; i < order.Length; i++)
            {
                if (!string.IsNullOrEmpty(order[i]) && !list.Contains(order[i]))
                {
                    list.Add(order[i]);
                }
            }
            return list;
        }

        // 当前年度库名：先看带时限的缓存，没有或过期就用种子连接串查 UA_AccountDatabase。
        static string YearDatabase(string seedOledb, string acc)
        {
            DateTime now = DateTime.UtcNow;
            lock (Gate)
            {
                DbEntry hit;
                if (DbByAcc.TryGetValue(acc, out hit) && DbFresh(hit.At, now, DbTtlSeconds))
                {
                    return hit.Db;
                }
            }
            string db = ResolveDb(seedOledb, acc);
            if (!string.IsNullOrEmpty(db))
            {
                lock (Gate)
                {
                    DbEntry entry = new DbEntry();
                    entry.Db = db;
                    entry.At = now;
                    DbByAcc[acc] = entry;
                }
            }
            return db;
        }

        // 缓存条目是否仍在时限内（纯函数）。
        internal static bool DbFresh(DateTime at, DateTime now, int ttlSeconds)
        {
            double age = (now - at).TotalSeconds;
            return age >= 0 && age < ttlSeconds;
        }

        static string ResolveDb(string seedOledb, string acc)
        {
            try
            {
                string beginYear = QueryBeginYear(ToSqlClient(seedOledb, null), acc);
                return string.IsNullOrEmpty(beginYear) ? null : AccountCopyData.Current.FormatDataDb(acc, beginYear);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // 全部账套的年度库：每项是账套号和库名，同一账套的当前年度库在前。登记不完整的行跳过。
        internal static List<string[]> YearDatabases(SqlConnection conn)
        {
            List<string[]> found = new List<string[]>();
            using (SqlCommand cmd = new SqlCommand(AllYearsSql, conn))
            {
                cmd.CommandTimeout = ProbeTimeoutSeconds;
                using (SqlDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string acc = reader.IsDBNull(0) ? "" : reader.GetString(0);
                        string year = reader.IsDBNull(1) ? "" : reader.GetString(1).Trim();
                        if (acc.Length == 3 && AllDigits(acc) && year.Length == 4 && AllDigits(year))
                        {
                            found.Add(new string[] { acc, AccountCopyData.Current.FormatDataDb(acc, year) });
                        }
                    }
                }
            }
            return found;
        }

        static string QueryBeginYear(string sqlConn, string acc)
        {
            StaWorker.BeginBgSql();
            try
            {
                using (SqlConnection conn = new SqlConnection(sqlConn))
                {
                    conn.Open();
                    using (SqlCommand cmd = new SqlCommand(DbYearSql, conn))
                    {
                        cmd.CommandTimeout = ProbeTimeoutSeconds;
                        cmd.Parameters.AddWithValue("@acc", acc);
                        object scalar = cmd.ExecuteScalar();
                        if (scalar == null || scalar is DBNull)
                        {
                            return null;
                        }
                        string text = Convert.ToString(scalar, CultureInfo.InvariantCulture).Trim();
                        return text.Length == 4 && AllDigits(text) ? text : null;
                    }
                }
            }
            finally
            {
                StaWorker.EndBgSql();
            }
        }

        internal static string SqlFallbackSeed(BridgeConfig cfg)
        {
            if (cfg == null || string.IsNullOrEmpty(cfg.SqlUser) || string.IsNullOrEmpty(cfg.SqlAddress))
            {
                return null;
            }
            return "Provider=SQLOLEDB;Data Source=" + cfg.SqlAddress + ";Initial Catalog=UFSystem;User ID="
                + cfg.SqlUser + ";Password=" + (cfg.SqlPassword ?? "");
        }

        // 把 OLE DB 连接串里的数据库名替换成目标库（纯函数，--selftest 可直接测）。
        internal static string WithDatabase(string oledb, string dbName)
        {
            if (string.IsNullOrEmpty(oledb) || string.IsNullOrEmpty(dbName))
            {
                throw new ArgumentException("连接串或数据库名为空");
            }
            DbConnectionStringBuilder builder = new DbConnectionStringBuilder();
            builder.ConnectionString = oledb;
            builder.Remove("Database");
            builder["Initial Catalog"] = dbName;
            return builder.ConnectionString;
        }

        // OLE DB 连接串转 SqlClient 连接串（禁用自动登记事务、标记 u8co-fingerprint，只做独立只读查询）。
        internal static string ToSqlClient(string oledb, string overrideDb)
        {
            string source = string.IsNullOrEmpty(overrideDb) ? oledb : WithDatabase(oledb, overrideDb);
            SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(GlPostSql.Text(source));
            builder.Enlist = false;
            builder.ConnectTimeout = ProbeTimeoutSeconds;
            builder.ApplicationName = "u8co-fingerprint";
            return builder.ConnectionString;
        }

        static bool AllDigits(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                {
                    return false;
                }
            }
            return text.Length > 0;
        }
    }
}
