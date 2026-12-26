using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using System.Threading;

namespace U8Co.ServiceHost
{
    internal static class Program
    {
        // 委托要一直被引用，否则会被回收。
        static Native.ConsoleHandler _handler;

        public static int Run(string[] args, ServiceSpec spec)
        {
            try
            {
                return Dispatch(HostOptions.Parse(args, spec));
            }
            catch (UsageException ex)
            {
                Console.Error.WriteLine(ex.Message);
                Console.Error.WriteLine(HostOptions.Usage(spec));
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
                case HostMode.Version:
                    return SettingsCommands.Version();
                case HostMode.GetSettings:
                    return SettingsCommands.Get(options);
                case HostMode.SetSettings:
                    return SettingsCommands.Set(options, Console.In);
                case HostMode.CheckConfig:
                    return SettingsCommands.Check(options);
                case HostMode.Health:
                    return RunPython(options, options.Spec.HealthCommand);
                case HostMode.Run:
                    return RunPython(options, HostConfig.ModuleCommand(options.Spec.Module, options.RunArgs));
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

        // 改设置和核对设置时用：除宿主自己的检查外，确认服务能用这些设置启动。
        public static void RequireStartable(HostConfig config, string serviceName)
        {
            RequireValid(config);
            CheckProblem problem = config.StartProblem(serviceName);
            if (problem != null)
            {
                throw new SettingsException("配置检查没有通过：" + problem.Text, problem.Code);
            }
        }

        static int RunService(HostOptions options)
        {
            if (Environment.UserInteractive)
            {
                throw new UsageException("服务方式只能由服务管理器启动；前台运行用 --console");
            }
            ServiceBase.Run(new HostedService(options.Spec, options.ServiceName, options.Root));
            return ExitCodes.Ok;
        }

        // 用服务的设置运行一条命令，直接使用当前的标准输入输出。
        static int RunPython(HostOptions options, string[] command)
        {
            HostConfig config = HostConfig.Load(options.Spec, options.Root);
            ProcessStartInfo info = config.PythonStart(HostConfig.PythonArgs(command));
            if (options.Spec.CommandsReadSecrets)
            {
                info.EnvironmentVariables[HostConfig.ServiceSidName] = HostConfig.ServiceSid(options.ServiceName);
            }
            using (Process process = Process.Start(info))
            {
                process.WaitForExit();
                return process.ExitCode;
            }
        }

        static int RunConsole(HostOptions options)
        {
            HostConfig config = HostConfig.Load(options.Spec, options.Root);
            RequireValid(config);
            using (EventWaitHandle stop = StopSignal(options.StopEvent))
            using (DailyLog log = new DailyLog(config.LogDir, config.LogDays, true))
            using (PythonRunner runner = new PythonRunner(config, log))
            {
                _handler = delegate
                {
                    stop.Set();
                    return true;
                };
                Native.SetConsoleCtrlHandler(_handler, true);
                runner.ServiceSid = HostConfig.ServiceSid(options.ServiceName);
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
