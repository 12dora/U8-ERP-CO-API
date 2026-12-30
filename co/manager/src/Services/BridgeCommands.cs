using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace U8CoManager
{
    /// <summary>u8co-bridge.exe 的管理开关。</summary>
    public sealed class BridgeCommands : IBridgeCommands
    {
        const string NoResult = "U8 连接服务程序未返回结果。";
        readonly Installation _place;

        public BridgeCommands(Installation place)
        {
            _place = place;
        }

        JsonMap Call(string input, int seconds, params string[] args)
        {
            return CommandRunner.Json(_place.BridgeExe, args, input, seconds, NoResult);
        }

        static JsonMap Good(JsonMap map)
        {
            if (!map.Flag("ok"))
            {
                throw new ToolException(map.Text("message") ?? NoResult);
            }
            return map;
        }

        public string Address()
        {
            JsonMap config = JsonMap.Parse(ReadConfig());
            if (config == null)
            {
                throw new ToolException("config.json 不是有效的 JSON，请先修复该文件。");
            }
            return Readers.PublicAddress(config.Text("listenPrefix"), Machine.Address());
        }

        string ReadConfig()
        {
            string file = Path.Combine(_place.BridgeRoot, "config.json");
            try
            {
                return File.ReadAllText(file, Encoding.UTF8);
            }
            catch (IOException)
            {
                throw new ToolException("无法读取 " + file + "。");
            }
        }

        /// <summary>空对象表示不改动，命令返回当前设置。</summary>
        public JsonMap Access()
        {
            return Good(Call("{}", CommandRunner.ShortSeconds, "--set-access", "--root", _place.BridgeRoot, "--json")).Map("new");
        }

        public JsonMap Accounts()
        {
            return Call(null, CommandRunner.ShortSeconds, "--accounts", "--root", _place.BridgeRoot, "--json");
        }

        public ErrorReport Errors(int count)
        {
            return Readers.Errors(Good(Call(null, CommandRunner.ShortSeconds, "--errors", "--root", _place.BridgeRoot, "--last",
                count.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json")));
        }

        public PeerReport Peers()
        {
            JsonMap map = Good(Call(null, CommandRunner.ShortSeconds, "--peers", "--root", _place.BridgeRoot, "--json"));
            return Connections.Read(map, DateTime.UtcNow, Machine.Addresses());
        }

        // 有异常项时 ok 为 false，但检查清单仍然完整。
        public IList<CheckItem> CheckHost()
        {
            return Readers.Host(Call(null, CommandRunner.LongSeconds, Arguments.ProbeHost(ConfigIfReadable())));
        }

        // 读不到时由探测程序自己查找 U8；配置本身的问题由「U8 连接服务配置」一项报告。
        string ConfigIfReadable()
        {
            try
            {
                return ReadConfig();
            }
            catch (ToolException)
            {
                return "";
            }
        }

        public IList<CheckItem> CheckConfig()
        {
            return ConfigItems(Call(null, CommandRunner.ShortSeconds, "--check-config", "--root", _place.BridgeRoot,
                "--service-name", _place.BridgeService, "--json"));
        }

        /// <summary>两个服务程序 --check-config --json 的结果：可用时列出提醒，不可用时给出原因。</summary>
        public static IList<CheckItem> ConfigItems(JsonMap map)
        {
            List<CheckItem> items = new List<CheckItem>();
            if (!map.Flag("ok"))
            {
                items.Add(new CheckItem("配置文件", Level.Bad, map.Text("message") ?? "配置文件不可用。"));
                return items;
            }
            items.Add(new CheckItem("配置文件", Level.Good, "可用"));
            foreach (string warning in map.List("warnings") ?? new string[0])
            {
                items.Add(new CheckItem("提醒", Level.Warn, warning));
            }
            return items;
        }

        public IList<CheckItem> CheckComponents()
        {
            return Readers.Components(Call(null, CommandRunner.LongSeconds, "--check-signatures"));
        }

        public string LoginCheck(LoginRequest request)
        {
            JsonMap map = Good(Call((request.Password ?? "") + "\n", CommandRunner.LongSeconds, "--login-check", "--root", _place.BridgeRoot,
                "--acc", Trim(request.Account), "--year", Trim(request.Year), "--operator", Trim(request.Operator), "--date", Trim(request.Date), "--json"));
            return "登录成功：" + map.Text("operator") + " " + map.Text("operator_name");
        }

        static string Trim(string text)
        {
            return (text ?? "").Trim();
        }

        // 保存对话框已确认覆盖同名文件。
        public void ExportConnection(ConnectionRequest request)
        {
            List<string> args = new List<string>
            {
                "-OutFile", request.File, "-ClientAddress", request.Client, "-BridgeRoot", _place.BridgeRoot,
                "-BridgeServiceName", _place.BridgeService, "-Force", "-Json"
            };
            bool locked = !string.IsNullOrEmpty(request.Password);
            if (locked)
            {
                args.AddRange(new string[] { "-PasswordFile", "-" });
            }
            Scripts.Run("api\\windows\\export-connection.ps1", args, locked ? request.Password + "\n" : null);
        }

        public void PairConnection(string clientAddress, bool testOnly, Action<PairEvent> onEvent, CancellationToken cancel)
        {
            Scripts.Stream("api\\windows\\pair-connection.ps1", PairJson.Parameters(_place, clientAddress, testOnly), delegate(JsonMap item)
            {
                PairEvent ev = PairJson.ReadEvent(item);
                if (ev != null && onEvent != null)
                {
                    onEvent(ev);
                }
            }, cancel);
        }

        public void Diagnose(string file)
        {
            Good(Call(null, CommandRunner.LongSeconds, "--diagnose", "--root", _place.BridgeRoot, "--out", file, "--json"));
        }

        public void CompatReport(string file, string apiVersion, string managerVersion)
        {
            Good(Call(null, CommandRunner.LongSeconds, Arguments.CompatReport(_place.BridgeRoot, file, apiVersion, managerVersion)));
        }
    }
}
