using System;

namespace U8CoManager
{
    public static partial class SelfTest
    {
        static LoginRequest GuideLogin()
        {
            return new LoginRequest { Account = " 801 ", Year = "2026", Date = "2026-01-15", Operator = "op'张\"\\", Password = "x" };
        }

        static GuideCall GuideLoad()
        {
            return GuideCall.Load("https://u8co.example.com/it's/", GuideLogin(), GuideType.All()[0], 1000123);
        }

        static void BuildsGuideCalls()
        {
            GuideType type = GuideType.All()[3];
            const string Start = "{\"acc\":\"801\",\"year\":\"2026\",\"date\":\"2026-01-15\",\"operator\":\"op'\\u5f20\\\"\\\\\",\"type\":\"purchase_order\",";
            GuideCall newest = GuideCall.Newest("http://127.0.0.1:18090/", GuideLogin(), type);
            Same("http://127.0.0.1:18090/v1/co/vouchers/search?fields=items.id,items.partner_name", newest.Url);
            Same(Start + "\"order\":\"desc\",\"limit\":1,\"password\":\"a\\\"\\\\\\u5bc6\"}", newest.Body("a\"\\密"));
            GuideCall load = GuideCall.Load("http://127.0.0.1:18090", GuideLogin(), type, 1000123);
            Same("http://127.0.0.1:18090/v1/co/vouchers/load?fields=head.dpodate,head.cvencode,lines.cinvcode,lines.iquantity", load.Url);
            Same(Start + "\"id\":1000123,\"password\":\"\"}", load.Body(null));
            Same("op'张\"\\", JsonMap.Parse(load.Body("x")).Text("operator"));
        }

        static void ChecksGuideAddress()
        {
            Same("https://u8co.example.com/a", GuideCall.Address(" https://U8co.example.com/a// "));
            Same("http://[::1]:18090", GuideCall.Address("http://[::1]:18090"));
            foreach (string bad in new string[] { null, "", "192.0.2.20:18090", "ftp://192.0.2.20", "http://a:b@192.0.2.20", "http://192.0.2.20/?a=1", "http://192.0.2.20/#a" })
            {
                Same("API 服务地址须以 http:// 或 https:// 开头，例如 https://u8co.example.com。", GuideProblem(delegate { GuideCall.Address(bad); }));
            }
        }

        static void WritesGuideExamples()
        {
            GuideCall call = GuideLoad();
            string shell = GuideExamples.PowerShell(call);
            string curl = GuideExamples.Curl(call);
            string sharp = GuideExamples.CSharp(call);
            Contains(shell, "$url = '" + call.Url.Replace("'", "''") + "'\r\n");
            Contains(shell, "$body = '" + call.Open.Replace("'", "''") + "' + (ConvertTo-Json $password) + '}'\r\n");
            Contains(curl, "url='" + call.Url.Replace("'", "'\\''") + "'\n");
            Contains(curl, "body='" + call.Open.Replace("'", "'\\''") + "'\"\\\"$password\\\"}\"\n");
            // 密钥和请求体只在 printf（bash 内部命令）里出现，不进 curl 的命令行。
            string command = curl.Substring(curl.IndexOf("curl -sS"));
            Same("True", (command.IndexOf("$key") < 0 && command.IndexOf("$body") < 0 && command.IndexOf("$password") < 0).ToString());
            Contains(shell, "$handler.AllowAutoRedirect = $false\r\n");
            Contains(sharp, "AllowAutoRedirect = false");
            Contains(sharp, "string url = @\"" + call.Url + "\";\r\n");
            Contains(sharp, "string body = @\"" + call.Open.Replace("\"", "\"\"") + "\" + \"\\\"\" + password + \"\\\"}\";\r\n");
            Same("-1", curl.IndexOf('\r').ToString());
            foreach (string text in new string[] { shell, curl, sharp })
            {
                Same("True", (text.IndexOf("<url>") < 0 && text.IndexOf("<open>") < 0 && !text.EndsWith("\n")).ToString());
                foreach (char c in text)
                {
                    Same("True", (c <= '~').ToString());
                }
            }
        }

        static void ReadsGuideReplies()
        {
            GuideType type = GuideType.All()[0];
            GuideFound found = GuideReplies.Found(new ApiReply { Status = 200, Body = SampleGuide.Search }, type);
            Same("1000123|示例客户", found.Id + "|" + found.PartnerName);
            GuideDocument read = GuideReplies.Document(new ApiReply { Status = 200, Body = SampleGuide.Load }, type, found);
            Same("0000000123|2026-01-15|C900001 示例客户|2 行", read.Number + "|" + read.Date + "|" + read.Partner + "|" + read.Lines);
            GuideDocument masked = GuideReplies.Document(new ApiReply { Status = 200, Body = "{\"ok\":true,\"id\":7,\"head\":{\"ddate\":null},\"lines\":[{}],\"lines_truncated\":true}" }, type, new GuideFound { Id = 7 });
            Same("—|—|—|1 行以上", masked.Number + "|" + masked.Date + "|" + masked.Partner + "|" + masked.Lines);
        }

