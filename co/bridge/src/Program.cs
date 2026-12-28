using System;
using System.Collections.Generic;
using System.ServiceProcess;

namespace U8Co
{
    internal static class Program
    {
        const string Usage =
            "用法: u8co-bridge.exe [--console|--selftest|--check-config [--json]|--check-signatures [--strict]|--check-compat [--strict]|--compat-accept [--note <备注>]|--dump-meta [--out <文件>]] [--root <运行目录>] [--service-name <服务名>] [--u8-home <U8 安装目录>]\r\n"
            + "管理命令（均可加 --json）: --probe-host | --login-check --acc <账套> --year <年度> --operator <操作员> [--date <日期>] | "
            + "--set-access | --diagnose --out <文件.zip> | --errors --last <条数> | --peers | --accounts\r\n"
            + "  | --compat-report --out <文件.json> [--api-version <版本>] [--manager-version <版本>]\r\n"
            + "  | --write-policy show|check|set [--confirm <项,项>] [--expect <SHA-256>|none] | --write-policy draft --freeze all|<账套,账套>|none [--reason <原因>]\r\n"
            + "  | --database show|test | --database clear [--expect <SHA-256>|none] | --database set [--force] [--expect <SHA-256>|none]"
            + "  | --database script [--user <登录名>]\r\n"
            + "  | --app-server show|test | --app-server set [--expect <SHA-256>|none]";

        static int Main(string[] args)
        {
            // 任何 U8 COM 之前装上。友空间程序集在线程池上解析失败会把进程打死。
            AppDomain.CurrentDomain.AssemblyResolve += AppHost.BlockMobile;
            AppDomain.CurrentDomain.UnhandledException += AppHost.NoteCrash;
            BridgeArgs opts = BridgeArgs.Parse(args);
            if (opts == null)
            {
                Console.Error.WriteLine(Usage);
                return 1;
            }
            if (opts.U8Home != null && !ApplyU8Home(opts.U8Home))
            {
                return 1;
            }
            int offline = RunOffline(opts);
            if (offline >= 0)
            {
                return offline;
            }
            // --check-config 按这个名字查服务的失败动作（「登录状态不是 0」自愈第二步）。
            WedgedRestart.InstalledName = opts.ServiceName;
            if (!ApplyRoot(opts.Root))
            {
                return 1;
            }
            if (AdminCli.Owns(opts.Mode))
            {
                return AdminCli.Run(opts);
            }
            if (opts.Mode == ConfigCheckCli.Mode)
            {
                return ConfigCheckCli.Run(opts.Json);
            }
            // 兼容性自检：--check-compat 只读（服务器侧探测，对照 <运行目录>\compat 下的基线），--compat-accept 写 baseline.json
            if (CompatCli.Owns(opts.Mode))
            {
                return CompatCli.Run(opts);
            }
            if (opts.Mode == "--console")
            {
                AppHost.RunConsole();
                return 0;
            }
            // 以服务运行：「登录状态不是 0」自愈第二步只在服务的第一条失败动作为重启时请求重启。
            WedgedRestart.ServiceName = opts.ServiceName;
            ServiceBase.Run(new U8CoService(opts.ServiceName));
            return 0;
        }

        // 不需要运行目录和配置的模式；返回 -1 表示不归这里处理。
        static int RunOffline(BridgeArgs opts)
        {
            if (opts.Mode == "--selftest")
            {
                // 给了 --root 时自检的临时目录建在那里，不进缺省运行目录。
                if (!ApplyRoot(opts.Root))
                {
                    return 1;
                }
                Environment.Exit(SelfTest.Run());
            }
            // 安装前探测
            if (opts.Mode == "--probe-host")
            {
                return AdminCli.Run(opts);
            }
            // COM 签名自检：只读注册表和类型库
            if (opts.Mode == "--check-signatures")
            {
                return SigCheck.RunCli(opts.Strict);
            }
            // 静态 meta 快照：不要 U8 登录；档案字段表读 --u8-home 下的 RsXml（读不到则该档案 tags 为空）。
            if (opts.Mode == "--dump-meta")
            {
                return MetaDump.RunCli(opts.Out);
            }
            return -1;
        }

