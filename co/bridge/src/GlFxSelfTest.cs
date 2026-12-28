using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的汇兑损益结转（GlFx）部分：只测纯逻辑（请求校验、锁键、期间判断、科目挑选、汇兑损益科目、U8 提示原话、
    // U8 应用服务地址与错误正文、回读核对、类型转换、写入分类与预演登记），不连库、不加载 U8 组件、不发 HTTP。由 GlPostSelfTest 调用。
    internal static class GlFxSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckParseFull();
            CheckParseBad();
            CheckLocks();
            CheckAccounts();
            CheckTexts();
            CheckSave();
            CheckReplies();
            CheckToken();
            CheckRegistry();
        }

        static Dictionary<string, object> Body(object year, object period)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            if (year != null)
            {
                body["fiscal_year"] = year;
            }
            if (period != null)
            {
                body["period"] = period;
            }
            return body;
        }

        static void CheckParse()
        {
            GlFxAsk ask = GlFxReq.Parse(Body(2026, 9), 2026);
            Expect("defaults month", ask.Year == 2026 && ask.Period == 9 && ask.YearMonth == "202609");
            Expect("defaults options", ask.Accounts.Count == 0 && !ask.ByPerson && ask.Sign == "" && ask.No == 0 && !ask.ConfirmUnposted);
        }

        static void CheckParseFull()
        {
            Dictionary<string, object> body = Body(2026, 1);
            body["accounts"] = new object[] { "801", " 802 ", "801" };
            body["by_person"] = true;
            body["sign"] = "转";
            body["no"] = 12;
            body["confirm_unposted"] = true;
            GlFxAsk ask = GlFxReq.Parse(body, 0);
            Expect("full accounts", ask.Accounts.Count == 2 && ask.Accounts[1] == "802" && ask.YearMonth == "202601");
            Expect("full options", ask.ByPerson && ask.Sign == "转" && ask.No == 12 && ask.ConfirmUnposted);
        }

        static void CheckParseBad()
        {
            Bad("no year", delegate { GlFxReq.Parse(Body(null, 9), 0); });
            Bad("no period", delegate { GlFxReq.Parse(Body(2026, null), 0); });
            Bad("period range", delegate { GlFxReq.Parse(Body(2026, 13), 0); });
            Bad("login year", delegate { GlFxReq.Parse(Body(2025, 9), 2026); });
            Bad("accounts empty", delegate { GlFxReq.Parse(With("accounts", new object[0]), 0); });
            Bad("accounts text", delegate { GlFxReq.Parse(With("accounts", "801"), 0); });
            Bad("accounts item", delegate { GlFxReq.Parse(With("accounts", new object[] { "80-1" }), 0); });
            Bad("by_person text", delegate { GlFxReq.Parse(With("by_person", "yes"), 0); });
            Bad("sign long", delegate { GlFxReq.Parse(With("sign", "转账凭证"), 0); });
            Bad("no zero", delegate { GlFxReq.Parse(With("no", 0), 0); });
            Bad("no text", delegate { GlFxReq.Parse(With("no", "1"), 0); });
        }

        static Dictionary<string, object> With(string key, object value)
        {
            Dictionary<string, object> body = Body(2026, 9);
            body[key] = value;
            return body;
        }

        static void CheckLocks()
        {
            string keys = string.Join("|", GlFxReq.LockKeys(Body(2026, 9)));
            Expect("keys", keys == "gl:transfer:2026-9|gl:post|period:gl|new:gl");
            Expect("within", GlFxCheck.Within("2026-09-30", "2026-09-01", "2026-09-30")
                && !GlFxCheck.Within("2026-10-01", "2026-09-01", "2026-09-30") && !GlFxCheck.Within("2026-09-15", "", ""));
            Expect("sign same keys", string.Join("|", GlFxReq.LockKeys(With("sign", "汇"))) == keys);
        }

        static void CheckAccounts()
        {
            List<string[]> codes = new List<string[]>();
            codes.Add(new string[] { "801", "USD", "" });
            codes.Add(new string[] { "802", "USD", "AR" });
            codes.Add(new string[] { "803", "EUR", "" });
            List<string> all = GlFxCheck.Pick(codes, new List<string>());
            Expect("default pick", all.Count == 2 && all[0] == "801" && all[1] == "803");
            Expect("controlled", GlFxCheck.Controlled("AR") && GlFxCheck.Controlled("ap") && !GlFxCheck.Controlled(""));
            Expect("asked", GlFxCheck.Pick(codes, new List<string>(new string[] { "803" }))[0] == "803");
            Bad("asked controlled", delegate { GlFxCheck.Pick(codes, new List<string>(new string[] { "802" })); });
            Bad("asked missing", delegate { GlFxCheck.Pick(codes, new List<string>(new string[] { "804" })); });
            List<string[]> none = new List<string[]>();
            none.Add(new string[] { "802", "USD", "AR" });
            Expect("none 409", Status(delegate { GlFxCheck.Pick(none, new List<string>()); }) == 409);
            Expect("currencies", string.Join(",", GlFxCheck.Needed(codes, all).ToArray()) == "USD,EUR");
            Expect("fx account", GlFxCheck.FxAccount(Fx("1", "", "")) == "801");
            Expect("fx none", Status(delegate { GlFxCheck.FxAccount(new List<Dictionary<string, object>>()); }) == 409);
            Expect("fx not leaf", Status(delegate { GlFxCheck.FxAccount(Fx("0", "", "")); }) == 409);
            Expect("fx currency", Status(delegate { GlFxCheck.FxAccount(Fx("1", "USD", "")); }) == 409);
            Expect("fx measure", Status(delegate { GlFxCheck.FxAccount(Fx("1", "", "kg")); }) == 409);
        }

        static List<Dictionary<string, object>> Fx(string bend, string exch, string measure)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ccode"] = "801";
            row["bend"] = bend;
            row["cexch_name"] = exch;
            row["cmeasure"] = measure;
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(row);
            return rows;
        }

        static void CheckTexts()
        {
            Expect("unposted", GlFxNet.UnpostedText("{0}月之前有未记账凭证,\r\n是否继续结转?", 9) == "9月之前有未记账凭证,是否继续结转?");
            Expect("unposted empty", GlFxNet.UnpostedText(null, 3).StartsWith("3月", StringComparison.Ordinal));
            Expect("url default", GlFxConfig.Check("http://localhost:11525/u8api/fag") == "http://localhost:11525/u8api/fag/");
            Expect("url ip", GlFxConfig.Check("http://127.0.0.1:11525/u8api/fag/") == "http://127.0.0.1:11525/u8api/fag/");
            foreach (string bad in new string[] { "https://localhost:11525/", "http://198.51.100.7:11525/u8api/fag/", "localhost:11525",
                "http://user@localhost:11525/", "http://localhost:11525/?a=1", "" })
            {
                Expect("url bad " + bad, Throws(bad));
            }
            Expect("webapi", GlFxHttp.WebApiError("WebApiException:不能使用【应收系统】的受控科目") == "不能使用【应收系统】的受控科目");
            Expect("webapi quoted", GlFxHttp.WebApiError("\"WebApiException:凭证号重复\"") == "凭证号重复");
            Expect("webapi none", GlFxHttp.WebApiError("{\"id\":\"202609-3-198\"}") == null && GlFxHttp.WebApiError(null) == null);
        }

        static bool Throws(string url)
        {
            try
            {
                GlFxConfig.Check(url);
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        static void CheckSave()
        {
            GlFxJob job = Job();
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Saved("转", "198", "H1", GlFxReq.OutSign));
            rows.Add(Saved("转", "198", "H1", GlFxReq.OutSign));
            Expect("saved ok", GlFxSave.Problem(rows, job) == null);
            rows.Add(Saved("转", "198", "", GlFxReq.OutSign));
            Expect("no chain code", GlFxSave.Problem(rows, job) != null);
            rows[2] = Saved("转", "199", "H1", GlFxReq.OutSign);
            Expect("two vouchers", GlFxSave.Problem(rows, job) != null);
            rows[2] = Saved("转", "198", "H1", "期间损益");
            Expect("out sign", GlFxSave.Problem(rows, job) != null);
            GlFxLine line = GlFx.Saved(Saved("转", "198", "H1", GlFxReq.OutSign));
            Expect("saved line", line.Entry == 1 && line.Account == "801" && line.Debit == 0.0031m);
            Expect("saved line fc", line.Fc == 0m && line.Rate == 7.1234m);
            Expect("convert", (short)GlFxDto.Convert(typeof(short), 3) == 3 && (byte)GlFxDto.Convert(typeof(byte?), 9) == 9
                && GlFxDto.Convert(typeof(int?), null) == null);
            Expect("num", GlFxDto.Num("1.5") == 1.5m && GlFxDto.Num(null) == 0m);
        }

        // 回读没有凭证时按服务的回应定性；超时预算。
        static void CheckReplies()
        {
            GlFxJob plan = Job();
            Expect("rejected", Code(plan, 500, "WebApiException:凭证号重复") == "409 u8_rejected");
            Expect("not found", Code(plan, 404, "") == "502 u8_service_error");
            Expect("http error", Code(plan, 500, "boom") == "502 u8_service_error");
            Expect("timeout", Code(plan, 0, "") == "504 outcome_unknown");
            Expect("ok but none", Code(plan, 200, "{\"id\":\"x\"}") == "504 outcome_unknown");
            Expect("token 200", Code(plan, 200, "token失效,请重新登录") == "502 u8_service_error");
            Expect("token quoted", Code(plan, 401, "\"token失效,请重新登录\"") == "502 u8_service_error");
            long now = 1000L * TimeSpan.TicksPerSecond;
            Expect("budget config", GlFxSave.Budget(60, 0, now) == 60 && GlFxSave.Budget(60, now + 100 * TimeSpan.TicksPerSecond, now) == 60);
            Expect("budget left", GlFxSave.Budget(60, now + 40 * TimeSpan.TicksPerSecond, now) == 30);
            Expect("budget floor", GlFxSave.Budget(60, now + 3 * TimeSpan.TicksPerSecond, now) == 5);
            Expect("not connected", GlFxHttp.NotConnected(System.Net.WebExceptionStatus.ConnectFailure)
                && !GlFxHttp.NotConnected(System.Net.WebExceptionStatus.Timeout)
                && !GlFxHttp.NotConnected(System.Net.WebExceptionStatus.SendFailure));
            GlFxReply r404 = new GlFxReply { Sent = true, Status = 404, Body = "partial" };
            GlFxHttp.FailRead(r404, new System.IO.IOException("stream broken"));
            Expect("failread keeps 404", r404.Status == 404 && r404.Body == "" && GlSaveCheck.NotRun(r404).Status == 502);
            GlFxReply r500 = new GlFxReply { Sent = true, Status = 500, Body = "partial" };
            GlFxHttp.FailRead(r500, new System.IO.IOException("stream broken"));
            Expect("failread clears 500", r500.Status == 0 && r500.Body == "" && GlSaveCheck.NotRun(r500) == null);
        }

        // userToken 的控制字符（含折行 CRLF + 空格）在发送前拒绝；回应正文先去掉 token 再截断。
        static void CheckToken()
        {
            foreach (string bad in new string[] { "<a>\r\n b</a>", "<a>\n</a>", "<a>\0</a>", "<a>\t</a>", "" })
            {
                Expect("token bad", Status(delegate { GlFxHttp.CheckToken(bad); }) == 500);
            }
            GlFxHttp.CheckToken("<ufsoft><data><SignedToken id=\"X\" /></data></ufsoft>");
            Expect("scrub token", GlFxHttp.Scrub("echo TKN123 end", "TKN123") == "echo [token] end");
            Expect("scrub signed", GlFxHttp.Scrub("<SignedToken value=\"x", "other").IndexOf("SignedToken", StringComparison.Ordinal) < 0);
            Expect("scrub plain", GlFxHttp.Scrub("boom", "TKN") == "boom" && GlFxHttp.Scrub(null, "TKN") == "");
        }

        static Dictionary<string, object> Saved(string sign, string no, string chain, string outSign)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["inid"] = "1";
            row["csign"] = sign;
            row["ino_id"] = no;
            row["ccode"] = "801";
            row["md"] = "0.0031";
            row["mc"] = "0";
            row["md_f"] = "0";
            row["mc_f"] = "0";
            row["nfrat"] = "7.1234";
            row["cpzchcode"] = chain;
            row["coutsign"] = outSign;
            return row;
        }

        static GlFxJob Job()
        {
            GlFxPlan plan = new GlFxPlan();
            plan.Ask = GlFxReq.Parse(Body(2026, 9), 0);
            plan.OutNo = "GL0000000000001";
            GlFxJob job = GlFxSave.Job(plan);
            Expect("job", job.OutSign == GlFxReq.OutSign && job.Year == 2026 && job.Period == 9 && job.OutNo == plan.OutNo);
            return job;
        }

        static string Code(GlFxJob plan, int status, string body)
        {
            GlFxReply reply = new GlFxReply();
            reply.Sent = true;
            reply.Status = status;
            reply.Body = body;
            BridgeException ex = GlFxSave.NotSaved(plan, reply);
            return ex.Status.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + ex.Code;
        }

        static void CheckRegistry()
        {
            Expect("rule", PermRegistry.ForKey(GlFxReq.Rule) != null && GlFxReq.Rule != "write:gl:create");
            Expect("write", WriteGate.IsWrite(GlFxReq.Path));
            WriteRequestInfo info = WriteClass.Of(GlFxReq.Path, Body(2026, 9));
            Expect("class", info != null && info.Type == "gl" && info.Op == "voucher");
            Expect("dry", DryRunModes.Lookup("gl/transfer/fx", "", "", "") == DryRunModes.Validate
                && (string)MetaDryRun.Routes()["gl/transfer/fx"] == DryRunModes.Validate);
            Expect("action", GlFxReq.Action == "gl_transfer_fx" && GlFxReq.IsPath(GlFxReq.Path) && !GlFxReq.IsPath(GlTransferReq.PnlPath));
        }

        static int Status(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
            return 0;
        }

        static void Bad(string name, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request");
                return;
            }
            throw new InvalidOperationException("glfx " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("glfx " + name);
            }
        }
    }
}
