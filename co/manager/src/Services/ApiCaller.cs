using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace U8CoManager
{
    /// <summary>像业务系统一样经 HTTP 调用 API 服务。</summary>
    public sealed class ApiCaller : IApiCaller
    {
        public const int MaxBytes = 4 * 1024 * 1024;
        const int BufferBytes = 16 * 1024;
        static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

        // 时限包括读完应答；到时或取消都中断请求。
        public ApiReply Post(string url, string key, string body, CancellationToken cancel)
        {
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                HttpWebRequest request = Create(url, key);
                stop.CancelAfter(Limit);
                using (stop.Token.Register(request.Abort))
                {
                    try
                    {
                        return Send(request, Encoding.UTF8.GetBytes(body));
                    }
                    catch (Exception ex)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (stop.IsCancellationRequested)
                        {
                            throw new ToolException("API 服务在 1 分钟内未应答，请稍后重试。");
                        }
                        WebException web = ex as WebException;
                        if (web == null)
                        {
                            throw;
                        }
                        throw new ToolException(Reason(web));
                    }
                }
            }
        }

        static HttpWebRequest Create(string url, string key)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Timeout = Timeout.Infinite;
            request.AllowAutoRedirect = false;
            request.ServicePoint.Expect100Continue = false;
            request.Headers[HttpRequestHeader.Authorization] = "Bearer " + key;
            return request;
        }

        static ApiReply Send(HttpWebRequest request, byte[] body)
        {
            using (Stream stream = request.GetRequestStream())
            {
                stream.Write(body, 0, body.Length);
            }
            using (HttpWebResponse response = Response(request))
            {
                try
                {
                    return new ApiReply { Status = (int)response.StatusCode, Body = ReadText(response.GetResponseStream()) };
                }
                catch (ToolException)
                {
                    // 不中断的话，关闭应答时会继续接收剩下的内容。
                    request.Abort();
                    throw;
                }
            }
        }

        // 4xx、5xx 也是应答。
        static HttpWebResponse Response(HttpWebRequest request)
        {
            try
            {
                return (HttpWebResponse)request.GetResponse();
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response == null)
                {
                    throw;
                }
                return response;
            }
        }

        /// <summary>按 UTF-8 读完；超过上限时停止并报错。</summary>
        public static string ReadText(Stream stream)
        {
            using (MemoryStream text = new MemoryStream())
            {
                byte[] buffer = new byte[BufferBytes];
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (text.Length + count > MaxBytes)
                    {
                        throw new ToolException("应答超过 4 MB，已停止读取。请核对 API 服务地址。");
                    }
                    text.Write(buffer, 0, count);
                }
                return Encoding.UTF8.GetString(text.ToArray());
            }
        }

        static string Reason(WebException ex)
        {
            return ex.Status == WebExceptionStatus.TrustFailure
                ? "本机不信任 API 服务的 HTTPS 证书，或证书名称与访问地址不匹配。请使用证书中的域名作为地址，并确认本机信任该证书颁发机构。"
                : "无法连接 API 服务，请核对地址和端口，并确认 API 服务正在运行且允许本机访问。原因：" + ex.Message;
        }
    }
}
