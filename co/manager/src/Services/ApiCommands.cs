using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace U8CoManager
{
    /// <summary>u8co-api-service.exe：密钥命令、设置和检查。</summary>
    public sealed class ApiCommands : IKeyCommands, IApiInfo
    {
        const string NoResult = "API 服务程序未返回结果。";
        const int ExpiryWarningDays = 30;
        readonly Installation _place;

        public ApiCommands(Installation place)
        {
            _place = place;
        }

        /// <summary>经服务程序运行 u8co-api 的命令，使用本服务的设置。</summary>
        public JsonMap Call(IEnumerable<string> command, string input)
        {
            List<string> args = new List<string> { "--root", _place.ApiRoot, "--run" };
            args.AddRange(command);
            return CommandRunner.Json(_place.ApiExe, args, input, CommandRunner.ShortSeconds, NoResult);
        }

        JsonMap Keys(IEnumerable<string> command)
        {
            return Good(Call(command, null));
        }

        public static JsonMap Good(JsonMap map)
        {
            if (!map.Flag("ok"))
            {
                JsonMap error = map.Map("error");
                throw error == null ? new ToolException(NoResult) : new ToolException(error.Text("message"), error.Text("code"));
            }
            return map;
        }

        public IList<KeyInfo> List()
        {
            return Keys(new string[] { "keys", "list", "--json" }).Maps("keys").ConvertAll<KeyInfo>(Readers.Key);
        }

        public NewKey Create(KeyRequest request)
        {
            return New(Keys(Arguments.CreateKey(request)));
        }

        public NewKey Rotate(RotateRequest request)
        {
            return New(Keys(Arguments.RotateKey(request)));
        }

        static NewKey New(JsonMap map)
        {
            return new NewKey { Key = Readers.Key(map.Map("key")), Token = map.Text("token") };
        }

        public void SetDisabled(string id, bool disabled)
        {
            Keys(new string[] { "keys", disabled ? "disable" : "enable", id, "--json" });
        }

        public void Delete(string id)
        {
            Keys(new string[] { "keys", "delete", id, "--json" });
        }

        public JsonMap Settings()
        {
            return CommandRunner.Json(_place.ApiExe, new string[] { "--get-settings", "--root", _place.ApiRoot }, null, CommandRunner.ShortSeconds,
                "API 服务配置文件不可用，请在「诊断」页检查");
        }

        public JsonMap Accounts()
        {
            return Call(new string[] { "accounts", "--json" }, null);
        }

        /// <summary>改动 api.env，values 为 JSON 对象，null 表示去掉。重新启动服务后生效。</summary>
        public void Set(string values)
        {
            CommandResult result = CommandRunner.Run(_place.ApiExe, new string[] { "--set-settings", "--root", _place.ApiRoot, "--service-name", _place.ApiService }, values, CommandRunner.ShortSeconds,
                Encoding.Default);
            if (result.ExitCode != 0)
            {
                string reason = result.Error.Trim();
                throw new ToolException(reason.Length == 0 ? "设置保存失败。" : reason);
            }
        }

        CommandResult Health()
        {
            return CommandRunner.Run(_place.ApiExe, new string[] { "--health", "--root", _place.ApiRoot }, null, CommandRunner.ShortSeconds);
        }

        public bool Healthy()
        {
            return Health().ExitCode == 0;
        }

        public BridgeLink BridgeLink()
        {
            return Connections.Link(JsonMap.LastLine(Health().Output));
        }

        public string Version()
        {
            return PackageVersion(_place.ApiRoot);
        }

        /// <summary>运行目录里离线包的版本，API 服务和事件推送服务相同。</summary>
        public static string PackageVersion(string root)
        {
            string file = Path.Combine(root, "app", "version.json");
            JsonMap map = File.Exists(file) ? JsonMap.Parse(File.ReadAllText(file, Encoding.UTF8)) : null;
            return map == null ? null : map.Text("version");
        }

        public IList<CheckItem> CheckConfig()
        {
            return BridgeCommands.ConfigItems(CommandRunner.Json(_place.ApiExe,
                new string[] { "--check-config", "--root", _place.ApiRoot, "--service-name", _place.ApiService, "--json" }, null, CommandRunner.ShortSeconds, NoResult));
        }

        public ListenInfo Listen()
        {
            JsonMap settings = Settings();
            string host = settings.Text("U8CO_API_HOST") ?? "0.0.0.0";
            string certificate = settings.Text("U8CO_TLS_CERT_FILE");
            string prefix = (certificate == null ? "http" : "https") + "://" + host + ":" + (settings.Text("U8CO_API_PORT") ?? "8080");
            ListenInfo info = new ListenInfo
            {
                Address = Readers.PublicAddress(prefix, Machine.Address()), Certificate = "未配置", CertificateLevel = Level.Neutral
            };
            if (certificate != null)
            {
                ReadCertificate(info, certificate);
            }
            else if (!AccessCommands.IsLocal(host))
            {
                info.Certificate = "未配置，密钥将明文传输";
                info.CertificateLevel = Level.Bad;
            }
            return info;
        }

        public CertificateInfo ReadCertificate(string file, string password)
        {
            try
            {
                using (X509Certificate2 certificate = new X509Certificate2(file, password))
                {
                    if (!certificate.HasPrivateKey)
                    {
                        throw new ToolException("文件不含私钥，请导出包含私钥的 PFX 文件。");
                    }
                    return new CertificateInfo
                    {
                        Subject = certificate.GetNameInfo(X509NameType.SimpleName, false),
                        Validity = Texts.Day(certificate.NotBefore.ToUniversalTime()) + " 至 " + Texts.Day(certificate.NotAfter.ToUniversalTime())
                            + (certificate.NotAfter < DateTime.Now ? "（已过期）" : "")
                    };
                }
            }
            catch (CryptographicException)
            {
                throw new ToolException("证书密码不正确，或文件不是 PFX 证书。");
            }
        }

        // 安装脚本重复运行时保留设置，只替换给出的证书并重新启动服务；失败时换回原证书。
        public void ImportCertificate(string file, string password)
        {
            List<string> args = new List<string>
            {
                "-Root", _place.ApiRoot, "-ServiceName", _place.ApiService, "-TlsPfx", file, "-TlsPfxPasswordFile", "-", "-Json"
            };
            if (_place.HasBridge)
            {
                args.AddRange(new string[] { "-BridgeRoot", _place.BridgeRoot });
            }
            Scripts.Run("api\\windows\\install-api.ps1", args, (password ?? "") + "\n");
        }

        static void ReadCertificate(ListenInfo info, string file)
        {
            try
            {
                using (X509Certificate2 certificate = new X509Certificate2(file))
                {
                    DateTime end = certificate.NotAfter;
                    info.CertificateHost = Readers.HostName(certificate.GetNameInfo(X509NameType.DnsName, false));
                    info.Certificate = (end < DateTime.Now ? "已于 " : "有效期至 ") + Texts.Day(end.ToUniversalTime()) + (end < DateTime.Now ? " 过期" : "");
                    info.CertificateLevel = end < DateTime.Now ? Level.Bad : end < DateTime.Now.AddDays(ExpiryWarningDays) ? Level.Warn : Level.Good;
                }
            }
            catch (CryptographicException)
            {
                info.Certificate = "证书文件无法读取";
                info.CertificateLevel = Level.Bad;
            }
        }
    }
}
