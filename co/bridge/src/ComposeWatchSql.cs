using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;

namespace U8Co
{
    // 组合写入自阻塞检查的一行视图（来自 sys.dm_exec_requests + sys.dm_exec_sessions）。
    internal sealed class BlockedSession
    {
        public int SessionId;
        public int BlockingSessionId;
        public int WaitTimeMs;
        public int HostProcessId;
        public string HostName;
    }

    // 一次看门狗采样结果：被阻塞的本机本进程会话列表 + 组合会话自身在 SQL 上是否已空闲超过阈值。
    internal sealed class WatchSample
    {
        public readonly List<BlockedSession> Rows = new List<BlockedSession>();
        public bool CompositeIdle;
    }

    // 看门狗纯判定输入（收拢参数个数，便于决策表自检）。
    internal sealed class WatchCheck
    {
        public int CompositeSpid;
        public int CurrentPid;
        public string CurrentHost;
        public int ThresholdMs;
        public long StepElapsedMs;
        public bool OtherTaskRunning;
        public bool CompositeIdle;
    }

    // 看门狗判定结果：KillSelf=true 表示中止组合自身会话（不碰其他并发请求）；false 表示中止被阻塞的 U8 内部连接。
    internal sealed class WatchDecision
    {
        public bool KillSelf;
        public readonly List<int> Targets = new List<int>();
    }

    // ComposeWatch 的独立 SqlClient 长连接、首次权限检查、阻塞会话查询（含组合会话 SQL 空闲判定）、
    // KILL 前二次复核、审计事件与连接串构造。
    internal sealed partial class ComposeWatch
    {
        const string IdlePred =
            "NOT EXISTS (SELECT 1 FROM sys.dm_exec_requests br WHERE br.session_id = @spid) "
            + "AND blk.last_request_end_time IS NOT NULL "
            + "AND DATEDIFF(ms, blk.last_request_end_time, GETDATE()) > @threshold";

        internal static readonly string QuerySql =
            "SELECT r.session_id, r.blocking_session_id, r.wait_time, s.host_process_id, ISNULL(s.host_name, N''), "
            + "CASE WHEN " + IdlePred + " THEN 1 ELSE 0 END AS composite_idle "
            + "FROM sys.dm_exec_requests r "
            + "INNER JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id "
            + "INNER JOIN sys.dm_exec_sessions blk ON blk.session_id = @spid "
            + "AND " + Compose.LoginTimeExpr("blk") + " = @login_time "
            + "WHERE r.blocking_session_id = @spid AND s.host_process_id = @pid "
            + "AND RTRIM(ISNULL(s.host_name, N'')) = @host "
            + "AND ISNULL(s.program_name, N'') NOT LIKE N'u8co-%' "
            + "AND " + IdlePred;

        static readonly string PermCheckSql =
            "SELECT ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE'), 0), "
            + "ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'ALTER ANY CONNECTION'), 0), "
            + "CASE WHEN EXISTS (SELECT 1 FROM sys.dm_exec_sessions blk "
            + "WHERE blk.session_id = @spid AND " + Compose.LoginTimeExpr("blk") + " = @login_time) THEN 1 ELSE 0 END";

        internal static string EvaluatePerms(bool hasView, bool hasKill, bool spidVisible)
        {
            if (!hasView)
            {
                return "missing_view_server_state";
            }
            if (!spidVisible)
            {
                return "spid_not_visible";
            }
            if (!hasKill)
            {
                return "missing_alter_any_connection";
            }
            return null;
        }

        internal const int KillNone = 0;
        internal const int KillOk = 1;
        internal const int KillTranMismatch = 2;

