using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace U8Co
{
    // 组合写入自阻塞看门狗：在后台定时（约每 1 秒）用独立长连接 SqlConnection 检查（数据模型、SQL 与审计辅助见 ComposeWatchSql.cs）。
    // 仅当当前步骤单调耗时超过 composeSelfBlockMs、组合自身 SQL 会话无运行中请求且已空闲超过阈值（说明 STA 卡在 U8 组件调用中）、
    // 且本机本桥进程（host_process_id + host_name，排除 u8co-* 内部连接）有会话被本组合 SPID 阻塞超过阈值时才动作：
    // 若此刻进程内无其他读写或后台 SQL 任务运行，则 KILL 首个被阻塞会话；否则仅 KILL 组合自身会话（SQL 回滚，绝不碰其他请求）。
    // 任何 KILL 前均复核组合 SPID 的 login_time、空闲状态与目标阻塞关系；Stop 等待在途轮询/KILL 结束后才关闭连接。
    internal sealed partial class ComposeWatch : IDisposable
    {
        public const string Code = "compose_self_block";
        public const string KillFailedEvent = "compose_self_block_kill_failed";
        public const string UnavailableEvent = "compose_self_block_unavailable";
        const int PollMs = 1000;
        const int SqlTimeoutSec = 3;
        const int MaxConsecutiveErrors = 3;

        readonly string _connStr;
        readonly string _acc;
        readonly int _spid;
        readonly string _loginTime;
        readonly string _hostName;
        readonly string _tranId;
        readonly int _pid;
        readonly int _thresholdMs;
        readonly object _gate = new object();
        readonly List<int> _killed = new List<int>();
        readonly HashSet<int> _killFailed = new HashSet<int>();
        Timer _timer;
        SqlConnection _watchConn;
        long _stepStartTicks;
        bool _inTick;
        bool _hadSuccess;
        int _consecutiveErrors;
        bool _permsChecked;
        volatile bool _stopped;
        volatile bool _disabled;
        volatile bool _triggered;
        volatile bool _killedSelf;
        volatile bool _tranMismatch;
        bool _unavailableLogged;

        internal ComposeWatch(string connStr, string acc, ComposeSessionInfo info, int pid, int thresholdMs)
        {
            _connStr = connStr;
            _acc = acc ?? "";
            _spid = info == null ? 0 : info.Spid;
            _loginTime = info == null ? "" : (info.LoginTime ?? "");
            _hostName = info == null ? "" : (info.HostName ?? "").Trim();
            _tranId = info == null ? "" : (info.TranId ?? "");
            _pid = pid;
            _thresholdMs = thresholdMs;
        }

        public bool Triggered
        {
            get { return _triggered; }
        }

        public bool KilledSelf
        {
            get { return _killedSelf; }
        }

        public bool TranMismatch
        {
            get { return _tranMismatch; }
        }

        internal bool Disabled
        {
            get { return _disabled; }
        }

        public void BeginStep()
        {
            Interlocked.Exchange(ref _stepStartTicks, Stopwatch.GetTimestamp());
        }

        public void EndStep()
        {
            Interlocked.Exchange(ref _stepStartTicks, 0);
        }

        internal long StepElapsedMs()
        {
            long start = Interlocked.Read(ref _stepStartTicks);
            if (start <= 0)
            {
                return 0;
            }
            long delta = Stopwatch.GetTimestamp() - start;
            if (delta <= 0)
            {
                return 0;
            }
            return (long)((double)delta * 1000.0 / Stopwatch.Frequency);
        }

        public string KilledSummary()
        {
            lock (_gate)
            {
                if (_killedSelf)
                {
                    return "self:" + _spid.ToString(CultureInfo.InvariantCulture);
                }
                if (_killed.Count == 0)
                {
                    return "";
                }
                string[] parts = new string[_killed.Count];
                for (int i = 0; i < _killed.Count; i++)
                {
                    parts[i] = _killed[i].ToString(CultureInfo.InvariantCulture);
                }
                return string.Join(",", parts);
            }
        }

        public static BridgeException SelfBlockError(int stepIndex, string stepPath)
        {
            return SelfBlockError(stepIndex, stepPath, false);
        }

        public static BridgeException SelfBlockError(int stepIndex, string stepPath, bool killedSelf)
        {
            string label = ComposeRun.StepLabel(stepIndex, stepPath);
            string msg = killedSelf
                ? label + "执行中本事务阻塞了本进程的其它会话超过阈值，已回滚"
                : label + "读取被本事务挡住（U8 组件另开连接），已回滚；请拆成单独调用";
            return new BridgeException(409, Code, msg);
        }

        // 在 STA 线程启动前一次性取出连接串，后台定时器全程只用纯字符串 + 独立 SqlConnection。
        // 无法启动（会话身份读不到或连接串构造失败）时写一条 compose_self_block_unavailable 审计事件，组合继续执行。
        public static ComposeWatch Start(WorkContext ctx, ComposeSessionInfo info, int thresholdMs)
        {
            if (thresholdMs <= 0)
            {
                return null;
            }
            string acc = ctx != null && ctx.Item != null ? ctx.Item.Acc : "";
            if (!ValidSessionInfo(info))
            {
                WriteUnavailableEvent(acc, info == null ? 0 : info.Spid, "session_info_unavailable");
                return null;
            }
            string connStr = BuildSqlConnString(ctx);
            if (string.IsNullOrEmpty(connStr))
            {
                WriteUnavailableEvent(acc, info.Spid, "conn_string_unavailable");
                return null;
            }
            ComposeWatch watch = new ComposeWatch(connStr, acc, info, Process.GetCurrentProcess().Id, thresholdMs);
            watch.StartTimer();
            return watch;
        }

        static bool ValidSessionInfo(ComposeSessionInfo info)
        {
            return info != null && info.Spid > 0
                && !string.IsNullOrEmpty(info.LoginTime)
                && !string.IsNullOrEmpty(info.HostName);
        }

        // 组合启动即在后台线程池触发首次权限检查与探活查询（不占 STA），之后每 PollMs 轮询。
        void StartTimer()
        {
            _timer = new Timer(OnTick, null, 0, PollMs);
        }

        public void Stop()
        {
            Dispose();
        }

        // 在 _gate 下置停止标志并等待在途轮询/KILL 完全结束（无短时截断，由 SQL CommandTimeout 兜底），再销毁定时器与连接。
        public void Dispose()
        {
            Timer t;
            lock (_gate)
            {
                _stopped = true;
                t = _timer;
                _timer = null;
                while (_inTick)
                {
                    Monitor.Wait(_gate);
                }
            }
            if (t != null)
            {
                try
                {
                    t.Dispose();
                }
                catch (Exception)
                {
                }
            }
            CloseWatchConn();
        }

        void OnTick(object state)
        {
            RunTickWithOutcome(
                delegate { return QueryBlocked(); },
                delegate(int sid, bool isSelf) { return KillSession(sid, isSelf); },
                StepElapsedMs(),
                StaWorker.SqlRunningCount() > 1);
        }

        internal void RunTick(
            Func<WatchSample> query, Func<int, bool, bool> kill, long elapsed, bool otherTaskRunning)
        {
            Func<int, bool, int> wrapped = kill == null
                ? null
                : new Func<int, bool, int>(delegate(int s, bool isSelf) { return kill(s, isSelf) ? KillOk : KillNone; });
            RunTickWithOutcome(query, wrapped, elapsed, otherTaskRunning);
        }

        internal void RunTickWithOutcome(
            Func<WatchSample> query, Func<int, bool, int> kill, long elapsed, bool otherTaskRunning)
        {
            if (!TryEnterTick())
            {
                return;
            }
            try
            {
                if (query == null || kill == null || (_hadSuccess && elapsed <= _thresholdMs))
                {
                    return;
                }
                WatchSample sample = query();
                if (sample == null || _disabled)
                {
                    return;
                }
                _hadSuccess = true;
                _consecutiveErrors = 0;
                if (elapsed <= _thresholdMs)
                {
                    return;
                }
                ExecuteDecision(sample, elapsed, otherTaskRunning, kill);
            }
            catch (Exception ex)
            {
                HandleTickError(ex);
            }
            finally
            {
                ExitTick();
            }
        }

        bool TryEnterTick()
        {
            lock (_gate)
            {
                if (_stopped || _disabled || _inTick)
                {
                    return false;
                }
                _inTick = true;
                return true;
            }
        }

        void ExitTick()
        {
            lock (_gate)
            {
                _inTick = false;
                Monitor.PulseAll(_gate);
            }
        }

        void ExecuteDecision(WatchSample sample, long elapsed, bool otherTaskRunning, Func<int, bool, int> kill)
        {
            WatchCheck check = BuildCheck(elapsed, otherTaskRunning, sample.CompositeIdle);
            WatchDecision decision = Decide(sample.Rows, check);
            int target = PickOneTarget(decision);
            if (target <= 0)
            {
                return;
            }
            lock (_gate)
            {
                if (_stopped || _disabled)
                {
                    return;
                }
            }
            TryKillOne(target, decision.KillSelf, kill);
        }

        int PickOneTarget(WatchDecision decision)
        {
            if (decision == null || decision.Targets.Count == 0)
            {
                return 0;
            }
            lock (_gate)
            {
                for (int i = 0; i < decision.Targets.Count; i++)
                {
                    if (!_killFailed.Contains(decision.Targets[i]))
                    {
                        return decision.Targets[i];
                    }
                }
            }
            return decision.Targets[0];
        }

        void HandleTickError(Exception ex)
        {
            CloseWatchConn();
            _consecutiveErrors++;
            if (!_hadSuccess || _consecutiveErrors >= MaxConsecutiveErrors)
            {
                DisableWithReason(ErrorTag(ex));
            }
        }

        // 纯判定逻辑（决策表自检直接测）：
        // 1) 组合自身 SQL 会话已空闲超过阈值且当前步骤已运行超过 composeSelfBlockMs（正在执行 SQL 的健康组合绝不中止）；
        // 2) 找出被组合 SPID 阻塞、同 PID、同 host_name 且等待超过阈值的会话；
        // 3) 进程内无其他读写或后台 SQL 任务运行 → KILL 这些被阻塞会话；否则 → 只 KILL 组合自身会话。
        internal static WatchDecision Decide(IList<BlockedSession> rows, WatchCheck check)
        {
            WatchDecision decision = new WatchDecision();
            if (!ValidCheck(check) || check.StepElapsedMs <= check.ThresholdMs)
            {
                return decision;
            }
            List<int> matched = MatchBlocked(rows, check);
            if (matched.Count == 0)
            {
                return decision;
            }
            if (check.OtherTaskRunning)
            {
                decision.KillSelf = true;
                decision.Targets.Add(check.CompositeSpid);
                return decision;
            }
            decision.Targets.AddRange(matched);
            return decision;
        }

        static bool ValidCheck(WatchCheck check)
        {
            return check != null && check.CompositeIdle
                && check.CompositeSpid > 0 && check.CurrentPid > 0
                && !string.IsNullOrEmpty(check.CurrentHost) && check.ThresholdMs >= 0;
        }

        static List<int> MatchBlocked(IList<BlockedSession> rows, WatchCheck check)
        {
            List<int> targets = new List<int>();
            if (rows == null)
            {
                return targets;
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                if (MatchesRow(rows[i], check) && seen.Add(rows[i].SessionId))
                {
                    targets.Add(rows[i].SessionId);
                }
            }
            return targets;
        }

        static bool MatchesRow(BlockedSession row, WatchCheck check)
        {
            if (row == null || row.SessionId <= 0 || row.SessionId == check.CompositeSpid)
            {
                return false;
            }
            return row.BlockingSessionId == check.CompositeSpid
                && row.HostProcessId == check.CurrentPid
                && row.WaitTimeMs > check.ThresholdMs
                && string.Equals((row.HostName ?? "").Trim(), check.CurrentHost.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        internal void PollOnce(
            Func<List<BlockedSession>> query, Func<int, bool> kill,
            long stepElapsedMs, bool otherTaskRunning, bool compositeIdle)
        {
            if (query == null || kill == null)
            {
                return;
            }
            RunTick(
                delegate
                {
                    WatchSample s = new WatchSample();
                    List<BlockedSession> rows = query();
                    if (rows != null)
                    {
                        s.Rows.AddRange(rows);
                    }
                    s.CompositeIdle = compositeIdle;
                    return s;
                },
                delegate(int sid, bool isSelf) { return kill(sid); },
                stepElapsedMs,
                otherTaskRunning);
        }

        WatchCheck BuildCheck(long stepElapsedMs, bool otherTaskRunning, bool compositeIdle)
        {
            WatchCheck check = new WatchCheck();
            check.CompositeSpid = _spid;
            check.CurrentPid = _pid;
            check.CurrentHost = _hostName;
            check.ThresholdMs = _thresholdMs;
            check.StepElapsedMs = stepElapsedMs;
            check.OtherTaskRunning = otherTaskRunning;
            check.CompositeIdle = compositeIdle;
            return check;
        }

        void TryKillOne(int sid, bool isSelf, Func<int, bool, int> kill)
        {
            if (!ValidKillTarget(sid, isSelf))
            {
                return;
            }
            try
            {
                int outcome = kill(sid, isSelf);
                if (outcome <= KillNone)
                {
                    return;
                }
                RecordKilled(sid, isSelf, isSelf && outcome == KillTranMismatch);
            }
            catch (Exception ex)
            {
                NoteKillFailed(sid, ex);
            }
        }

        bool ValidKillTarget(int sid, bool isSelf)
        {
            return sid > 0 && (isSelf ? sid == _spid : sid != _spid);
        }

        void RecordKilled(int sid, bool isSelf, bool tranMismatch)
        {
            lock (_gate)
            {
                if (isSelf)
                {
                    _killedSelf = true;
                    if (tranMismatch)
                    {
                        _tranMismatch = true;
                    }
                }
                else if (!_killed.Contains(sid))
                {
                    _killed.Add(sid);
                }
            }
            _triggered = true;
            if (isSelf)
            {
                _stopped = true;
            }
        }
    }
}
