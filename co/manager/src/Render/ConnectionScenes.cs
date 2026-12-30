using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>概览页「连接」一段的各种情形。</summary>
    public static class ConnectionScenes
    {
        public static void Add(List<Scene> list)
        {
            Scenes.Add<OverviewViewModel>(list, "connections-good", new Sample { Remote = "good" }, null);
            Scenes.Add<OverviewViewModel>(list, "connections-mixed", new Sample { Remote = "mixed", Api = false, Events = false }, null);
            Scenes.AddBottom<OverviewViewModel>(list, "connections-mixed-bottom", new Sample { Remote = "mixed", Api = false, Events = false, Empty = true });
            Scenes.Add<OverviewViewModel>(list, "connections-none", new Sample { Remote = "none", Api = false, Events = false, Empty = true }, null);
            Scenes.Add<OverviewViewModel>(list, "connections-failed", new Sample { Remote = "failed" }, null);
            foreach (string state in new string[] { "refused", "unreachable", "stopped" })
            {
                Scenes.Add<OverviewViewModel>(list, "connections-api-" + state, new Sample { Bridge = false, Events = false, Link = state }, null);
            }
        }
    }

    public sealed partial class Sample
    {
        static readonly DateTime Clock = new DateTime(2026, 1, 15, 2, 45, 0, DateTimeKind.Utc);

        /// <summary>其他计算机的连接：null 没有，good、mixed、none（连本机也没有）、failed（读取失败）。</summary>
        public string Remote;

        /// <summary>只装 API 服务时与 U8 连接服务的连接，取值同 /healthz；stopped 表示 API 服务没有应答。</summary>
        public string Link = "ok";

        public Func<PeerReport> PeersAction;

        public PeerReport Peers()
        {
            if (PeersAction != null)
            {
                return PeersAction();
            }
            List<PeerInfo> peers = new List<PeerInfo>();
            PeerReport report = new PeerReport { Now = Clock, Peers = peers };
            if (Remote == "failed")
            {
                throw new ToolException("日志读取失败（IOException）");
            }
            if (Remote == "none")
            {
                return report;
            }
            peers.Add(Peer("127.0.0.1", Api ? 20 : (int?)null));
            peers[0].Local = true;
            if (Remote != null)
            {
                peers.Add(Peer("192.0.2.10", 12));
            }
            if (Remote == "mixed")
            {
                peers.Add(Peer("2001:db8:1234:5678:9abc:def0:1234:5678", 5400));
                peers.Add(Refused("192.0.2.12", "signature", null));
                peers.Add(Refused("192.0.2.13", "clock", -312));
                peers.Add(Peer("192.0.2.14", 9000));
                peers[peers.Count - 1].Client = null;
                peers[peers.Count - 1].Probe = null;
                peers.Add(Peer("192.0.2.15", null));
                peers.Add(Peer("192.0.2.16", 25));
                peers[peers.Count - 1].Client = null;
                peers[peers.Count - 1].Accepted = null;
                peers[peers.Count - 1].Probe = null;
                peers.Add(Refused("192.0.2.50", "address", null));
                peers[peers.Count - 1].Allowed = false;
            }
            return report;
        }

        static PeerInfo Peer(string address, int? seconds)
        {
            DateTime? time = seconds == null ? (DateTime?)null : Clock.AddSeconds(-seconds.Value);
            return new PeerInfo { Address = address, Allowed = true, Contact = time, Accepted = time, Probe = time, Client = time == null ? null : "u8co-api/" + Sample.Release };
        }

        static PeerInfo Refused(string address, string kind, int? skew)
        {
            PeerInfo peer = Peer(address, 15);
            peer.Accepted = null;
            peer.Problem = kind;
            peer.ProblemTime = peer.Contact;
            peer.Skew = skew;
            return peer;
        }

        public BridgeLink BridgeLink()
        {
            return new BridgeLink { Answered = Link != "stopped", State = Link, Checked = Clock };
        }
    }
}
