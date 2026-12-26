using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8CoManager
{
    /// <summary>备份文件的内容，恢复前显示。</summary>
    public sealed class BackupInfo
    {
        public BackupInfo()
        {
            Lines = new List<KeyValuePair<string, string>>();
            Differences = new string[0];
            Widening = new string[0];
        }

        public List<KeyValuePair<string, string>> Lines { get; private set; }

        /// <summary>随计算机而变的设置里，备份与本机不同的。</summary>
        public string[] Differences { get; set; }

        public bool HasDifferences
        {
            get { return Differences.Length > 0; }
        }

        /// <summary>恢复后比现在放宽的限制，每项一句话。</summary>
        public string[] Widening { get; set; }

        public bool HasWidening
        {
            get { return Widening.Length > 0; }
        }
    }

    public sealed class RestoreRequest
    {
        public string File { get; set; }
        public string Password { get; set; }

        /// <summary>保留本机的服务地址、端口和 U8 位置。</summary>
        public bool KeepMachineSettings { get; set; }

        /// <summary>已逐项核对并同意放宽的限制。</summary>
        public bool ConfirmWidening { get; set; }
    }

    public interface IMaintenance
    {
        /// <summary>服务日志的文件夹：依次取 U8 连接服务、API 服务、事件推送服务中第一个装有的。</summary>
        string LogFolder();

        IList<CheckItem> CheckChanges();

        /// <summary>把 U8 现在的状态作为以后比较的依据。</summary>
        void AcceptChanges(string note);

        ScriptResult RotateSecret();
        void Backup(string file, string password);

        /// <summary>备份的内容，以及按这个请求恢复时会放宽的限制。</summary>
        BackupInfo Inspect(RestoreRequest request);

        ScriptResult Restore(RestoreRequest request);
    }

    /// <summary>变更检查和备份内容的说明文字，纯函数。</summary>
    public static class MaintenanceJson
    {
        static readonly Dictionary<string, string> Scopes = new Dictionary<string, string>
        {
            { "signatures", "组件接口" }, { "components", "U8 组件" }, { "assemblies", "U8 程序文件" }, { "eai", "EAI 文件" }, { "patches", "U8 补丁" }
        };

        // 随计算机而变的设置。
        static readonly Dictionary<string, string> Settings = new Dictionary<string, string>
        {
            { "u8Server", "U8 应用服务器" }, { "u8Home", "U8 安装目录" }, { "listenPrefix", "U8 连接服务地址" },
            { "U8CO_API_HOST", "API 服务监听地址" }, { "U8CO_API_PORT", "API 服务端口" }, { "U8CO_BRIDGE_URL", "API 服务连接的地址" },
            { "bridge.base_url", "事件推送服务连接的地址" }, { "health.listen", "事件推送服务状态地址" }
        };

        // 按这个顺序取第一处不同来说明。
        static readonly string[,] Facts = new string[,]
        {
            { "file_version", "文件版本" }, { "version", "版本" }, { "date", "安装日期" }, { "path", "文件位置" }, { "size", "文件大小" }
        };

        /// <summary>--check-compat 的结果：每处不同一条；没有不同时一条总的说明。</summary>
        public static List<CheckItem> Changes(JsonMap map)
        {
            List<CheckItem> items = new List<CheckItem>();
            string summary = map.Text("summary");
            if (summary == "no_baseline")
            {
                items.Add(new CheckItem("比较依据", Level.Warn, "还没有接受过 U8 的状态。确认接口工作正常后，接受当前状态作为以后比较的依据。"));
            }
            foreach (JsonMap change in map.Maps("changes"))
            {
                items.Add(new CheckItem(Scope(change.Text("scope")), Level.Warn, Change(change)));
            }
            foreach (JsonMap section in map.Maps("sections"))
            {
                if (section.Text("error") != null)
                {
                    items.Add(new CheckItem(Scope(section.Text("name")), Level.Bad, "没有检查成功：" + section.Text("error")));
                }
            }
            if (map.Flag("changes_truncated"))
            {
                items.Add(new CheckItem("其他", Level.Warn, "变化较多，只列出一部分。"));
            }
            if (items.Count == 0)
            {
                items.Add(summary == "ok" ? new CheckItem("U8 环境", Level.Good, "与" + Accepted(map.Map("baseline")) + "接受的状态一致")
                    : new CheckItem("U8 环境", Level.Warn, "没有得到检查结果，请稍后重试。"));
            }
            return items;
        }

        static string Accepted(JsonMap baseline)
        {
            DateTime? time = baseline == null ? null : baseline.Time("accepted_at");
            return time == null ? "上次" : " " + time.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " ";
        }

        static string Scope(string scope)
        {
            string name;
            return Scopes.TryGetValue(scope ?? "", out name) ? name : (scope ?? "").StartsWith("db:", StringComparison.Ordinal) ? "数据库结构" : scope;
        }

        static string Change(JsonMap change)
        {
            JsonMap before = change.Map("before");
            JsonMap after = change.Map("after");
            string name = change.Text("key");
            if (change.Text("scope") == "patches")
            {
                name = Name(after) ?? Name(before) ?? name;
            }
            switch (change.Text("change"))
            {
                case "added":
                    return name + "：新增" + Version(after);
                case "removed":
                    return name + "：已不存在" + Version(before);
                default:
                    return name + "：" + (Fact(before, after) ?? "内容已变化");
            }
        }

        static string Name(JsonMap facts)
        {
            return facts == null ? null : facts.Text("name");
        }

        static string Version(JsonMap facts)
        {
            string version = facts == null ? null : facts.Text("version") ?? facts.Text("file_version");
            return string.IsNullOrEmpty(version) ? "" : "（版本 " + version + "）";
        }

        static string Fact(JsonMap before, JsonMap after)
        {
            for (int i = 0; before != null && after != null && i < Facts.GetLength(0); i++)
            {
                string was = before.Text(Facts[i, 0]);
                string now = after.Text(Facts[i, 0]);
                if (was != now && !string.IsNullOrEmpty(was) && !string.IsNullOrEmpty(now))
                {
                    return Facts[i, 1] + "由 " + was + " 变为 " + now;
                }
            }
            return null;
        }

        /// <summary>restore-config.ps1 -Inspect 的结果。</summary>
        public static BackupInfo Backup(JsonMap map)
        {
            JsonMap backup = map.Map("backup") ?? map;
            BackupInfo info = new BackupInfo();
            DateTime? time = backup.Time("created_at");
            Line(info, "备份时间", time == null ? null : time.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            Line(info, "来源计算机", backup.Text("computer"));
            List<string> parts = new List<string>();
            int files = 0;
            foreach (JsonMap part in backup.Maps("parts"))
            {
                string version = part.Text("version");
                parts.Add(Texts.Service(Part(part.Text("name"))) + (version == null ? "" : " " + version));
                files += (part.List("files") ?? new string[0]).Length;
            }
            Line(info, "内容", string.Join(Texts.Separator, parts.ToArray()) + "，共 " + files + " 个配置文件");
            info.Differences = map.Maps("differences").ConvertAll<string>(Difference).ToArray();
            info.Widening = map.List("widening") ?? info.Widening;
            return info;
        }

        static ServiceKind Part(string name)
        {
            return name == "api" ? ServiceKind.Api : name == "events" ? ServiceKind.Events : ServiceKind.Bridge;
        }

        static void Line(BackupInfo info, string name, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                info.Lines.Add(new KeyValuePair<string, string>(name, value));
            }
        }

        static string Difference(JsonMap map)
        {
            string name;
            string key = map.Text("name") ?? "";
            return (Settings.TryGetValue(key, out name) ? name : key) + "：备份为 " + (string.IsNullOrEmpty(map.Text("backup")) ? "空" : map.Text("backup"))
                + "，本机为 " + map.Text("present");
        }
    }
}
