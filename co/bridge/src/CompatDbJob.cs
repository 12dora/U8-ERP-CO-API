using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // 子线程上的一次日常账套库探测：用连接串自己开一条 ADO 连接，探测完关掉。结果只写进这个对象，父线程等它结束才采用。
    // 连接串在构造时从任务上取走（任务上不再留），只交给 Open，交出后这个对象也不再引用它（ADO 连接对象在关闭前仍持有它）。
    // 连接超时、命令超时都按剩余预算给。这个库（以及认领了的 UFSystem）的认领由这个线程结束时自己释放。
    internal sealed class CompatDbJob
    {
        const int MaxConnectSeconds = 15;
        readonly CompatJob _job;
        readonly bool _ufSystem;
        string _connString;
        int _released;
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
                Scopes = CompatDbProbe.Run(conn, _job.Acc, _job.Year, _ufSystem, deadline);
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
                Release();
            }
        }

        public void Release()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return;
            }
            CompatWorker.Claims.Release(_job.Key);
            if (_ufSystem)
            {
                CompatWorker.Claims.Release(CompatDbProbe.UfSystem);
            }
        }
    }
}
