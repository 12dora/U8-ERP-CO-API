using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace U8Co
{
    internal sealed class HttpReply
    {
        public int Status;
        public string ContentType;
        public string Body;
    }

    // http.post：向本机（localhost / 127.0.0.1 加显式端口）上 U8 自己的 HTTP 服务发一个 JSON POST。写步骤（ProbeMain.WriteOps）。
    // 只认本机地址，不跟重定向，不走代理；头的值可引用变量（如登录令牌），输出里只打印头的名字，从不回显值。
    // 非 2xx 不是异常：照常输出 status 和 body。连接失败、超时才报错。
    internal static class ProbeHttp
    {
        const int DefaultSeconds = 60;
        const int MaxSeconds = 300;
        // 看门狗（ProbeWatch）比请求自己的超时多等几秒，让请求超时先以普通错误行报出来。
        const int WatchGrace = 15;
        const int ReadCap = 4 * 1024 * 1024;
        const int BodyCap = 1024 * 1024;
        const int DefaultMax = 4000;
        const int MaxMax = 20000;
        const int HeaderCap = 4096;

        static readonly Regex LocalUrl = new Regex(@"^http://(localhost|127\.0\.0\.1):([0-9]{1,5})(/[^\s#\x00-\x1f]*)?\z");
        static readonly Regex HeaderName = new Regex(@"^[A-Za-z0-9-]{1,64}\z");
        static readonly Regex Charset = new Regex(@"(?i)charset\s*=\s*""?([A-Za-z0-9_.:-]+)");

        // 由探针自己设、或 HttpWebRequest 不让直接设的头（与 comprobe_http.py 的 FORBIDDEN_HEADERS 相同）。
        static readonly string[] Forbidden = new string[]
        {
            "accept", "connection", "content-length", "content-type", "date", "expect", "host",
            "if-modified-since", "keep-alive", "proxy-connection", "range", "referer",
            "transfer-encoding", "user-agent"
        };

        // 看门狗的秒数：请求超时（缺省 60，1–300）加宽限。ProbeWatch.Seconds 解析脚本时就调一遍做校验。
        public static int WatchSeconds(Dictionary<string, object> step)
        {
            return TimeoutSeconds(step) + WatchGrace;
        }

        public static int TimeoutSeconds(Dictionary<string, object> step)
        {
            if (!StepIo.Has(step, "timeout_s"))
            {
                return DefaultSeconds;
            }
            int value = Nums.AsInt(step["timeout_s"]);
            if (value < 1 || value > MaxSeconds)
            {
                throw new BridgeException(400, "bad_request", "http.post 的 timeout_s 超出范围（1–300）");
            }
            return value;
        }

        public static void Exec(ProbeRun run, Dictionary<string, object> step)
        {
            Uri uri = LocalUri(StepIo.Req(step, "url"));
            string body = BodyText(run, step);
            List<KeyValuePair<string, string>> headers = Headers(run, step);
            int max = ShowMax(step);
            HttpReply reply = Send(uri, body, headers, TimeoutSeconds(step));
            Line line = ProbeOut.Begin(run, step, true);
            line.Num("status", reply.Status);
            line.Raw("headers", HeaderJson(reply));
            line.Raw("body", Line.Quote(Shown(reply.Body, max)));
            if (reply.Body.Length > max)
            {
                line.Bool("truncated", true);
            }
            Keep(run, step, reply.Body, line);
            ProbeOut.Emit(line);
        }

        static Uri LocalUri(string url)
        {
            Match m = LocalUrl.Match(url);
            int port;
            if (!m.Success || !int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                || port < 1 || port > 65535)
            {
                throw new BridgeException(403, "http_refused", "只允许本机地址");
            }
            return new Uri(url);
        }

        static string BodyText(ProbeRun run, Dictionary<string, object> step)
        {
            string text = StepIo.Raw(step, "body") as string;
            if (text == null)
            {
                throw new BridgeException(400, "bad_request", "body 必须是字符串或变量引用");
            }
            if (text.StartsWith("$", StringComparison.Ordinal))
            {
                text = AsText(run.NeedRef(text), "body 变量必须是字符串");
            }
            if (Encoding.UTF8.GetByteCount(text) > BodyCap)
            {
                throw new BridgeException(400, "bad_request", "body 超过 1 MiB");
            }
            return text;
        }

        static string AsText(object value, string message)
        {
            string text = value as string;
            if (text == null)
            {
                throw new BridgeException(400, "bad_request", message);
            }
            return text;
        }

        static List<KeyValuePair<string, string>> Headers(ProbeRun run, Dictionary<string, object> step)
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            if (!StepIo.Has(step, "headers"))
            {
                return list;
            }
            Dictionary<string, object> raw = step["headers"] as Dictionary<string, object>;
            if (raw == null)
            {
                throw new BridgeException(400, "bad_request", "headers 必须是对象");
            }
            foreach (KeyValuePair<string, object> kv in raw)
            {
                CheckName(kv.Key);
                string value = AsText(kv.Value, "头的值必须是字符串或变量引用");
                if (value.StartsWith("$", StringComparison.Ordinal))
                {
                    value = AsText(run.NeedRef(value), "头的值变量必须是字符串");
                }
                CheckValue(kv.Key, value);
                list.Add(new KeyValuePair<string, string>(kv.Key, value));
            }
            return list;
        }

        static void CheckName(string name)
        {
            if (!HeaderName.IsMatch(name))
            {
                throw new BridgeException(400, "bad_request", "头的名字无效");
            }
            if (Array.IndexOf(Forbidden, name.ToLowerInvariant()) >= 0)
            {
                throw new BridgeException(400, "bad_request", "头 " + name + " 由探针设置，不能指定");
            }
        }

        // 值不回显，报错里也只带头的名字。
        static void CheckValue(string name, string value)
        {
            bool bad = value.Length > HeaderCap;
            for (int i = 0; i < value.Length && !bad; i++)
            {
                bad = value[i] < ' ' || value[i] == (char)127;
            }
            if (bad)
            {
                throw new BridgeException(400, "bad_request", "头 " + name + " 的值无效（过长或含控制字符）");
            }
        }

        static int ShowMax(Dictionary<string, object> step)
        {
            if (!StepIo.Has(step, "max"))
            {
                return DefaultMax;
            }
            int value = Nums.AsInt(step["max"]);
            if (value < 1 || value > MaxMax)
            {
                throw new BridgeException(400, "bad_request", "max 无效");
            }
            return value;
        }

        static HttpWebRequest Build(Uri uri, List<KeyValuePair<string, string>> headers, int seconds, int length)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(uri);
            req.Method = "POST";
            req.Proxy = null;
            req.AllowAutoRedirect = false;
            req.KeepAlive = false;
            req.ServicePoint.Expect100Continue = false;
            req.Timeout = seconds * 1000;
            req.ReadWriteTimeout = seconds * 1000;
            req.ContentType = "application/json; charset=utf-8";
            req.ContentLength = length;
            foreach (KeyValuePair<string, string> kv in headers)
            {
                req.Headers.Set(kv.Key, kv.Value);
            }
            return req;
        }

        static HttpReply Send(Uri uri, string body, List<KeyValuePair<string, string>> headers, int seconds)
        {
            byte[] data = new UTF8Encoding(false).GetBytes(body);
            HttpWebRequest req = Build(uri, headers, seconds, data.Length);
            try
            {
                using (Stream stream = req.GetRequestStream())
                {
                    stream.Write(data, 0, data.Length);
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    return Read(resp);
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse err = ex.Response as HttpWebResponse;
                if (err == null)
                {
                    throw Transport(ex);
                }
                using (err)
                {
                    return Read(err);
                }
            }
        }

        static BridgeException Transport(WebException ex)
        {
            if (ex.Status == WebExceptionStatus.Timeout)
            {
                return new BridgeException(504, "http_timeout", "HTTP 请求超时");
            }
            return new BridgeException(502, "http_failed", "HTTP 请求失败（" + ex.Status.ToString() + "）：" + ex.Message);
        }

        static HttpReply Read(HttpWebResponse resp)
        {
            HttpReply reply = new HttpReply();
            reply.Status = (int)resp.StatusCode;
            reply.ContentType = resp.ContentType ?? "";
            using (Stream stream = resp.GetResponseStream())
            {
                reply.Body = Decode(Drain(stream), reply.ContentType);
            }
            return reply;
        }

        static byte[] Drain(Stream stream)
        {
            // 204、空响应等：GetResponseStream 可能返回 null，当作空响应体。
            if (stream == null)
            {
                return new byte[0];
            }
            MemoryStream mem = new MemoryStream();
            byte[] buf = new byte[8192];
            int n;
            while ((n = stream.Read(buf, 0, buf.Length)) > 0)
            {
                mem.Write(buf, 0, n);
                if (mem.Length > ReadCap)
                {
                    throw new BridgeException(502, "http_too_large", "响应超过 4 MiB");
                }
            }
            return mem.ToArray();
        }

        // 缺省 UTF-8；只有 Content-Type 明写了 charset 才按它解码（HttpWebResponse.CharacterSet 缺省会给 ISO-8859-1）。
        static string Decode(byte[] data, string contentType)
        {
            Encoding enc = new UTF8Encoding(false);
            Match m = Charset.Match(contentType);
            if (m.Success)
            {
                try
                {
                    enc = Encoding.GetEncoding(m.Groups[1].Value);
                }
                catch (ArgumentException)
                {
                    enc = new UTF8Encoding(false);
                }
            }
            return enc.GetString(data);
        }

        // 响应头只选 Content-Type；含口令、连接串的整个换成 ***。
        static string HeaderJson(HttpReply reply)
        {
            if (reply.ContentType.Length == 0)
            {
                return "{}";
            }
            return "{\"Content-Type\":" + Line.Quote(Shown(reply.ContentType, 200)) + "}";
        }

        static string Shown(string text, int max)
        {
            if (ProbeSecret.IsSecret(text))
            {
                return "***";
            }
            return ProbeOut.Cut(text, max);
        }

        // var 存完整响应体；像口令、连接串的不存（标 var_refused），免得后面的步骤把它拆开绕过擦除。
        static void Keep(ProbeRun run, Dictionary<string, object> step, string body, Line line)
        {
            if (!StepIo.Has(step, "var"))
            {
                return;
            }
            if (ProbeSecret.IsSecret(body))
            {
                line.Bool("var_refused", true);
                return;
            }
            ProbeOut.Keep(run, step, body, line);
        }
    }
}
