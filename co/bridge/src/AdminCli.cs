using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 安装程序和管理工具用的命令行：--probe-host、--login-check、--set-access、--diagnose、--compat-report、--errors、--peers、--accounts、--write-policy、--database、--app-server。
    // --json 时标准输出恰好一行纯 ASCII JSON，否则是简短中文。
    // 退出码：0 成功，1 意外错误（命令行写法错误也是 1），2 执行了但结果为否，3 需要管理员身份或无权读写。
    internal static class AdminCli
    {
        public const int Ok = 0;
        public const int Failed = 1;
        public const int Negative = 2;
        public const int Denied = 3;

        public static readonly string[] Modes = new string[]
        {
            "--probe-host", "--login-check", "--set-access", "--diagnose", "--errors", Peers.Mode, AccountNames.Mode,
            WritePolicyCli.Mode, DatabaseCli.Mode, AppServerCli.Mode, CompatReport.Mode
        };

        public static bool Owns(string mode)
        {
            return Array.IndexOf(Modes, mode) >= 0;
        }

        // 带子命令的管理命令的子命令；其他开关返回 null。
        internal static string[] Verbs(string mode)
        {
            if (mode == WritePolicyCli.Mode)
            {
                return WritePolicyCli.Verbs;
            }
            if (mode == DatabaseCli.Mode)
            {
                return DatabaseCli.Verbs;
            }
            return mode == AppServerCli.Mode ? AppServerCli.Verbs : null;
        }

        internal static bool NeedsAdmin(string mode)
        {
            return mode == "--login-check" || mode == "--set-access" || mode == "--diagnose"
                || mode == AccountNames.Mode || Verbs(mode) != null;
        }

        public static int Run(BridgeArgs opts)
        {
            AdminResult result = Guarded(opts);
            if (opts.Json)
            {
                Console.WriteLine(SigReport.AsciiJson(result.Body));
            }
            else if (result.Exit == Ok || result.Body.ContainsKey("state"))
            {
                Console.WriteLine(result.Text);
            }
            else
            {
                Console.Error.WriteLine(result.Text);
            }
            return result.Exit;
        }

        static AdminResult Guarded(BridgeArgs opts)
        {
            try
            {
                if (NeedsAdmin(opts.Mode) && !IsAdmin())
                {
                    return AdminResult.Fail(Denied, "not_admin", opts.Mode + " 需要管理员身份运行");
                }
                return Dispatch(opts);
            }
            catch (AdminRefusal ex)
            {
                return AdminResult.Fail(Negative, ex.Code, ex.Message);
            }
            catch (UnauthorizedAccessException)
            {
                return AdminResult.Fail(Denied, "access_denied", "无权限读写运行目录或目标文件，请以管理员身份运行");
            }
            catch (Exception ex)
            {
                return AdminResult.Fail(Failed, "internal", "执行失败：" + ex.GetType().Name);
            }
        }

        static AdminResult Dispatch(BridgeArgs opts)
        {
            switch (opts.Mode)
            {
                case "--probe-host":
                    return ProbeHost.Run(opts.U8Home != null);
                case "--login-check":
                    return LoginCheckCli.Run(opts);
                case "--set-access":
                    return SetAccess.Run(opts);
                case "--diagnose":
                    return Diagnose.Run(opts);
                case CompatReport.Mode:
                    return CompatReport.Run(opts);
                default:
                    return DispatchMore(opts);
            }
        }

        static AdminResult DispatchMore(BridgeArgs opts)
        {
            switch (opts.Mode)
            {
                case Peers.Mode:
                    return Peers.Run(opts);
                case AccountNames.Mode:
                    return AccountNames.Run(opts);
                case WritePolicyCli.Mode:
                    return WritePolicyCli.Run(opts);
                case DatabaseCli.Mode:
                    return DatabaseCli.Run(opts);
                case AppServerCli.Mode:
                    return AppServerCli.Run(opts);
                default:
                    return RecentErrors.Run(opts);
            }
        }

        static bool IsAdmin()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }
    }

    // 管理命令的结果：退出码、--json 时的对象、不加 --json 时的文本。
    internal sealed class AdminResult
    {
        public int Exit;
        public Dictionary<string, object> Body;
        public string Text;

        public static AdminResult Done(Dictionary<string, object> body, string text)
        {
            AdminResult result = new AdminResult();
            result.Exit = AdminCli.Ok;
            result.Body = body;
            result.Text = text;
            return result;
        }

        public static AdminResult Fail(int exit, string code, string message)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = false;
            body["code"] = code;
            body["message"] = message;
            AdminResult result = Done(body, message);
            result.Exit = exit;
            return result;
        }
    }

    // 参数、输入或现状不允许执行：退出码 2。
    internal sealed class AdminRefusal : Exception
    {
        public readonly string Code;

        public AdminRefusal(string code, string message)
            : base(message)
        {
            Code = code;
        }
    }

    // 管理命令对运行目录和标准输入的读取。
    internal static class AdminRoot
    {
        const int MaxInput = 65536;

        // --root 必须给出、存在、上级可信（与服务启动相同的检查）。
        public static void Require(BridgeArgs opts)
        {
            if (opts.Root == null)
            {
                throw new AdminRefusal("bad_request", opts.Mode + " 须使用 --root 指定运行目录");
            }
            try
            {
                Paths.CheckAncestors();
            }
            catch (InvalidOperationException ex)
            {
                throw new AdminRefusal("config_invalid", ex.Message);
            }
            if (!Directory.Exists(Paths.Root))
            {
                throw new AdminRefusal("bad_request", "运行目录不存在：" + Paths.Root);
            }
            // 没有权限时 File.Exists 只返回假；先列一次目录，让它报无权访问。
            Directory.GetFileSystemEntries(Paths.Root);
        }

        // config.json 原样读出（不做启动校验）。
        public static Dictionary<string, object> ReadConfig()
        {
            if (!File.Exists(Paths.ConfigFile))
            {
                throw new AdminRefusal("config_invalid", "运行目录中未找到 config.json");
            }
            return JsonObject(File.ReadAllText(Paths.ConfigFile, Encoding.UTF8), "config_invalid", "config.json");
        }

        // 读不了或格式不对时返回 null：诊断和错误列表在配置坏掉时也要能用。
        public static Dictionary<string, object> TryReadConfig()
        {
            try
            {
                return ReadConfig();
            }
            catch (AdminRefusal)
            {
                return null;
            }
        }

        public static Dictionary<string, object> JsonObject(string text, string code, string what)
        {
            Dictionary<string, object> map = null;
            try
            {
                map = new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
            }
            catch (Exception)
            {
            }
            if (map == null)
            {
                throw new AdminRefusal(code, what + " 必须是 JSON 对象");
            }
            return map;
        }

        // 审计日志目录：config.json 的 auditLog（须在运行目录之下），缺省或写错时 <运行目录>\logs。
        public static string LogDir(Dictionary<string, object> map)
        {
            object raw;
            if (map == null || !map.TryGetValue("auditLog", out raw) || !(raw is string))
            {
                return Paths.DefaultAuditLog;
            }
            try
            {
                return Paths.UnderRoot((string)raw);
            }
            catch (Exception)
            {
                return Paths.DefaultAuditLog;
            }
        }

        // 标准输入按 UTF-8 读，去掉 BOM。
        public static string ReadInput()
        {
            return ReadInput(MaxInput);
        }

        // limit 按字符数。
        public static string ReadInput(int limit)
        {
            using (StreamReader reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), true))
            {
                char[] buf = new char[limit + 1];
                int used = 0;
                int n;
                while (used < buf.Length && (n = reader.Read(buf, used, buf.Length - used)) > 0)
                {
                    used += n;
                }
                if (used > limit)
                {
                    throw new AdminRefusal("bad_input", "标准输入超过 " + (limit / 1024).ToString() + " KB");
                }
                return new string(buf, 0, used).TrimStart('\uFEFF');
            }
        }

        // JSON 树里的数组（反序列化得到的是 object[] 或 ArrayList）。
        public static IList List(object value)
        {
            return value as IList ?? new object[0];
        }
    }
}
