using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

namespace U8Co
{
    internal sealed class AuthAttempt
    {
        public string Method;
        public string Path;
        public string Ts;
        public string Nonce;
        public string Sig;
        public byte[] Body;
        public string Ip;
        public long Now;
    }

    // 一次签名检查的结论。只写进本机的审计日志，不告诉调用方是哪一项没有通过。
    internal sealed class AuthCheck
    {
        public const string Passed = "ok";
        public const string Address = "address";
        public const string Signature = "signature";
        public const string Clock = "clock";
        public const string Replay = "replay";

        public readonly string Kind;
        // 调用方时间减本机时间（秒）；签名不对时时间不可信，为 null。
        public readonly long? Skew;

        public AuthCheck(string kind, long? skew)
        {
            Kind = kind;
            Skew = skew;
        }

        public bool Ok
        {
            get { return Kind == Passed; }
        }
    }

    internal static class Auth
    {
        const int ClientLimit = 64;
        const int WindowSeconds = 120;
        const int NonceTtlSeconds = 600;
        static readonly object Gate = new object();
        static readonly Dictionary<string, long> Nonces = new Dictionary<string, long>();

        public static string Sign(byte[] macKey, string method, string path, string ts, string nonce, byte[] body)
        {
            string canon = method + "\n" + path + "\n" + ts + "\n" + nonce + "\n" + Crypto.Hex(Crypto.Sha256(body));
            return Crypto.Hex(Crypto.Hmac(macKey, Encoding.ASCII.GetBytes(canon)));
        }

        public static bool Allow(BridgeConfig cfg, AuthAttempt attempt)
        {
            return AllowWith(cfg.MacKey, cfg.AllowedClients, attempt);
        }

        public static bool AllowWith(byte[] macKey, string[] allowedClients, AuthAttempt attempt)
        {
            return Check(macKey, allowedClients, attempt).Ok;
        }

        // 判定只在这里：来源地址、签名、时间、随机数。
        public static AuthCheck Check(byte[] macKey, string[] allowedClients, AuthAttempt attempt)
        {
            if (macKey == null || !IpInList(allowedClients, attempt.Ip))
            {
                return new AuthCheck(AuthCheck.Address, null);
            }
            // 先算出期望签名再比较，失败请求也走同样的比较，不靠提前返回泄露密钥。
            string expected = Sign(
                macKey, Text(attempt.Method), Text(attempt.Path), Text(attempt.Ts), Text(attempt.Nonce), BodyOf(attempt.Body));
            bool sigOk = FixedHex(expected, attempt.Sig);
            long? skew = SkewOf(attempt.Ts, attempt.Now);
            if (!sigOk || skew == null || !NonceFormat(attempt.Nonce))
            {
                return new AuthCheck(AuthCheck.Signature, null);
            }
            if (Math.Abs(skew.Value) > WindowSeconds)
            {
                return new AuthCheck(AuthCheck.Clock, skew);
            }
            return new AuthCheck(Remember(attempt.Nonce, attempt.Now) ? AuthCheck.Passed : AuthCheck.Replay, skew);
        }

        // 调用方自报的程序名和版本（X-U8co-Client）：只留 [A-Za-z0-9./_-]，最多 64 个字符。
        public static string ClientName(string header)
        {
            StringBuilder kept = new StringBuilder();
            foreach (char c in header ?? "")
            {
                bool plain = c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '/' || c == '_' || c == '-');
                if (plain && kept.Length < ClientLimit)
                {
                    kept.Append(c);
                }
            }
            return kept.ToString();
        }

        static string Text(string value)
        {
            return value ?? "";
        }

        static byte[] BodyOf(byte[] body)
        {
            if (body == null)
            {
                return new byte[0];
            }
            return body;
        }

        public static string ClientIp(HttpListenerRequest req)
        {
            try
            {
                if (req.RemoteEndPoint == null || req.RemoteEndPoint.Address == null)
                {
                    return "";
                }
                // 只认 TCP 对端。X-Forwarded-For 可以被调用方伪造。
                string ip = req.RemoteEndPoint.Address.ToString();
                const string mapped = "::ffff:";
                if (ip.StartsWith(mapped, StringComparison.OrdinalIgnoreCase))
                {
                    return ip.Substring(mapped.Length);
                }
                return ip;
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static long UnixNow()
        {
            TimeSpan span = DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (long)span.TotalSeconds;
        }

        public static bool IpAllowed(BridgeConfig cfg, string ip)
        {
            return cfg != null && IpInList(cfg.AllowedClients, ip);
        }

        public static bool IpInList(string[] allowedClients, string ip)
        {
            if (ip == null || allowedClients == null)
            {
                return false;
            }
            for (int i = 0; i < allowedClients.Length; i++)
            {
                if (string.Equals(allowedClients[i], ip, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        // 写法不对时为 null。
        static long? SkewOf(string ts, long now)
        {
            if (ts == null || ts.Length == 0 || ts.Length > 12)
            {
                return null;
            }
            for (int i = 0; i < ts.Length; i++)
            {
                if (ts[i] < '0' || ts[i] > '9')
                {
                    return null;
                }
            }
            long stamp;
            return long.TryParse(ts, out stamp) ? stamp - now : (long?)null;
        }

        static bool NonceFormat(string nonce)
        {
            if (nonce == null || nonce.Length != 32)
            {
                return false;
            }
            return Crypto.ParseHexLower(nonce) != null;
        }

        static bool Remember(string nonce, long now)
        {
            lock (Gate)
            {
                Prune(now);
                if (Nonces.ContainsKey(nonce))
                {
                    return false;
                }
                Nonces[nonce] = now;
                return true;
            }
        }

        static void Prune(long now)
        {
            List<string> dead = new List<string>();
            foreach (KeyValuePair<string, long> pair in Nonces)
            {
                if (now - pair.Value > NonceTtlSeconds)
                {
                    dead.Add(pair.Key);
                }
            }
            for (int i = 0; i < dead.Count; i++)
            {
                Nonces.Remove(dead[i]);
            }
        }

        // 长度固定为 64 个十六进制字符时逐字符异或，避免按第一个不同字节提前返回。
        static bool FixedHex(string expected, string given)
        {
            if (expected == null || given == null || expected.Length != given.Length)
            {
                return false;
            }
            int diff = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                diff |= expected[i] ^ given[i];
            }
            return diff == 0;
        }
    }
}