        static void RejectsMalformedGuideReplies()
        {
            const string Wrong = "应答格式不符，请核对 API 服务地址。";
            foreach (string rest in new string[] { "", ",\"id\":7", ",\"lines\":[]", ",\"id\":8,\"lines\":[]", ",\"id\":\"7\",\"lines\":[]", ",\"id\":7,\"lines\":{}", ",\"id\":7,\"lines\":[{},1]" })
            {
                ApiReply reply = new ApiReply { Status = 200, Body = "{\"ok\":true,\"head\":{}" + rest + "}" };
                Same(Wrong, GuideProblem(delegate { GuideReplies.Document(reply, GuideType.All()[0], new GuideFound { Id = 7 }); }));
            }
            Same(Wrong, GuideFailure(200, "{\"ok\":true}"));
            Same(Wrong, GuideFailure(200, "{\"ok\":true,\"order_applied\":true,\"items\":[{\"id\":\"a\"}]}"));
        }

        static void LimitsGuideReplies()
        {
            Same("中文", ApiCaller.ReadText(new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes("中文"))));
            Same(ApiCaller.MaxBytes.ToString(), ApiCaller.ReadText(new System.IO.MemoryStream(new byte[ApiCaller.MaxBytes])).Length.ToString());
            Contains(GuideProblem(delegate { ApiCaller.ReadText(new System.IO.MemoryStream(new byte[ApiCaller.MaxBytes + 1])); }), "应答超过 4 MB");
        }

        static void SuggestsGuideAddress()
        {
            Same("https://u8co.example.com:18090", GuideCall.Suggested(new ListenInfo { Address = "https://192.0.2.20:18090", CertificateHost = Readers.HostName("u8co.example.com") }));
            Same("https://127.0.0.1:18090", GuideCall.Suggested(new ListenInfo { Address = "https://127.0.0.1:18090", CertificateHost = "u8co.example.com" }));
            Same("http://192.0.2.20:18090", GuideCall.Suggested(new ListenInfo { Address = "http://192.0.2.20:18090" }));
            foreach (string name in new string[] { null, "", "*.example.com", "192.0.2.20", "localhost", "示例 证书" })
            {
                Same(null, Readers.HostName(name));
            }
        }

        // 关闭后才返回的结果不再改变对话框，正在进行的请求收到取消。
        static void IgnoresLateGuideAnswers()
        {
            Sample sample = new Sample();
            ShellViewModel shell = new ShellViewModel(sample, new SampleJobs(), new SampleDesktop());
            shell.Page = shell.Pages[0];
            GuideDialog dialog = GuideScenes.Open(shell);
            dialog.AcceptCommand.Execute(null);
            dialog.Key = "x";
            bool canClose = false;
            bool cancelled = false;
            sample.GuidePosting = delegate(System.Threading.CancellationToken cancel)
            {
                canClose |= dialog.CancelCommand.CanExecute(null);
                shell.CloseDialog();
                cancelled = cancel.IsCancellationRequested;
            };
            dialog.AcceptCommand.Execute(null);
            Same("True|True|True|True", canClose + "|" + cancelled + "|" + (dialog.Document == null) + "|" + dialog.OnRead);
        }

        static void DescribesGuideErrors()
        {
            Same("缺少或无效的访问令牌（unauthorized）。请核对密钥是否完整，是否已停用、已过期，或只允许其他计算机使用。", GuideFailure(401, SampleGuide.Error("unauthorized", "缺少或无效的访问令牌")));
            Same("U8 许可点数已满（u8_license_full）。稍后重试", GuideFailure(503, SampleGuide.Error("u8_license_full", "U8 许可点数已满。")));
            Same("这个地址返回的不是 API 服务的应答（HTTP 404），请核对地址。", GuideFailure(404, "<html></html>"));
            Same("这个地址返回的不是 API 服务的应答（HTTP 200），请核对地址。", GuideFailure(200, "{}"));
            Contains(GuideFailure(200, "{\"ok\":true,\"items\":[],\"order_applied\":true}"), "没有读到销售订单");
            Contains(GuideFailure(200, "{\"ok\":true,\"items\":[{\"id\":1}],\"order_applied\":false}"), "请先更新 U8 连接服务");
        }

        static string GuideFailure(int status, string body)
        {
            return GuideProblem(delegate { GuideReplies.Found(new ApiReply { Status = status, Body = body }, GuideType.All()[0]); });
        }

        static string GuideProblem(Action work)
        {
            try
            {
                work();
                return null;
            }
            catch (ToolException ex)
            {
                return ex.Message;
            }
        }

        static void Contains(string text, string part)
        {
            if (text == null || !text.Contains(part))
            {
                throw new InvalidOperationException("[" + text + "] 中没有 [" + part + "]");
            }
        }
    }
}
