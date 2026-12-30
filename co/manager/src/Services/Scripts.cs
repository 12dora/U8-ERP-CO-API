using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace U8CoManager
{
    /// <summary>运行安装目录里的 PowerShell 脚本。输出最后一行是 JSON，失败时用其中的说明。</summary>
    public static class Scripts
    {
        const int ParentLevels = 4;
        const string NoResult = "脚本未返回结果。若组策略禁止运行 PowerShell 脚本，请联系系统管理员";

        public static JsonMap Run(string script, IEnumerable<string> parameters, string input)
        {
            JsonMap map = CommandRunner.Json(Shell(), Args(script, parameters), input, Seconds(script, parameters), NoResult);
            return Check(map);
        }

        /// <summary>运行输出多行 JSON 事件的脚本：每收到带 event 的对象立即回调，最后一行作为最终结果。取消时终止进程。</summary>
        public static JsonMap Stream(string script, IEnumerable<string> parameters, Action<JsonMap> onEvent, CancellationToken cancel)
        {
            CommandResult result = CommandRunner.Stream(Shell(), Args(script, parameters), null, delegate(string line)
            {
                JsonMap item = EventLine(line);
                if (item != null && onEvent != null)
                {
                    onEvent(item);
                }
            }, cancel);
            JsonMap map = JsonMap.LastLine(result.Output);
            if (map == null || map.Text("event") != null)
            {
                throw new ToolException(NoResult + "（退出码 " + result.ExitCode + "）");
            }
            return Check(map);
        }

        static string Shell()
        {
            return Path.Combine(Environment.SystemDirectory, "WindowsPowerShell\\v1.0\\powershell.exe");
        }

        static List<string> Args(string script, IEnumerable<string> parameters)
        {
            List<string> args = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Find(script) };
            args.AddRange(CommandLine.ScriptParameters(parameters));
            return args;
        }

        static JsonMap Check(JsonMap map)
        {
            if (!map.Flag("ok"))
            {
                JsonMap error = map.Map("error");
                throw error == null ? new ToolException("操作未完成。") : new ToolException(error.Text("message"), error.Text("code"));
            }
            return map;
        }

        static JsonMap EventLine(string line)
        {
            string trimmed = (line ?? "").Trim();
            if (trimmed.Length == 0 || trimmed[0] != '{')
            {
                return null;
            }
            JsonMap map = JsonMap.Parse(trimmed);
            return map != null && map.Text("event") != null ? map : null;
        }

        // 只读的调用有时限。其余脚本会改配置、停启服务，中途结束进程会停在改了一半的状态，所以一直等它结束。
        internal static int Seconds(string script, IEnumerable<string> parameters)
        {
            bool inspect = script.EndsWith("restore-config.ps1", StringComparison.Ordinal) && new List<string>(parameters).Contains("-Inspect");
            return inspect ? CommandRunner.LongSeconds : CommandRunner.NoLimit;
        }

        // 安装程序把脚本和本工具放在同一个目录树里，从程序所在目录逐级向上找。
        static string Find(string script)
        {
            DirectoryInfo directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int i = 0; i < ParentLevels && directory != null; i++)
            {
                string file = Path.Combine(directory.FullName, script);
                if (File.Exists(file))
                {
                    return file;
                }
                directory = directory.Parent;
            }
            throw new ToolException("未找到脚本 " + script + "。请重新运行安装程序修复安装。");
        }
    }
}
