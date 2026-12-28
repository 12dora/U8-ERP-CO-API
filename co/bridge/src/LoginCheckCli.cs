using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 命令行登录检查的输入（--login-check 和 --app-server 共用）。
    internal sealed class LoginCheckInput
    {
        public string Acc;
        public string Year;
        public string Operator;
        public string Date;
        public string Password;
    }

    // --login-check：在本进程按 /u8co/v1/login-check 的解析（账套名单、字段校验）和写线程执行体登录一次，写一行审计。
    // 口令只从标准输入读。
    internal static class LoginCheckCli
    {
        const string Route = "/u8co/v1/login-check";
        // 账套名称的连接和查询各至多 5 秒。
        const int NamesWaitSeconds = 12;

        public static AdminResult Run(BridgeArgs opts)
        {
            AdminRoot.Require(opts);
            BridgeConfig cfg = Prepare();
            string password = ReadPassword();
            if (password.Length == 0)
            {
                throw new AdminRefusal("bad_request", "口令为空");
            }
            LoginCheckInput input = new LoginCheckInput();
            input.Acc = opts.Value("--acc") ?? "";
            input.Year = opts.Value("--year") ?? "";
            input.Operator = opts.Value("--operator") ?? "";
            input.Date = opts.Value("--date");
            input.Password = password;
            AuditDraft draft = NewDraft();
            try
            {
                ApiResult result = Check(cfg, input, draft, WorkItem.HttpWaitMs);
                AccountNames.Finish(NamesWaitSeconds);
                AuditLog.Write(cfg, draft, result.Code, "", null);
                return AdminResult.Done(result.Body, "登录成功：" + result.Body["operator_name"]);
            }
            catch (BridgeException ex)
            {
                AuditLog.Fail(cfg, draft, ex, null);
                return AdminResult.Fail(AdminCli.Negative, ex.Code, ex.Message);
            }
        }

        internal static AuditDraft NewDraft()
        {
            AuditDraft draft = new AuditDraft();
            draft.Start = DateTime.UtcNow;
            draft.Ip = "local";
            draft.Path = Route;
            draft.Route = Route;
            return draft;
        }

        // 服务启动里登录用得到的那部分。登录不复用，用完即关。
        internal static BridgeConfig Prepare()
        {
            try
            {
                BridgeConfig cfg = BridgeConfig.Load();
                PermModuleOptions.Init();
                WriteOperations.Load();
                Paths.SetU8Home(cfg.U8Home);
                U8Resolve.SetMobilePush(cfg.MobilePush);
                AuditEvent.SetDir(cfg.AuditLog);
                ReadOnlyGate.Configure(cfg);
                cfg.LoginReuse = false;
                return cfg;
            }
            catch (InvalidOperationException ex)
            {
                throw new AdminRefusal("config_invalid", ex.Message);
            }
        }

        internal static ApiResult Check(BridgeConfig cfg, LoginCheckInput input, AuditDraft draft, int waitMs)
        {
            WorkItem item = Requests.ForPath(cfg, Route, Body(cfg, input), draft);
            return OnSta(item, waitMs);
        }

        internal static byte[] Body(BridgeConfig cfg, LoginCheckInput input)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["acc"] = input.Acc ?? "";
            body["year"] = input.Year ?? "";
            body["operator"] = input.Operator ?? "";
            string date = input.Date;
            body["date"] = string.IsNullOrEmpty(date)
                ? DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : date;
            body["password_enc"] = Crypto.Encrypt(cfg.EncKey, input.Password);
            return Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
        }

        static ApiResult OnSta(WorkItem item, int waitMs)
        {
            ApiResult result = null;
            Exception error = null;
            Thread thread = new Thread(delegate()
            {
                try
                {
                    result = StaExec.Write(item);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(waitMs))
            {
                throw new BridgeException(504, "timeout", "U8 登录超过 " + (waitMs / 1000) + " 秒未返回");
            }
            BridgeException refused = error as BridgeException;
            if (refused != null)
            {
                throw refused;
            }
            if (error != null)
            {
                throw new BridgeException(500, "internal", "登录出错：" + error.GetType().Name);
            }
            return result;
        }

        // 重定向时读一行；在控制台前直接运行时提示输入且不回显。
        static string ReadPassword()
        {
            if (Console.IsInputRedirected)
            {
                return FirstLine(AdminRoot.ReadInput());
            }
            Console.Error.Write("口令: ");
            StringBuilder typed = new StringBuilder();
            for (ConsoleKeyInfo key = Console.ReadKey(true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(true))
            {
                if (key.Key == ConsoleKey.Backspace)
                {
                    typed.Length = Math.Max(typed.Length - 1, 0);
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    typed.Append(key.KeyChar);
                }
            }
            Console.Error.WriteLine();
            return typed.ToString();
        }

        internal static string FirstLine(string text)
        {
            int end = text.IndexOf('\n');
            return (end < 0 ? text : text.Substring(0, end)).TrimEnd('\r');
        }
    }
}
