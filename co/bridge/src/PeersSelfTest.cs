using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8Co
{
    // 签名检查的结论及其审计字段、健康检查的 auth、--peers 的汇总。只测纯逻辑。由 AdminSelfTest.Run 调用。
    internal static class PeersSelfTest
    {
        const string Ip = "192.0.2.10";
        const long Now = 1790434800L;
        static readonly byte[] Key = new byte[] { 1, 2, 3 };

        public static void Run()
        {
            Kinds();
            AuditFields();
            HealthBody();
            Scan();
            Files();
            BridgeArgs args = BridgeArgs.Parse(new string[] { "--peers", "--root", "C:\\x\\y", "--json" });
            Expect("args", args != null && args.Mode == Peers.Mode && args.Json && !AdminCli.NeedsAdmin(Peers.Mode));
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("peers " + name);
            }
        }

        static AuthAttempt Attempt(long ts)
        {
            AuthAttempt attempt = new AuthAttempt();
            attempt.Method = "GET";
            attempt.Path = "/u8co/v1/health";
            attempt.Ts = ts.ToString();
            attempt.Nonce = Guid.NewGuid().ToString("N");
            attempt.Ip = Ip;
            attempt.Now = Now;
            return Signed(attempt);
        }

        static AuthAttempt Signed(AuthAttempt attempt)
        {
            attempt.Sig = Auth.Sign(Key, attempt.Method, attempt.Path, attempt.Ts, attempt.Nonce, new byte[0]);
            return attempt;
        }

        static string Show(AuthAttempt attempt)
        {
            AuthCheck check = Auth.Check(Key, new string[] { Ip }, attempt);
            return check.Kind + "|" + check.Skew;
        }

        static void Kinds()
        {
            AuthAttempt good = Attempt(Now + 5);
            Expect("ok", Show(good) == "ok|5");
            Expect("replay", Show(good) == "replay|5");
            Expect("edge", Show(Attempt(Now - 120)) == "ok|-120");
            Expect("clock", Show(Attempt(Now - 121)) == "clock|-121" && Show(Attempt(Now + 3600)) == "clock|3600");
            AuthAttempt forged = Attempt(Now - 900);
            forged.Sig = new string('0', 64);
            Expect("signature hides skew", Show(forged) == "signature|");
            AuthAttempt words = Attempt(Now);
            words.Ts = "now";
            Expect("bad time", Show(Signed(words)) == "signature|");
            AuthAttempt upper = Attempt(Now);
            upper.Nonce = "ABC";
            Expect("bad nonce", Show(Signed(upper)) == "signature|");
            AuthAttempt other = Attempt(Now);
            other.Ip = "192.0.2.99";
            Expect("address", Show(other) == "address|" && !Auth.AllowWith(Key, new string[] { Ip }, other));
        }

        static void AuditFields()
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            AuditLog.AddAuth(row, new AuditDraft());
            Expect("unsigned row", row.Count == 0);
            AuditDraft draft = new AuditDraft();
            draft.Auth = AuthCheck.Clock;
            draft.Skew = 300;
            draft.Client = Auth.ClientName("u8co-api/1.2.3+x \"\r\n张");
            AuditLog.AddAuth(row, draft);
            Expect("signed row", (string)row["auth"] == "clock" && (long)row["skew"] == 300 && (string)row["client"] == "u8co-api/1.2.3x");
            draft.Path = "/u8co/v1/vouchers/load";
            BridgeConfig cfg = new BridgeConfig();
            cfg.EncKey = Crypto.EncKey(Crypto.ParseHexLower(SelfTest.SecretHex));
            cfg.AllowedAccounts = new string[] { "801" };
            WorkItem item = Requests.ForPath(cfg, draft.Path, Encoding.UTF8.GetBytes("{\"acc\":\"801\",\"year\":\"2026\","
                + "\"operator\":\"op001\",\"date\":\"2026-12-14\",\"type\":\"sale_order\",\"id\":1,\"password_enc\":\"" + SelfTest.PasswordEnc + "\"}"), draft);
            AuditDraft worker = WorkRun.DraftOf(item);
            Expect("queued row", worker.Auth == draft.Auth && worker.Skew == 300 && worker.Client == draft.Client);
            Expect("client length", Auth.ClientName(new string('a', 99)).Length == 64 && Auth.ClientName(null) == "");
        }

        static void HealthBody()
        {
            Expect("health unsigned", HttpServer.WithAuth(AppInfo.SickJson, null) == AppInfo.SickJson);
            Expect("health signed", HttpServer.WithAuth("{\"ok\":true}", true) == "{\"ok\":true,\"auth\":true}"
                && HttpServer.WithAuth("{\"ok\":true}", false) == "{\"ok\":true,\"auth\":false}");
        }

        static string Line(string ts, string ip, string path, string rest)
        {
            return "{\"ts\":\"2026-01-15T" + ts + "Z\",\"ip\":\"" + ip + "\",\"path\":\"" + path + "\",\"message\":\"\\\"auth\\\":\\\"ok\\\"\"" + rest + "}";
        }

        static Dictionary<string, object> Problem(Dictionary<string, object> peer)
        {
            return (Dictionary<string, object>)peer["problem"];
        }

        // 临时触发的健康检查不算定时探测。
        static void OnDemandScan(string health)
        {
            PeerScan scan = new PeerScan(new object[] { Ip }, "2026-01-15T01:00:00Z");
            scan.Take(Line("08:00:10", Ip, health, ",\"auth\":\"ok\",\"client\":\"u8co-api/1.0.0\""));
            scan.NextFile();
            Dictionary<string, object> peer = (Dictionary<string, object>)scan.Result(1)[0];
            Expect("on demand", peer["last_probe"] == null && (string)peer["last_accepted"] == "2026-01-15T08:00:10Z");
        }

        static void Scan()
        {
            const string health = "/u8co/v1/health";
            PeerScan scan = new PeerScan(new object[] { Ip, "192.0.2.11", "192.0.2.12" }, "2026-01-15T01:00:00Z");
            scan.Take(Line("08:00:00", Ip, health, ",\"auth\":\"clock\",\"skew\":300,\"client\":\"u8co-api/1.0.0/watch\""));
            scan.Take(Line("08:00:30", Ip, "/u8co/v1/accounts/list", ",\"auth\":\"signature\""));
            scan.Take(Line("08:01:00", "192.0.2.11", health, ""));
            scan.NextFile();
            scan.Take(Line("00:30:00", "192.0.2.12", health, ",\"auth\":\"ok\""));
            scan.Take(Line("02:00:00", Ip, health, ",\"auth\":\"ok\",\"skew\":1,\"client\":\"old\""));
            scan.Take(Line("02:00:00", "192.0.2.50", health, ""));
            scan.Take(Line("02:00:00", "192.0.2.51", health, ",\"auth\":\"address\""));
            scan.Take(Line("03:00:00", "192.0.2.52", health, ",\"auth\":\"address\""));
            scan.Take("{\"ts\":\"2026-01-15T09:00:00Z\",\"ip\":\"" + Ip + "\",\"pa");
            scan.NextFile();
            List<object> peers = scan.Result(1);
            Expect("count", peers.Count == 4);
            Dictionary<string, object> first = (Dictionary<string, object>)peers[0];
            Expect("newest wins", (string)first["last_contact"] == "2026-01-15T08:00:00Z" && (string)first["client"] == "u8co-api/1.0.0"
                && (string)first["last_accepted"] == "2026-01-15T02:00:00Z");
            Expect("last probe", (string)first["last_probe"] == "2026-01-15T08:00:00Z");
            OnDemandScan(health);
            Expect("problem", (string)Problem(first)["kind"] == "clock" && Convert.ToInt32(Problem(first)["skew"]) == 300);
            Dictionary<string, object> plain = (Dictionary<string, object>)peers[1];
            Expect("unsigned contact", plain["last_contact"] != null && plain["last_accepted"] == null && plain["problem"] == null);
            Expect("no probe", plain["last_probe"] == null && ((Dictionary<string, object>)peers[3])["last_probe"] == null);
            Expect("never seen", ((Dictionary<string, object>)peers[2])["last_contact"] == null);
            Dictionary<string, object> stranger = (Dictionary<string, object>)peers[3];
            Expect("stranger", (string)stranger["address"] == "192.0.2.52" && !(bool)stranger["allowed"]);
        }

        static void Files()
        {
            string path = Path.Combine(Path.GetTempPath(), "u8co-peers-" + Guid.NewGuid().ToString("N") + ".log");
            try
            {
                File.WriteAllText(path, "第一行\nsecond\nthird\n", new UTF8Encoding(true));
                List<string> lines = new List<string>();
                Expect("tail bytes", AuditLogFiles.Each(path, 9, lines.Add) == 9 && string.Join(",", lines.ToArray()) == "third");
                Expect("tail rows", string.Join(",", AuditLogFiles.Tail<string>(path, 2, delegate(string x) { return x; }).ToArray()) == "second,third");
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
