using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;

namespace U8Co
{
    // --selftest 的月末结账总账步骤（经 U8 应用服务）部分：请求正文、MonthCheck 回应解析、拒绝消息、定性表、
    // 与其他模块的先后、部分完成的错误、配置开关。只跑纯函数，不连库、不发 HTTP。
    internal static class PeriodGlSvcSelfTest
    {
        const string At = "总账 2026 年 9 期：";
        const string AllTrue = "{\"GLUpper_Lower\":true,\"GLSum_Vouch\":true,\"GLSum_Ass\":true,\"GLAss_Vouch\":true,"
            + "\"GLSum_MultiAss\":true,\"GLAss_MultiAss\":true,\"GLMultiAss_Vouch\":true,\"GLMonthCheck\":true}";

        public static void Run()
        {
            CheckBodies();
            CheckParse();
            CheckParseOther();
            CheckMessage();
            CheckSettleVerdict();
            CheckCheckVerdict();
            CheckReached();
            CheckOrder();
            CheckPartial();
            CheckConfig();
        }

        static void CheckBodies()
        {
            Expect("check body", PeriodGlSvc.CheckBody(2026, 9) == "{\"iperiod\":9,\"iyear\":2026,\"isCloseAcc\":false}");
            Expect("close body", PeriodGlSvc.SettleBody(2026, 9, true)
                == "{\"iperiod\":9,\"iyear\":2026,\"isJz\":true,\"isCloseAcc\":false}");
            Expect("reopen body", PeriodGlSvc.SettleBody(2026, 12, false)
                == "{\"iperiod\":12,\"iyear\":2026,\"isJz\":false,\"isCloseAcc\":false}");
        }

        static void CheckParse()
        {
            PeriodGlCheck check = PeriodGlCheck.Parse(AllTrue);
            Expect("parse pass", check != null && check.Passed);
            check = PeriodGlCheck.Parse(AllTrue.Replace("\"GLMonthCheck\":true", "\"GLMonthCheck\":false"));
            Expect("parse overall", check != null && !check.Passed && check.Failed.Count == 1
                && check.Failed[0].StartsWith("结账条件不满足", StringComparison.Ordinal));
            // 对账某项不平而 GLMonthCheck 为真：同 U8 客户端放行（只记在 Failed 里）。
            check = PeriodGlCheck.Parse(AllTrue.Replace("\"GLAss_Vouch\":true", "\"GLAss_Vouch\":false"));
            Expect("parse one", check != null && check.Passed && check.Failed.Count == 1 && check.Failed[0] == "辅助账与明细账不平");
        }

        // 不认识的项、认不出的回应。
        static void CheckParseOther()
        {
            PeriodGlCheck check = PeriodGlCheck.Parse("{\"GLNew\":false,\"GLOther\":true,\"note\":\"x\",\"GLMonthCheck\":false,\"GLUpper_Lower\":false}");
            Expect("parse unknown", check != null && !check.Passed && check.Failed.Count == 3 && check.Failed[0] == "上下级科目不平"
                && check.Failed[2] == "GLNew");
            Expect("parse unknown false allowed", PeriodGlCheck.Parse("{\"GLNew\":false,\"GLMonthCheck\":true}").Passed);
            Expect("parse unknown pass", PeriodGlCheck.Parse("{\"GLMonthCheck\":true,\"x\":1}").Passed);
            string[] bad = new string[]
            {
                "", "[]", "\"WebApiException:x\"", "{}", "{\"GLSum_Vouch\":true}", "{\"GLMonthCheck\":\"true\"}",
                "{\"GLMonthCheck\":true,\"GLSum_Vouch\":null}", "{\"GLMonthCheck\":tr"
            };
            foreach (string body in bad)
            {
                Expect("parse bad " + body, PeriodGlCheck.Parse(body) == null);
            }
        }

        static void CheckMessage()
        {
            PeriodGlCheck check = PeriodGlCheck.Parse("{\"GLSum_Vouch\":false,\"GLMonthCheck\":false}");
            string plain = check.Message(2026, 9);
            Expect("message names", plain.StartsWith(At + "U8 月末结账检查未通过：总账与明细账不平、结账条件不满足", StringComparison.Ordinal)
                && plain.IndexOf("检查报告", StringComparison.Ordinal) < 0);
            check.Report = new List<string>(new string[] { "1. 本月未记账凭证共2张凭证", "付款凭证1号" });
            Expect("message report", check.Message(2026, 9).EndsWith("检查报告：1. 本月未记账凭证共2张凭证；付款凭证1号", StringComparison.Ordinal));
            Expect("line", PeriodGlCheck.Line("1.", "  应付系统：本月未结账 ") == "1. 应付系统：本月未结账");
            Expect("line blanks", PeriodGlCheck.Line("", "    资产 =   借      1.00") == "资产 = 借 1.00");
            Expect("line long", PeriodGlCheck.Line("", new string('a', 200)).Length == 81);
            Expect("line count", PeriodGlCheck.ReportLines == 10
                && PeriodGlCheck.ReportSql.StartsWith("SELECT TOP 10 ", StringComparison.Ordinal));
            Expect("line priority", PeriodGlCheck.ReportSql.IndexOf(" ORDER BY CASE WHEN ", StringComparison.Ordinal) > 0
                && PeriodGlCheck.ReportSql.IndexOf("LIKE N'%未结账%'", StringComparison.Ordinal) > 0
                && PeriodGlCheck.ReportSql.IndexOf("LIKE N'%不平%' THEN 0 ELSE 1 END, id", StringComparison.Ordinal) > 0);
        }