        // KILL 前在同一批处理里复核：组合 SPID 的 login_time 与 SQL 空闲条件仍成立，且目标（或本进程被阻塞会话）仍被本组合阻塞；
        // 自杀路径同步核对 sys.dm_tran_session_transactions 的 transaction_id 是否仍等于哨兵 @tid（1=一致，2=已变化/丢失）。
        internal static string BuildKillSql(int sid, bool isSelf)
        {
            string targetPred = isSelf
                ? "tr.wait_time > @threshold"
                : "tr.session_id = @target AND tr.wait_time > @threshold";
            string setOk = isSelf
                ? "IF @tid = N'' OR EXISTS (SELECT 1 FROM sys.dm_tran_session_transactions st "
                    + "WHERE st.session_id = @spid AND CONVERT(varchar(30), st.transaction_id) = @tid) "
                    + "SET @ok = 1; ELSE SET @ok = 2; "
                : "SET @ok = 1; ";
            return "DECLARE @ok int = 0; "
                + "IF EXISTS (SELECT 1 FROM sys.dm_exec_sessions blk "
                + "WHERE blk.session_id = @spid AND " + Compose.LoginTimeExpr("blk") + " = @login_time "
                + "AND " + IdlePred + ") "
                + "AND EXISTS (SELECT 1 FROM sys.dm_exec_requests tr "
                + "INNER JOIN sys.dm_exec_sessions ts ON ts.session_id = tr.session_id "
                + "WHERE tr.blocking_session_id = @spid AND ts.host_process_id = @pid "
                + "AND RTRIM(ISNULL(ts.host_name, N'')) = @host "
                + "AND ISNULL(ts.program_name, N'') NOT LIKE N'u8co-%' AND " + targetPred + ") "
                + "BEGIN " + setOk + "KILL " + sid.ToString(CultureInfo.InvariantCulture) + "; END; "
                + "SELECT @ok;";
        }

        SqlConnection EnsureConn()
        {
            if (_watchConn != null && _watchConn.State == ConnectionState.Open)
            {
                return _watchConn;
            }
            CloseWatchConn();
            SqlConnection c = new SqlConnection(_connStr);
            try
            {
                c.Open();
                _watchConn = c;
                return c;
            }
            catch
            {
                try
                {
                    c.Dispose();
                }
                catch (Exception)
                {
                }
                throw;
            }
        }

        void CloseWatchConn()
        {
            SqlConnection c = _watchConn;
            _watchConn = null;
            if (c == null)
            {
                return;
            }
            try
            {
                c.Close();
            }
            catch (Exception)
            {
            }
            try
            {
                c.Dispose();
            }
            catch (Exception)
            {
            }
        }

        // 首次连接时核对 VIEW SERVER STATE、ALTER ANY CONNECTION 与组合 SPID 可见性，缺失时写一次不可用审计并停用。
        bool CheckPermsOnce(SqlConnection c)
        {
            if (_permsChecked)
            {
                return true;
            }
            using (SqlCommand cmd = new SqlCommand(PermCheckSql, c))
            {
                cmd.CommandTimeout = SqlTimeoutSec;
                cmd.Parameters.Add(GlPostSql.P("@spid", _spid));
                cmd.Parameters.Add(GlPostSql.P("@login_time", _loginTime));
                using (SqlDataReader r = cmd.ExecuteReader())
                {
                    if (!r.Read())
                    {
                        DisableWithReason("perm_check_empty");
                        return false;
                    }
                    string reason = EvaluatePerms(
                        GlPostSql.Int(r.GetValue(0)) == 1,
                        GlPostSql.Int(r.GetValue(1)) == 1,
                        GlPostSql.Int(r.GetValue(2)) == 1);
                    if (reason != null)
                    {
                        DisableWithReason(reason);
                        return false;
                    }
                }
            }
            _permsChecked = true;
            return true;
        }

        WatchSample QueryBlocked()
        {
            SqlConnection c = EnsureConn();
            if (!CheckPermsOnce(c))
            {
                return null;
            }
            WatchSample sample = new WatchSample();
            using (SqlCommand cmd = new SqlCommand(QuerySql, c))
            {
                cmd.CommandTimeout = SqlTimeoutSec;
                BindWatchParams(cmd);
                using (SqlDataReader r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        BlockedSession row = new BlockedSession();
                        row.SessionId = GlPostSql.Int(r.GetValue(0));
                        row.BlockingSessionId = GlPostSql.Int(r.GetValue(1));
                        row.WaitTimeMs = GlPostSql.Int(r.GetValue(2));
                        row.HostProcessId = GlPostSql.Int(r.GetValue(3));
                        row.HostName = GlPostSql.Str(r.GetValue(4), false);
                        sample.Rows.Add(row);
                        if (GlPostSql.Int(r.GetValue(5)) == 1)
                        {
                            sample.CompositeIdle = true;
                        }
                    }
                }
            }
            return sample;
        }

