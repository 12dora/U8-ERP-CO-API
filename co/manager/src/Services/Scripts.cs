using System;
using System.Collections.Generic;
using System.IO;

namespace U8CoManager
{
    /// <summary>运行安装目录里的 PowerShell 脚本。输出最后一行是 JSON，失败时用其中的说明。</summary>
    public static class Scripts
    {
        const int ParentLevels = 4;

        public static JsonMap Run(string script, IEnumerable<string> parameters, string input)
        {
            string shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell\\v1.0\\powershell.exe");
            List<string> args = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Find(script) };
            args.AddRange(CommandLine.ScriptParameters(parameters));
            JsonMap map = CommandRunner.Json(shell, args, input, Seconds(script, parameters), "脚本没有返回结果。如果组策略禁止运行 PowerShell 脚本，请联系系统管理员");
            if (!map.Flag("ok"))
            {
                JsonMap error = map.Map("error");
                throw error == null ? new ToolException("操作没有完成。") : new ToolException(error.Text("message"), error.Text("code"));
            }
            return map;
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
            throw new ToolException("找不到脚本 " + script + "。请重新运行安装程序修复安装。");
        }
    }
}
