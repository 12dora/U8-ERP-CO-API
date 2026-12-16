using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace U8Co
{
    // U8 制单引擎（ArapZdEngine）残留清理唯一属主（多桥实例共享同机同 SQL Server 严格隔离）：
    // 1. 每个桥实例按「服务名 + 监听端口」SHA-256 前 6 位小写十六进制生成稳定实例标签 <tag>（绝不用主机名），
    //    工作站名为 U8CO_<tag>_<12hex>，临时表名为 tempdb..U8CO_<tag>_TmpZD[12]_<12hex>[_fl]；
    // 2. tempdb 清扫仅删严格匹配本实例 <tag> + 12 位十六进制且 create_date 超过 10 分钟的孤儿表；
    // 3. LockVouch 表无时间戳列，清扫仅在桥启动/重启后对本桥 allowedAccounts 账套库各执行一次；
    // 4. 进程内任何引擎调用在途期间完全跳过 LockVouch / tempdb 清扫；正在清扫时 Enter 等待清扫结束再进入，
    //    确保清扫与在途引擎调用绝不重叠，且启动阶段后台异步执行不阻塞；
    // 5. NoteLogin / SweepCurrentOnce 在进入时即原子登记库为已处理（跳过或失败不再重复起线程），使用独立 SQL ApplicationName。
    internal static class ArapZdSweep
    {
        const int CommandTimeoutSeconds = 15;
        internal const int MinTempAgeMinutes = 10;
        internal const string SweepAppName = "u8co-zd-sweep";
        const string Hex12Like = "[0-9a-fA-F][0-9a-fA-F][0-9a-fA-F][0-9a-fA-F][0-9a-fA-F][0-9a-fA-F]"
            + "[0-9a-fA-F][0-9a-fA-F][0-9a-fA-F][0-9a-fA-F][0-9a-fA-F][0-9a-fA-F]";

        static readonly Regex TagPattern = new Regex("^[0-9a-f]{6}\\z", RegexOptions.CultureInvariant);
        static readonly Regex PortPattern = new Regex(":([0-9]{1,5})(?:/|\\z)", RegexOptions.CultureInvariant);
        static readonly Regex OrphanTempPattern = new Regex("^U8CO_([0-9a-f]{6})_TmpZD[12]_[0-9a-fA-F]{12}(_fl)?\\z", RegexOptions.CultureInvariant);
        static readonly Regex StationPattern = new Regex("^U8CO_([0-9a-f]{6})_[0-9a-fA-F]{12}\\z", RegexOptions.CultureInvariant);
        static readonly Regex AccountDbPattern = new Regex("^UFDATA_([A-Za-z0-9]{3})_[0-9]{4}\\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        static readonly object Gate = new object();
        static readonly HashSet<string> SweptDbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool _tempdbSwept;
        static int _inFlight;
        static bool _sweeping;
        static string _tag = "";
        static HashSet<string> _allowedAccounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static string ComputeTag(string serviceName, string listenPrefix)
        {
            string svc = (serviceName ?? "").Trim().ToLowerInvariant();
            string port = ExtractPort(listenPrefix);
            return Crypto.Hex(Crypto.Sha256(Encoding.UTF8.GetBytes(svc + "|" + port))).Substring(0, 6);
        }

        internal static string ExtractPort(string listenPrefix)
        {
            string raw = (listenPrefix ?? "").Trim().ToLowerInvariant();
            Match m = PortPattern.Match(raw);
            return m.Success ? m.Groups[1].Value : raw;
        }

        internal static bool IsValidTag(string tag)
        {
            return tag != null && TagPattern.IsMatch(tag);
        }

        internal static string TagFor(BridgeConfig cfg)
        {
            lock (Gate)
            {
                if (IsValidTag(_tag)) { return _tag; }
            }
            return ComputeTag(WedgedRestart.InstalledName, cfg == null ? "" : cfg.ListenPrefix);
        }

        internal static bool IsSafeOrphanTempTable(string name, string tag)
        {
            if (name == null || !IsValidTag(tag)) { return false; }
            Match m = OrphanTempPattern.Match(name);
            return m.Success && string.Equals(m.Groups[1].Value, tag, StringComparison.Ordinal);
        }

        internal static bool IsOwnWorkstation(string station, string tag)
        {
            if (station == null || !IsValidTag(tag)) { return false; }
            Match m = StationPattern.Match(station);
            return m.Success && string.Equals(m.Groups[1].Value, tag, StringComparison.Ordinal);
        }

        internal static bool IsAllowedAccountDb(string name, ICollection<string> allowedAccounts)
        {
            if (name == null || allowedAccounts == null || allowedAccounts.Count == 0) { return false; }
            Match m = AccountDbPattern.Match(name);
            return m.Success && allowedAccounts.Contains(m.Groups[1].Value);
        }

        internal static string TempSelectSql(string tag)
        {
            RequireTag(tag);
            string pfx = "U8CO[_]" + tag + "[_]TmpZD[12][_]" + Hex12Like;
            return "SELECT name FROM tempdb.sys.tables WHERE (name LIKE N'" + pfx
                + "' OR name LIKE N'" + pfx + "[_][fF][lL]') AND create_date < DATEADD(minute, -"
                + MinTempAgeMinutes.ToString(CultureInfo.InvariantCulture) + ", GETDATE())";
        }

        internal static string StationLikePattern(string tag)
        {
            RequireTag(tag);
            return "U8CO[_]" + tag + "[_]" + Hex12Like;
        }

        internal static void Configure(BridgeConfig cfg, string serviceName)
        {
            string tag = ComputeTag(serviceName, cfg == null ? "" : cfg.ListenPrefix);
            HashSet<string> allowed = BuildAllowed(cfg == null ? null : cfg.AllowedAccounts);
            lock (Gate)
            {
                _tag = tag;
                _allowedAccounts = allowed;
            }
        }

        internal static void ResetForTest(BridgeConfig cfg, string serviceName)
        {
            lock (Gate)
            {
                SweptDbs.Clear();
                _tempdbSwept = false;
                _inFlight = 0;
                _sweeping = false;
                _tag = ComputeTag(serviceName, cfg == null ? "" : cfg.ListenPrefix);
                _allowedAccounts = BuildAllowed(cfg == null ? null : cfg.AllowedAccounts);
            }
        }

        // 引擎调用开始：若后台清扫正在执行则等待其结束，再登记在途计数（期间任何清扫均直接跳过）。
        internal static void Enter()
        {
            lock (Gate)
            {
                while (_sweeping)
                {
                    Monitor.Wait(Gate);
                }
                _inFlight++;
            }
        }

        internal static void Leave()
        {
            lock (Gate)
            {
                if (_inFlight > 0) { _inFlight--; }
                if (_inFlight == 0)
                {
                    Monitor.PulseAll(Gate);
                }
            }
        }

        // 尝试进入清扫临界区：有引擎调用在途或已有清扫执行中时立即返回 false（跳过清扫，不阻塞）。
        internal static bool TryBeginSweep()
        {
            lock (Gate)
            {
                if (_inFlight > 0 || _sweeping)
                {
                    return false;
                }
                _sweeping = true;
                return true;
            }
        }

        internal static void EndSweep()
        {
            lock (Gate)
            {
                _sweeping = false;
                Monitor.PulseAll(Gate);
            }
        }

        internal static string WithSweepAppName(string sqlConnStr)
        {
            SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(sqlConnStr);
            builder.ApplicationName = SweepAppName;
            return builder.ConnectionString;
        }

        public static void Start(BridgeConfig cfg)
        {
            Configure(cfg, WedgedRestart.InstalledName);
            string seed = AccConnStore.SqlFallbackSeed(cfg);
            if (!string.IsNullOrEmpty(seed))
            {
                Launch("u8co-zd-sweep", delegate { SweepAll(seed); });
            }
        }

        // 首次登录某账套库时异步补扫一次该库（仅允许账套库）及 tempdb；无论跳过或失败均立即登记，避免每次登录起线程。
        public static void NoteLogin(string oledbConn)
        {
            string db = string.IsNullOrEmpty(oledbConn) ? "" : ExtractDb(oledbConn);
            bool claimTemp;
            if (db.Length == 0 || !TryClaimDb(db, out claimTemp)) { return; }
            bool sweepLock = IsAllowedAccountDb(db, SnapshotAllowed());
            if (!claimTemp && !sweepLock) { return; }
            string tag = TagFor(null);
            Launch("u8co-zd-sweep-db", delegate { SweepOneSql(oledbConn, db, tag, claimTemp, sweepLock); });
        }

        internal static void SweepCurrentOnce(WorkContext ctx)
        {
            if (ctx == null || ctx.Conn == null || !TryBeginSweep()) { return; }
            try
            {
                string db = (Rows.Scalar(ctx.Conn, "select db_name()", null) ?? "").Trim();
                bool claimTemp;
                if (db.Length == 0 || !TryClaimDb(db, out claimTemp)) { return; }
                string tag = TagFor(ctx.Config);
                HashSet<string> allowed = BuildOrSnapshotAllowed(ctx.Config);
                if (claimTemp) { SweepTempDbAdo(ctx.Conn, tag); }
                if (IsAllowedAccountDb(db, allowed)) { SweepLocksAdo(ctx.Conn, tag); }
            }
            catch (Exception)
            {
                // 已登记为已处理，清扫失败不阻断正常制单且不再反复重试。
            }
            finally
            {
                EndSweep();
            }
        }

        internal static bool TryClaimDb(string db, out bool claimTemp)
        {
            claimTemp = false;
            if (string.IsNullOrEmpty(db)) { return false; }
            lock (Gate)
            {
                if (SweptDbs.Contains(db)) { return false; }
                SweptDbs.Add(db);
                if (!_tempdbSwept)
                {
                    _tempdbSwept = true;
                    claimTemp = true;
                }
                return true;
            }
        }

        static bool TryClaimTempOnly()
        {
            lock (Gate)
            {
                if (_tempdbSwept) { return false; }
                _tempdbSwept = true;
                return true;
            }
        }

        static void Launch(string name, ThreadStart work)
        {
            try
            {
                Thread t = new Thread(work);
                t.IsBackground = true;
                t.Name = name;
                t.Priority = ThreadPriority.BelowNormal;
                t.Start();
            }
            catch (Exception)
            {
            }
        }

        static void SweepAll(string seedOledb)
        {
            string tag = TagFor(null);
            HashSet<string> allowed = SnapshotAllowed();
            try
            {
                using (SqlConnection conn = new SqlConnection(WithSweepAppName(AccConnStore.ToServerSqlClient(seedOledb))))
                {
                    conn.Open();
                    RunTempSweepGuarded(conn, tag);
                    List<string> dbs = ListAllowedAccountDbs(conn, allowed);
                    for (int i = 0; i < dbs.Count; i++)
                    {
                        RunDbLockSweepGuarded(conn, dbs[i], tag);
                    }
                }
            }
            catch (Exception ex)
            {
                AppHost.NoteDiag("zd sweep startup: " + ex.GetType().Name);
            }
        }

        static void RunTempSweepGuarded(SqlConnection conn, string tag)
        {
            if (!TryBeginSweep()) { return; }
            try
            {
                if (TryClaimTempOnly()) { SweepTempDbSql(conn, tag); }
            }
            finally
            {
                EndSweep();
            }
        }

        static void RunDbLockSweepGuarded(SqlConnection conn, string db, string tag)
        {
            if (!TryBeginSweep()) { return; }
            try
            {
                bool ignore;
                if (TryClaimDb(db, out ignore)) { SweepDbLocksSql(conn, db, tag); }
            }
            finally
            {
                EndSweep();
            }
        }

        static void SweepOneSql(string oledbConn, string db, string tag, bool claimTemp, bool sweepLock)
        {
            if (!TryBeginSweep()) { return; }
            try
            {
                using (SqlConnection conn = new SqlConnection(WithSweepAppName(AccConnStore.ToSqlClient(oledbConn, db))))
                {
                    conn.Open();
                    if (claimTemp) { SweepTempDbSql(conn, tag); }
                    if (sweepLock) { SweepDbLocksSql(conn, db, tag); }
                }
            }
            catch (Exception ex)
            {
                AppHost.NoteDiag("zd sweep db: " + ex.GetType().Name);
            }
            finally
            {
                EndSweep();
            }
        }

        static List<string> ListAllowedAccountDbs(SqlConnection conn, HashSet<string> allowed)
        {
            List<string> list = new List<string>();
            if (allowed.Count == 0) { return list; }
            const string sql = "SELECT name FROM sys.databases WHERE state = 0 AND name LIKE N'UFDATA[_]%'";
            using (SqlCommand cmd = new SqlCommand(sql, conn))
            {
                cmd.CommandTimeout = CommandTimeoutSeconds;
                using (SqlDataReader r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        string name = r.IsDBNull(0) ? "" : r.GetString(0).Trim();
                        if (IsAllowedAccountDb(name, allowed)) { list.Add(name); }
                    }
                }
            }
            return list;
        }

        static void SweepTempDbSql(SqlConnection conn, string tag)
        {
            List<string> names = new List<string>();
            using (SqlCommand cmd = new SqlCommand(TempSelectSql(tag), conn))
            {
                cmd.CommandTimeout = CommandTimeoutSeconds;
                using (SqlDataReader r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        string name = r.IsDBNull(0) ? "" : r.GetString(0).Trim();
                        if (IsSafeOrphanTempTable(name, tag)) { names.Add(name); }
                    }
                }
            }
            for (int i = 0; i < names.Count; i++)
            {
                ExecSqlQuiet(conn, "IF OBJECT_ID(N'tempdb.." + names[i] + "', N'U') IS NOT NULL DROP TABLE tempdb.." + names[i]);
            }
        }

        static void SweepDbLocksSql(SqlConnection conn, string db, string tag)
        {
            string tbl = "[" + db + "].dbo.LockVouch";
            string sql = "IF OBJECT_ID(N'" + tbl + "', N'U') IS NOT NULL DELETE FROM " + tbl
                + " WHERE cWorkStation LIKE N'" + StationLikePattern(tag) + "'";
            ExecSqlQuiet(conn, sql);
        }

        static void SweepTempDbAdo(object adoConn, string tag)
        {
            List<Dictionary<string, object>> rows = Rows.Query(adoConn, TempSelectSql(tag), null, 500);
            for (int i = 0; i < rows.Count; i++)
            {
                string name = CoRows.Col(rows[i], "name").Trim();
                if (IsSafeOrphanTempTable(name, tag))
                {
                    try { GlSql.Exec(adoConn, "drop table tempdb.." + name, new object[0]); }
                    catch (Exception) { }
                }
            }
        }

        static void SweepLocksAdo(object adoConn, string tag)
        {
            string sql = "delete from LockVouch where cWorkStation like N'" + StationLikePattern(tag) + "'";
            GlSql.Exec(adoConn, sql, new object[0]);
        }

        static void ExecSqlQuiet(SqlConnection conn, string sql)
        {
            try
            {
                using (SqlCommand cmd = new SqlCommand(sql, conn))
                {
                    cmd.CommandTimeout = CommandTimeoutSeconds;
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception)
            {
            }
        }

        static string ExtractDb(string oledbConn)
        {
            try
            {
                return (new SqlConnectionStringBuilder(GlPostSql.Text(oledbConn)).InitialCatalog ?? "").Trim();
            }
            catch (Exception)
            {
                return "";
            }
        }

        static HashSet<string> BuildAllowed(string[] accounts)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (accounts != null)
            {
                for (int i = 0; i < accounts.Length; i++)
                {
                    string acc = (accounts[i] ?? "").Trim();
                    if (acc.Length > 0) { set.Add(acc); }
                }
            }
            return set;
        }

        static HashSet<string> SnapshotAllowed()
        {
            lock (Gate) { return new HashSet<string>(_allowedAccounts, StringComparer.OrdinalIgnoreCase); }
        }

        static HashSet<string> BuildOrSnapshotAllowed(BridgeConfig cfg)
        {
            if (cfg != null && cfg.AllowedAccounts != null && cfg.AllowedAccounts.Length > 0)
            {
                return BuildAllowed(cfg.AllowedAccounts);
            }
            return SnapshotAllowed();
        }

        static void RequireTag(string tag)
        {
            if (!IsValidTag(tag)) { throw new InvalidOperationException("invalid sweep tag"); }
        }
    }
}
