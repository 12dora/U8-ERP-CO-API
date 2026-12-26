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
                return new ConnectionRow(name, Level.Bad, "不在允许名单", detail, "需要允许访问时，在「账套与访问」中添加这台计算机。");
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
                        ? "在「诊断」中更换连接密钥，本机的两个服务会同时使用新密钥。"
                        : "在「账套与访问」重新导出连接文件，到这台计算机上导入。");
                case "clock":
                    return new ConnectionRow(name, Level.Bad, "时间相差 " + Math.Abs(peer.Skew ?? 0) + " 秒", detail,
                        "校对两台计算机的时间，相差超过 120 秒的请求会被拒绝。");
                case "address":
                    return new ConnectionRow(name, Level.Bad, "不在允许名单", detail, "名单中已有这台计算机，重新启动 U8 连接服务后生效。");
                default:
                    return null;
            }
        }

        static ConnectionRow Quiet(PeerInfo peer, string name, string detail)
        {
            if (peer.Contact == null)
            {
                return new ConnectionRow(name, Level.Warn, "未连接过", detail, peer.Local
                    ? "最近 24 小时没有收到请求。检查本机 API 服务是否在运行，以及它使用的连接地址和端口。"
                    : "最近 24 小时没有收到请求。检查那台计算机上设置的连接地址和端口，以及本机的防火墙。");
            }
            if (peer.Accepted == null)
            {
                return new ConnectionRow(name, Level.Neutral, "没有调用", detail, "只收到健康检查。那台计算机上的 API 服务是较早的版本时，升级后显示准确的状态。");
            }
            // 直接调用的程序和按账套分流过来的 API 服务没有定时检查，长时间没有请求也不是故障。
            if (peer.Probe == null)
            {
                return new ConnectionRow(name, Level.Neutral, "最近调用 " + Local(peer.Accepted.Value, "MM-dd HH:mm"), detail, "只在调用接口时连接，不需要处理。");
            }
            return new ConnectionRow(name, Level.Bad, "已断开", detail, peer.Local
                ? "检查本机 API 服务是否在运行，以及它使用的连接地址和端口。"
                : "检查那台计算机上的 API 服务是否在运行、连接地址和端口是否正确，以及本机的防火墙。");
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
                        "本机不在允许名单、连接密钥不一致或时间相差过大。在装有 U8 连接服务的计算机上打开本工具，概览页列出具体原因。");
                case "unhealthy":
                    return new ConnectionRow(Name, Level.Warn, "运行异常", detail, "在装有 U8 连接服务的计算机上打开本工具，查看服务状态和最近的错误。");
                case "unreachable":
                    return new ConnectionRow(Name, Level.Bad, "已断开", detail, "检查 U8 连接服务是否在运行、连接地址和端口是否正确，以及那台计算机的防火墙。");
                case "pending":
                    return new ConnectionRow(Name, Level.Neutral, "正在检查", detail, "API 服务刚启动，稍后自动更新。");
                default:
                    return new ConnectionRow(Name, Level.Bad, "未设置", detail, "没有可用的连接地址或连接密钥，请重新导入连接文件。");
            }
        }
    }
}
