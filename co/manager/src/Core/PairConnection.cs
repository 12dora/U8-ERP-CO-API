using System;
using System.Collections.Generic;

namespace U8CoManager
{
    public enum PairEventKind
    {
        Check,
        Waiting
    }

    /// <summary>pair-connection.ps1 -Json 标准输出的一行事件。</summary>
    public sealed class PairEvent
    {
        public PairEventKind Kind { get; set; }
        public CheckItem Check { get; set; }
        public string Code { get; set; }
        public string Address { get; set; }
        public string Client { get; set; }
        public int ExpiresIn { get; set; }
        public string Command { get; set; }
    }

    /// <summary>pair-connection.ps1 的参数拼接、地址校验与事件解析，纯函数。</summary>
    public static class PairJson
    {
        const int DefaultSeconds = 600;

        public static string ClientAddress(string text)
        {
            string[] parts = Texts.Split(text);
            if (parts.Length != 1)
            {
                throw new ToolException("请填写一个 IP 地址。");
            }
            return parts[0];
        }

        public static List<string> Parameters(Installation place, string clientAddress, bool testOnly)
        {
            List<string> args = new List<string> { "-ClientAddress", clientAddress };
            if (testOnly)
            {
                args.Add("-TestOnly");
            }
            args.AddRange(Arguments.Places(place));
            args.Add("-Json");
            return args;
        }

        public static PairEvent ReadEvent(JsonMap map)
        {
            if (map == null)
            {
                return null;
            }
            string kind = map.Text("event");
            if (kind == "check")
            {
                return new PairEvent
                {
                    Kind = PairEventKind.Check,
                    Check = new CheckItem("", CheckLevel(map.Text("level")), map.Text("text") ?? "")
                };
            }
            if (kind == "waiting")
            {
                long? expires = map.Integer("expires_in");
                int seconds = expires == null || expires.Value <= 0 ? DefaultSeconds : (int)Math.Min(expires.Value, int.MaxValue);
                return new PairEvent
                {
                    Kind = PairEventKind.Waiting,
                    Code = map.Text("code"),
                    Address = map.Text("address"),
                    Client = map.Text("client"),
                    ExpiresIn = seconds,
                    Command = map.Text("command")
                };
            }
            return null;
        }

        static Level CheckLevel(string value)
        {
            switch (value)
            {
                case "ok":
                    return Level.Good;
                case "warn":
                    return Level.Warn;
                case "fail":
                    return Level.Bad;
                default:
                    return Level.Neutral;
            }
        }
    }
}
