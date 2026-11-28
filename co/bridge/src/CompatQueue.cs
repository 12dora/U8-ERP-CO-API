using System;
using System.Collections.Generic;
using System.Data.Common;

namespace U8Co
{
    // 一次账套库结构探测：去重键、连接串（只在内存里、只给这一次探测用，不写日志、审计、文件或响应）、登录的账套与年度。
    // Provisional：连接串里取不到库名，键是「账套:年度」，探测失败时不按这个键留下任何记录。
    internal sealed class CompatJob
    {
        public string Key;
        public string ConnString;
        public string Acc;
        public int Year;
        public bool Provisional;
        public DateTime EnqueuedUtc;
    }

    // 有界、按键去重的探测队列：排队中或正在跑的键不再收；满了直接丢；排队超过 10 分钟的任务在入队和取出时都清掉
    // （连同连接串），worker 卡住时过期任务也不会占满队列。
    // Close（停止时）在同一把锁里关闭入口并清空，之后 Offer 一律不收，直到 Open。Offer 只做内存操作，不阻塞调用方。
    internal sealed class CompatQueue
    {
        public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
        readonly int _cap;
        readonly object _gate = new object();
        readonly Queue<CompatJob> _jobs = new Queue<CompatJob>();
        readonly HashSet<string> _keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool _open = true;

        public CompatQueue(int cap)
        {
            _cap = cap;
        }

        public bool Offer(CompatJob job)
        {
            if (job == null || string.IsNullOrEmpty(job.Key))
            {
                return false;
            }
            lock (_gate)
            {
                PurgeLocked(job.EnqueuedUtc);
                if (!_open || _jobs.Count >= _cap || _keys.Contains(job.Key))
                {
                    return false;
                }
                _keys.Add(job.Key);
                _jobs.Enqueue(job);
                return true;
            }
        }

        // 取出一个没过期的；键仍算在跑，直到 Done。
        public CompatJob Take(DateTime nowUtc)
        {
            lock (_gate)
            {
                PurgeLocked(nowUtc);
                return _jobs.Count > 0 ? _jobs.Dequeue() : null;
            }
        }

        // 调用方持有 _gate：清掉排队超过 MaxAge 的任务（连接串置空，键放开）。
        void PurgeLocked(DateTime nowUtc)
        {
            int n = _jobs.Count;
            for (int i = 0; i < n; i++)
            {
                CompatJob job = _jobs.Dequeue();
                if (nowUtc - job.EnqueuedUtc <= MaxAge)
                {
                    _jobs.Enqueue(job);
                    continue;
                }
                job.ConnString = null;
                _keys.Remove(job.Key);
            }
        }

        public void Done(string key)
        {
            lock (_gate)
            {
                _keys.Remove(key ?? "");
            }
        }

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _jobs.Count;
                }
            }
        }

        public bool IsOpen
        {
            get
            {
                lock (_gate)
                {
                    return _open;
                }
            }
        }

        public void Open()
        {
            lock (_gate)
            {
                _open = true;
            }
        }

        // 停止时：关闭入口并清空，连接串不再留在内存里。
        public void Close()
        {
            lock (_gate)
            {
                _open = false;
                foreach (CompatJob job in _jobs)
                {
                    job.ConnString = null;
                }
                _jobs.Clear();
                _keys.Clear();
            }
        }

        // 去重键：连接串里的库名（Initial Catalog / Database，大写）；取不到时用 账套:年度（provisional 为 true）。
        internal static string KeyOf(string connString, string acc, string year, out bool provisional)
        {
            provisional = false;
            try
            {
                DbConnectionStringBuilder b = new DbConnectionStringBuilder();
                b.ConnectionString = connString ?? "";
                object db;
                if ((b.TryGetValue("Initial Catalog", out db) || b.TryGetValue("Database", out db))
                    && db != null && db.ToString().Trim().Length > 0)
                {
                    return db.ToString().Trim().ToUpperInvariant();
                }
            }
            catch (ArgumentException)
            {
            }
            provisional = true;
            return (acc ?? "") + ":" + (year ?? "");
        }
    }

    // 每个库的探测认领（日常顺带探测与 compat/check 共用，键不区分大小写）：同一个库同一时刻只有一次探测；
    // 日常探测每天至多一次（认领即算今天已探测，在派出时认领）。认领由跑探测的那个线程自己释放，
    // 被放弃的子线程没结束前这个库一直算在跑。
    internal sealed class CompatClaims
    {
        readonly object _gate = new object();
        readonly Dictionary<string, DateTime> _done = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool DoneOn(string key, DateTime today)
        {
            lock (_gate)
            {
                DateTime day;
                return _done.TryGetValue(key ?? "", out day) && day == today;
            }
        }

        // 日常探测：今天还没探测、也没有在跑才认领。
        public bool TryDaily(string key, DateTime today)
        {
            lock (_gate)
            {
                DateTime day;
                if (_running.Contains(key) || (_done.TryGetValue(key, out day) && day == today))
                {
                    return false;
                }
                _running.Add(key);
                _done[key] = today;
                return true;
            }
        }

        // compat/check：不看今天探测过没有，只要没有在跑就认领。
        public bool TryNow(string key, DateTime today)
        {
            lock (_gate)
            {
                if (_running.Contains(key))
                {
                    return false;
                }
                _running.Add(key);
                _done[key] = today;
                return true;
            }
        }

        public void Release(string key)
        {
            lock (_gate)
            {
                _running.Remove(key ?? "");
            }
        }

        public void MarkDone(string key, DateTime day)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }
            lock (_gate)
            {
                DateTime have;
                if (!_done.TryGetValue(key, out have) || have < day)
                {
                    _done[key] = day;
                }
            }
        }
    }
}
