using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace U8Co.ApiHost
{
    // 运行目录里的各个位置、由 api.env 得出的几项宿主设置，以及启动前的检查。
    internal sealed class HostConfig
    {
        public const string LogDaysName = "U8CO_SERVICE_LOG_DAYS";
        const int GraceDefault = 100;
        const int LogDaysDefault = 30;

        public readonly string Root;
        public readonly string AppDir;
        public readonly EnvFile Settings;

        public HostConfig(string root, string appDir, EnvFile settings)
        {
            Root = root;
            AppDir = appDir;
            Settings = settings;
        }

        public string PythonExe
        {
            get { return Path.Combine(Path.Combine(AppDir, "runtime"), "python.exe"); }
        }

        public string LogDir
        {
            get { return Path.Combine(Root, "logs"); }
        }

        // 与 API 服务的 shutdown_grace 相同：不是正整数时用缺省值。
        public int GraceSeconds
        {
            get { return Positive(Settings.Get("U8CO_SHUTDOWN_GRACE"), GraceDefault); }
        }

        public int LogDays
        {
            get { return Positive(Settings.Get(LogDaysName), LogDaysDefault); }
        }

        static int Positive(string raw, int fallback)
        {
            int value;
            return int.TryParse(raw, out value) && value >= 1 ? value : fallback;
        }

        public static string EnvPath(string root)
        {
            return Path.Combine(Path.Combine(root, "config"), "api.env");
        }

        public static HostConfig Load(string root)
        {
            string full = Path.GetFullPath(root);
            return new HostConfig(full, AppDomain.CurrentDomain.BaseDirectory, EnvFile.Load(EnvPath(full)));
        }

        public List<string> Problems()
        {
            List<string> found = new List<string>();
            if (!File.Exists(PythonExe))
            {
                found.Add("缺少 " + PythonExe);
            }
            if (!Directory.Exists(LogDir))
            {
                found.Add("缺少日志目录 " + LogDir);
            }
            AddPort(found);
            AddDays(found);
            foreach (KeyValuePair<string, string> pair in Settings.Values)
            {
                AddPath(found, pair.Key, pair.Value);
            }
            return found;
        }

        void AddPort(List<string> found)
        {
            string raw = Settings.Get("U8CO_API_PORT");
            int port;
            if (raw.Length > 0 && (!int.TryParse(raw, out port) || port < 1 || port > 65535))
            {
                found.Add("U8CO_API_PORT 必须是 1 到 65535");
            }
        }

        void AddDays(List<string> found)
        {
            string raw = Settings.Get(LogDaysName);
            int days;
            if (raw.Length > 0 && (!int.TryParse(raw, out days) || days < 1 || days > 3660))
            {
                found.Add(LogDaysName + " 必须是 1 到 3660");
            }
        }

        static void AddPath(List<string> found, string name, string value)
        {
            bool file = name.EndsWith("_FILE", StringComparison.Ordinal);
            bool dir = name.EndsWith("_DIR", StringComparison.Ordinal);
            if (value.Length == 0 || (!file && !dir))
            {
                return;
            }
            if (!IsAbsolute(value))
            {
                found.Add(name + " 必须是带盘符的绝对路径");
                return;
            }
            if (file && !File.Exists(value))
            {
                found.Add(name + " 指向的文件不存在：" + value);
            }
        }

        public static bool IsAbsolute(string path)
        {
            bool drive = path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
            return drive && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        }

        // 配置文件内容里的相对路径以它为准（子进程的工作目录是程序目录）。
        public const string RootName = "U8CO_RUNTIME_ROOT";

        // 由管理员代服务核对设置时给出服务的 SID：私密文件允许它读。服务运行时不设，api.env 里写了也不用。
        public const string ServiceSidName = "U8CO_SERVICE_SID";

        // 子进程的环境：本进程的环境去掉 U8CO_* 和 PYTHON*（配置只有 api.env 一处），再加 api.env 和运行目录。
        public SortedDictionary<string, string> ChildEnvironment(IDictionary inherited)
        {
            SortedDictionary<string, string> env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry item in inherited)
            {
                string name = (string)item.Key;
                if (!name.StartsWith("U8CO_", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase))
                {
                    env[name] = (string)item.Value;
                }
            }
            foreach (KeyValuePair<string, string> pair in Settings.Values)
            {
                env[pair.Key] = pair.Value;
            }
            env[RootName] = Root;
            env.Remove(ServiceSidName);
            return env;
        }

        // -X utf8：输出和缺省编码为 UTF-8；-u：不缓冲；-B：程序目录对服务账户只读，不写 .pyc。
        static readonly string[] PythonSwitches = { "-X", "utf8", "-u", "-B" };

        public static string[] PythonArgs(string module, string[] rest)
        {
            List<string> args = new List<string>(PythonSwitches) { "-m", module };
            args.AddRange(rest);
            return args.ToArray();
        }

        // 用本配置的设置运行 Python。
        public ProcessStartInfo PythonStart(string[] args)
        {
            ProcessStartInfo info = new ProcessStartInfo(PythonExe, CommandLine.Args(args));
            info.UseShellExecute = false;
            info.EnvironmentVariables.Clear();
            foreach (KeyValuePair<string, string> pair in ChildEnvironment(Environment.GetEnvironmentVariables()))
            {
                info.EnvironmentVariables[pair.Key] = pair.Value;
            }
            return info;
        }

        // 用 API 服务自己的代码读一遍全部设置，和它启动时一样；返回它拒绝启动的原因，能启动为空串。
        // 各项设置之间的约束（分流路由、只读例外与账套名单等）只在 API 服务里有一份。
        public string StartProblem(string serviceName)
        {
            List<string> args = new List<string>(PythonSwitches) { "-c", "from u8co_api.config import load_settings; load_settings()" };
            ProcessStartInfo info = PythonStart(args.ToArray());
            info.EnvironmentVariables[ServiceSidName] = ServiceSid(serviceName);
            info.CreateNoWindow = true;
            info.RedirectStandardError = true;
            info.StandardErrorEncoding = new UTF8Encoding(false);
            using (Process process = Process.Start(info))
            {
                string errors = process.StandardError.ReadToEnd();
                process.WaitForExit();
                return process.ExitCode == 0 ? "" : LastLine(errors);
            }
        }

        // 与 ApiCommon.ps1 的 Get-ServiceSid 相同：由服务名算出，不依赖服务已登记。
        public static string ServiceSid(string name)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.Unicode.GetBytes(name.ToUpperInvariant()));
                StringBuilder text = new StringBuilder("S-1-5-80");
                for (int i = 0; i < hash.Length; i += 4)
                {
                    text.Append('-').Append(BitConverter.ToUInt32(hash, i));
                }
                return text.ToString();
            }
        }

        // 前面的行可能是警告或调用栈，原因在最后一行。
        public static string LastLine(string text)
        {
            string[] lines = text.Trim().Split('\n');
            string last = lines[lines.Length - 1].Trim();
            return last.Length == 0 ? "API 服务读不了这些设置" : last;
        }
    }
}
