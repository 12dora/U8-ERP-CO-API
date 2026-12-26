using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using System.Threading;

namespace U8Co.ApiHost
{
    internal static class Program
    {
        // 委托要一直被引用，否则会被回收。
        static Native.ConsoleHandler _handler;

        static int Main(string[] args)
        {
            try
            {
                return Dispatch(HostOptions.Parse(args));
            }
            catch (UsageException ex)
            {
                Console.Error.WriteLine(ex.Message);
                Console.Error.WriteLine(HostOptions.Usage);
                return ExitCodes.Usage;
            }
            catch (SettingsException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return ExitCodes.Config;
            }
            catch (Win32Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return ExitCodes.StartFailed;
            }
        }

        static int Dispatch(HostOptions options)
        {
            switch (options.Mode)
            {
                case HostMode.SelfTest:
                    return SelfTest.RunAll();
                case HostMode.GetSettings:
                    return SettingsCommands.Get(options);
                case HostMode.SetSettings:
                    return SettingsCommands.Set(options, Console.In);
                case HostMode.CheckConfig:
                    return SettingsCommands.Check(options);
                case HostMode.Health:
                    return RunPython(options, "u8co_api.healthcheck", new string[0]);
                case HostMode.Run:
                    return RunPython(options, "u8co_api", options.RunArgs);
                case HostMode.Console:
                    return RunConsole(options);
                default:
                    return RunService(options);
            }
        }

        public static void RequireValid(HostConfig config)
        {
            List<string> problems = config.Problems();
            if (problems.Count > 0)
            {
                throw new SettingsException("配置检查没有通过：" + string.Join("；", problems.ToArray()));
            }
        }

        // 改设置和核对设置时用：除宿主自己的检查外，确认 API 服务能用这些设置启动。
        public static void RequireStartable(HostConfig config, string serviceName)
        {
            RequireValid(config);
            string problem = config.StartProblem(serviceName);
            if (problem.Length > 0)
            {
                throw new SettingsException("配置检查没有通过：" + problem);
            }
        }

        static int RunService(HostOptions options)
        {
            if (Environment.UserInteractive)
            {
                throw new UsageException("服务方式只能由服务管理器启动；前台运行用 --console");
            }
            ServiceBase.Run(new ApiService(options.ServiceName, options.Root));
            return ExitCodes.Ok;
        }

        // 用 api.env 的设置运行一条命令，直接使用当前的标准输入输出。
        static int RunPython(HostOptions options, string module, string[] rest)
        {
            HostConfig config = HostConfig.Load(options.Root);
            using (Process process = Process.Start(config.PythonStart(HostConfig.PythonArgs(module, rest))))
            {
                process.WaitForExit();
                return process.ExitCode;
            }
        }

        static int RunConsole(HostOptions options)
        {
            HostConfig config = HostConfig.Load(options.Root);
            RequireValid(config);
            using (EventWaitHandle stop = StopSignal(options.StopEvent))
            using (DailyLog log = new DailyLog(config.LogDir, config.LogDays, true))
            using (ApiRunner runner = new ApiRunner(config, log))
            {
                _handler = delegate
                {
                    stop.Set();
                    return true;
                };
                Native.SetConsoleCtrlHandler(_handler, true);
                runner.Start();
                if (WaitHandle.WaitAny(new[] { stop, runner.Exited }) == 1)
                {
                    return ExitCodes.ChildExited;
                }
                return runner.Stop(runner.StopSeconds) ? ExitCodes.Ok : ExitCodes.Killed;
            }
        }

        static EventWaitHandle StopSignal(string name)
        {
            return name.Length == 0
                ? new EventWaitHandle(false, EventResetMode.ManualReset)
                : new EventWaitHandle(false, EventResetMode.ManualReset, name);
        }
    }
}
