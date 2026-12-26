using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --database show|test|set|clear|script：查看、核对和切换桥连接数据库用的登录（sql.json）。不登录 U8，不重启服务。
    // 密码只从标准输入或 sql.json 读，不进输出、报错和审计。
    internal static class DatabaseCli
    {
        public const string Mode = "--database";
        public static readonly string[] Verbs = new string[] { "show", "test", "set", "clear", "script" };

        public static AdminResult Run(BridgeArgs opts)
        {
            AdminRoot.Require(opts);
            string verb = opts.Value(Mode);
            CheckFlags(opts, verb);
            BridgeConfig cfg = SetAccess.Current(AdminRoot.ReadConfig());
            switch (verb)
            {
                case "show":
                    return Show(cfg);
                case "test":
                    return Test(cfg);
                case "set":
                    return Set(opts, cfg);
                case "clear":
                    return Clear(opts, cfg);
                default:
                    return Script(opts, cfg);
            }
        }

        internal static void CheckFlags(BridgeArgs opts, string verb)
        {
            if ((opts.Force && verb != "set") || (opts.Value("--user") != null && verb != "script")
                || (opts.Value("--expect") != null && verb != "set" && verb != "clear"))
            {
                throw new AdminRefusal("bad_request", "--force 仅用于 set，--expect 仅用于 set 和 clear，--user 仅用于 script");
            }
        }

        // sql.json 的原始字节；没有文件时为 null。
        static byte[] Raw()
        {
            return File.Exists(Paths.SqlFile) ? File.ReadAllBytes(Paths.SqlFile) : null;
        }

        static string Revision(byte[] raw)
        {
            return raw == null ? "none" : Crypto.Hex(Crypto.Sha256(raw));
        }

        // sql.json 只读一次：读进 cfg 的设置和返回的版本号出自同一份内容。
        internal static string Load(BridgeConfig cfg, byte[] raw)
        {
            if (raw != null)
            {
                using (StreamReader reader = new StreamReader(new MemoryStream(raw), Encoding.UTF8, true))
                {
                    Take(cfg, reader.ReadToEnd(), "config_invalid", "sql.json");
                }
            }
            return Revision(raw);
        }

        // sql.json 存在时读进 cfg；没有时返回 false。
        static bool Saved(BridgeConfig cfg)
        {
            byte[] raw = Raw();
            Load(cfg, raw);
            return raw != null;
        }

        internal static void Take(BridgeConfig cfg, string text, string code, string what)
        {
            Dictionary<string, object> map = AdminRoot.JsonObject(text, code, what);
            try
            {
                BridgeConfig.UseSql(cfg, map);
            }
            catch (InvalidOperationException ex)
            {
                throw new AdminRefusal(code, ex.Message);
            }
        }

        static AdminResult Show(BridgeConfig cfg)
        {
            byte[] raw = Raw();
            string revision = Load(cfg, raw);
            bool dedicated = raw != null;
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["mode"] = dedicated ? "dedicated" : "u8";
            body["user"] = dedicated ? cfg.SqlUser : null;
            body["server"] = cfg.SqlAddress;
            body["server_source"] = cfg.SqlServer == null ? "u8" : "file";
            body["accounts"] = cfg.AllowedAccounts;
            body["revision"] = revision;
            return AdminResult.Done(body, "数据库服务器 " + cfg.SqlAddress + "，"
                + (dedicated ? "使用专用登录 " + cfg.SqlUser : "使用 U8 登录给出的连接"));
        }

        static AdminResult Test(BridgeConfig cfg)
        {
            // 在控制台直接运行时不等输入，核对已保存的登录。
            string input = Console.IsInputRedirected ? AdminRoot.ReadInput() : "";
            if (input.Trim().Length > 0)
            {
                Take(cfg, input, "bad_input", "标准输入");
            }
            else if (!Saved(cfg))
            {
                throw new AdminRefusal("not_configured", "尚未配置专用登录（sql.json）");
            }
            return Report(DatabaseCheck.Run(cfg, GrantFacts.Of(cfg)));
        }

        static AdminResult Report(DatabaseCheck check)
        {
            AdminResult result = AdminResult.Done(check.Body(), check.Text());
            result.Exit = check.Error == null ? AdminCli.Ok : AdminCli.Negative;
            return result;
        }

        // 登录能用、只是权限或个别库有问题时，--force 才起作用。
        internal static bool MaySave(string error, bool force)
        {
            return error == null
                || (force && (error == DatabaseCheck.RightMissing || error == DatabaseCheck.DatabaseUnreachable));
        }

        static AdminResult Set(BridgeArgs opts, BridgeConfig cfg)
        {
            Take(cfg, AdminRoot.ReadInput(), "bad_input", "标准输入");
            DatabaseCheck check = DatabaseCheck.Run(cfg, GrantFacts.Of(cfg));
            AdminResult result = Report(check);
            if (!MaySave(check.Error, opts.Force))
            {
                return result;
            }
            Dictionary<string, object> file = FileBody(cfg);
            using (AdminFile.Lock(Paths.SqlFile))
            {
                if (!WritePolicyDoc.Expected(opts.Value("--expect"), Revision(Raw())))
                {
                    return Conflict();
                }
                AdminFile.RemoveAbandoned(Paths.SqlFile);
                AdminFile.ReplacePrivate(Paths.SqlFile, new JavaScriptSerializer().Serialize(file));
            }
            Audit(cfg, "set", check.Error != null);
            result.Exit = AdminCli.Ok;
            result.Body["ok"] = true;
            result.Body.Remove("code");
            result.Body["restart_required"] = true;
            result.Text = "已保存专用登录，重启服务后生效\r\n" + result.Text;
            return result;
        }

        // 地址与 u8Server 相同时不写 server，以后随 u8Server 走。
        internal static Dictionary<string, object> FileBody(BridgeConfig cfg)
        {
            Dictionary<string, object> file = new Dictionary<string, object>();
            file["user"] = cfg.SqlUser;
            file["password"] = cfg.SqlPassword;
            if (!string.Equals(cfg.SqlAddress, cfg.U8Server, StringComparison.OrdinalIgnoreCase))
            {
                file["server"] = cfg.SqlServer;
            }
            return file;
        }

        static AdminResult Conflict()
        {
            return AdminResult.Fail(AdminCli.Failed, "conflict", "数据库连接设置已被其他会话修改，请重新核对后再保存");
        }

        // 不解析 sql.json：内容写坏时也能退回。
        static AdminResult Clear(BridgeArgs opts, BridgeConfig cfg)
        {
            bool found;
            using (AdminFile.Lock(Paths.SqlFile))
            {
                if (!WritePolicyDoc.Expected(opts.Value("--expect"), Revision(Raw())))
                {
                    return Conflict();
                }
                AdminFile.RemoveAbandoned(Paths.SqlFile);
                found = File.Exists(Paths.SqlFile);
                File.Delete(Paths.SqlFile);
            }
            if (found)
            {
                Audit(cfg, "clear", false);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["restart_required"] = true;
            return AdminResult.Done(body, found ? "已删除 sql.json，重启服务后使用 U8 登录给出的连接" : "尚未配置专用登录，未作修改");
        }

        static void Audit(BridgeConfig cfg, string action, bool forced)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["action"] = action;
            fields["user"] = action == "set" ? cfg.SqlUser : null;
            fields["forced"] = forced;
            AuditEvent.SetDir(cfg.AuditLog);
            AuditEvent.Write("database_login_changed", fields);
        }

        static AdminResult Script(BridgeArgs opts, BridgeConfig cfg)
        {
            // 给了 --user 也要读 sql.json：脚本里写明的数据库服务器以它为准。
            bool saved = Saved(cfg);
            string login = opts.Value("--user") ?? (saved ? cfg.SqlUser : null);
            if (login == null)
            {
                throw new AdminRefusal("bad_request", "尚未配置专用登录，请使用 --user 指定登录名");
            }
            try
            {
                BridgeConfig.CheckSqlUser(login);
            }
            catch (InvalidOperationException ex)
            {
                throw new AdminRefusal("bad_request", ex.Message);
            }
            string script = SqlGrantScript.Build(login, GrantFacts.Of(cfg));
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["script"] = script;
            body["file_name"] = SqlGrantScript.FileName(login);
            return AdminResult.Done(body, script);
        }
    }
}
