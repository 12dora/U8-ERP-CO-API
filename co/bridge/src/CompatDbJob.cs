using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // 子线程上的一次日常账套库探测：用连接串自己开一条 ADO 连接，探测完关掉。结果只写进这个对象，父线程等它结束才采用。
    // 连接串在构造时从任务上取走（任务上不再留），只交给 Open，交出后这个对象也不再引用它（ADO 连接对象在关闭前仍持有它）。
    // 连接超时、命令超时都按剩余预算给。这个库（以及认领了的 UFSystem）的认领到探测线程结束、
    // 结果也已发布之后才释放（Leave）：旧结果不会在更新的一次之后发布。任务键不是库名时，取到库名后先认领这个库再探测。
    internal sealed class CompatDbJob
    {
        const int MaxConnectSeconds = 15;
        readonly CompatJob _job;
        readonly bool _ufSystem;
        string _connString;
        // 探测线程按实际库名另外认领的库；没有为 null。
        string _claimed;
        // 还没离开的：探测线程、发布结果的线程。
        int _holders = 2;
        public volatile List<CompatScope> Scopes;

        public CompatDbJob(CompatJob job, bool ufSystem)
        {
            _job = job;
            _ufSystem = ufSystem;
            _connString = job.ConnString;
            job.ConnString = null;
        }

        string TakeConn()
        {
            string conn = _connString;
            _connString = null;
            return conn;
        }

        public void Run()
        {
            object conn = null;
            StaWorker.BeginBgSql();
            try
            {
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(CompatRun.ProbeLimitMs - 5000);
                int command = CompatDbProbe.CommandSeconds(deadline, DateTime.UtcNow);
                conn = AdoXml.Open(TakeConn(), Math.Min(MaxConnectSeconds, command), command);
                Scopes = Probe(conn, deadline);
            }
            catch (CompatTimeoutException)
            {
                Scopes = CompatWorker.Failed(_job, "探测超时");
            }
            catch (Exception ex)
            {
                // 异常文本可能带连接信息，只记类型名。
                Scopes = CompatWorker.Failed(_job, "探测出错 " + ex.GetType().Name);
            }
            finally
            {
                _connString = null;
                AdoXml.Close(conn);
                StaWorker.EndBgSql();
                Leave();
            }
        }

        List<CompatScope> Probe(object conn, DateTime deadline)
        {
            string db = CompatDbProbe.DbName(conn, deadline);
            if (db == null)
            {
                return new List<CompatScope>(new CompatScope[] { CompatDbProbe.Nameless(_job.Acc, _job.Year) });
            }
            return CompatDbProbe.Scopes(conn, Claim(db) ? db : null, _job.Acc, _job.Year, _ufSystem, deadline);
        }

        // 认领实际的库；任务键就是库名时派出前已认领。正在探测或今天探测过的返回 false，这次不探测它。
        internal bool Claim(string db)
        {
            if (CompatNames.Comparer.Equals(db, _job.Key))
            {
                return true;
            }
            if (!CompatWorker.Claims.TryDaily(db, DateTime.Now.Date))
            {
                return false;
            }
            _claimed = db;
            return true;
        }

        // 探测线程结束时、父线程发布结果后各调一次，后一次释放认领。
        public void Leave()
        {
            if (Interlocked.Decrement(ref _holders) != 0)
            {
                return;
            }
            CompatWorker.Claims.Release(_job.Key);
            CompatWorker.Claims.Release(_claimed);
            if (_ufSystem)
            {
                CompatWorker.Claims.Release(CompatDbProbe.UfSystem);
            }
        }
    }
}
