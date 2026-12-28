using System.Collections.Generic;
using System.Globalization;

namespace U8CoManager
{
    /// <summary>把界面上的填写转成命令参数，纯函数。取值是否正确由命令判断。</summary>
    public static class Arguments
    {
        const string EmptyList = "none";

        /// <summary>主机探测；桥的 config.json 写了 u8Home 时按它查找 U8。</summary>
        public static string[] ProbeHost(string config)
        {
            JsonMap map = JsonMap.Parse(config);
            string home = map == null ? null : map.Text("u8Home");
            return string.IsNullOrEmpty(home) ? new[] { "--probe-host", "--json" } : new[] { "--probe-host", "--u8-home", home, "--json" };
        }

        /// <summary>桥的 --compat-report；没有的版本号不带开关。</summary>
        public static string[] CompatReport(string root, string file, string apiVersion, string managerVersion)
        {
            List<string> args = new List<string> { "--compat-report", "--root", root, "--out", file };
            if (!string.IsNullOrEmpty(apiVersion))
            {
                args.Add("--api-version");
                args.Add(apiVersion);
            }
            if (!string.IsNullOrEmpty(managerVersion))
            {
                args.Add("--manager-version");
                args.Add(managerVersion);
            }
            args.Add("--json");
            return args.ToArray();
        }

        public static List<string> CreateKey(KeyRequest request)
        {
            List<string> args = new List<string> { "keys", "create", "--json", "--name=" + (request.Name ?? "").Trim() };
            args.Add("--accounts=" + (Texts.CommaList(request.Accounts) ?? ""));
            Switch(args, request.Read, "--read");
            Switch(args, request.Write, "--write");
            Switch(args, request.Mgmt, "--mgmt");
            Switch(args, request.Stats, "--stats");
            Switch(args, request.PermEvaluate, "--perm-evaluate");
            Switch(args, request.AccountOps, "--account-ops");
            Switch(args, request.OnBehalf, "--on-behalf-header");
            Value(args, "--allow-operators=", Texts.CommaList(request.Operators));
            Value(args, "--allow-ips=", Texts.CommaList(request.Clients));
            Value(args, "--expires-days=", Number(request.Days));
            return args;
        }

        public static List<string> RotateKey(RotateRequest request)
        {
            List<string> args = new List<string> { "keys", "rotate", request.Id, "--json" };
            Value(args, "--old-valid-hours=", Number(request.OldHours));
            if (request.HadExpiry)
            {
                Value(args, "--expires-days=", Number(request.Days));
                Switch(args, request.Days == null, "--no-expiry");
            }
            return args;
        }

        /// <summary>set-access.ps1 的参数：只写有改动的部分。</summary>
        public static List<string> SaveAccess(Installation place, AccessSettings before, AccessSettings after)
        {
            List<string> args = Places(place);
            List<string> readOnly = Accounts(after, true);
            Changed(args, "-Accounts", Accounts(before, false), Accounts(after, false));
            Changed(args, "-ReadOnlyAccounts", Accounts(before, true), readOnly);
            string[] writable = AccessDiff.MadeWritable(before, after);
            if (writable.Length > 0)
            {
                args.Add("-MakeWritable");
                args.Add(string.Join(",", writable));
            }
            Changed(args, "-BridgeClients", before.BridgeClients, after.BridgeClients);
            if (before.WritePermission != after.WritePermission)
            {
                args.Add("-WritePermission");
                args.Add(after.WritePermission);
            }
            if (before.Network != after.Network)
            {
                args.Add("-ListenScope");
                args.Add(after.Network ? "Network" : "Local");
            }
            if (after.Network)
            {
                Changed(args, "-ApiClients", before.ApiClients, after.ApiClients);
            }
            args.Add("-Json");
            return args;
        }

        /// <summary>脚本用的运行目录和服务名。没有安装的一侧写 none，脚本不到缺省目录查找。</summary>
        public static List<string> Places(Installation place)
        {
            List<string> args = new List<string>();
            args.AddRange(place.HasBridge ? new string[] { "-BridgeRoot", place.BridgeRoot, "-BridgeServiceName", place.BridgeService } : new string[] { "-BridgeRoot", "none" });
            args.AddRange(place.HasApi ? new string[] { "-Root", place.ApiRoot, "-ServiceName", place.ApiService } : new string[] { "-Root", "none" });
            return args;
        }

        /// <summary>更换密钥、备份和恢复另外涉及事件推送服务。</summary>
        static List<string> AllPlaces(Installation place)
        {
            List<string> args = Places(place);
            args.AddRange(place.HasEvents ? new string[] { "-EventsRoot", place.EventsRoot, "-EventsServiceName", place.EventsService } : new string[] { "-EventsRoot", "none" });
            return args;
        }