        static void CheckSettleVerdict()
        {
            Expect("not sent", Settle(false, 0, "", false, false) == "502 u8_service_error");
            Expect("reached", Settle(true, 200, "", true, true) == "ok");
            Expect("timeout reached", Settle(true, 0, "", true, true) == "ok");
            Expect("readback", Settle(true, 200, "", false, false) == "504 outcome_unknown");
            Expect("readback timeout", Settle(true, 0, "", false, false) == "504 outcome_unknown");
            Expect("timeout", Settle(true, 0, "", true, false) == "504 outcome_unknown");
            Expect("200 unchanged", Settle(true, 200, "", true, false) == "504 outcome_unknown");
            CheckSettleRefused();
            BridgeException ex = PeriodGlSvc.SettleVerdict(At, false, Reply(true, 500, "{\"message\":\"原话\"}"), true, true);
            Expect("reopen text", ex.Message == At + "U8 拒绝取消结账：原话");
        }

        // U8 明确拒绝或没有执行。
        static void CheckSettleRefused()
        {
            Refused(500, "\"WebApiException:不能结账\"", "409 u8_rejected");
            Refused(200, "\"WebApiException:不能结账\"", "409 u8_rejected");
            Refused(500, "{\"message\":\"不能结账\"}", "409 u8_rejected");
            Generic(500, "{\"Message\":\"An error has occurred.\"}");
            Refused(500, "\"token失效\"", "502 u8_service_error");
            Refused(200, "token失效,请重新登录", "502 u8_service_error");
            Refused(404, "", "502 u8_service_error");
            Generic(503, "x");
        }

        // 其他 HTTP 错误不能说明没执行：回读仍是原状态 502，已是目标状态或回读失败 504。
        static void Generic(int status, string body)
        {
            string name = "generic " + status.ToString(CultureInfo.InvariantCulture);
            Expect(name + " reached", Settle(true, status, body, true, true) == "504 outcome_unknown");
            Expect(name + " unchanged", Settle(true, status, body, true, false) == "502 u8_service_error");
            Expect(name + " read failed", Settle(true, status, body, false, false) == "504 outcome_unknown");
        }

        // 回读到目标状态（别人做的）、没到、回读失败都是同一个结果：不算成功，也不报结果未知。
        static void Refused(int status, string body, string want)
        {
            string name = "refused " + status.ToString(CultureInfo.InvariantCulture) + " " + body;
            Expect(name + " reached", Settle(true, status, body, true, true) == want);
            Expect(name + " unchanged", Settle(true, status, body, true, false) == want);
            Expect(name + " read failed", Settle(true, status, body, false, false) == want);
        }

        // 检查不改结账标志：超时也是确定的未结账（502），不报结果未知。
        static void CheckCheckVerdict()
        {
            Expect("check ok", Check(true, 200, AllTrue) == "ok");
            Expect("check not sent", Check(false, 0, "") == "502 u8_service_error");
            Expect("check timeout", Check(true, 0, "") == "502 u8_service_error");
            Expect("check refused", Check(true, 500, "\"WebApiException:x\"") == "409 u8_rejected");
            Expect("check 500", Check(true, 500, "oops") == "502 u8_service_error");
            Expect("check 404", Check(true, 404, "") == "502 u8_service_error");
            Expect("check token", Check(true, 200, "\"token失效\"") == "502 u8_service_error");
            Expect("connect", GlFxHttp.NotConnected(WebExceptionStatus.ConnectFailure));
        }

        static void CheckReached()
        {
            Expect("close both", PeriodGlSvc.Reached(true, false, "1", "1") && !PeriodGlSvc.Reached(true, false, "1", "0")
                && !PeriodGlSvc.Reached(true, false, "0", "1"));
            Expect("close adjust", PeriodGlSvc.Reached(true, true, "1", "0") && !PeriodGlSvc.Reached(true, true, "0", "0"));
            Expect("reopen both", PeriodGlSvc.Reached(false, false, "0", "0") && !PeriodGlSvc.Reached(false, false, "0", "1"));
            Expect("reopen adjust", PeriodGlSvc.Reached(false, true, "0", "1") && !PeriodGlSvc.Reached(false, true, "1", "0"));
        }