        int KillSession(int sid, bool isSelf)
        {
            if (sid <= 0)
            {
                return KillNone;
            }
            SqlConnection c = EnsureConn();
            using (SqlCommand cmd = new SqlCommand(BuildKillSql(sid, isSelf), c))
            {
                cmd.CommandTimeout = SqlTimeoutSec;
                BindWatchParams(cmd);
                if (isSelf)
                {
                    cmd.Parameters.Add(GlPostSql.P("@tid", _tranId));
                }
                else
                {
                    cmd.Parameters.Add(GlPostSql.P("@target", sid));
                }
                return GlPostSql.Int(cmd.ExecuteScalar());
            }
        }

        void BindWatchParams(SqlCommand cmd)
        {
            cmd.Parameters.Add(GlPostSql.P("@spid", _spid));
            cmd.Parameters.Add(GlPostSql.P("@login_time", _loginTime));
            cmd.Parameters.Add(GlPostSql.P("@pid", _pid));
            cmd.Parameters.Add(GlPostSql.P("@host", _hostName));
            cmd.Parameters.Add(GlPostSql.P("@threshold", _thresholdMs));
        }

        void NoteKillFailed(int sid, Exception ex)
        {
            lock (_gate)
            {
                if (!_killFailed.Add(sid))
                {
                    return;
                }
            }
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["acc"] = _acc;
            fields["spid"] = _spid;
            fields["target_spid"] = sid;
            fields["error"] = ErrorTag(ex);
            AuditEvent.Write(KillFailedEvent, fields);
        }

        internal void DisableWithAudit(Exception ex)
        {
            DisableWithReason(ErrorTag(ex));
        }

        internal void DisableWithReason(string reason)
        {
            _disabled = true;
            CloseWatchConn();
            bool shouldLog;
            lock (_gate)
            {
                shouldLog = !_unavailableLogged;
                _unavailableLogged = true;
            }
            if (shouldLog)
            {
                WriteUnavailableEvent(_acc, _spid, reason);
            }
        }

        static void WriteUnavailableEvent(string acc, int spid, string reason)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["acc"] = acc ?? "";
            fields["spid"] = spid;
            fields["reason"] = reason ?? "";
            AuditEvent.Write(UnavailableEvent, fields);
        }

        static string ErrorTag(Exception ex)
        {
            SqlException sqlEx = ex as SqlException;
            if (sqlEx != null)
            {
                return "SqlException:" + sqlEx.Number.ToString(CultureInfo.InvariantCulture);
            }
            return ex == null ? "" : ex.GetType().Name;
        }

        // 复用 GlPostSql.Text 的 OLE DB → SqlClient 转换，再覆写非池化看门狗连接属性（唯一属主，不重复键值循环）。
        internal static string BuildSqlConnString(WorkContext ctx)
        {
            if (ctx == null || ctx.Session == null || ctx.Session.Login == null || ctx.Config == null)
            {
                return null;
            }
            try
            {
                string oledb = AdoXml.ConnectionString(ctx.Session.Login, ctx.Config);
                return ToSqlClientConnString(oledb);
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static string ToSqlClientConnString(string oledb)
        {
            try
            {
                string baseStr = GlPostSql.Text(oledb);
                SqlConnectionStringBuilder sql = new SqlConnectionStringBuilder(baseStr);
                sql.Pooling = false;
                sql.Enlist = false;
                sql.MinPoolSize = 0;
                sql.ConnectTimeout = SqlTimeoutSec;
                sql.ApplicationName = "u8co-selfblock-watch";
                return sql.ConnectionString;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