        // --u8-home 只给 --selftest、--check-signatures、--dump-meta、--check-compat、--compat-accept、--probe-host、--compat-report 用
        // （服务和 --check-config 用 config.json 的 u8Home）。
        static bool ApplyU8Home(string dir)
        {
            try
            {
                Paths.SetU8Home(dir);
                return true;
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return false;
            }
        }

        // 不给 --root 时用缺省运行目录（%ProgramData%\U8Co\u8co）。
        static bool ApplyRoot(string root)
        {
            if (root == null)
            {
                return true;
            }
            try
            {
                Paths.SetRoot(root);
                return true;
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return false;
            }
        }
    }

    // 命令行：至多一个模式开关，外加可选的 --root、--service-name。服务的 binPath 里带后两个。
    internal sealed class BridgeArgs
    {
        public string Mode = "";
        public string Root;
        public string ServiceName = "u8co";
        public string U8Home;
        // --check-signatures 的 --strict：有不匹配时退出码 2
        public bool Strict;
        // --compat-accept 的 --note：写进基线的备注（至多 200 字）
        public string Note;
        // --dump-meta 的 --out：快照写到这个文件（缺省写标准输出）；--diagnose 的 --out：诊断包；--compat-report 的 --out：兼容报告
        public string Out;
        // 管理命令的 --json
        public bool Json;
        // --database set 的 --force
        public bool Force;
        readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

