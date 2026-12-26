using System;
using System.Collections.Generic;

namespace U8Co.ServiceHost
{
    internal enum HostMode
    {
        Service,
        Console,
        CheckConfig,
        Health,
        GetSettings,
        SetSettings,
        Run,
        Version,
        SelfTest
    }

    internal static class ExitCodes
    {
        public const int Ok = 0;
        public const int Failed = 1;
        public const int Usage = 2;
        public const int Config = 3;
        public const int StartFailed = 4;
        public const int ChildExited = 5;
        public const int Killed = 6;
    }

    internal sealed class UsageException : Exception
    {
        public UsageException(string message) : base(message)
        {
        }
    }

    // 命令行。--run 之后的参数原样交给 python -m <服务的模块>。
    internal sealed class HostOptions
    {
        public static string Usage(ServiceSpec spec)
        {
            string check = spec.HasSettings ? "--check-config [--json] [--skip-tls]" : "--check-config [--json]";
            string settings = spec.HasSettings ? "|--get-settings|--set-settings" : "";
            return spec.ExeName + " --root <目录> [--service-name <名字>]\r\n" +
                "  [--console [--stop-event <名字>]|" + check + "|--health" + settings + "|--run <参数...>]\r\n" +
                spec.ExeName + " --version|--selftest";
        }

        static readonly Dictionary<string, HostMode> Modes = new Dictionary<string, HostMode>(StringComparer.Ordinal)
        {
            { "--console", HostMode.Console },
            { "--check-config", HostMode.CheckConfig },
            { "--health", HostMode.Health },
            { "--get-settings", HostMode.GetSettings },
            { "--set-settings", HostMode.SetSettings },
            { "--run", HostMode.Run },
            { "--version", HostMode.Version },
            { "--selftest", HostMode.SelfTest }
        };

        public HostMode Mode = HostMode.Service;
        public string Root = "";
        public readonly ServiceSpec Spec;
        public string ServiceName;
        public string StopEvent = "";
        public string[] RunArgs = new string[0];
        // --check-config 的 --json
        public bool Json;
        // --check-config 的 --skip-tls：证书随后要换，不核对现有的
        public bool SkipTls;
        bool _modeSet;

        HostOptions(ServiceSpec spec)
        {
            Spec = spec;
            ServiceName = spec.ServiceName;
        }

        public static HostOptions Parse(string[] args, ServiceSpec spec)
        {
            HostOptions found = new HostOptions(spec);
            int i = 0;
            while (i < args.Length)
            {
                i = found.Take(args, i);
            }
            found.Validate();
            return found;
        }

        int Take(string[] args, int i)
        {
            HostMode mode;
            if (Modes.TryGetValue(args[i], out mode))
            {
                SetMode(mode);
                if (mode != HostMode.Run)
                {
                    return i + 1;
                }
                RunArgs = new string[args.Length - i - 1];
                Array.Copy(args, i + 1, RunArgs, 0, RunArgs.Length);
                return args.Length;
            }
            if (args[i] == "--json")
            {
                Json = true;
                return i + 1;
            }
            if (args[i] == "--skip-tls")
            {
                SkipTls = true;
                return i + 1;
            }
            if (i + 1 >= args.Length)
            {
                throw new UsageException("无法识别的参数或缺少值：" + args[i]);
            }
            SetValue(args[i], args[i + 1]);
            return i + 2;
        }

        void SetMode(HostMode mode)
        {
            if (_modeSet)
            {
                throw new UsageException("一次仅可指定一个操作");
            }
            _modeSet = true;
            Mode = mode;
        }

        void SetValue(string name, string value)
        {
            switch (name)
            {
                case "--root":
                    Root = value;
                    return;
                case "--service-name":
                    ServiceName = value;
                    return;
                case "--stop-event":
                    StopEvent = value;
                    return;
                default:
                    throw new UsageException("无法识别的参数：" + name);
            }
        }

        void Validate()
        {
            if (Mode == HostMode.SelfTest || Mode == HostMode.Version)
            {
                return;
            }
            RequireSettingsSupport();
            ValidateCombination();
        }

        void RequireSettingsSupport()
        {
            if (!Spec.HasSettings && (SkipTls || Mode == HostMode.GetSettings || Mode == HostMode.SetSettings))
            {
                throw new UsageException("无法识别的参数：" + Spec.ExeName + " 不支持 --get-settings、--set-settings、--skip-tls");
            }
        }

        void ValidateCombination()
        {
            if (Root.Length == 0)
            {
                throw new UsageException("必须指定 --root");
            }
            if ((Json || SkipTls) && Mode != HostMode.CheckConfig)
            {
                throw new UsageException("--json、--skip-tls 仅可与 --check-config 同时使用");
            }
            if (StopEvent.Length > 0 && Mode != HostMode.Console)
            {
                throw new UsageException("--stop-event 仅可与 --console 同时使用");
            }
            if (Mode == HostMode.Run && RunArgs.Length == 0)
            {
                throw new UsageException("--run 后须指定命令");
            }
        }
    }
}
