using System;
using System.ServiceProcess;

namespace U8Co.ServiceHost
{
    internal sealed class HostedService : ServiceBase
    {
        // 关机时系统只给很短的时间。
        const int ShutdownSeconds = 15;

        readonly ServiceSpec _spec;
        readonly string _root;
        DailyLog _log;
        PythonRunner _runner;

        public HostedService(ServiceSpec spec, string name, string root)
        {
            ServiceName = name;
            _spec = spec;
            _root = root;
            CanStop = true;
            CanShutdown = true;
            AutoLog = true;
        }

        // 抛出的错误由 ServiceBase 写进应用程序事件日志，服务启动失败。
        protected override void OnStart(string[] args)
        {
            HostConfig config = HostConfig.Load(_spec, _root);
            Program.RequireValid(config);
            _log = new DailyLog(config.LogDir, config.LogDays, false);
            _runner = new PythonRunner(config, _log);
            _runner.Died += ExitForRecovery;
            try
            {
                _runner.Start();
            }
            catch (Exception ex)
            {
                // 服务账户不一定能写事件日志，原因同时记入服务日志。
                _log.Host(_spec.ProcessTitle + "没有启动：" + ex.Message);
                _log.Dispose();
                throw;
            }
        }

        // 不向 SCM 报告「已停止」就结束进程，SCM 才按失败处理并执行恢复动作（重新启动）。
        void ExitForRecovery(int code)
        {
            _log.Dispose();
            Environment.Exit(ExitCodes.ChildExited);
        }

        protected override void OnStop()
        {
            RequestAdditionalTime((_runner.StopSeconds + 10) * 1000);
            StopRunner(_runner.StopSeconds);
        }

        protected override void OnShutdown()
        {
            StopRunner(ShutdownSeconds);
        }

        void StopRunner(int seconds)
        {
            _runner.Stop(seconds);
            _runner.Dispose();
            _log.Dispose();
        }
    }
}