        // 取值开关跟哪个模式。
        static readonly Dictionary<string, string> ValueOwners = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "--acc", "--login-check" }, { "--year", "--login-check" }, { "--operator", "--login-check" },
            { "--date", "--login-check" }, { "--last", "--errors" },
            { CompatReport.ApiFlag, CompatReport.Mode }, { CompatReport.ManagerFlag, CompatReport.Mode },
            { WritePolicyCli.Mode, WritePolicyCli.Mode }, { "--confirm", WritePolicyCli.Mode },
            { "--freeze", WritePolicyCli.Mode }, { "--reason", WritePolicyCli.Mode },
            { DatabaseCli.Mode, DatabaseCli.Mode }, { "--user", DatabaseCli.Mode },
            { AppServerCli.Mode, AppServerCli.Mode },
            // 带子命令的管理命令共用
            { "--expect", null }
        };

        // 上面这些开关的值；没给返回 null。
        public string Value(string flag)
        {
            string value;
            return _values.TryGetValue(flag, out value) ? value : null;
        }

        public static BridgeArgs Parse(string[] args)
        {
            BridgeArgs opts = new BridgeArgs();
            int i = 0;
            while (args != null && i < args.Length)
            {
                int used = opts.Take(args, i);
                if (used == 0)
                {
                    return null;
                }
                i += used;
            }
            // --note 只跟 --compat-accept。
            if (opts.Note != null && opts.Mode != "--compat-accept")
            {
                return null;
            }
            return opts.OutFits() && opts.AdminFlagsFit() ? opts : null;
        }

        // --out 只跟这几个命令。
        bool OutFits()
        {
            return Out == null || Mode == "--dump-meta" || Mode == "--diagnose" || Mode == CompatReport.Mode;
        }

        bool AdminFlagsFit()
        {
            foreach (string flag in _values.Keys)
            {
                string owner = ValueOwners[flag];
                if (owner == null ? AdminCli.Verbs(Mode) == null : owner != Mode)
                {
                    return false;
                }
            }
            if (Force && Mode != DatabaseCli.Mode)
            {
                return false;
            }
            return !Json || Mode == ConfigCheckCli.Mode || AdminCli.Owns(Mode);
        }

        // 返回用掉的参数个数；0 表示无法识别。
        int Take(string[] args, int i)
        {
            string flag = args[i].ToLowerInvariant();
            if (AdminCli.Verbs(flag) != null)
            {
                return TakeVerb(args, i, flag);
            }
            if (IsMode(flag))
            {
                if (Mode.Length > 0)
                {
                    return 0;
                }
                Mode = flag;
                return 1;
            }
            if (flag == "--strict")
            {
                Strict = true;
                return 1;
            }
            if (flag == "--json")
            {
                Json = true;
                return 1;
            }
            if (flag == "--force")
            {
                Force = true;
                return 1;
            }
            if (i + 1 >= args.Length)
            {
                return 0;
            }
            return TakeValue(flag, args[i + 1]);
        }

        // --write-policy、--database 后面跟子命令。
        int TakeVerb(string[] args, int i, string mode)
        {
            string verb = i + 1 < args.Length ? args[i + 1].ToLowerInvariant() : null;
            if (Mode.Length > 0 || Array.IndexOf(AdminCli.Verbs(mode), verb) < 0)
            {
                return 0;
            }
            Mode = mode;
            _values[Mode] = verb;
            return 2;
        }

        static bool IsMode(string flag)
        {
            return Array.IndexOf(Modes, flag) >= 0 || AdminCli.Owns(flag);
        }

        static readonly string[] Modes = new string[]
        {
            "--console", "--selftest", "--check-config", "--check-signatures", "--check-compat", "--compat-accept", "--dump-meta"
        };

        // 只跟某个模式的文本参数：--compat-accept 的 --note、--dump-meta 的 --out。
        bool TakeText(string flag, string value)
        {
            if (flag == "--note" && Note == null)
            {
                Note = value;
                return true;
            }
            if (flag == "--out" && Out == null)
            {
                Out = value;
                return true;
            }
            return false;
        }

        int TakeValue(string flag, string value)
        {
            if (flag == "--root" && Root == null)
            {
                Root = value;
                return 2;
            }
            if (flag == "--u8-home" && U8Home == null)
            {
                U8Home = value;
                return 2;
            }
            if (TakeText(flag, value))
            {
                return 2;
            }
            if (ValueOwners.ContainsKey(flag) && !_values.ContainsKey(flag))
            {
                _values[flag] = value;
                return 2;
            }
            if (flag == "--service-name" && ServiceNameOk(value))
            {
                ServiceName = value;
                return 2;
            }
            return 0;
        }

        // 与 install.ps1 的 -ServiceName 规则相同：字母或数字开头，只含字母、数字、点、下划线、连字符，最长 64。
        static bool ServiceNameOk(string name)
        {
            if (name == null || name.Length == 0 || name.Length > 64 || !char.IsLetterOrDigit(name[0]))
            {
                return false;
            }
            for (int i = 0; i < name.Length; i++)
            {
                if (!NameChar(name[i]))
                {
                    return false;
                }
            }
            return true;
        }

        static bool NameChar(char c)
        {
            if (c >= 128)
            {
                return false;
            }
            return char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-';
        }
    }

    internal sealed class U8CoService : ServiceBase
    {
        public U8CoService(string name)
        {
            ServiceName = name;
            CanStop = true;
            AutoLog = true;
        }

        // ServiceHandle 是受保护成员；StopGuard 强制结束前向 SCM 报告已停止要用它。
        internal IntPtr StatusHandle
        {
            get { return ServiceHandle; }
        }

        protected override void OnStart(string[] args)
        {
            AppHost.StartOrExplain();
        }

        // 进入停止先挂上 90 秒兜底（StopGuard），再申请 120 秒附加时间：无论卡在哪一步，进程都不会停在「SCM 已停止、exe 仍被锁」。
        protected override void OnStop()
        {
            StopGuard.Arm(this, StopGuard.LimitMs);
            try
            {
                RequestAdditionalTime(120000);
            }
            catch (Exception)
            {
            }
            AppHost.Stop();
            StopGuard.Returned();
        }
    }
}