        static void CheckOrder()
        {
            PeriodRun run = Through();
            Expect("sql all", PeriodGlRun.Pick(run, true).Count == 0 && PeriodGlRun.Pick(run, false).Count == 4);
            run.GlViaService = true;
            Expect("tran order", Text(PeriodGlRun.Pick(run, false)) == "0:8,2:8");
            Expect("service order", Text(PeriodGlRun.Pick(run, true)) == "6:8,6:9");
            Expect("commit no service", PeriodGlRun.Commits(2, 2) && PeriodGlRun.Commits(0, 0));
            Expect("commit mixed", PeriodGlRun.Commits(2, 4));
            Expect("commit gl only", !PeriodGlRun.Commits(0, 1));
            long now = 1000L * TimeSpan.TicksPerSecond;
            Expect("time", PeriodGlRun.Enough(0, now, 25) && PeriodGlRun.Enough(now + 25 * TimeSpan.TicksPerSecond, now, 25)
                && !PeriodGlRun.Enough(now + 24 * TimeSpan.TicksPerSecond, now, 25));
        }

        static void CheckPartial()
        {
            PeriodRun run = Through();
            run.GlViaService = true;
            BridgeException failed = new BridgeException(409, "state_mismatch", "x");
            Expect("partial none", PeriodGlRun.Partial(run, new List<int[]>(), failed) == failed);
            List<int[]> done = PeriodGlRun.Pick(run, false);
            done.Add(run.Steps[2]);
            BridgeException ex = PeriodGlRun.Partial(run, done, new BridgeException(504, "outcome_unknown", "y"));
            Expect("partial code", ex.Status == 504 && ex.Code == "outcome_unknown" && ex.Message.StartsWith("y。", StringComparison.Ordinal));
            Expect("partial text", ex.Message.IndexOf("已结账并提交", StringComparison.Ordinal) > 0
                && ex.Message.IndexOf("采购管理 2026 年 8 期、库存管理 2026 年 8 期、总账 2026 年 8 期", StringComparison.Ordinal) > 0);
            Expect("partial detail", ((List<object>)ex.Detail["done"]).Count == 3 && ((List<object>)ex.Detail["pending"]).Count == 1);
            Expect("partial idempotent", ReferenceEquals(PeriodGlRun.Partial(run, done, ex), ex));
            BridgeException withReason = Reasons.WithReason(new BridgeException(422, "login_failed", "账套年度不存在"), Reasons.YearMissing);
            BridgeException partialReason = PeriodGlRun.Partial(run, done, withReason);
            Expect("partial keeps reason", partialReason.Status == 422 && partialReason.Code == "login_failed"
                && (string)partialReason.Detail["reason"] == Reasons.YearMissing
                && ((List<object>)partialReason.Detail["done"]).Count == 3
                && ((List<object>)partialReason.Detail["pending"]).Count == 1
                && partialReason.Message.IndexOf("已结账并提交", StringComparison.Ordinal) > 0);
            done.Add(run.Steps[3]);
            Expect("summary range", PeriodGlRun.Summary(done).EndsWith("总账 2026 年 8 期至 2026 年 9 期", StringComparison.Ordinal));
        }

        static void CheckConfig()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            try
            {
                GlCloseConfig.Load(map);
                Expect("config default", GlCloseConfig.ViaService);
                map[GlCloseConfig.Key] = false;
                GlCloseConfig.Load(map);
                Expect("config off", !GlCloseConfig.ViaService);
                map[GlCloseConfig.Key] = "false";
                bool refused = false;
                try
                {
                    GlCloseConfig.Load(map);
                }
                catch (InvalidOperationException)
                {
                    refused = true;
                }
                Expect("config string", refused);
            }
            finally
            {
                GlCloseConfig.Load(new Dictionary<string, object>());
            }
        }

        // through 到 2026 年 9 期：采购 8、库存 8、总账 8、总账 9（执行顺序，总账最后）。
        static PeriodRun Through()
        {
            PeriodRun run = new PeriodRun();
            run.Ask = new PeriodAsk();
            run.Ask.Close = true;
            run.Ask.Through = true;
            run.Steps.Add(new int[] { PeriodModules.Pu, 2026, 8 });
            run.Steps.Add(new int[] { PeriodModules.St, 2026, 8 });
            run.Steps.Add(new int[] { PeriodModules.Gl, 2026, 8 });
            run.Steps.Add(new int[] { PeriodModules.Gl, 2026, 9 });
            return run;
        }

        static string Text(List<int[]> steps)
        {
            List<string> parts = new List<string>();
            foreach (int[] step in steps)
            {
                parts.Add(PeriodGate.N(step[0]) + ":" + PeriodGate.N(step[2]));
            }
            return string.Join(",", parts.ToArray());
        }

        static string Settle(bool sent, int status, string body, bool readOk, bool reached)
        {
            return Code(PeriodGlSvc.SettleVerdict(At, true, Reply(sent, status, body), readOk, reached));
        }

        static string Check(bool sent, int status, string body)
        {
            return Code(PeriodGlSvc.CheckVerdict(Reply(sent, status, body)));
        }

        static string Code(BridgeException ex)
        {
            return ex == null ? "ok" : ex.Status.ToString(CultureInfo.InvariantCulture) + " " + ex.Code;
        }

        static GlFxReply Reply(bool sent, int status, string body)
        {
            GlFxReply reply = new GlFxReply();
            reply.Sent = sent;
            reply.Status = status;
            reply.TimedOut = sent && status == 0;
            reply.Body = body;
            return reply;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("period gl " + name);
            }
        }
    }
}
