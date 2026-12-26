using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace U8CoManager
{
    /// <summary>事件推送服务：读配置文件，经服务程序看状态和试发，经脚本改设置。</summary>
    public sealed class EventsCommands : IEventsCommands
    {
        const string SetScript = "api\\windows\\set-events.ps1";
        readonly Installation _place;

        public EventsCommands(Installation place)
        {
            _place = place;
        }

        static string Read(string file)
        {
            try
            {
                return File.ReadAllText(file, Encoding.UTF8);
            }
            catch (IOException)
            {
                throw new ToolException("没有读取到 " + file + "。");
            }
            catch (UnauthorizedAccessException)
            {
                throw new ToolException("没有权限读取 " + file + "。");
            }
        }

        // 读不出来时为 null，页面其余内容照常显示。
        static string TryRead(string file)
        {
            try
            {
                return string.IsNullOrEmpty(file) ? null : Read(file);
            }
            catch (ToolException)
            {
                return null;
            }
        }

        string ConfigFile
        {
            get { return Path.Combine(_place.EventsRoot, "config\\config.json"); }
        }

        JsonMap Config(string text)
        {
            JsonMap map = JsonMap.Parse(text);
            if (map == null)
            {
                throw new ToolException(ConfigFile + " 不是有效的 JSON，请先修复该文件。");
            }
            return map;
        }

        static string SecretFile(JsonMap config)
        {
            JsonMap push = config.Map("push");
            return push == null ? null : push.Text("secret_file");
        }

        public EventSettings Settings()
        {
            string text = Read(ConfigFile);
            JsonMap config = Config(text);
            EventSettings settings = EventsJson.Settings(config, Operator);
            settings.Revision = Hash(text + "\n" + TryRead(SecretFile(config)));
            return settings;
        }

        static string Hash(string text)
        {
            using (SHA256 hash = SHA256.Create())
            {
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(text)));
            }
        }

        static string Operator(string file)
        {
            JsonMap map = JsonMap.Parse(TryRead(file) ?? "");
            return map == null ? null : map.Text("operator");
        }

        CommandResult Call(List<string> args, int seconds)
        {
            return CommandRunner.Run(_place.EventsExe, args, null, seconds);
        }

        CommandResult Health()
        {
            return Call(EventsJson.Health(_place), CommandRunner.ShortSeconds);
        }

        static EventReport Live(CommandResult health)
        {
            return EventsJson.Live(health.Output, health.Error);
        }

        bool Listens()
        {
            return EventsJson.Listens(JsonMap.Parse(TryRead(ConfigFile) ?? ""));
        }

        // 关闭了状态地址时没有可以检查的，服务在运行就算正常。
        public bool Healthy()
        {
            if (!Listens())
            {
                return true;
            }
            CommandResult health = Health();
            return health.ExitCode == 0 && Live(health).Failure == null;
        }

        // 运行中的服务知道发送失败的情况；没有得到它的状态时只有状态库里的内容。
        public EventReport Report(bool running)
        {
            try
            {
                EventReport live = running && Listens() ? Live(Health()) : null;
                if (live != null && live.Failure == null)
                {
                    return live;
                }
                CommandResult saved = Call(EventsJson.Run(_place, "status"), CommandRunner.ShortSeconds);
                return EventsJson.Saved(saved.Output, saved.Error, running, live);
            }
            catch (ToolException ex)
            {
                return new EventReport { Failure = ex.Message };
            }
        }

        // 接收方应答的时限可设到 60 秒，连接和应答分别计时，所以用长时限。
        public string Test()
        {
            CommandResult result = Call(EventsJson.Run(_place, "push-test"), CommandRunner.LongSeconds);
            return EventTexts.TestResult(result.ExitCode, EventsJson.LastLine(result.Error) ?? EventsJson.NoResult);
        }

        public string Secret()
        {
            string file = SecretFile(Config(Read(ConfigFile)));
            if (string.IsNullOrEmpty(file))
            {
                throw new ToolException("config.json 中没有签名密钥文件的位置（push.secret_file）。");
            }
            return Read(file).Trim();
        }

        EventChange Set(string input, params string[] change)
        {
            return new EventChange(Scripts.Run(SetScript, EventsJson.Set(_place, change), input));
        }

        public EventChange NewSecret()
        {
            return Set(null, "-NewPushSecret");
        }

        public EventChange SaveUrl(string url)
        {
            return Set(EventsJson.Url(url), "-SettingsFile", "-");
        }

        public EventChange SaveAccount(EventLogin login)
        {
            return Set(EventsJson.Account(login), "-SettingsFile", "-");
        }

        public EventChange RemoveAccount(string account)
        {
            return Set(null, "-RemoveAccounts", account);
        }

        public string LogFolder()
        {
            return LogFolders.Service(_place.EventsRoot);
        }
    }
}
