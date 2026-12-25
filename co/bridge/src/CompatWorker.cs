using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace U8Co
{
    // 兼容性自检的后台线程 u8co-compat（STA、低优先级，AppHost.Start 起）：启动时和每隔 compatIntervalMinutes 分钟跑一轮
    // 服务器侧探测（0 只在启动时跑）；两次看计时之间至多处理 2 个账套库探测任务，每分钟看一次 baseline.json 有没有换、
    // 读不了的文件能不能读了，
    // 并写出 CompatOutbox 里积压的审计与 state.json。不碰 STA 线程池和看门狗的槽位；每次探测在自己的子线程上跑，
    // 超过 120 秒这一轮记 unknown，子线程没结束前同一范围的下一轮直接记 unknown（上一轮仍未结束）。
    // 账套库探测（compatDailyDb）：写线程每次真实登录成功后（StaExec.Open，不看 authCacheSeconds）调 NoteLogin，
    // 这个库今天还没探测才入队；入队只做内存操作，不拖慢请求。派出时认领（CompatClaims，与 compat/check 共用），
    // 每个库、UFSystem 每个进程每天至多一次。账套库探测的子线程被放弃、还没结束时：这个库的任务记 unknown
    // （上一轮仍未结束），别的库的任务不派出、也不算今天已探测（下次登录再排）。停止后不再开始新的一轮。
    // 线程起不来不影响桥启动，summary 记 unknown。
    internal static class CompatWorker
    {
        const int QueueCap = 8;
        const int JobsPerTick = 2;
        const int BaselineCheckMs = 60000;
        static readonly CompatQueue Queue = new CompatQueue(QueueCap);
        static readonly AutoResetEvent Signal = new AutoResetEvent(false);
        internal static readonly CompatClaims Claims = new CompatClaims();
        static volatile bool _started;
        static volatile bool _stopping;
        static int _intervalMinutes = 60;
        static volatile bool _dailyDb;
        static string[] _vendors = new string[0];
        static Thread _dbStraggler;
        static string _dbStragglerKey;

        public static void Start(BridgeConfig cfg)
        {
            try
            {
                _intervalMinutes = cfg.CompatIntervalMinutes;
                _dailyDb = cfg.CompatDailyDb;
                _vendors = cfg.CompatPatchVendors ?? new string[0];
                _stopping = false;
                Queue.Open();
                Thread t = new Thread(Loop);
                t.IsBackground = true;
                t.Name = "u8co-compat";
                t.Priority = ThreadPriority.BelowNormal;
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                _started = true;
            }
            catch (Exception ex)
            {
                StartFailed(ex);
            }
        }

        static void StartFailed(Exception ex)
        {
            _started = false;
            try
            {
                Queue.Close();
                CompatOutbox.Post("signature_check", SigCheck.FailIfPending());
                CompatState.StartFailed("兼容性自检线程启动失败（" + ex.GetType().Name + "）");
            }
            catch (Exception)
            {
            }
        }

        public static void Stop()
        {
            _stopping = true;
            _started = false;
            Queue.Close();
            Signal.Set();
        }

        public static void Wake()
        {
            Signal.Set();
        }

        // 写线程真实登录成功后要不要把连接串交过来（compatDailyDb 开、线程在跑、没在停止）。
        public static bool WantsLogins
        {
            get { return _started && !_stopping && _dailyDb; }
        }

        // 写线程登录成功后调用。不抛异常、不做 I/O。
        public static void NoteLogin(string connString, string acc, string year)
        {
            try
            {
                if (!WantsLogins || string.IsNullOrEmpty(connString))
                {
                    return;
                }
                CompatJob job = NewJob(connString, acc, year, DateTime.UtcNow);
                if (Claims.DoneOn(job.Key, DateTime.Now.Date))
                {
                    return;
                }
                if (Queue.Offer(job))
                {
                    Signal.Set();
                }
                else
                {
                    job.ConnString = null;
                }
            }
            catch (Exception)
            {
            }
        }

        internal static CompatJob NewJob(string connString, string acc, string year, DateTime nowUtc)
        {
            CompatJob job = new CompatJob();
            bool provisional;
            job.Key = CompatQueue.KeyOf(connString, acc, year, out provisional);
            job.Provisional = provisional;
            job.ConnString = connString;
            job.Acc = acc ?? "";
            int y;
            job.Year = int.TryParse(year, NumberStyles.Integer, CultureInfo.InvariantCulture, out y) ? y : 0;
            job.EnqueuedUtc = nowUtc;
            return job;
        }

        static void Loop()
        {
            try
            {
                CompatState.Load(true, false, _vendors);
                Seed();
            }
            catch (Exception)
            {
            }
            RunServer();
            CompatOutbox.Flush();
            DateTime next = NextServer(DateTime.UtcNow);
            DateTime nextBaseline = DateTime.UtcNow.AddMilliseconds(BaselineCheckMs);
            while (!_stopping)
            {
                Signal.WaitOne(WaitMs(next, nextBaseline));
                if (_stopping)
                {
                    break;
                }
                Tick(ref next, ref nextBaseline);
            }
            Queue.Close();
            CompatOutbox.Flush();
        }

        static void Seed()
        {
            foreach (KeyValuePair<string, DateTime> pair in CompatState.DbDates())
            {
                Claims.MarkDone(pair.Key, pair.Value);
            }
        }

        static void Tick(ref DateTime next, ref DateTime nextBaseline)
        {
            try
            {
                bool more = RunJobs(JobsPerTick);
                DateTime now = DateTime.UtcNow;
                if (now >= nextBaseline)
                {
                    CompatState.Refresh();
                    nextBaseline = now.AddMilliseconds(BaselineCheckMs);
                }
                if (now >= next)
                {
                    RunServer();
                    next = NextServer(DateTime.UtcNow);
                }
                CompatOutbox.Flush();
                if (more)
                {
                    Signal.Set();
                }
            }
            catch (Exception)
            {
                // 后台线程不能死：这一轮出的错只丢这一轮。
            }
        }

        static DateTime NextServer(DateTime now)
        {
            return _intervalMinutes > 0 ? now.AddMinutes(_intervalMinutes) : DateTime.MaxValue;
        }

        internal static int WaitMs(DateTime next, DateTime nextBaseline)
        {
            DateTime first = next < nextBaseline ? next : nextBaseline;
            double ms = (first - DateTime.UtcNow).TotalMilliseconds;
            return (int)Math.Max(0, Math.Min(BaselineCheckMs, ms));
        }

        static void RunServer()
        {
            if (_stopping)
            {
                return;
            }
            try
            {
                CompatRound round = CompatServer.Round(_vendors, CompatRun.ProbeLimitMs + 5000);
                if (round != null && !_stopping)
                {
                    CompatState.RecordServer(round, DateTime.MaxValue);
                }
            }
            catch (Exception)
            {
            }
        }

        // 至多跑 max 个任务；队列里还有返回 true。
        static bool RunJobs(int max)
        {
            for (int i = 0; i < max && !_stopping; i++)
            {
                CompatJob job = Queue.Take(DateTime.UtcNow);
                if (job == null)
                {
                    return false;
                }
                try
                {
                    RunDb(job);
                }
                finally
                {
                    job.ConnString = null;
                    Queue.Done(job.Key);
                }
            }
            return Queue.Count > 0;
        }

        static void RunDb(CompatJob job)
        {
            DateTime today = DateTime.Now.Date;
            string deferral = Deferral(Straggling(), job.Key);
            if (deferral != null)
            {
                job.ConnString = null;
                if (deferral == "busy")
                {
                    Publish(job, Failed(job, "上一轮仍未结束"), 0);
                }
                return;
            }
            if (_stopping || !Claims.TryDaily(job.Key, today))
            {
                return;
            }
            CompatDbJob run = new CompatDbJob(job, Claims.TryDaily(CompatDbProbe.UfSystem, today));
            Stopwatch watch = Stopwatch.StartNew();
            Thread thread;
            bool done;
            try
            {
                done = CompatRun.Bounded("u8co-compat-db", run.Run, CompatRun.ProbeLimitMs, out thread);
            }
            catch (Exception)
            {
                run.Leave();
                run.Leave();
                throw;
            }
            if (!done)
            {
                _dbStraggler = thread;
                _dbStragglerKey = job.Key;
            }
            try
            {
                if (!_stopping)
                {
                    List<CompatScope> scopes = done ? run.Scopes : null;
                    Publish(job, scopes ?? Failed(job, "探测超时"), watch.ElapsedMilliseconds);
                }
            }
            finally
            {
                run.Leave();
            }
        }

        // 有被放弃、还没结束的账套库子线程（它的任务键 straggling）时这个任务怎么办：null 照常派出；
        // busy 是同一个库，记上一轮仍未结束；defer 是别的库，不派出、不记，也不算今天已探测。
        internal static string Deferral(string straggling, string key)
        {
            if (straggling == null)
            {
                return null;
            }
            return string.Equals(straggling, key, StringComparison.OrdinalIgnoreCase) ? "busy" : "defer";
        }

        // 被放弃、还没结束的账套库子线程的任务键；没有为 null。
        static string Straggling()
        {
            return _dbStraggler != null && _dbStraggler.IsAlive ? _dbStragglerKey : null;
        }

        // 库名都没取到的失败范围：连接串里有库名时记在这个库名下，否则不留记录（CompatState.RecordDb 只记审计）。
        static void Publish(CompatJob job, List<CompatScope> scopes, long durationMs)
        {
            DateTime today = DateTime.Now.Date;
            for (int i = 0; i < scopes.Count; i++)
            {
                if (scopes[i].Name == null && !job.Provisional)
                {
                    scopes[i].Name = job.Key;
                }
                Claims.MarkDone(scopes[i].Name, today);
            }
            CompatState.RecordDb(scopes, durationMs, DateTime.MaxValue);
        }

        // 探测失败的一份：键是临时的（连接串里没有库名）时没有库名，不留记录。
        internal static List<CompatScope> Failed(CompatJob job, string error)
        {
            CompatScope scope = CompatScope.Failed(job.Provisional ? null : job.Key, error);
            scope.Acc = job.Acc;
            scope.Year = job.Year;
            List<CompatScope> list = new List<CompatScope>();
            list.Add(scope);
            return list;
        }
    }
}
