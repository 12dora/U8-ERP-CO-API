using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8CoManager
{
    /// <summary>U8 连接服务的审计日志里，一个来源地址最近 24 小时的情况。时间为 UTC，没有为 null。</summary>
    public sealed class PeerInfo
    {
        public string Address { get; set; }

        /// <summary>地址属于本机。</summary>
        public bool Local { get; set; }

        public bool Allowed { get; set; }
        public DateTime? Contact { get; set; }
        public DateTime? Accepted { get; set; }

        /// <summary>最近一次定时检查；只有 API 服务的缺省连接有。</summary>
        public DateTime? Probe { get; set; }

        /// <summary>程序名和版本，如 u8co-api/0.2.0。</summary>
        public string Client { get; set; }

        /// <summary>最近一次没有通过检查的原因：address、signature、clock、replay。</summary>
        public string Problem { get; set; }

        public DateTime? ProblemTime { get; set; }

        /// <summary>对方时间减本机时间（秒）。</summary>
        public int? Skew { get; set; }
    }

    public sealed class PeerReport
    {
        public DateTime Now { get; set; }
        public IList<PeerInfo> Peers { get; set; }
    }

    /// <summary>API 服务报告的、与 U8 连接服务的连接。</summary>
    public sealed class BridgeLink
    {
        /// <summary>false 表示 API 服务没有应答，其余内容无意义。</summary>
        public bool Answered { get; set; }

        public string State { get; set; }
        public DateTime? Checked { get; set; }
    }

    /// <summary>概览页「连接」的一行。</summary>
    public sealed class ConnectionRow
    {
        public ConnectionRow(string name, Level level, string state, string detail, string advice)
        {
            Name = name;
            Level = level;
            StateText = state;
            Text = string.IsNullOrEmpty(advice) ? detail : string.IsNullOrEmpty(detail) ? advice : detail + "\n" + advice;
        }

        public string Name { get; private set; }
        public Level Level { get; private set; }
        public string StateText { get; private set; }

        /// <summary>版本和最近连接的时间；需要处理时另起一行说明怎么做。</summary>
        public string Text { get; private set; }
    }

    /// <summary>把连接记录换成状态和处理办法，纯函数。</summary>
    public static class Connections
    {
        // API 服务每 30 秒检查一次连接，两分钟内有通过的请求就是正常。
        static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);
        const string ApiClient = "u8co-api/";

        public static PeerReport Read(JsonMap map, DateTime now, ICollection<string> local)
        {
            List<PeerInfo> peers = new List<PeerInfo>();
            foreach (JsonMap item in map.Maps("peers"))
            {
                JsonMap problem = item.Map("problem");
                PeerInfo peer = new PeerInfo
                {
                    Address = item.Text("address"), Allowed = item.Flag("allowed"), Client = item.Text("client"),
                    Contact = item.Time("last_contact"), Accepted = item.Time("last_accepted"), Probe = item.Time("last_probe")
                };
                peer.Local = local.Contains(peer.Address);
                if (problem != null)
                {
                    int skew;
                    peer.Problem = problem.Text("kind");
                    peer.ProblemTime = problem.Time("time");
                    peer.Skew = int.TryParse(problem.Text("skew"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out skew) ? skew : (int?)null;
                }
                peers.Add(peer);
            }
            return new PeerReport { Now = now, Peers = peers };
        }

        /// <summary>/healthz 的应答；没有应答时 map 为 null。</summary>
        public static BridgeLink Link(JsonMap map)
        {
            return map == null ? new BridgeLink()
                : new BridgeLink { Answered = true, State = map.Flag("configured") ? map.Text("bridge") : null, Checked = map.Time("bridge_checked_at") };
        }

        /// <summary>某台计算机的连接状态；不在报告中时返回 null。</summary>
        public static ConnectionRow ForClient(PeerReport report, string address)
        {
            return ForClient(report, address, null);
        }

        /// <summary>某台计算机的连接状态；指定 probeAfter 时，须在该时间之后收到 API 服务的正常定时检查才视为正常。</summary>
        public static ConnectionRow ForClient(PeerReport report, string address, DateTime? probeAfter)
        {
            PeerInfo peer = Find(report, address);
            if (peer == null)
            {
                return null;
            }
            ConnectionRow row = Row(peer, report.Now);
            if (probeAfter == null || row.Level != Level.Good)
            {
                return row;
            }
            return HasFreshProbe(peer, probeAfter.Value) ? row : Refused(peer, row.Name, Detail(peer));
        }

        static PeerInfo Find(PeerReport report, string address)
        {
            if (report == null || report.Peers == null || string.IsNullOrEmpty(address))
            {
                return null;
            }
            foreach (PeerInfo peer in report.Peers)
            {
                if (string.Equals(peer.Address, address, StringComparison.OrdinalIgnoreCase))
                {
                    return peer;
                }
            }
            return null;
        }

        // 定时检查的时间不表示是否通过：同一时间或之后有被拒绝的请求时，不能据此判断连接正常。
        static bool HasFreshProbe(PeerInfo peer, DateTime after)
        {
            return peer.Probe != null && peer.Probe.Value > after
                && peer.Accepted != null && peer.Accepted.Value >= peer.Probe.Value
                && (peer.ProblemTime == null || peer.ProblemTime.Value < peer.Probe.Value);
        }

        /// <summary>每台计算机一行，本机的多个地址合成一行。本机没有 API 服务、也没有程序连接过时不列本机。</summary>
        public static List<ConnectionRow> Rows(PeerReport report, bool hasApi)
        {
            List<ConnectionRow> rows = new List<ConnectionRow>();
            PeerInfo own = null;
            foreach (PeerInfo peer in report.Peers)
            {
                if (peer.Local)
                {
                    own = own == null || Later(peer, own) ? peer : own;
                }
                else
                {
                    rows.Add(Row(peer, report.Now));
                }
            }
            if (own != null && (hasApi || own.Accepted != null || own.Problem != null))
            {
                rows.Insert(0, Row(own, report.Now));
            }
            return rows;
        }

        static bool Later(PeerInfo a, PeerInfo b)
        {
            DateTime? first = Latest(a);
            DateTime? second = Latest(b);
            return first != null && (second == null || first > second);
        }

        // 通过和没通过检查的请求里较近的一次；都没有时看健康检查。
        static DateTime? Latest(PeerInfo peer)
        {
            if (peer.Accepted == null || peer.ProblemTime == null)
            {
                return peer.Accepted ?? peer.ProblemTime ?? peer.Contact;
            }
            return peer.Accepted > peer.ProblemTime ? peer.Accepted : peer.ProblemTime;
        }

        static ConnectionRow Row(PeerInfo peer, DateTime now)
        {
            string name = peer.Local ? "本机" : peer.Address;
            string detail = Detail(peer);
            if (!peer.Allowed)
            {
                return new ConnectionRow(name, Level.Bad, "不在允许名单", detail, "如需允许访问，请在「账套与访问」中添加该计算机。");
            }
            if (peer.Accepted != null && now - peer.Accepted <= Fresh)
            {
                return new ConnectionRow(name, Level.Good, "正常", detail, null);
            }
            return Refused(peer, name, detail) ?? Quiet(peer, name, detail);
        }

        // 最近一次检查没有通过。重复的随机数不影响之后的请求，不作为状态。
        static ConnectionRow Refused(PeerInfo peer, string name, string detail)
        {
            if (peer.ProblemTime == null || (peer.Accepted != null && peer.Accepted >= peer.ProblemTime))
            {
                return null;
            }
            switch (peer.Problem)
            {
                case "signature":
                    return new ConnectionRow(name, Level.Bad, "连接密钥不一致", detail, peer.Local
                        ? "请在「诊断」页更换连接密钥，本机的两个服务将同步使用新密钥。"
                        : "请在「账套与访问」中重新连接 Linux 主机，或重新导出连接文件并在目标计算机上导入。");
                case "clock":
                    return new ConnectionRow(name, Level.Bad, "时间偏差 " + Math.Abs(peer.Skew ?? 0) + " 秒", detail,
                        "请校对双方计算机的系统时间，偏差超过 120 秒的请求将被拒绝。");
                case "address":
                    return new ConnectionRow(name, Level.Bad, "不在允许名单", detail, "允许名单中已包含该计算机，重新启动 U8 连接服务后生效。");
                default:
                    return null;
            }
        }

        static ConnectionRow Quiet(PeerInfo peer, string name, string detail)
        {
            if (peer.Contact == null)
            {
                return new ConnectionRow(name, Level.Warn, "未连接过", detail, peer.Local
                    ? "最近 24 小时未收到请求。请检查本机 API 服务运行状态及连接地址、端口配置。"
                    : "最近 24 小时未收到请求。请检查对应计算机的连接地址、端口配置及本机防火墙。");
            }
            if (peer.Accepted == null)
            {
                return new ConnectionRow(name, Level.Neutral, "无调用", detail, "仅收到健康检查。若对应计算机上的 API 服务版本较旧，升级后可显示准确状态。");
            }
            // 直接调用的程序和按账套分流过来的 API 服务没有定时检查，长时间没有请求也不是故障。
            if (peer.Probe == null)
            {
                return new ConnectionRow(name, Level.Neutral, "最近调用 " + Local(peer.Accepted.Value, "MM-dd HH:mm"), detail, "仅在调用接口时连接，无需处理。");
            }
            return new ConnectionRow(name, Level.Bad, "已断开", detail, peer.Local
                ? "请检查本机 API 服务运行状态及连接地址、端口配置。"
                : "请检查对应计算机上的 API 服务运行状态、连接地址、端口配置及本机防火墙。");
        }

        static bool IsApi(PeerInfo peer)
        {
            return (peer.Client ?? "").StartsWith(ApiClient, StringComparison.Ordinal);
        }

        static string Detail(PeerInfo peer)
        {
            List<string> parts = new List<string>();
            if (IsApi(peer))
            {
                parts.Add("API 服务 " + peer.Client.Substring(ApiClient.Length));
            }
            else if (!string.IsNullOrEmpty(peer.Client))
            {
                parts.Add(peer.Client);
            }
            if (peer.Contact != null)
            {
                parts.Add("最近连接 " + Local(peer.Contact.Value, "yyyy-MM-dd HH:mm:ss"));
            }
            return string.Join("，", parts.ToArray());
        }

        static string Local(DateTime utc, string format)
        {
            return utc.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);
        }

        /// <summary>只装了 API 服务时的一行；API 服务没有应答时为 null。</summary>
        public static ConnectionRow Row(BridgeLink link)
        {
            const string Name = "U8 连接服务";
            string detail = link.Checked == null ? null : "最近检查 " + Local(link.Checked.Value, "yyyy-MM-dd HH:mm:ss");
            if (!link.Answered)
            {
                return null;
            }
            switch (link.State)
            {
                case "ok":
                    return new ConnectionRow(Name, Level.Good, "正常", detail, null);
                case "refused":
                    return new ConnectionRow(Name, Level.Bad, "拒绝连接", detail,
                        "本机不在允许名单、连接密钥不一致或时间偏差过大。请在安装了 U8 连接服务的计算机上打开本工具，在概览页查看具体原因。");
                case "unhealthy":
                    return new ConnectionRow(Name, Level.Warn, "运行异常", detail, "请在安装了 U8 连接服务的计算机上打开本工具，查看服务状态与近期错误。");
                case "unreachable":
                    return new ConnectionRow(Name, Level.Bad, "已断开", detail, "请检查 U8 连接服务运行状态、连接地址、端口配置及对应计算机的防火墙。");
                case "pending":
                    return new ConnectionRow(Name, Level.Neutral, "正在检查", detail, "API 服务刚启动，稍后自动更新。");
                default:
                    return new ConnectionRow(Name, Level.Bad, "未配置", detail, "无可用的连接地址或连接密钥，请重新导入连接文件。");
            }
        }
    }
}
