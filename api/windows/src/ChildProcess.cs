using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace U8Co.ServiceHost
{
    // 一个子进程：自成进程组（Ctrl+Break 只发给它），放进「句柄关闭即结束」的作业对象
    // （本程序以任何方式结束，它都不会留下），标准输出和标准错误合成一条管道。
    // .NET 的 Process.Start 不能建进程组，也不能先挂起再放进作业，所以直接用 CreateProcessW。
    internal sealed class ChildProcess : IDisposable
    {
        IntPtr _job;
        IntPtr _process;
        uint _id;

        public Stream Output { get; private set; }

        public uint Id
        {
            get { return _id; }
        }

        public static ChildProcess Start(string exe, string[] args, string directory, IEnumerable<KeyValuePair<string, string>> env)
        {
            // Ctrl+Break 只能发给同一控制台里的进程组；服务进程没有控制台，先建一个。已有时调用失败，不影响。
            Native.AllocConsole();
            ChildProcess child = new ChildProcess();
            try
            {
                child._job = CreateJob();
                child.Launch(exe, CommandLine.Join(exe, args), directory, CommandLine.EnvironmentBlock(env));
                return child;
            }
            catch (Exception)
            {
                child.Dispose();
                throw;
            }
        }

        static IntPtr CreateJob()
        {
            IntPtr job = Native.CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
            {
                throw Fail("CreateJobObject");
            }
            Native.JobExtendedLimit info = new Native.JobExtendedLimit();
            info.Basic.LimitFlags = Native.JobKillOnClose;
            if (!Native.SetInformationJobObject(job, Native.JobExtendedLimitInformation, ref info, Marshal.SizeOf(info)))
            {
                Win32Exception error = Fail("SetInformationJobObject");
                Native.CloseHandle(job);
                throw error;
            }
            return job;
        }

        void Launch(string exe, string commandLine, string directory, string environment)
        {
            Native.SecurityAttributes inherit = new Native.SecurityAttributes();
            inherit.Length = Marshal.SizeOf(inherit);
            inherit.Inherit = true;
            SafeFileHandle read;
            SafeFileHandle write;
            if (!Native.CreatePipe(out read, out write, ref inherit, 0))
            {
                throw Fail("CreatePipe");
            }
            Output = new FileStream(read, FileAccess.Read, 4096, false);
            IntPtr block = Marshal.StringToHGlobalUni(environment);
            using (write)
            using (SafeFileHandle nul = Native.CreateFileW("NUL", Native.GenericRead, 3, ref inherit, Native.OpenExisting, 0, IntPtr.Zero))
            {
                try
                {
                    if (!Native.SetHandleInformation(read, Native.HandleFlagInherit, 0))
                    {
                        throw Fail("SetHandleInformation");
                    }
                    Native.StartupInfo startup = new Native.StartupInfo();
                    startup.Size = Marshal.SizeOf(startup);
                    startup.Flags = Native.StartfUseStdHandles;
                    startup.StdInput = nul.DangerousGetHandle();
                    startup.StdOutput = write.DangerousGetHandle();
                    startup.StdError = write.DangerousGetHandle();
                    Create(exe, commandLine, directory, block, ref startup);
                }
                finally
                {
                    Marshal.FreeHGlobal(block);
                }
            }
        }

        void Create(string exe, string commandLine, string directory, IntPtr environment, ref Native.StartupInfo startup)
        {
            uint flags = Native.CreateSuspended | Native.CreateNewProcessGroup | Native.CreateUnicodeEnvironment;
            Native.ProcessInformation created;
            if (!Native.CreateProcessW(exe, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, true, flags, environment, directory, ref startup, out created))
            {
                throw Fail("CreateProcess");
            }
            _process = created.Process;
            _id = created.ProcessId;
            try
            {
                // 放进作业之前是挂起状态，还没有任何代码运行；放不进去就结束它。
                if (!Native.AssignProcessToJobObject(_job, _process))
                {
                    Win32Exception error = Fail("AssignProcessToJobObject");
                    Native.TerminateProcess(_process, 1);
                    throw error;
                }
                Native.ResumeThread(created.Thread);
            }
            finally
            {
                Native.CloseHandle(created.Thread);
            }
        }

        static Win32Exception Fail(string call)
        {
            int code = Marshal.GetLastWin32Error();
            return new Win32Exception(code, call + " 失败（" + code + "）：" + new Win32Exception(code).Message);
        }

        // 请求正常停止。返回 false 表示没发出去。
        public bool SendBreak()
        {
            return Native.GenerateConsoleCtrlEvent(Native.CtrlBreakEvent, _id);
        }

        public bool Wait(uint milliseconds)
        {
            return Native.WaitForSingleObject(_process, milliseconds) == Native.WaitObject0;
        }

        public int ExitCode()
        {
            uint code;
            return Native.GetExitCodeProcess(_process, out code) ? unchecked((int)code) : -1;
        }

        // 关闭作业句柄会结束仍在运行的子进程。
        public void CloseJob()
        {
            if (_job != IntPtr.Zero)
            {
                Native.CloseHandle(_job);
                _job = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            CloseJob();
            if (_process != IntPtr.Zero)
            {
                Native.CloseHandle(_process);
                _process = IntPtr.Zero;
            }
            if (Output != null)
            {
                Output.Dispose();
            }
        }
    }
}
