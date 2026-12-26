using System;
using System.Globalization;
using Microsoft.Win32;

namespace U8Co
{
    // 桥所在机器的运行前提（Windows 版本、.NET Framework、Windows PowerShell）和缺少时的提示。
    // 只读注册表，不装任何东西。exe.config 不写 sku：缺 4.8 时程序仍能启动，由这里给出提示，
    // 只挡服务启动和 --check-config，--probe-host 不受限。
    internal static class HostRequirements
    {
        public const int Net48Release = 528040;
        public const string Net48Page = "https://dotnet.microsoft.com/download/dotnet-framework/net48";
        public const string Wmf51Page = "https://www.microsoft.com/download/details.aspx?id=54616";
        const string Restart = "安装后可能需要重启，请安排时间：重启会中断 U8。";

        // 没问题返回 null。release 为 0 表示读不到（低于 4.5）。
        public static string DotNetProblem(int release)
        {
            if (release >= Net48Release)
            {
                return null;
            }
            return "缺少 .NET Framework 4.8（当前 Release=" + release.ToString(CultureInfo.InvariantCulture)
                + "，需要 " + Net48Release + " 或更高）。下载页：" + Net48Page + " 。" + Restart;
        }

        // 版本形如 5.1.17763.1；null 表示读不到。
        public static string PowerShellProblem(string version)
        {
            Version parsed;
            if (version != null && Version.TryParse(version, out parsed) && parsed >= new Version(5, 1))
            {
                return null;
            }
            return "缺少 Windows PowerShell 5.1（Windows Management Framework 5.1，当前 " + (version ?? "未能读取")
                + "）。下载页：" + Wmf51Page + " 。" + Restart;
        }

        public static void RequireDotNet()
        {
            string problem = DotNetProblem(DotNetRelease());
            if (problem != null)
            {
                throw new InvalidOperationException(problem);
            }
        }

        public static int DotNetRelease()
        {
            object raw = Machine(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release");
            return raw is int ? (int)raw : 0;
        }

        public static string PowerShellVersion()
        {
            return Machine(@"SOFTWARE\Microsoft\PowerShell\3\PowerShellEngine", "PowerShellVersion") as string;
        }

        // 读 HKLM 的 64 位视图（32 位系统上就是唯一视图）；读不到返回 null。
        internal static object Machine(string key, string name)
        {
            try
            {
                using (RegistryKey hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey k = hive.OpenSubKey(key, false))
                {
                    return k == null ? null : k.GetValue(name);
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
