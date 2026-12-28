using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace U8Co
{
    // 本机 U8 应用服务（Windows 服务 U8FAGHttpPool，U8 新界面总账的 Web API）的设置：config.json 的 u8AppServiceUrl
    // （缺省 http://localhost:11525/u8api/fag/，只许 http://localhost 或 http://127.0.0.1）、u8AppServiceSeconds（缺省 60，10–60）。
    // 桥的 HTTP 等待是 75 秒：实际超时另按本请求剩余的等待时间收紧（GlFxSave.Budget）。
    internal static class GlFxConfig
    {
        internal const string UrlKey = "u8AppServiceUrl";
        internal const string SecondsKey = "u8AppServiceSeconds";
        internal const string DefaultUrl = "http://localhost:11525/u8api/fag/";
        static string _base = DefaultUrl;
        static int _seconds = 60;

        public static string Base
        {
            get { return _base; }
        }

        public static int Seconds
        {
            get { return _seconds; }
        }

        public static void Load(Dictionary<string, object> map)
        {
            object raw;
            _base = map.TryGetValue(UrlKey, out raw) ? Check(raw as string) : DefaultUrl;
            _seconds = BridgeConfig.OptionalInt(map, SecondsKey, 60, 10, 60);
        }

        // 规整成以 / 结尾的地址；不是本机 http 地址抛 InvalidOperationException（启动失败）。
        internal static string Check(string text)
        {
            Uri uri;
            string value = (text ?? "").Trim();
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || !Local(uri))
            {
                throw new InvalidOperationException(UrlKey + " 必须是本机的 http 地址（http://localhost:端口/路径/ 或 http://127.0.0.1:端口/路径/）");
            }
            string url = uri.GetLeftPart(UriPartial.Path);
            return url.EndsWith("/", StringComparison.Ordinal) ? url : url + "/";
        }

        // 本机的 http 地址，不带用户名、查询串和片段。
        static bool Local(Uri uri)
        {
            bool host = uri.Host == "localhost" || uri.Host == "127.0.0.1";
            return host && uri.Scheme == Uri.UriSchemeHttp && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
        }
    }

    // 一次 HTTP 调用的结果。Sent 为假：连接没建立（拒绝连接、解析不了主机名），请求一定没送达。
    // 连接建立后的任何失败都算已送出（Sent 为真），由调用方回读定性。Status 为 0：送出后没收到响应（超时或断开）。
    internal sealed class GlFxReply
    {
        public bool Sent;
        public int Status;
        public bool TimedOut;
        public string Body = "";
        public string Error = "";
    }

    // POST <base>voucher/SaveVoucher：头 userToken（登录对象的 userToken）、isDebug=True（明文 JSON；加密模式要 U8 门户的
    // clsLogin，桥里不可用），正文是 U8 的 VoucherDto JSON。不走系统代理，不跟随重定向，不用 100-continue。
    // 连接、发送、接收共用一个截止时刻（seconds 秒）。响应正文最多读 1 MB。
    internal static class GlFxHttp
    {
        public const string SavePath = "voucher/SaveVoucher";
        const int MaxBody = 1 << 20;

        // userToken 含控制字符（含 CR、LF、TAB）时不发送：避免请求头折行或被截断。消息不带 token。
        public static void CheckToken(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                throw new BridgeException(500, "internal", "登录对象没有 userToken，无法调用 U8 应用服务");
            }
            foreach (char c in token)
            {
                if (c < ' ' || c == (char)127)
                {
                    throw new BridgeException(500, "internal", "登录对象的 userToken 含无效控制字符，无法调用 U8 应用服务");
                }
            }
        }

        public static GlFxReply Post(string url, string token, string json, int seconds)
        {
            CheckToken(token);
            GlFxReply reply = new GlFxReply();
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            byte[] data = new UTF8Encoding(false).GetBytes(json ?? "");
            HttpWebRequest req = Build(url, token, data.Length, Left(deadline));
            Stream s;
            try
            {
                s = req.GetRequestStream();
            }
            catch (WebException ex)
            {
                reply.Error = GlPostTx.FirstLine(ex.Message);
                reply.Sent = !NotConnected(ex.Status);
                reply.TimedOut = ex.Status == WebExceptionStatus.Timeout;
                return reply;
            }
            reply.Sent = true;
            try
            {
                using (s)
                {
                    s.Write(data, 0, data.Length);
                }
            }
            catch (Exception ex)
            {
                reply.Error = GlPostTx.FirstLine(ex.Message);
                return reply;
            }
            Receive(req, reply, deadline);
            return reply;
        }

        // 连接前就失败、请求一定没送到服务的情形。
        internal static bool NotConnected(WebExceptionStatus status)
        {
            return status == WebExceptionStatus.ConnectFailure || status == WebExceptionStatus.NameResolutionFailure;
        }

        static HttpWebRequest Build(string url, string token, int length, int ms)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Proxy = null;
            req.KeepAlive = false;
            req.AllowAutoRedirect = false;
            req.ServicePoint.Expect100Continue = false;
            req.Timeout = ms;
            req.ReadWriteTimeout = ms;
            req.Headers["userToken"] = token;
            req.Headers["isDebug"] = "True";
            req.ContentLength = length;
            return req;
        }

        // 到截止时刻还剩的毫秒数，至少 1。
        static int Left(DateTime deadline)
        {
            double ms = (deadline - DateTime.UtcNow).TotalMilliseconds;
            return ms < 1 ? 1 : (int)ms;
        }

        static void Receive(HttpWebRequest req, GlFxReply reply, DateTime deadline)
        {
            try
            {
                req.Timeout = Left(deadline);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    Fill(resp, reply, deadline);
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse resp = ex.Response as HttpWebResponse;
                if (resp != null)
                {
                    try
                    {
                        using (resp)
                        {
                            Fill(resp, reply, deadline);
                        }
                    }
                    catch (Exception readEx)
                    {
                        FailRead(reply, readEx);
                    }
                    return;
                }
                reply.TimedOut = ex.Status == WebExceptionStatus.Timeout;
                reply.Error = GlPostTx.FirstLine(ex.Message);
            }
            catch (IOException ex)
            {
                reply.Error = GlPostTx.FirstLine(ex.Message);
            }
        }

        // 读取错误响应正文失败时：保留已收到的 404（端点不存在，一定未执行）；其余状态清 0 交由回读定性。
        internal static void FailRead(GlFxReply reply, Exception ex)
        {
            if (reply.Status != 404)
            {
                reply.Status = 0;
            }
            reply.Body = "";
            reply.Error = GlPostTx.FirstLine(ex == null ? "" : ex.Message);
        }

        static void Fill(HttpWebResponse resp, GlFxReply reply, DateTime deadline)
        {
            reply.Status = (int)resp.StatusCode;
            using (Stream s = resp.GetResponseStream())
            {
                reply.Body = Read(s, deadline);
            }
        }

        // 读到截止时刻为止（超过时只留已读到的部分）。
        static string Read(Stream s, DateTime deadline)
        {
            if (s == null)
            {
                return "";
            }
            MemoryStream buf = new MemoryStream();
            byte[] chunk = new byte[8192];
            int n;
            while (buf.Length < MaxBody && DateTime.UtcNow < deadline && (n = s.Read(chunk, 0, chunk.Length)) > 0)
            {
                buf.Write(chunk, 0, n);
            }
            return Encoding.UTF8.GetString(buf.ToArray());
        }

        // 回应正文里去掉 userToken：整串替换，含 SignedToken 的正文整段不留（先去掉再截断，免得截断后认不出）。
        internal static string Scrub(string body, string token)
        {
            string text = body ?? "";
            if (!string.IsNullOrEmpty(token))
            {
                text = text.Replace(token, "[token]");
            }
            return text.IndexOf("SignedToken", StringComparison.OrdinalIgnoreCase) >= 0 ? "[正文含登录凭据，已略去]" : text;
        }

        // U8 应用服务的业务错误：正文 "WebApiException:<消息>"（U8 客户端去掉前缀后显示）。不是返回 null。
        internal static string WebApiError(string body)
        {
            const string Prefix = "WebApiException:";
            string text = (body ?? "").Trim().Trim('"');
            int at = text.IndexOf(Prefix, StringComparison.Ordinal);
            if (at < 0 || at > 8)
            {
                return null;
            }
            string msg = text.Substring(at + Prefix.Length).Replace("\\r", " ").Replace("\\n", " ").Trim();
            return GlPostTx.FirstLine(msg.Length > 0 ? msg : "U8 应用服务拒绝保存");
        }
    }
}
