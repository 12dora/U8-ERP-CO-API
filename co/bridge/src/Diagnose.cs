using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace U8Co
{
    // --diagnose：收集诊断包。secret.hex、account-ops.hex、sql.json、compat 下的文件本身从不读进包里；
    // 放进去的内容都经 DiagRedact。
    internal static class Diagnose
    {
        const int LogDays = 7;
        const int LogLines = 20000;
        const int CrashLines = 2000;
        const string ContentsFile = "files.txt";

        public static AdminResult Run(BridgeArgs opts)
        {
            string target = Target(opts.Out);
            AdminRoot.Require(opts);
            Dictionary<string, object> config = AdminRoot.TryReadConfig();
            List<KeyValuePair<string, byte[]>> entries = Collect(config);
            List<string> files = new List<string>();
            files.Add(ContentsFile);
            foreach (KeyValuePair<string, byte[]> entry in entries)
            {
                files.Add(entry.Key);
            }
            entries.Insert(0, Entry(ContentsFile, string.Join("\r\n", files.ToArray()) + "\r\n"));
            try
            {
                File.WriteAllBytes(target, ZipWriter.Build(entries, DateTime.Now));
            }
            catch (IOException ex)
            {
                throw new AdminRefusal("write_failed", "诊断包写入失败（" + ex.GetType().Name + "）");
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["file"] = target;
            body["files"] = files;
            return AdminResult.Done(body, "已生成诊断包 " + target + "（" + files.Count + " 个文件）");
        }

        static string Target(string path)
        {
            if (path == null || !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                throw new AdminRefusal("bad_request", "--out 必须是以 .zip 结尾的文件路径");
            }
            return Path.GetFullPath(path);
        }

        static List<KeyValuePair<string, byte[]>> Collect(Dictionary<string, object> config)
        {
            HostFacts host = ProbeHost.Collect(false);
            List<string> names = DiagRedact.Names(config, SiteNames(host));
            List<KeyValuePair<string, byte[]>> entries = new List<KeyValuePair<string, byte[]>>();
            entries.Add(Json("host.json", DiagRedact.Tree(ProbeJudge.Result(host).Body, names)));
            if (config != null)
            {
                entries.Add(Json("config.json", DiagRedact.Config(config)));
            }
            entries.Add(Json("check.json", CheckConfig(names)));
            entries.Add(Json("signatures.json", DiagRedact.Tree(host.Signatures, names)));
            entries.Add(Json("compat.json", DiagRedact.Tree(Compat(config), names)));
            entries.Add(Json("health.json", Health(config)));
            AddTexts(entries, names);
            AddLogs(entries, AdminRoot.LogDir(config));
            return entries;
        }

        // 配置之外的现场名字：计算机、账户、服务器、自定的服务名。
        static string[] SiteNames(HostFacts host)
        {
            List<string> names = new List<string>();
            names.AddRange(new string[] { Environment.MachineName, Environment.UserName, Environment.UserDomainName,
                host.U8Server, host.LicenseServer });
            foreach (HostBridge bridge in host.Bridges)
            {
                if (bridge.Service != "u8co")
                {
                    names.Add(bridge.Service);
                }
            }
            return names.ToArray();
        }

        static Dictionary<string, object> CheckConfig(List<string> names)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            List<string> warnings = new List<string>();
            try
            {
                BridgeConfig cfg = BridgeConfig.Load();
                foreach (string warning in ConfigRules.Warnings(cfg))
                {
                    warnings.Add(DiagRedact.Text(warning, names));
                }
                body["ok"] = true;
            }
            catch (Exception ex)
            {
                body["ok"] = false;
                body["error"] = ex is InvalidOperationException ? DiagRedact.Text(ex.Message, names) : ex.GetType().Name;
            }
            body["warnings"] = warnings;
            return body;
        }

        // 与 --check-compat 相同的服务器侧探测，只读。
        static object Compat(Dictionary<string, object> config)
        {
            try
            {
                SetHome(config);
                CompatCli.Probe(false, Vendors(config));
                return CompatState.StatusBody(false);
            }
            catch (Exception ex)
            {
                return Error(ex);
            }
        }

        // 兼容性探测按 config.json 的 u8Home 看文件；写错时按缺省目录。
        // 换用了返回真。
        internal static bool SetHome(Dictionary<string, object> config)
        {
            object home;
            if (config == null || !config.TryGetValue("u8Home", out home))
            {
                return false;
            }
            try
            {
                Paths.SetU8Home(home as string);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        internal static string[] Vendors(Dictionary<string, object> config)
        {
            BridgeConfig cfg = new BridgeConfig();
            try
            {
                if (config != null)
                {
                    CompatRules.Load(cfg, config);
                }
            }
            catch (InvalidOperationException)
            {
                // 配置写错时按缺省厂商名单探测。
            }
            return cfg.CompatPatchVendors;
        }

        static Dictionary<string, object> Health(Dictionary<string, object> config)
        {
            object prefix = null;
            if (config != null)
            {
                config.TryGetValue("listenPrefix", out prefix);
            }
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(HealthUrl(prefix as string));
                request.Proxy = null;
                request.Timeout = 5000;
                using (WebResponse response = request.GetResponse())
                using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    return DiagRedact.Health(AdminRoot.JsonObject(reader.ReadToEnd(), "read_failed", "健康检查"));
                }
            }
            catch (Exception ex)
            {
                return Error(ex);
            }
        }

        // 本机访问健康检查的地址：监听 + 或 * 时用 127.0.0.1。
        internal static string HealthUrl(string prefix)
        {
            Match m = Regex.Match(prefix ?? "", "^http://(.+):([0-9]{1,5})/u8co/$");
            string host = "127.0.0.1";
            string port = ProbeHost.DefaultPort.ToString();
            if (m.Success)
            {
                host = m.Groups[1].Value == "+" || m.Groups[1].Value == "*" ? host : m.Groups[1].Value;
                port = m.Groups[2].Value;
            }
            return "http://" + host + ":" + port + "/u8co/v1/health";
        }

        static Dictionary<string, object> Error(Exception ex)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["error"] = ex.GetType().Name;
            return body;
        }

        static void AddTexts(List<KeyValuePair<string, byte[]>> entries, List<string> names)
        {
            if (File.Exists(Paths.StartupError))
            {
                string text = File.ReadAllText(Paths.StartupError, Encoding.UTF8);
                entries.Add(Entry("startup-error.txt", DiagRedact.Text(text, names)));
            }
            string crash = Path.Combine(Paths.Root, "unhandled.log");
            if (File.Exists(crash))
            {
                List<string> lines = AuditLogFiles.Tail<string>(crash, CrashLines, delegate(string line) { return line; });
                entries.Add(Entry("unhandled.log", DiagRedact.Unhandled(lines, names)));
            }
        }

        static void AddLogs(List<KeyValuePair<string, byte[]>> entries, string dir)
        {
            List<string> files = AuditLogFiles.NewestFirst(dir);
            for (int i = 0; i < files.Count && i < LogDays; i++)
            {
                List<string> lines = AuditLogFiles.Tail<string>(files[i], LogLines, DiagRedact.LogLine);
                string name = Path.GetFileName(files[i]);
                if (name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                {
                    name = name.Substring(0, name.Length - 3);
                }
                entries.Add(Entry("logs/" + name, string.Join("\n", lines.ToArray()) + "\n"));
            }
        }

        static KeyValuePair<string, byte[]> Json(string name, object value)
        {
            return Entry(name, SigReport.AsciiJson(value));
        }

        static KeyValuePair<string, byte[]> Entry(string name, string text)
        {
            return new KeyValuePair<string, byte[]>(name, Encoding.UTF8.GetBytes(text));
        }
    }
}
