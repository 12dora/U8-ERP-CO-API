using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace U8CoManager
{
    public sealed class CommandResult
    {
        public int ExitCode { get; set; }
        public string Output { get; set; }
        public string Error { get; set; }
    }

    /// <summary>运行外部命令。密码和密钥只经标准输入输出传递，不进参数、日志和临时文件。</summary>
    public static class CommandRunner
    {
        public const int ShortSeconds = 60;
        public const int LongSeconds = 600;
        /// <summary>一直等到命令结束。</summary>
        public const int NoLimit = 0;

        public static CommandResult Run(string exe, IEnumerable<string> args, string input, int seconds)
        {
            return Run(exe, args, input, seconds, new UTF8Encoding(false));
        }

        /// <summary>命令的非 JSON 文字用系统代码页输出时，由调用方给出编码。</summary>
        public static CommandResult Run(string exe, IEnumerable<string> args, string input, int seconds, Encoding encoding)
        {
            using (Process process = Start(Prepare(exe, args, encoding)))
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = process.StandardError.ReadToEndAsync();
                Send(process, input);
                if (!process.WaitForExit(seconds == NoLimit ? Timeout.Infinite : seconds * 1000))
                {
                    Kill(process);
                    throw new ToolException("命令在 " + Texts.Elapsed(seconds) + "内未完成，已停止等待。");
                }
                return new CommandResult { ExitCode = process.ExitCode, Output = output.Result, Error = error.Result };
            }
        }

        /// <summary>逐行读取标准输出；取消时终止进程并抛出 OperationCanceledException。</summary>
        public static CommandResult Stream(string exe, IEnumerable<string> args, string input, Action<string> onLine, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            using (Process process = Start(Prepare(exe, args, new UTF8Encoding(false))))
            using (cancel.Register(delegate { Kill(process); }))
            {
                Task<string> error = process.StandardError.ReadToEndAsync();
                Send(process, input);
                string output = ReadLines(process, onLine, cancel);
                process.WaitForExit();
                cancel.ThrowIfCancellationRequested();
                return new CommandResult { ExitCode = process.ExitCode, Output = output, Error = error.Result };
            }
        }

        static ProcessStartInfo Prepare(string exe, IEnumerable<string> args, Encoding encoding)
        {
            ProcessStartInfo info = new ProcessStartInfo(exe, CommandLine.Join(args))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = encoding, StandardErrorEncoding = encoding
            };
            // 从 PowerShell 7 启动本工具时，它的模块路径会传下来，系统自带的 5.1 加载不了那些模块。
            info.EnvironmentVariables.Remove("PSModulePath");
            return info;
        }

        static string ReadLines(Process process, Action<string> onLine, CancellationToken cancel)
        {
            StringBuilder output = new StringBuilder();
            try
            {
                string line;
                while ((line = process.StandardOutput.ReadLine()) != null)
                {
                    output.AppendLine(line);
                    if (onLine != null && !cancel.IsCancellationRequested)
                    {
                        onLine(line);
                    }
                }
            }
            catch (IOException)
            {
                if (!cancel.IsCancellationRequested)
                {
                    throw;
                }
            }
            return output.ToString();
        }

        static Process Start(ProcessStartInfo info)
        {
            try
            {
                return Process.Start(info);
            }
            catch (Win32Exception ex)
            {
                throw new ToolException("无法运行 " + Path.GetFileName(info.FileName) + "：" + ex.Message);
            }
        }

        static void Send(Process process, string input)
        {
            try
            {
                if (input != null)
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(input);
                    process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                }
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // 命令没有读完输入就结束，原因看它的输出。
            }
        }

        static void Kill(Process process)
        {
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }
        }

        /// <summary>运行输出一行 JSON 的命令；没有 JSON 时报 failed。</summary>
        public static JsonMap Json(string exe, IEnumerable<string> args, string input, int seconds, string failed)
        {
            CommandResult result = Run(exe, args, input, seconds);
            JsonMap map = JsonMap.LastLine(result.Output);
            if (map == null)
            {
                throw new ToolException(failed + "（退出码 " + result.ExitCode + "）");
            }
            return map;
        }
    }
}