        /// <summary>更换连接密钥：本机的各个服务一次换好，事件推送服务由脚本判断是否一起换。</summary>
        public static List<string> RotateSecret(Installation place)
        {
            List<string> args = new List<string> { "-Target", place.HasApi ? "Both" : "Bridge" };
            args.AddRange(AllPlaces(place));
            args.Add("-Json");
            return args;
        }

        /// <summary>备份和恢复脚本的参数，密码从标准输入读。</summary>
        public static List<string> WithPassword(Installation place, params string[] first)
        {
            List<string> args = new List<string>(first) { "-PasswordFile", "-", "-Json" };
            args.AddRange(AllPlaces(place));
            return args;
        }

        /// <summary>restore-config.ps1 的参数。inspect 只查看，与恢复用同一套设置，列出的放宽项才对得上。</summary>
        public static List<string> Restore(Installation place, RestoreRequest request, bool inspect)
        {
            List<string> args = WithPassword(place, "-In", request.File);
            Switch(args, inspect, "-Inspect");
            Switch(args, request.KeepMachineSettings, "-KeepMachineSettings");
            Switch(args, request.ConfirmWidening && !inspect, "-ConfirmWidening");
            return args;
        }

        /// <summary>set-policy.ps1 的参数。action 为 -Policy、-Undo 等开关及其值；revision 为 null 时不核对版本。</summary>
        public static List<string> SetPolicy(Installation place, IEnumerable<string> action, string revision, IList<string> confirmed)
        {
            // Windows 命令行至多 32767 个字符，给目录和其他参数留出余量。
            const int LongestConfirm = 24000;
            List<string> args = new List<string>(action);
            string ids = string.Join(",", confirmed);
            if (ids.Length > LongestConfirm)
            {
                throw new ToolException("单次放宽项过多，请分批保存。");
            }
            if (ids.Length > 0)
            {
                args.AddRange(new string[] { "-Confirm", ids });
            }
            if (!string.IsNullOrEmpty(revision))
            {
                args.AddRange(new string[] { "-Expect", revision });
            }
            args.AddRange(Places(place));
            args.Add("-Json");
            return args;
        }

        /// <summary>u8co-bridge.exe --database 的参数。</summary>
        public static List<string> Database(Installation place, string action)
        {
            return new List<string> { "--database", action, "--root", place.BridgeRoot, "--json" };
        }

        /// <summary>set 和 clear 的参数。revision 为 null 时不核对版本。</summary>
        public static List<string> ChangeDatabase(Installation place, string action, string revision, bool force)
        {
            List<string> args = Database(place, action);
            if (!string.IsNullOrEmpty(revision))
            {
                args.AddRange(new string[] { "--expect", revision });
            }
            Switch(args, force, "--force");
            return args;
        }

        public static List<string> GrantScript(Installation place, string user)
        {
            List<string> args = Database(place, "script");
            string name = (user ?? "").Trim();
            if (name.Length > 0)
            {
                args.AddRange(new string[] { "--user", name });
            }
            return args;
        }

        /// <summary>u8co-bridge.exe --app-server 的参数。</summary>
        public static List<string> AppServer(Installation place, string action)
        {
            return new List<string> { "--app-server", action, "--root", place.BridgeRoot, "--json" };
        }

        /// <summary>--app-server set 的参数。revision 为 null 时不核对版本。</summary>
        public static List<string> SetAppServer(Installation place, string revision)
        {
            List<string> args = AppServer(place, "set");
            if (!string.IsNullOrEmpty(revision))
            {
                args.AddRange(new string[] { "--expect", revision });
            }
            return args;
        }

        static List<string> Accounts(AccessSettings settings, bool readOnlyOnly)
        {
            List<string> found = new List<string>();
            foreach (AccountAccess item in settings.Accounts)
            {
                if (item.ReadOnly || !readOnlyOnly)
                {
                    found.Add(item.Account);
                }
            }
            return found;
        }

        static void Changed(List<string> args, string name, List<string> before, List<string> after)
        {
            if (new HashSet<string>(before).SetEquals(after))
            {
                return;
            }
            args.Add(name);
            args.Add(after.Count == 0 ? EmptyList : string.Join(",", after.ToArray()));
        }

        static void Switch(List<string> args, bool on, string name)
        {
            if (on)
            {
                args.Add(name);
            }
        }

        static void Value(List<string> args, string name, string value)
        {
            if (value != null)
            {
                args.Add(name + value);
            }
        }

        static string Number(int? value)
        {
            return value == null ? null : value.Value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
