using System;
using System.Collections.Generic;

namespace U8CoManager
{
    public static partial class SelfTest
    {
        static readonly DateTime PeerNow = new DateTime(2026, 1, 15, 8, 0, 0, DateTimeKind.Utc);

        static PeerReport Report(params PeerInfo[] peers)
        {
            return new PeerReport { Now = PeerNow, Peers = peers };
        }

        static PeerInfo Seen(int? acceptedSeconds, string client)
        {
            DateTime? time = acceptedSeconds == null ? (DateTime?)null : PeerNow.AddSeconds(-acceptedSeconds.Value);
            return new PeerInfo { Address = "192.0.2.10", Allowed = true, Contact = time, Accepted = time, Client = client,
                Probe = (client ?? "").StartsWith("u8co-api/", StringComparison.Ordinal) ? time : null };
        }

        static PeerInfo Failed(PeerInfo peer, string kind, int seconds)
        {
            peer.Problem = kind;
            peer.ProblemTime = PeerNow.AddSeconds(-seconds);
            peer.Contact = peer.ProblemTime;
            peer.Skew = kind == "clock" ? -300 : (int?)null;
            return peer;
        }

        static string State(PeerInfo peer)
        {
            ConnectionRow row = Connections.Rows(Report(peer), true)[0];
            string text = row.StateText;
            return row.Level + " " + (text.StartsWith("最近调用", StringComparison.Ordinal) ? "最近调用" : text);
        }

        static void ReadsPeers()
        {
            PeerReport report = Connections.Read(JsonMap.Parse("{\"ok\":true,\"peers\":[{\"address\":\"192.0.2.10\",\"allowed\":true,\"last_contact\":\"2026-01-15T07:59:30Z\","
                + "\"last_accepted\":null,\"client\":\"u8co-api/0.2.0\",\"problem\":{\"kind\":\"clock\",\"time\":\"2026-01-15T07:59:30Z\",\"skew\":-300}},"
                + "{\"address\":\"::1\",\"allowed\":true,\"last_contact\":null,\"last_accepted\":null,\"last_probe\":\"2026-01-15T07:59:00Z\",\"client\":null,\"problem\":null}]}"), PeerNow, new string[] { "::1" });
            Same("True|59", (report.Peers[0].Probe == null) + "|" + report.Peers[1].Probe.Value.Minute);
            List<ConnectionRow> rows = Connections.Rows(report, true);
            Same("本机 未连接过|192.0.2.10 时间相差 300 秒", rows[0].Name + " " + rows[0].StateText + "|" + rows[1].Name + " " + rows[1].StateText);
            Same("True", rows[1].Text.StartsWith("API 服务 0.2.0，最近连接 ", StringComparison.Ordinal).ToString());
        }

        static void DescribesPeers()
        {
            const string api = "u8co-api/0.2.0";
            Same("Good 正常|Bad 已断开|Warn 未连接过", State(Seen(120, api)) + "|" + State(Seen(121, api)) + "|" + State(Seen(null, null)));
            Same("Good 正常|Neutral 最近调用|Neutral 最近调用", State(Seen(5, null)) + "|" + State(Seen(4000, null)) + "|" + State(Seen(4000, "app-a/1")));
            Same("Bad 连接密钥不一致|Bad 连接密钥不一致|Bad 已断开", State(Failed(Seen(null, api), "signature", 5)) + "|" + State(Failed(Seen(600, api), "signature", 5)) + "|"
                + State(Failed(Seen(600, api), "signature", 900)));
            Same("Bad 不在允许名单|Bad 已断开", State(Failed(Seen(null, api), "address", 5)) + "|" + State(Failed(Seen(600, api), "replay", 5)));
            PeerInfo routed = Seen(200, api);
            routed.Probe = null;
            Same("Neutral 最近调用", State(routed));
            PeerInfo stranger = Failed(Seen(null, null), "address", 5);
            stranger.Allowed = false;
            Same("Bad 不在允许名单", State(stranger));
            PeerInfo unsigned = Seen(5, null);
            unsigned.Accepted = null;
            Same("Neutral 没有调用", State(unsigned));
        }

        static void PicksOwnRow()
        {
            PeerInfo loopback = Seen(null, null);
            PeerInfo named = Seen(5, "u8co-api/0.2.0");
            loopback.Local = named.Local = true;
            List<ConnectionRow> rows = Connections.Rows(Report(loopback, Seen(5, null), named), false);
            Same("2 本机 正常", rows.Count + " " + rows[0].Name + " " + rows[0].StateText);
            PeerInfo refused = Failed(Seen(null, null), "signature", 5);
            refused.Local = true;
            named = Seen(600, "u8co-api/0.2.0");
            named.Local = true;
            Same("连接密钥不一致", Connections.Rows(Report(named, refused), true)[0].StateText);
            Same("0|1", Connections.Rows(Report(loopback), false).Count + "|" + Connections.Rows(Report(loopback), true).Count);
        }

        static void DescribesLink()
        {
            Same(null, Connections.Row(Connections.Link(null)) == null ? null : "行");
            string found = "";
            foreach (string state in new string[] { "ok", "refused", "unhealthy", "unreachable", "pending" })
            {
                found += Connections.Row(Connections.Link(JsonMap.Parse("{\"ok\":true,\"configured\":true,\"bridge\":\"" + state + "\"}"))).StateText + " ";
            }
            Same("正常 拒绝连接 运行异常 已断开 正在检查 ", found);
            Same("未设置", Connections.Row(Connections.Link(JsonMap.Parse("{\"ok\":true,\"configured\":false}"))).StateText);
        }
    }
}
