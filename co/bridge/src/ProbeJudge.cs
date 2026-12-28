using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // --probe-host 的判定：事实 → 检查项和输出。纯函数。
    internal static class ProbeJudge
    {
        public static AdminResult Result(HostFacts facts)
        {
            List<object> checks = Checks(facts);
            string state = Worst(checks);
            AdminResult result = AdminResult.Done(Body(facts, checks, state), Text(checks));
            result.Exit = state == "fail" ? AdminCli.Negative : AdminCli.Ok;
            return result;
        }

        internal static bool ApiService(HostFacts facts)
        {
            return facts.Os64 && Supported(facts);
        }

        // 桥和 API 服务的最低系统相同：6.3（Server 2012 R2、Windows 8.1）。
        static bool Supported(HostFacts facts)
        {
            return facts.Major > 6 || (facts.Major == 6 && facts.Minor >= 3);
        }

        internal static List<object> Checks(HostFacts facts)
        {
            List<object> list = new List<object>();
            list.Add(Windows(facts));
            list.Add(Check("os64", facts.Os64 ? "ok" : "fail", facts.Os64 ? "64 位系统" : "不支持 32 位系统"));
            string dotnet = HostRequirements.DotNetProblem(facts.DotNetRelease);
            list.Add(Check("dotnet", dotnet == null ? "ok" : "fail",
                dotnet ?? ".NET Framework 4.8 或更高（Release=" + facts.DotNetRelease + "）"));
            string shell = HostRequirements.PowerShellProblem(facts.PowerShell);
            list.Add(Check("powershell", shell == null ? "ok" : "fail", shell ?? "Windows PowerShell " + facts.PowerShell));
            AddU8(facts, list);
            list.Add(Port(facts.Port));
            list.Add(Existing(facts.Bridges));
            return list;
        }

        static Dictionary<string, object> Windows(HostFacts facts)
        {
            if (!Supported(facts))
            {
                return Check("windows", "fail", "不支持的 Windows 版本 " + Version(facts)
                    + "：需要 Windows Server 2012 R2、Windows 8.1 或更新的 64 位系统");
            }
            // 32 位系统另由 os64 一项拦下。
            return Check("windows", "ok", "Windows " + Version(facts) + (facts.Os64 ? "：可安装桥和 API 服务" : ""));
        }

        static string Version(HostFacts facts)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", facts.Major, facts.Minor, facts.Build);
        }

        static void AddU8(HostFacts facts, List<object> list)
        {
            if (facts.RegistrationUnread)
            {
                list.Add(Check("u8_registration", "warn", "无法读取 U8 登录组件的注册表信息，按缺省位置查找安装目录"));
            }
            list.Add(Home(facts));
            if (facts.U8Home != null)
            {
                list.Add(Release(Recognized(facts)));
            }
            list.Add(facts.U8Server != null
                ? Check("u8_server", "ok", "本机已配置 U8 应用服务器，u8Server 建议填写 " + facts.U8Server)
                : Check("u8_server", "warn", "本机未配置 U8 应用服务器，请填写应用服务器的计算机名或 IP"));
            list.Add(AppService(facts.U8AppService));
            list.Add(facts.LicenseServer != null
                ? Check("license_server", "ok", "加密服务器 " + facts.LicenseServer)
                : Check("license_server", "warn", "应用服务器配置中未能读取加密服务器"));
            if (facts.ProductsUnread > 0)
            {
                list.Add(Check("u8_install_records", "warn", facts.ProductsUnread + " 项安装记录无法读取，清单不完整"));
            }
            list.Add(facts.Products.Count > 0
                ? Check("u8_products", "ok", "U8 产品和补丁安装记录 " + facts.Products.Count + " 项")
                : Check("u8_products", "warn", "未找到 U8 产品或补丁的安装记录"));
            list.Add(Signatures(facts));
        }

        static Dictionary<string, object> AppService(string status)
        {
            if (status == "running")
            {
                return Check("u8_app_service", "ok", "U8 应用服务 U8FAGHttpPool 正在运行");
            }
            if (string.IsNullOrEmpty(status) || status == "missing")
            {
                return Check("u8_app_service", "warn",
                    "未安装 U8 应用服务 U8FAGHttpPool，影响总账、应收应付、存货核算凭证的保存与月末结账；请确认本机为 U8 应用服务器");
            }
            return Check("u8_app_service", "warn",
                "U8 应用服务 U8FAGHttpPool 未运行，影响总账、应收应付、存货核算凭证的保存与月末结账；请在 Windows 服务中启动 U8FAGHttpPool");
        }

        static Dictionary<string, object> Home(HostFacts facts)
        {
            if (facts.U8Home == null)
            {
                return Check("u8_home", "fail",
                    facts.HomeProblem ?? "未找到 U8 安装目录（目录下应包含 EAI\\XML\\RsXml），可使用 --u8-home 指定");
            }
            if (facts.OtherHome != null)
            {
                return Check("u8_home", "warn", "取 U8 组件登记的安装目录 " + facts.U8Home + "；" + facts.OtherHome + " 也像安装目录");
            }
            return Check("u8_home", "ok", "U8 安装目录 " + facts.U8Home);
        }

        static string Recognized(HostFacts facts)
        {
            return facts.U8Home == null ? null : U8Version.Recognize(facts.LoginFileVersion, facts.Products);
        }

        // 版本只提示，不阻止安装。
        static Dictionary<string, object> Release(string release)
        {
            if (release == U8Version.Verified)
            {
                return Check("u8_version", "ok", "U8 V" + release);
            }
            string found = release == null ? "未能识别 U8 版本" : "U8 V" + release + " 未经验证";
            return Check("u8_version", "warn", found + "，本项目在 U8 V" + U8Version.Verified + " 上开发和测试；请先在测试账套上复核");
        }

        static Dictionary<string, object> Signatures(HostFacts facts)
        {
            if (Summary(facts) == "ok")
            {
                return Check("signatures", "ok", "COM 签名自检通过");
            }
            int broken = SigReport.Broken(facts.Signatures).Count;
            return Check("signatures", "warn", broken > 0
                ? broken + " 个功能的 COM 组件与接口程序不匹配，相关接口可能不可用"
                : "COM 签名自检未返回结果，部分功能可能不可用");
        }

        static string Summary(HostFacts facts)
        {
            object value;
            return facts.Signatures != null && facts.Signatures.TryGetValue("summary", out value) ? value as string : "unknown";
        }

        static Dictionary<string, object> Port(int port)
        {
            if (port == ProbeHost.DefaultPort)
            {
                return Check("port", "ok", "缺省端口 " + port + " 空闲");
            }
            if (port == 0)
            {
                return Check("port", "fail", "自 " + ProbeHost.DefaultPort + " 起的端口均已被占用");
            }
            return Check("port", "warn", "缺省端口 " + ProbeHost.DefaultPort + " 已被监听，建议使用 " + port);
        }

        static Dictionary<string, object> Existing(List<HostBridge> bridges)
        {
            if (bridges.Count == 0)
            {
                return Check("existing", "ok", "尚未安装桥服务");
            }
            StringBuilder names = new StringBuilder();
            foreach (HostBridge bridge in bridges)
            {
                names.Append(names.Length > 0 ? "；" : "").Append(bridge.Service).Append("（").Append(bridge.Root).Append("）");
            }
            return Check("existing", "warn", "已安装桥服务 " + names);
        }

        static Dictionary<string, object> Check(string id, string state, string text)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["id"] = id;
            item["state"] = state;
            item["text"] = text;
            return item;
        }

        internal static string Worst(List<object> checks)
        {
            string worst = "ok";
            foreach (Dictionary<string, object> check in checks)
            {
                string state = (string)check["state"];
                if (state == "fail" || (state == "warn" && worst == "ok"))
                {
                    worst = state;
                }
            }
            return worst;
        }

        static Dictionary<string, object> Body(HostFacts facts, List<object> checks, string state)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = state != "fail";
            body["state"] = state;
            body["windows"] = Version(facts);
            body["api_service"] = ApiService(facts);
            body["dotnet_release"] = facts.DotNetRelease;
            body["powershell"] = facts.PowerShell;
            body["u8_home"] = facts.U8Home;
            body["u8_version"] = Recognized(facts);
            body["u8_server"] = facts.U8Server;
            body["license_server"] = facts.LicenseServer;
            body["port"] = facts.Port == 0 ? null : (object)facts.Port;
            body["signatures"] = Summary(facts);
            body["signature_problems"] = SigReport.Broken(facts.Signatures);
            body["products"] = facts.Products;
            body["installations"] = Installations(facts.Bridges);
            body["checks"] = checks;
            return body;
        }

        static List<object> Installations(List<HostBridge> bridges)
        {
            List<object> list = new List<object>();
            foreach (HostBridge bridge in bridges)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["service"] = bridge.Service;
                item["root"] = bridge.Root;
                item["port"] = bridge.Port == 0 ? null : (object)bridge.Port;
                item["status"] = bridge.Status;
                list.Add(item);
            }
            return list;
        }

        static string Text(List<object> checks)
        {
            StringBuilder text = new StringBuilder();
            foreach (Dictionary<string, object> check in checks)
            {
                text.Append(text.Length > 0 ? "\r\n" : "").Append('[').Append((string)check["state"]).Append("] ")
                    .Append((string)check["text"]);
            }
            return text.ToString();
        }
    }
}
