using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace U8Co
{
    // --probe-host 采集到的事实。Body、Checks 在 ProbeJudge。
    internal sealed class HostFacts
    {
        public int Major;
        public int Minor;
        public int Build;
        public bool Os64;
        public int DotNetRelease;
        public string PowerShell;
        public string U8Home;
        // --u8-home 指定的目录不能用的原因。
        public string HomeProblem;
        // U8 登录组件的文件版本。
        public string LoginFileVersion;
        // 另一处也像 U8 安装目录（登记位置与缺省位置不同）。
        public string OtherHome;
        public string U8Server;
        // 本机 U8 应用服务（U8FAGHttpPool）的状态：running / stopped / other / missing。
        public string U8AppService;
        public string LicenseServer;
        public List<object> Products = new List<object>();
        // 读不出的项目：U8 登录组件的注册表登记；安装记录的项数。
        public bool RegistrationUnread;
        public int ProductsUnread;
        public Dictionary<string, object> Signatures;
        // 签名自检逐行结果（兼容报告用）。
        public List<SigEntry> SigEntries;
        public int Port;
        public List<HostBridge> Bridges = new List<HostBridge>();
    }

    // 已登记的桥服务。
    internal sealed class HostBridge
    {
        public string Service;
        public string Root;
        public int Port;
        public string Status;
    }

    // --probe-host：安装前探测。不要配置和运行目录，只读注册表、文件是否存在、监听端口和服务列表。
    internal static class ProbeHost
    {
        public const int DefaultPort = 18089;
        public const string AppServiceName = "U8FAGHttpPool";
        const int PortSpan = 101;
        const string Services = @"SYSTEM\CurrentControlSet\Services";
        static readonly Regex RootArg = new Regex("--root\\s+(?:\"([^\"]+)\"|(\\S+))", RegexOptions.IgnoreCase);
        static readonly Regex PortPart = new Regex(":([0-9]{1,5})/u8co/$");

        public static AdminResult Run(bool homeGiven)
        {
            return ProbeJudge.Result(Collect(homeGiven));
        }

        public static HostFacts Collect(bool homeGiven)
        {
            HostFacts facts = new HostFacts();
            ReadWindows(facts);
            facts.Os64 = Environment.Is64BitOperatingSystem;
            facts.DotNetRelease = HostRequirements.DotNetRelease();
            facts.PowerShell = HostRequirements.PowerShellVersion();
            FindHome(facts, homeGiven);
            if (facts.U8Home != null)
            {
                bool app = File.Exists(Path.Combine(facts.U8Home, @"AppServer\UFSoft.U8.Framework.Login.BO.config"));
                facts.U8Server = app ? Environment.MachineName : null;
                facts.LicenseServer = LicenseServer.TryFromBoConfig(facts.U8Home);
                facts.LoginFileVersion = U8Version.LoginFileVersion(facts.U8Home);
            }
            facts.U8AppService = Status(AppServiceName);
            facts.Products = Products(facts);
            facts.Signatures = SigCheck.RunReport(out facts.SigEntries);
            facts.Port = FreePort(ListeningPorts(), DefaultPort);
            facts.Bridges = Bridges();
            return facts;
        }

        // 版本号从注册表读：没有兼容性清单时 Environment.OSVersion 在 8.1 以后报旧版本号。
        static void ReadWindows(HostFacts facts)
        {
            const string key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            object major = HostRequirements.Machine(key, "CurrentMajorVersionNumber");
            object minor = HostRequirements.Machine(key, "CurrentMinorVersionNumber");
            if (major is int && minor is int)
            {
                facts.Major = (int)major;
                facts.Minor = (int)minor;
            }
            else
            {
                Version old;
                if (Version.TryParse(HostRequirements.Machine(key, "CurrentVersion") as string ?? "", out old))
                {
                    facts.Major = old.Major;
                    facts.Minor = old.Minor;
                }
            }
            int build;
            int.TryParse(HostRequirements.Machine(key, "CurrentBuildNumber") as string ?? "", out build);
            facts.Build = build;
        }

        // 给了 --u8-home 只看它；否则先看 U8 登录组件登记在哪个安装目录下，再看缺省目录。
        static void FindHome(HostFacts facts, bool homeGiven)
        {
            if (homeGiven)
            {
                facts.U8Home = IsHome(Paths.U8Home) ? Paths.U8Home : null;
                facts.HomeProblem = facts.U8Home == null ? HomeProblem(Paths.U8Home) : null;
                return;
            }
            string registered = RegisteredHome(facts, delegate { return SigReg.Lookup("U8Login.clsLogin"); });
            string fallback = IsHome(Paths.DefaultU8Home) ? Paths.DefaultU8Home : null;
            facts.U8Home = registered ?? fallback;
            if (registered != null && fallback != null && !string.Equals(registered, fallback, StringComparison.OrdinalIgnoreCase))
            {
                facts.OtherHome = fallback;
            }
        }

        static bool IsHome(string dir)
        {
            return Directory.Exists(Path.Combine(dir, @"EAI\XML\RsXml"));
        }

        static string HomeProblem(string dir)
        {
            return Directory.Exists(dir) ? dir + " 下缺少 EAI\\XML\\RsXml，不是 U8 安装目录" : "目录不存在：" + dir;
        }

        internal static string RegisteredHome(HostFacts facts, Func<SigComp> lookup)
        {
            try
            {
                SigComp comp = lookup();
                string file = comp.Managed ? comp.CodeBase : comp.Server;
                if (string.IsNullOrEmpty(file) || !Path.IsPathRooted(file))
                {
                    return null;
                }
                for (string dir = Path.GetDirectoryName(file); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                {
                    if (IsHome(dir))
                    {
                        return dir.TrimEnd('\\');
                    }
                }
            }
            catch (Exception)
            {
                facts.RegistrationUnread = true;
            }
            return null;
        }

        static List<object> Products(HostFacts facts)
        {
            List<object> list = new List<object>();
            List<string> unreadable = new List<string>();
            SortedDictionary<string, object> records = CompatPatches.Read(unreadable);
            facts.ProductsUnread = unreadable.Count;
            foreach (object row in records.Values)
            {
                if (!CompatPatches.Relevant(CompatRules.DefaultVendors, row))
                {
                    continue;
                }
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["name"] = CompatPatches.Text(row, "name");
                item["version"] = CompatPatches.Text(row, "version");
                item["installed"] = CompatPatches.Text(row, "installed");
                list.Add(item);
            }
            return list;
        }

        static HashSet<int> ListeningPorts()
        {
            HashSet<int> used = new HashSet<int>();
            foreach (IPEndPoint point in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
            {
                used.Add(point.Port);
            }
            return used;
        }

        // 从 start 起第一个没有被监听的端口；全被占返回 0。
        internal static int FreePort(HashSet<int> used, int start)
        {
            for (int port = start; port < start + PortSpan; port++)
            {
                if (!used.Contains(port))
                {
                    return port;
                }
            }
            return 0;
        }

        // 服务命令行里指向 u8co-bridge.exe 的 --root；不是桥返回 null，没带 --root 返回缺省运行目录。
        internal static string BridgeRoot(string imagePath, string defaultRoot)
        {
            if (imagePath == null || imagePath.IndexOf("u8co-bridge.exe", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return null;
            }
            Match m = RootArg.Match(imagePath);
            if (!m.Success)
            {
                return defaultRoot;
            }
            return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        }

        // listenPrefix 里的端口；不是这个形状返回 0。
        internal static int PortOf(string prefix)
        {
            Match m = PortPart.Match(prefix ?? "");
            int port;
            return m.Success && int.TryParse(m.Groups[1].Value, out port) ? port : 0;
        }

        static List<HostBridge> Bridges()
        {
            List<HostBridge> list = new List<HostBridge>();
            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(Services, false))
            {
                string[] names = root == null ? new string[0] : root.GetSubKeyNames();
                for (int i = 0; i < names.Length; i++)
                {
                    string dir = BridgeRoot(ImagePath(root, names[i]), Paths.Root);
                    if (dir != null)
                    {
                        list.Add(Bridge(names[i], dir));
                    }
                }
            }
            return list;
        }

        static string ImagePath(RegistryKey root, string name)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(name, false))
                {
                    return k == null ? null : k.GetValue("ImagePath") as string;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        static HostBridge Bridge(string service, string dir)
        {
            HostBridge bridge = new HostBridge();
            bridge.Service = service;
            bridge.Root = dir;
            bridge.Status = Status(service);
            try
            {
                string text = File.ReadAllText(Path.Combine(dir, "config.json"), Encoding.UTF8);
                Dictionary<string, object> map = new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
                object prefix;
                bridge.Port = map != null && map.TryGetValue("listenPrefix", out prefix) ? PortOf(prefix as string) : 0;
            }
            catch (Exception)
            {
                // 运行目录只对管理员开放；读不到就不给端口。
            }
            return bridge;
        }

        static string Status(string service)
        {
            try
            {
                using (ServiceController controller = new ServiceController(service))
                {
                    ServiceControllerStatus status = controller.Status;
                    if (status == ServiceControllerStatus.Running)
                    {
                        return "running";
                    }
                    return status == ServiceControllerStatus.Stopped ? "stopped" : "other";
                }
            }
            catch (InvalidOperationException ex)
            {
                return MissingService(ex) ? "missing" : "other";
            }
            catch (Exception)
            {
                return "other";
            }
        }

        static bool MissingService(InvalidOperationException ex)
        {
            Win32Exception win = ex.InnerException as Win32Exception;
            return win != null && win.NativeErrorCode == 1060;
        }
    }
}
