using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的总账凭证保存回读核对（GlSaveCheck.Ours）与结果定性矩阵（GlSaveCheck.Verdict）、回应凭证号（GlSaveSvc.IdNo）、
    // 发送前的剩余时间。纯逻辑，不连库、不发 HTTP。由 GlSaveSvcSelfTest 调用。
    internal static class GlSaveCheckSelfTest
    {
        const string Since = "2026-11-29 10:00:00.000";
        const string Mark1 = "101/AAAA";

        public static void Run()
        {
            CheckOurs();
            CheckOursUpdate();
            CheckOursNew();
            CheckOursRed();
            CheckCode();
            CheckMatrix();
            CheckUpdateMatrix();
            CheckIdNo();
            CheckByOutNoKnown();
            CheckBudget();
            CheckPreSendAndSafe();
            CheckLockOwned();
        }

        static GlSaveAsk Ask(GlCarry carry)
        {
            GlKey key = new GlKey();
            key.Year = 2026;
            key.Period = 11;
            key.Sign = "转";
            key.No = 5;
            GlDraft draft = new GlDraft();
            draft.Sign = "转";
            draft.Lines.Add(Line("A6602", 1m, 0m));
            draft.Lines.Add(Line("2241", 0m, 1m));
            return GlSaveAsk.Of(key, 3, draft, new string[] { "2026-11-29", "张三" }, carry);
        }

        static GlLine Line(string account, decimal debit, decimal credit)
        {
            GlLine line = new GlLine();
            line.Account = account;
            line.Digest = "测试";
            line.Debit = debit;
            line.Credit = credit;
            return line;
        }

        static Dictionary<string, object> Row(int inid, string ccode, decimal md, decimal mc, string t)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["id"] = (100 + inid).ToString(System.Globalization.CultureInfo.InvariantCulture);
            row["inid"] = inid;
            row["ccode"] = ccode;
            row["md"] = md;
            row["mc"] = mc;
            row["cdigest"] = "测试";
            row["cbill"] = "张三";
            row["code"] = "PZ" + inid;
            row["t"] = t;
            row["mark"] = inid == 1 ? Mark1 : "102/BBBB";
            return row;
        }

        static List<Dictionary<string, object>> Two(string t)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Row(1, "A6602", 1.0000m, 0m, t));
            rows.Add(Row(2, "2241", 0m, 1.0000m, t));
            return rows;
        }

        static void CheckOurs()
        {
            GlSaveAsk ask = Ask(null);
            Expect("ours", GlSaveCheck.Ours(ask, Two("2026-11-29 10:00:00.350"), St(), null));
            Expect("ours tolerance", GlSaveCheck.Ours(ask, Two("2026-11-29 09:59:01.000"), St(), null));
            Expect("ours old", !GlSaveCheck.Ours(ask, Two("2026-11-29 09:58:59.000"), St(), null));
            Expect("ours no time", !GlSaveCheck.Ours(ask, Two(""), St(), null));
            Expect("ours no since", !GlSaveCheck.Ours(ask, Two("2026-11-29 10:00:01.000"), StartOf("", 0), null));
            Expect("ours empty", !GlSaveCheck.Ours(ask, new List<Dictionary<string, object>>(), St(), null));
            List<Dictionary<string, object>> rows = Two("2026-11-29 10:00:01.000");
            rows[0]["ccode"] = "a6602";
            Expect("ours account case", GlSaveCheck.Ours(ask, rows, St(), null));
            rows = Two("2026-11-29 10:00:01.000");
            rows[1]["mc"] = 2m;
            Expect("ours amount", !GlSaveCheck.Ours(ask, rows, St(), null));
            rows = Two("2026-11-29 10:00:01.000");
            rows[1]["cdigest"] = "别的";
            Expect("ours digest", !GlSaveCheck.Ours(ask, rows, St(), null));
            rows = Two("2026-11-29 10:00:01.000");
            rows[0]["cbill"] = "李四";
            Expect("ours maker", !GlSaveCheck.Ours(ask, rows, St(), null));
            rows = Two("2026-11-29 10:00:01.000");
            rows.RemoveAt(1);
            Expect("ours count", !GlSaveCheck.Ours(ask, rows, St(), null));
            rows = Two("2026-11-29 10:00:01.000");
            rows[1]["inid"] = 3;
            Expect("ours inid", !GlSaveCheck.Ours(ask, rows, St(), null));
        }

        // 修改：第 1 行还是保存前那一行时不是本次写的。
        static void CheckOursUpdate()
        {
            GlSaveAsk ask = Ask(new GlCarry());
            Expect("ours update same", !GlSaveCheck.Ours(ask, Two("2026-11-29 10:00:01.000"), St(), Mark1));
            Expect("ours update new", GlSaveCheck.Ours(ask, Two("2026-11-29 10:00:01.000"), St(), "99/OLD"));
        }

        static GlSaveStart StartOf(string since, long beforeId)
        {
            GlSaveStart start = new GlSaveStart();
            start.Since = since;
            start.BeforeId = beforeId;
            return start;
        }

        // 发送前的高水位：i_id 100（Two 的行是 101、102）。
        static GlSaveStart St()
        {
            return StartOf(Since, 100);
        }

        // 发送前就有的凭证（i_id 不大于高水位）不是本次写的：多份复制第 2 份被拒时第 1 份不会冒充，仍按 U8 的拒绝返回 409。
        static void CheckOursNew()
        {
            GlSaveAsk ask = Ask(null);
            List<Dictionary<string, object>> rows = Two("2026-11-29 10:00:01.000");
            Expect("ours above mark", GlSaveCheck.Ours(ask, rows, StartOf(Since, 100), null));
            Expect("ours old id", !GlSaveCheck.Ours(ask, rows, StartOf(Since, 101), null));
            Expect("ours old voucher", !GlSaveCheck.Ours(ask, rows, StartOf(Since, 102), null));
            rows[1]["id"] = "";
            Expect("ours no id", !GlSaveCheck.Ours(ask, rows, St(), null));
            Verdict("copy second rejected", Reply(500, "WebApiException:科目出现赤字"), Facts(false, false, false, false), false, 409, "u8_rejected");
        }

        // 红字分录（借方、贷方负数）同 DTO 的方向和舍入。
        static void CheckOursRed()
        {
            GlSaveAsk ask = Ask(null);
            ask.Draft.Lines[0] = Line("A6602", -50m, 0m);
            ask.Draft.Lines[1] = Line("2241", 0m, -50m);
            List<Dictionary<string, object>> rows = Two("2026-11-29 10:00:01.000");
            rows[0]["md"] = -50.0000m;
            rows[1]["mc"] = -50.0000m;
            Expect("ours red", GlSaveCheck.Ours(ask, rows, St(), null));
            rows[1]["mc"] = 0m;
            rows[1]["md"] = -50m;
            Expect("ours red side", !GlSaveCheck.Ours(ask, rows, St(), null));
        }

        static void CheckCode()
        {
            List<Dictionary<string, object>> rows = Two(Since);
            Expect("code all", GlSaveCheck.HasCode(rows));
            rows[1]["code"] = "";
            Expect("code missing", !GlSaveCheck.HasCode(rows));
            Expect("code none", !GlSaveCheck.HasCode(new List<Dictionary<string, object>>()));
        }

        static GlSaveFacts Facts(bool ours, bool code, bool rows, bool changed)
        {
            GlSaveFacts f = new GlSaveFacts();
            f.Ours = ours;
            f.OursCode = code;
            f.KeyRows = rows;
            f.KeyChanged = changed;
            return f;
        }

        // 新增：库里有几张带本次外部业务号的凭证，内容都没有认定为本次写的。
        static GlSaveFacts Sent(int count)
        {
            GlSaveFacts f = new GlSaveFacts();
            f.Sent = count;
            return f;
        }

        static GlFxReply Reply(int status, string body)
        {
            GlFxReply reply = new GlFxReply();
            reply.Sent = true;
            reply.Status = status;
            reply.Body = body;
            return reply;
        }

        static void CheckMatrix()
        {
            // 明确拒绝 + 同号的别人凭证（不是本次写的）→ 409，不报成功。
            Verdict("reject same no", Reply(500, "\"WebApiException:该凭证号已存在\""), Facts(false, false, true, false), false, 409, "u8_rejected");
            Expect("reject text", GlSaveCheck.Verdict(Key(), Reply(500, "WebApiException:日期不能滞后系统日期"), Facts(false, false, false, false),
                false).Message == "日期不能滞后系统日期");
            Expect("timeout ours", GlSaveCheck.Verdict(Key(), Reply(0, ""), Facts(true, true, true, false), false) == null);
            Expect("200 id ours", GlSaveCheck.Verdict(Key(), Reply(200, "{}"), Valid(Facts(true, true, true, false)), false) == null);
            Verdict("timeout not ours", Reply(0, ""), Facts(false, false, true, false), false, 504, "outcome_unknown");
            Verdict("500 nothing", Reply(500, "boom"), Facts(false, false, false, false), false, 504, "outcome_unknown");
            Verdict("200 no id", Reply(200, "{}"), Facts(false, false, false, false), false, 504, "outcome_unknown");
            // 外部业务号已在库里就是已经保存：U8 之后报错、或内容对不上，都不能报「未保存」（否则调用方会重复提交）。
            Verdict("sent then clue error", Reply(500, "WebApiException:生成凭证线索号失败：x"), Sent(1), false, 504, "outcome_unknown");
            Verdict("sent then any error", Reply(500, "WebApiException:x"), Sent(1), false, 504, "outcome_unknown");
            Verdict("sent timeout", Reply(0, ""), Sent(1), false, 504, "outcome_unknown");
            Expect("sent wording", GlSaveCheck.Verdict(Key(), Reply(0, ""), Sent(1), false).Message
                .IndexOf("凭证已保存", StringComparison.Ordinal) == 0);
            Verdict("sent twice", Reply(0, ""), Sent(2), false, 504, "outcome_unknown");
            Expect("sent twice wording", GlSaveCheck.Verdict(Key(), Reply(0, ""), Sent(2), false).Message
                .IndexOf("凭证可能已保存", StringComparison.Ordinal) == 0);
            Verdict("ours no code", Reply(0, ""), Facts(true, false, true, false), false, 504, "outcome_unknown");
            Verdict("id not ours", Reply(200, "{}"), Valid(Facts(false, false, true, false)), false, 504, "outcome_unknown");
            Verdict("token", Reply(200, "\"token失效\""), Facts(false, false, true, false), false, 502, "u8_service_error");
            Verdict("404", Reply(404, ""), Facts(false, false, false, false), false, 502, "u8_service_error");
            // 登录失效、404 先于回读结果：即使回读到了看似本次的凭证也是 502。
            Verdict("token before ours", Reply(200, "token失效"), Facts(true, true, true, false), false, 502, "u8_service_error");
            Verdict("404 before ours", Reply(404, ""), Facts(true, true, true, false), false, 502, "u8_service_error");
            // U8 明确报错（不含线索号）却回读到本次的凭证：不报成功，504。
            Verdict("reject ours", Reply(500, "WebApiException:x"), Facts(true, true, true, false), false, 504, "outcome_unknown");
            Verdict("reject ours no code", Reply(500, "WebApiException:x"), Facts(true, false, true, false), false, 504, "outcome_unknown");
            Expect("saved wording", GlSaveCheck.Verdict(Key(), Reply(0, ""), Facts(true, false, true, false), false).Message
                .IndexOf("凭证已保存", StringComparison.Ordinal) == 0);
            Expect("unknown wording", GlSaveCheck.Verdict(Key(), Reply(0, ""), Facts(false, false, false, false), false).Message
                .IndexOf("请先查询再决定是否重试", StringComparison.Ordinal) > 0);
        }

        static void CheckUpdateMatrix()
        {
            Verdict("update 500 unchanged", Reply(500, "boom"), Facts(false, false, true, false), true, 502, "u8_service_error");
            Verdict("update 500 changed", Reply(500, "boom"), Facts(false, false, true, true), true, 504, "outcome_unknown");
            Verdict("update 500 gone", Reply(500, "boom"), Facts(false, false, false, false), true, 504, "outcome_unknown");
            Verdict("update reject gone", Reply(500, "WebApiException:x"), Facts(false, false, false, false), true, 504, "outcome_unknown");
            Verdict("update reject changed", Reply(500, "WebApiException:x"), Facts(false, false, true, true), true, 504, "outcome_unknown");
            Verdict("update reject", Reply(500, "WebApiException:x"), Facts(false, false, true, false), true, 409, "u8_rejected");
            Verdict("update timeout unchanged", Reply(0, ""), Facts(false, false, true, false), true, 504, "outcome_unknown");
            Verdict("update token", Reply(200, "token失效"), Facts(false, false, true, true), true, 502, "u8_service_error");
            Expect("update ours", GlSaveCheck.Verdict(Key(), Reply(0, ""), Facts(true, true, true, true), true) == null);
        }

        static void CheckIdNo()
        {
            GlSaveAsk manual = Ask(null);
            manual.Known = true;
            Expect("idno same", GlSaveSvc.IdNo(manual, Reply(200, "{\"id\":\"202611-3-5\"}")) == 5);
            Expect("idno other", GlSaveSvc.IdNo(manual, Reply(200, "{\"id\":\"202611-3-6\"}")) == -1);
            Expect("idno not 200", GlSaveSvc.IdNo(manual, Reply(500, "{\"id\":\"202611-3-5\"}")) == 0);
            GlSaveAsk auto = Ask(null);
            auto.Key.No = 0;
            Expect("idno auto", GlSaveSvc.IdNo(auto, Reply(200, "{\"id\":\"202611-3-6\"}")) == 6);
            Expect("idno bad", GlSaveSvc.IdNo(auto, Reply(200, "{\"id\":\"202610-3-6\"}")) == -1);
            Expect("update known", Ask(new GlCarry()).Known);
            Expect("line sql", GlSaveSvc.LineSql.IndexOf("tvouchtime", StringComparison.Ordinal) > 0);
            Expect("line sql code", GlSaveSvc.LineSql.IndexOf("cpzchcode", StringComparison.Ordinal) > 0);
            Expect("line sql id", GlSaveSvc.LineSql.IndexOf("CONVERT(varchar(20), i_id) id", StringComparison.Ordinal) > 0);
            Expect("out no sql", GlSaveSvc.OutNoSql.IndexOf("coutno_id=? AND i_id > CONVERT(bigint, ?)", StringComparison.Ordinal) > 0);
            GlSaveAsk big = Ask(null);
            Expect("limit small", GlSaveSvc.Limit(big) == 1000);
            for (int i = 0; i < 1500; i++)
            {
                big.Draft.Lines.Add(Line("2241", 0m, 1m));
            }
            Expect("limit big", GlSaveSvc.Limit(big) == 1503);
        }

        // 发送前凭证号已知（Known=true）而按外部业务号找到的凭证号不同：不接受（Sent=1、Ours=false，不改写 key.No），Verdict 504 指出外部业务号与实际找到的号。
        static void CheckByOutNoKnown()
        {
            GlSaveAsk known = Ask(null);
            known.Key.No = 7;
            known.Known = true;
            known.OutNo = "GL0000000000007";
            List<Dictionary<string, object>> rows = Two("2026-11-29 10:00:01.000");
            rows[0]["ino_id"] = 8;
            rows[1]["ino_id"] = 8;
            GlSaveFacts f = GlSaveSvc.FactsByOutNo(known, 0, St(), rows);
            Expect("byoutno known mismatch", All(f.Sent == 1, !f.Ours, known.Key.No == 7, f.FoundNo == 8, f.OutNo == "GL0000000000007"));
            BridgeException mismatch = GlSaveCheck.Verdict(known.Key, Reply(0, ""), f, false);
            Expect("byoutno known 504", All(mismatch != null, mismatch.Status == 504, mismatch.Code == "outcome_unknown",
                mismatch.Message.StartsWith("凭证已保存（2026年11期 转-8）", StringComparison.Ordinal),
                mismatch.Message.Contains("GL0000000000007"), mismatch.Message.Contains("转-7")));
            GlSaveAsk auto = Ask(null);
            auto.Key.No = 0;
            auto.Known = false;
            GlSaveFacts ok = GlSaveSvc.FactsByOutNo(auto, 0, St(), rows);
            Expect("byoutno auto accept", All(ok.Sent == 1, ok.Ours, ok.OursCode, auto.Key.No == 8));
        }

        // 发送前剩余时间不足 SaveSeconds 不发送；GlSaveSvc 文案路由中性（不含复制提示）。
        static void CheckBudget()
        {
            long now = DateTime.UtcNow.Ticks;
            Expect("budget none", PeriodGlRun.Enough(0, now, GlSaveSvc.SaveSeconds));
            Expect("budget ok", PeriodGlRun.Enough(now + 30 * TimeSpan.TicksPerSecond, now, GlSaveSvc.SaveSeconds));
            Expect("budget short", !PeriodGlRun.Enough(now + 10 * TimeSpan.TicksPerSecond, now, GlSaveSvc.SaveSeconds));
            Expect("budget neutral", !GlSaveSvc.TimeShort.Contains("复制"));
            WorkContext ctx = new WorkContext { Item = new WorkItem { DeadlineUtcTicks = now + 10 * TimeSpan.TicksPerSecond } };
            bool refused = false;
            try
            {
                GlSaveSvc.RequireTime(ctx);
            }
            catch (BridgeException ex)
            {
                refused = ex.Status == 409 && ex.Code == "state_mismatch" && ex.Message == GlSaveSvc.TimeShort;
            }
            Expect("budget require", refused);
        }

        // 发送前意外异常（含读取登录凭据）转 502 u8_service_error「…，未保存」；发送中意外异常转 Sent=true 交由回读定性。
        static void CheckPreSendAndSafe()
        {
            BridgeException pre = GlSaveSvc.PreSendError(null, "取号", new InvalidOperationException("COM timeout"));
            Expect("presend 502", All(pre.Status == 502, pre.Code == "u8_service_error",
                pre.Message.EndsWith("，未保存", StringComparison.Ordinal), !pre.Message.Contains("COM timeout")));
            CheckReadToken();
            GlFxReply failed = GlSaveSvc.SendSafe(delegate { throw new InvalidOperationException("stream broken"); });
            Expect("sendsafe sent", All(failed.Sent, failed.Status == 0, failed.Error == "stream broken"));
        }

        static void CheckReadToken()
        {
            Expect("readtoken ok", GlSaveSvc.ReadToken(null, delegate { return "TKN"; }) == "TKN");
            BridgeException com = Catch(delegate { GlSaveSvc.ReadToken(null, delegate { throw new InvalidOperationException("SignedToken secret"); }); });
            Expect("readtoken com 502", All(com != null, com.Status == 502, com.Code == "u8_service_error",
                com.Message.EndsWith("，未保存", StringComparison.Ordinal)));
            BridgeException empty = Catch(delegate { GlSaveSvc.ReadToken(null, delegate { return ""; }); });
            Expect("readtoken check 500", All(empty != null, empty.Status == 500, empty.Code == "internal"));
        }

        static BridgeException Catch(Action run)
        {
            try
            {
                run();
                return null;
            }
            catch (BridgeException ex)
            {
                return ex;
            }
        }

        static bool All(params bool[] checks)
        {
            return Array.IndexOf(checks, false) < 0;
        }

        // 回写 / 补偿前的凭证归属核对：表头存在、每行外部业务号一致且分录号不重复才放行。
        static void CheckLockOwned()
        {
            GlHead head = new GlHead { Lines = 2, UniqueEntries = 2, OutNo = "AR0000000000001", MinOutNo = "AR0000000000001" };
            Expect("own ok", GlState.SameOutNo(head, "AR0000000000001"));
            Expect("own diff", !GlState.SameOutNo(head, "AR0000000000002"));
            Expect("own mixed outno", !GlState.SameOutNo(new GlHead { Lines = 4, UniqueEntries = 4, OutNo = "AR0000000000002", MinOutNo = "AR0000000000001" }, "AR0000000000002"));
            Expect("own dup inid", !GlState.SameOutNo(new GlHead { Lines = 4, UniqueEntries = 2, OutNo = "AR0000000000001", MinOutNo = "AR0000000000001" }, "AR0000000000001"));
            Expect("own empty", !GlState.SameOutNo(head, "") && !GlState.SameOutNo(null, "AR0000000000001")
                && !GlState.SameOutNo(new GlHead { Lines = 0, UniqueEntries = 0, OutNo = "AR0000000000001", MinOutNo = "AR0000000000001" }, "AR0000000000001"));
        }

        static GlKey Key()
        {
            return Ask(null).Key;
        }

        static GlSaveFacts Valid(GlSaveFacts f)
        {
            f.IdValid = true;
            return f;
        }

        static void Verdict(string name, GlFxReply reply, GlSaveFacts f, bool update, int status, string code)
        {
            BridgeException ex = GlSaveCheck.Verdict(Key(), reply, f, update);
            Expect("verdict " + name, ex != null);
            Expect("verdict " + name + " status", ex.Status == status);
            Expect("verdict " + name + " code", ex.Code == code);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("glsavecheck " + name);
            }
        }
    }
}
