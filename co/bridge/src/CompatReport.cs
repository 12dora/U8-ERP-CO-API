using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 兼容报告的输入。只有 CompatReport 里逐项列出的字段进报告。
    internal sealed class CompatReportInput
    {
        public HostFacts Host;
        // compat/status 的响应体；没给 --root 时为 null。
        public Dictionary<string, object> Compat;
        public string BridgeVersion;
        public string ApiVersion;
        public string ManagerVersion;
        public DateTime GeneratedUtc;
    }

    // --compat-report --out <文件.json> [--root <运行目录>] [--api-version <版本>] [--manager-version <版本>]：
    // 生成公开反馈用的兼容报告。报告只由下面逐项列出的字段组成，不整个拷贝任何对象：
    // 没有账套号、模块选项、计算机名、目录、地址和检查项的说明文字；不连数据库，不登录 U8。
    // 补丁只列名称符合官方写法的条目，其余安装记录只计数。版本号只写数字和点（本项目程序可带 -rc.N），
    // 构建标记不写，不符合写法的写 unrecognized；日期不符合写法时不写。
    internal static class CompatReport
    {
        public const string Mode = "--compat-report";
        public const string ApiFlag = "--api-version";
        public const string ManagerFlag = "--manager-version";
        public const string Format = "u8co-compat-report/1";
        public const int MaxBytes = 60 * 1024;
        public const string Unrecognized = "unrecognized";

        static readonly string[] CheckIds = new string[]
        {
            "windows", "os64", "dotnet", "powershell", "u8_registration", "u8_home", "u8_version", "u8_server",
            "u8_app_service", "license_server", "u8_install_records", "u8_products", "signatures"
        };
        static readonly string[] Statuses = new string[] { "ok", "mismatch", "missing", "unknown" };
        // 超过 MaxBytes 时逐级收紧：每个功能列出的问题行数、列出的补丁数。
        static readonly int[][] Limits = new int[][]
        {
            new int[] { int.MaxValue, 300 }, new int[] { 40, 300 }, new int[] { 20, 200 },
            new int[] { 8, 150 }, new int[] { 2, 100 }, new int[] { 0, 50 }
        };
        // 官方写法：CP-/KB- 补丁（U8 版本、编号、日期、模块）、Windows 的 KB 编号、U8 产品组件 U8ERP-<产品组>-<模块>。
        static readonly Regex PatchName = new Regex(
            @"^(?:(?i:CP|KB)-(?i:U8V)[0-9]{1,2}\.[0-9]{1,2}-[0-9]{4,6}-[0-9]{6}-"
            + @"(?:[A-Z]{2,4}|U8V[0-9]{3}SP[0-9]{1,2}|InterfaceChangeFiles)"
            + @"|KB[0-9]{6,8}"
            + @"|U8ERP-(?:SA|(?:BPM|CRM|CW|ECE|GreenService|HR|MA|OA|PUBLIC|SCM|U8M)-"
            + @"(?:[A-Z][A-Z0-9]{1,3}|COMMON2?|DSaaS|MobileApp|Portal|U8KCSN|WebApiNew|openapix86)))\z");
        // 文件版本和 .NET 版本：1 到 4 段数字。本项目程序的版本：x.y.z 或 x.y.z-rc.N。
        static readonly Regex FileVersion = new Regex(@"^[0-9]{1,5}(?:\.[0-9]{1,6}){0,3}\z");
        static readonly Regex ReleaseVersion = new Regex(@"^[0-9]{1,5}(?:\.[0-9]{1,5}){2}(?:-rc\.[0-9]{1,5})?\z");
        // 私有网段和文档网段：{首段, 次段下限, 次段上限, 第三段（-1 为任意）}。
        static readonly int[][] ReservedNets = new int[][]
        {
            new int[] { 10, 0, 255, -1 }, new int[] { 100, 64, 127, -1 }, new int[] { 127, 0, 255, -1 },
            new int[] { 169, 254, 254, -1 }, new int[] { 172, 16, 31, -1 }, new int[] { 192, 168, 168, -1 },
            new int[] { 192, 0, 0, 2 }, new int[] { 198, 51, 51, 100 }, new int[] { 203, 0, 0, 113 }
        };
        static readonly Regex DateText = new Regex(@"^[0-9]{8}\z");
        static readonly Regex SectionStatus = new Regex(@"^[a-z_]{1,16}\z");

        public static AdminResult Run(BridgeArgs opts)
        {
            string target = Target(opts.Out);
            string text = Render(Collect(opts));
            try
            {
                File.WriteAllText(target, text, new UTF8Encoding(true));
            }
            catch (IOException ex)
            {
                throw new AdminRefusal("write_failed", "兼容报告写入失败（" + ex.GetType().Name + "）");
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["file"] = target;
            return AdminResult.Done(body, "已生成兼容报告 " + target);
        }

        static string Target(string path)
        {
            if (path == null || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                throw new AdminRefusal("bad_request", "--out 必须是以 .json 结尾的文件路径");
            }
            return Path.GetFullPath(path);
        }

        // 给了 --root 时按 config.json 的 u8Home（--u8-home 优先），并做一轮与 --check-compat 相同的探测。
        static CompatReportInput Collect(BridgeArgs opts)
        {
            Dictionary<string, object> config = null;
            if (opts.Root != null)
            {
                AdminRoot.Require(opts);
                config = AdminRoot.TryReadConfig();
            }
            bool homeGiven = opts.U8Home != null || Diagnose.SetHome(config);
            CompatReportInput input = new CompatReportInput();
            input.Host = ProbeHost.Collect(homeGiven);
            input.Compat = opts.Root == null ? null : Probe(config);
            input.BridgeVersion = AppInfo.Release;
            input.ApiVersion = opts.Value(ApiFlag);
            input.ManagerVersion = opts.Value(ManagerFlag);
            input.GeneratedUtc = DateTime.UtcNow;
            return input;
        }

        // 探测出错时报告里没有 compat_sections，其余照常生成。
        static Dictionary<string, object> Probe(Dictionary<string, object> config)
        {
            try
            {
                CompatCli.Probe(false, Diagnose.Vendors(config));
                return CompatState.StatusBody(false);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // 带 BOM 写盘后不超过 MaxBytes 的缩进 JSON。
        internal static string Render(CompatReportInput input)
        {
            string text = null;
            for (int i = 0; i < Limits.Length; i++)
            {
                text = MetaDump.Render(Build(input, Limits[i][0], Limits[i][1]));
                if (Encoding.UTF8.GetByteCount(text) + 3 <= MaxBytes)
                {
                    break;
                }
            }
            return text;
        }

        static Dictionary<string, object> Build(CompatReportInput input, int rows, int patches)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["format"] = Format;
            body["generated_utc"] = input.GeneratedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            body["programs"] = Programs(input);
            body["windows"] = Windows(input.Host);
            body["u8"] = U8(input.Host, patches);
            body["checks"] = Checks(input.Host);
            body["signatures"] = Signatures(input.Host.SigEntries, rows);
            if (input.Compat != null)
            {
                body["compat_sections"] = Sections(input.Compat);
            }
            return body;
        }

        static Dictionary<string, object> Programs(CompatReportInput input)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["bridge"] = Version(ReleaseVersion, input.BridgeVersion);
            map["api"] = Version(ReleaseVersion, input.ApiVersion);
            map["manager"] = Version(ReleaseVersion, input.ManagerVersion);
            return map;
        }

        // 没有值为 null；+ 之后的构建标记去掉；写法不对或是内网、文档网段的 IPv4 地址为 unrecognized。
        static string Version(Regex shape, string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            int plus = text.IndexOf('+');
            string number = plus < 0 ? text : text.Substring(0, plus);
            return shape.IsMatch(number) && !ReservedAddress(number) ? number : Unrecognized;
        }

        static bool ReservedAddress(string number)
        {
            string[] parts = number.Split('.');
            if (parts.Length != 4)
            {
                return false;
            }
            byte[] octets = new byte[4];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out octets[i]))
                {
                    return false;
                }
            }
            return Array.Exists(ReservedNets, delegate(int[] net) { return InNet(octets, net); });
        }

        static bool InNet(byte[] octets, int[] net)
        {
            return octets[0] == net[0] && octets[1] >= net[1] && octets[1] <= net[2] && (net[3] < 0 || octets[2] == net[3]);
        }

        static string Only(Regex shape, string text)
        {
            return text != null && shape.IsMatch(text) ? text : null;
        }

        static Dictionary<string, object> Windows(HostFacts facts)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["version"] = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", facts.Major, facts.Minor, facts.Build);
            map["os64"] = facts.Os64;
            map["dotnet_release"] = facts.DotNetRelease;
            map["powershell"] = Version(FileVersion, facts.PowerShell);
            return map;
        }

        static Dictionary<string, object> U8(HostFacts facts, int limit)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["version"] = facts.U8Home == null ? null : U8Version.Recognize(facts.LoginFileVersion, facts.Products);
            map["login_file_version"] = Version(FileVersion, facts.LoginFileVersion);
            map["home_found"] = facts.U8Home != null;
            map["app_server_local"] = facts.U8Server != null;
            int others;
            List<object> all = Patches(facts.Products, out others);
            if (others > 0)
            {
                map["other_patches"] = others;
            }
            if (all.Count > limit)
            {
                map["patches_omitted"] = all.Count - limit;
                all.RemoveRange(limit, all.Count - limit);
            }
            map["patches"] = all;
            return map;
        }

        // 名称符合官方写法的安装记录，按名称排序；others 是其余记录的条数。
        static List<object> Patches(List<object> products, out int others)
        {
            others = 0;
            SortedDictionary<string, object> found = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (object row in products)
            {
                string name = Only(PatchName, CompatPatches.Text(row, "name"));
                if (name == null)
                {
                    others++;
                    continue;
                }
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["name"] = name;
                item["version"] = Version(FileVersion, CompatPatches.Text(row, "version"));
                item["installed"] = Only(DateText, CompatPatches.Text(row, "installed"));
                found[name] = item;
            }
            return new List<object>(found.Values);
        }

        // 检查项只给 id 和 state：说明文字里有目录、计算机名和服务名。
        static List<object> Checks(HostFacts facts)
        {
            List<object> list = new List<object>();
            foreach (object row in ProbeJudge.Checks(facts))
            {
                Dictionary<string, object> check = (Dictionary<string, object>)row;
                string id = (string)check["id"];
                if (Array.IndexOf(CheckIds, id) < 0)
                {
                    continue;
                }
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["id"] = id;
                item["state"] = (string)check["state"];
                list.Add(item);
            }
            return list;
        }

        // 通过的行只按功能计数，其余逐行列出。entries 为 null 表示自检没有得出结果。
        static Dictionary<string, object> Signatures(List<SigEntry> entries, int rows)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            List<SigEntry> all = entries ?? new List<SigEntry>();
            map["summary"] = entries == null ? "unknown" : SigReport.Summary(all);
            Dictionary<string, object> counts = new Dictionary<string, object>();
            foreach (string status in Statuses)
            {
                counts[status] = all.FindAll(delegate(SigEntry e) { return e.Status == status; }).Count;
            }
            map["counts"] = counts;
            List<object> features = new List<object>();
            SortedDictionary<string, string> byFeature = new SortedDictionary<string, string>(
                SigReport.FeatureStatus(all), StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in byFeature)
            {
                string feature = pair.Key;
                features.Add(Feature(feature, pair.Value, all.FindAll(delegate(SigEntry e) { return e.Need.Feature == feature; }), rows));
            }
            map["features"] = features;
            return map;
        }

        static Dictionary<string, object> Feature(string feature, string status, List<SigEntry> entries, int rows)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["feature"] = feature;
            map["title"] = SigTitles.Of(feature);
            map["status"] = status;
            List<SigEntry> bad = entries.FindAll(delegate(SigEntry e) { return e.Status != "ok"; });
            map["ok"] = entries.Count - bad.Count;
            List<object> problems = new List<object>();
            for (int i = 0; i < bad.Count && i < rows; i++)
            {
                problems.Add(Problem(bad[i]));
            }
            if (problems.Count > 0)
            {
                map["problems"] = problems;
            }
            if (bad.Count > problems.Count)
            {
                map["problems_omitted"] = bad.Count - problems.Count;
            }
            return map;
        }

        // 组件、成员和说明都出自签名表与自检的固定文字。
        static Dictionary<string, object> Problem(SigEntry entry)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["progid"] = entry.Need.ProgId;
            row["status"] = entry.Status;
            if (!string.IsNullOrEmpty(entry.Need.Member))
            {
                row["member"] = entry.Need.Member;
                row["invoke"] = entry.Need.Invoke;
                row["args"] = entry.Need.ArgCount;
            }
            if (!string.IsNullOrEmpty(entry.Detail))
            {
                row["detail"] = entry.Detail;
            }
            if (!string.IsNullOrEmpty(entry.Note))
            {
                row["note"] = entry.Note;
            }
            return row;
        }

        // 服务器侧各节只给状态和条数；基线备注、账套库、差异内容和出错说明都不取。
        static List<object> Sections(Dictionary<string, object> status)
        {
            List<object> list = new List<object>();
            object raw;
            List<object> sections = status.TryGetValue("sections", out raw) ? raw as List<object> : null;
            foreach (object row in sections ?? new List<object>())
            {
                Dictionary<string, object> from = (Dictionary<string, object>)row;
                string name = from["name"] as string;
                if (Array.IndexOf(CompatSections.Names, name) < 0)
                {
                    continue;
                }
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["name"] = name;
                item["status"] = Only(SectionStatus, from["status"] as string);
                item["items"] = Convert.ToInt32(from["items"], CultureInfo.InvariantCulture);
                item["changes"] = Convert.ToInt32(from["changes"], CultureInfo.InvariantCulture);
                list.Add(item);
            }
            return list;
        }
    }
}
