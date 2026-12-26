using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace U8Co.ServiceHost
{
    internal sealed class CheckProblem
    {
        public const string ConfigInvalid = "config_invalid";

        public readonly string Code;
        public readonly string Text;

        public CheckProblem(string code, string text)
        {
            Code = code;
            Text = text;
        }
    }

    // 宿主程序带的是哪个 Python 服务。各程序只差这份说明：进程看护、日志、恢复和命令行共用一套代码。
    internal abstract class ServiceSpec
    {
        public abstract string ExeName { get; }

        // 缺省服务名。
        public abstract string ServiceName { get; }

        // 日志和提示里的称呼。
        public abstract string Title { get; }

        public abstract string ProcessTitle { get; }

        // python -m 的模块；--run 的参数原样交给它。
        public abstract string Module { get; }

        // 启动服务时给模块的参数。
        public virtual string[] StartArgs
        {
            get { return new string[0]; }
        }

        // 健康检查：python 的参数（开关之后）。
        public abstract string[] HealthCommand { get; }

        // 按服务启动时的规则核对配置：python 的参数（开关之后）。
        public abstract string[] CheckCommand { get; }

        // 设置在 api.env 里，由 --get-settings、--set-settings、--skip-tls 读写。
        public virtual bool HasSettings
        {
            get { return false; }
        }

        // 管理员用 --run、--health 执行的命令要读只给服务账户的私密文件。
        public virtual bool CommandsReadSecrets
        {
            get { return false; }
        }

        // 传给 Python 的环境变量设置。读不到时抛 SettingsException。
        public abstract EnvFile LoadSettings(string root);

        // 服务自己停机最多用的秒数。
        public abstract int GraceSeconds(string root, EnvFile settings);

        public virtual void AddProblems(HostConfig config, List<string> found)
        {
        }

        // 核对命令的结果；能启动时为 null。缺省取错误输出的最后一行。
        public virtual CheckProblem ReadProblem(int exitCode, string output, string errors)
        {
            return exitCode == 0 ? null : new CheckProblem(CheckProblem.ConfigInvalid, LastLine(errors));
        }

        // 前面的行可能是警告或调用栈，原因在最后一行。
        public string LastLine(string text)
        {
            string[] lines = text.Trim().Split('\n');
            string last = lines[lines.Length - 1].Trim();
            return last.Length == 0 ? Title + "读不了这些设置" : last;
        }
    }

    internal sealed class ApiSpec : ServiceSpec
    {
        const int GraceDefault = 100;

        static int Main(string[] args)
        {
            return Program.Run(args, new ApiSpec());
        }

        public override string ExeName
        {
            get { return "u8co-api-service.exe"; }
        }

        public override string ServiceName
        {
            get { return "u8co-api"; }
        }

        public override string Title
        {
            get { return "API 服务"; }
        }

        public override string ProcessTitle
        {
            get { return "API 进程"; }
        }

        public override string Module
        {
            get { return "u8co_api"; }
        }

        public override string[] HealthCommand
        {
            get { return new[] { "-m", "u8co_api.healthcheck" }; }
        }

        // 各项设置之间的约束（分流路由、只读例外与账套名单等）只在 API 服务里有一份。
        public override string[] CheckCommand
        {
            get { return new[] { "-c", "from u8co_api.config import load_settings; load_settings()" }; }
        }

        public override bool HasSettings
        {
            get { return true; }
        }

        public static string EnvPath(string root)
        {
            return Path.Combine(Path.Combine(root, "config"), "api.env");
        }

        public override EnvFile LoadSettings(string root)
        {
            return EnvFile.Load(EnvPath(root));
        }

        // 与 API 服务的 shutdown_grace 相同：不是正整数时用缺省值。
        public override int GraceSeconds(string root, EnvFile settings)
        {
            return HostConfig.Positive(settings.Get("U8CO_SHUTDOWN_GRACE"), GraceDefault);
        }

        public override void AddProblems(HostConfig config, List<string> found)
        {
            string raw = config.Settings.Get("U8CO_API_PORT");
            int port;
            if (raw.Length > 0 && (!int.TryParse(raw, out port) || port < 1 || port > 65535))
            {
                found.Add("U8CO_API_PORT 必须是 1 到 65535");
            }
        }
    }

    // 设置在 config\config.json 里，由服务自己读；宿主只看停机时限和路径写法。
    internal sealed class EventsSpec : ServiceSpec
    {
        const string ConfigName = "U8CO_EVENTS_CONFIG";
        // 下面三个数与 events/u8co_events 的缺省时限和 Runner.wait 相同，events/tests/test_health_main.py 核对。
        const int BridgeTimeoutDefault = 60;
        const int PushTimeoutDefault = 10;
        const int StopMargin = 10;
        const int TimeoutLimit = 600;

        static int Main(string[] args)
        {
            return Program.Run(args, new EventsSpec());
        }

        public override string ExeName
        {
            get { return "u8co-events-service.exe"; }
        }

        public override string ServiceName
        {
            get { return "u8co-events"; }
        }

        public override string Title
        {
            get { return "事件推送服务"; }
        }

        public override string ProcessTitle
        {
            get { return "事件推送进程"; }
        }

        public override string Module
        {
            get { return "u8co_events"; }
        }

        public override string[] StartArgs
        {
            get { return new[] { "run" }; }
        }

        public override string[] HealthCommand
        {
            get { return new[] { "-m", "u8co_events", "healthcheck" }; }
        }

        public override string[] CheckCommand
        {
            get { return new[] { "-m", "u8co_events", "check", "--json" }; }
        }

        public override bool CommandsReadSecrets
        {
            get { return true; }
        }

        static string ConfigPath(string root)
        {
            return Path.Combine(Path.Combine(root, "config"), "config.json");
        }

        public override EnvFile LoadSettings(string root)
        {
            string path = ConfigPath(root);
            if (!File.Exists(path))
            {
                throw new SettingsException("配置文件读不到：" + path);
            }
            EnvFile settings = EnvFile.Parse("");
            settings.Set(ConfigName, path);
            return settings;
        }

        public override int GraceSeconds(string root, EnvFile settings)
        {
            return StopSeconds(ReadConfig(root));
        }

        public override void AddProblems(HostConfig config, List<string> found)
        {
            AddRelativePaths(ReadConfig(config.Root), "", found);
        }

        // 内容不是 JSON 对象时为 null：原因由服务自己的检查给出。
        static Dictionary<string, object> ReadConfig(string root)
        {
            try
            {
                return ParseObject(File.ReadAllText(ConfigPath(root)));
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is UnauthorizedAccessException)
                {
                    return null;
                }
                throw;
            }
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            try
            {
                return new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            }
            catch (Exception ex)
            {
                if (ex is ArgumentException || ex is InvalidOperationException)
                {
                    return null;
                }
                throw;
            }
        }

        public static int StopSeconds(Dictionary<string, object> config)
        {
            return Math.Max(Timeout(config, "bridge", BridgeTimeoutDefault), Timeout(config, "push", PushTimeoutDefault)) + StopMargin;
        }

        // 没写或写错时用缺省值；写错的配置服务不会启动。
        static int Timeout(Dictionary<string, object> config, string name, int fallback)
        {
            object section;
            object value;
            if (config == null || !config.TryGetValue(name, out section))
            {
                return fallback;
            }
            Dictionary<string, object> values = section as Dictionary<string, object>;
            if (values == null || !values.TryGetValue("timeout_seconds", out value) || !(value is int || value is decimal || value is double))
            {
                return fallback;
            }
            double seconds = Convert.ToDouble(value);
            return seconds > 0 && seconds <= TimeoutLimit ? (int)Math.Ceiling(seconds) : fallback;
        }

        // 子进程的工作目录是程序目录，相对路径会指到那里。
        public static void AddRelativePaths(object node, string where, List<string> found)
        {
            object[] items = node as object[];
            for (int i = 0; items != null && i < items.Length; i++)
            {
                AddRelativePaths(items[i], where + "[" + i + "]", found);
            }
            Dictionary<string, object> values = node as Dictionary<string, object>;
            if (values == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> pair in values)
            {
                string name = where.Length == 0 ? pair.Key : where + "." + pair.Key;
                string text = pair.Value as string;
                if (text == null)
                {
                    AddRelativePaths(pair.Value, name, found);
                }
                else if (IsPathName(pair.Key) && text.Trim().Length > 0 && !HostConfig.IsAbsolute(text.Trim()))
                {
                    found.Add(name + " 必须是带盘符的绝对路径");
                }
            }
        }

        static bool IsPathName(string key)
        {
            return key.EndsWith("_file", StringComparison.Ordinal) || key.EndsWith("_path", StringComparison.Ordinal);
        }

        // 输出的最后一行是 check --json 的结果；不是时说明命令没有正常执行完。
        public override CheckProblem ReadProblem(int exitCode, string output, string errors)
        {
            string[] lines = output.Trim().Split('\n');
            Dictionary<string, object> result = ParseObject(lines[lines.Length - 1]);
            object problems;
            object[] items = result != null && result.TryGetValue("problems", out problems) ? problems as object[] : null;
            if (items == null)
            {
                return new CheckProblem(CheckProblem.ConfigInvalid, LastLine(errors));
            }
            if (exitCode == 0 && items.Length == 0)
            {
                return null;
            }
            Dictionary<string, object> first = items.Length > 0 ? items[0] as Dictionary<string, object> : null;
            return first == null
                ? new CheckProblem(CheckProblem.ConfigInvalid, LastLine(errors))
                : new CheckProblem((string)first["code"], (string)first["text"]);
        }
    }
}
