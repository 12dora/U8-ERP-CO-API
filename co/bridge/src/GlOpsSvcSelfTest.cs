using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // --selftest 的总账凭证状态操作经 U8 应用服务（GlOpsSvc）部分：只测纯逻辑（凭证 id、动作路径、请求正文、审核 code 与
    // WebApiException 的解析、回读定性表、目标状态、超时预算、配置开关、预演模式），不连库、不发 HTTP。由 GlPostSelfTest 调用。
    internal static class GlOpsSvcSelfTest
    {
        static readonly string[] Ops = new string[] { "void", "unvoid", "verify", "unverify", "sign", "unsign", "delete" };

        public static void Run()
        {
            CheckId();
            CheckBodies();
            CheckReplies();
            CheckVerdict();
            CheckReached();
            CheckBudget();
            CheckConfig();
            CheckDryRun();
            CheckLocks();
            CheckDeletable();
            CheckSignFirst();
        }

        static void CheckId()
        {
            Expect("id", GlOpsSvc.IdText("202611", "202611", "1", "1", 5) == "202611-1-5");
            Expect("id trim", GlOpsSvc.IdText(" 202601", " 202601", "12 ", "12 ", 1234) == "202601-12-1234");
            Expect("id mixed period", GlOpsSvc.IdText("202611", "202612", "1", "1", 5) == null);
            Expect("id mixed seq", GlOpsSvc.IdText("202611", "202611", "1", "2", 5) == null);
            Expect("id empty", GlOpsSvc.IdText("", "", "1", "1", 5) == null && GlOpsSvc.IdText(null, null, null, null, 5) == null);
            Expect("id month", GlOpsSvc.IdText("202613", "202613", "1", "1", 5) == null && GlOpsSvc.IdText("202600", "202600", "1", "1", 5) == null);
            Expect("id short", GlOpsSvc.IdText("2611", "2611", "1", "1", 5) == null);
            Expect("id seq zero", GlOpsSvc.IdText("202611", "202611", "0", "0", 5) == null);
            Expect("id sign", GlOpsSvc.IdText("-202611", "-202611", "1", "1", 5) == null);
            Expect("id no", GlOpsSvc.IdText("202611", "202611", "1", "1", 0) == null);
            // 空值按 -1 参与 MIN / MAX：部分行为空时两端不同，全为空时 -1 不是正数，都拒绝。
            Expect("id sql nulls", GlOpsSvc.IdSql.IndexOf("MIN(ISNULL(iYPeriod,-1))", StringComparison.Ordinal) > 0
                && GlOpsSvc.IdSql.IndexOf("MAX(ISNULL(isignseq,-1))", StringComparison.Ordinal) > 0);
            Expect("id null part", GlOpsSvc.IdText("-1", "202611", "1", "1", 5) == null && GlOpsSvc.IdText("202611", "202611", "-1", "1", 5) == null);
            Expect("id null all", GlOpsSvc.IdText("-1", "-1", "-1", "-1", 5) == null);
        }

        static void CheckBodies()
        {
            string[] paths = new string[] { "voucher/CancelVoucher", "voucher/RestoreVoucher", "voucher/VoucherAudit",
                "voucher/CancelVoucherAudit", "voucher/CashierSign", "voucher/CancelCashierSign", "voucher/DeleteVoucher" };
            for (int i = 0; i < Ops.Length; i++)
            {
                Expect("path " + Ops[i], GlOpsSvc.PathOf(Ops[i]) == paths[i]);
                Expect("name " + Ops[i], GlOpsSvc.NameOf(Ops[i]).Length > 0);
            }
            Expect("body void", GlOpsSvc.BodyOf("void", "202611-1-5") == "{\"id\":\"202611-1-5\"}");
            Expect("body unsign", GlOpsSvc.BodyOf("unsign", "202611-1-5") == "{\"id\":\"202611-1-5\"}");
            Expect("body verify", GlOpsSvc.BodyOf("verify", "202611-1-5") == "{\"id\":\"202611-1-5\",\"batch\":false}");
            Expect("body delete", GlOpsSvc.BodyOf("delete", "202611-1-5") == "[\"202611-1-5\"]");
        }

        static void CheckReplies()
        {
            Expect("audit ok", GlOpsSvc.AuditRefusal("{\"code\":200,\"id\":\"202611-1-5\",\"message\":\"\"}") == null);
            Expect("audit ok text", GlOpsSvc.AuditRefusal("{\"Code\":\"200\"}") == null);
            Expect("audit 400", GlOpsSvc.AuditRefusal("{\"code\":400,\"id\":\"x\",\"message\":\"此凭证有错,不能审核\"}") == "此凭证有错,不能审核");
            Expect("audit 500 bare", GlOpsSvc.AuditRefusal("{\"code\":\"500\"}") == "VoucherAudit 返回 code 500");
            Expect("audit none", GlOpsSvc.AuditRefusal("{\"id\":\"x\"}") == null && GlOpsSvc.AuditRefusal("") == null
                && GlOpsSvc.AuditRefusal(null) == null && GlOpsSvc.AuditRefusal("{bad") == null && GlOpsSvc.AuditRefusal("[1]") == null);
            Expect("rejected webapi", GlOpsSvc.Rejected("void", "WebApiException:已审核的凭证不能作废") == "已审核的凭证不能作废");
            Expect("rejected quoted", GlOpsSvc.Rejected("delete", "\"WebApiException:作废失败\"") == "作废失败");
            Expect("rejected verify code", GlOpsSvc.Rejected("verify", "{\"code\":400,\"message\":\"制单人和审核人不能同为一人\"}")
                == "制单人和审核人不能同为一人");
            Expect("rejected code only verify", GlOpsSvc.Rejected("sign", "{\"code\":400,\"message\":\"x\"}") == null);
            Expect("rejected none", GlOpsSvc.Rejected("void", "true") == null && GlOpsSvc.Rejected("void", null) == null);
        }

        // 回读定性表：(是否送出, HTTP 状态, 正文, 回读成功, 到达目标状态) → 状态码。
        static void CheckVerdict()
        {
            Expect("not sent", Verdict("void", false, 0, "", true, true) == "502 u8_service_error");
            Expect("ok", Verdict("void", true, 200, "true", true, true) == "ok");
            Expect("timeout reached", Verdict("sign", true, 0, "", true, true) == "ok");
            // U8 明确拒绝或没有执行：即使回读到目标状态（别人做的）也不算成功。
            Expect("rejected but reached", Verdict("void", true, 500, "WebApiException:凭证已作废", true, true) == "409 u8_rejected");
            Expect("audit code reached", Verdict("verify", true, 200, "{\"code\":400,\"message\":\"x\"}", true, true) == "409 u8_rejected");
            Expect("token reached", Verdict("unvoid", true, 200, "token失效,请重新登录", true, true) == "502 u8_service_error");
            Expect("404 reached", Verdict("delete", true, 404, "", true, true) == "502 u8_service_error");
            Expect("http error reached", Verdict("sign", true, 500, "boom", true, true) == "504 outcome_unknown");
            Expect("http error read failed", Verdict("sign", true, 503, "busy", false, false) == "504 outcome_unknown");
            Expect("read failed", Verdict("void", true, 200, "true", false, false) == "504 outcome_unknown");
            Expect("read failed timeout", Verdict("void", true, 0, "", false, false) == "504 outcome_unknown");
            Expect("read failed rejected", Verdict("void", true, 500, "WebApiException:作废失败", false, false) == "409 u8_rejected");
            Expect("webapi", Verdict("void", true, 500, "WebApiException:已审核的凭证不能作废", true, false) == "409 u8_rejected");
            Expect("audit code", Verdict("verify", true, 200, "{\"code\":400,\"message\":\"此凭证有错,不能审核\"}", true, false)
                == "409 u8_rejected");
            Expect("audit code ok not reached", Verdict("verify", true, 200, "{\"code\":200}", true, false) == "504 outcome_unknown");
            Expect("token", Verdict("unsign", true, 200, "token失效,请重新登录", true, false) == "502 u8_service_error");
            Expect("404", Verdict("delete", true, 404, "", true, false) == "502 u8_service_error");
            Expect("http error", Verdict("delete", true, 500, "boom", true, false) == "502 u8_service_error");
            Expect("timeout", Verdict("delete", true, 0, "", true, false) == "504 outcome_unknown");
            Expect("ok not reached", Verdict("unvoid", true, 200, "true", true, false) == "504 outcome_unknown");
            GlFxReply reply = Reply(false, 0, "");
            reply.Error = "refused";
            BridgeException ex = GlOpsSvc.Verdict(Key(), "void", reply, false, false);
            Expect("not sent text", ex.Message.IndexOf("U8FAGHttpPool", StringComparison.Ordinal) >= 0
                && ex.Message.IndexOf("未作废", StringComparison.Ordinal) >= 0);
            ex = GlOpsSvc.Verdict(Key(), "void", Reply(true, 500, "WebApiException:凭证已作废"), true, false);
            Expect("rejected text", ex.Message == "U8 拒绝作废凭证：凭证已作废");
            ex = GlOpsSvc.Verdict(Key(), "delete", Reply(true, 0, ""), true, false);
            Expect("unknown text", ex.Message.IndexOf("gl/vouchers/load", StringComparison.Ordinal) >= 0);
        }

        // 回读的目标状态：作废 iflag=1、取消作废 iflag 空、审核 ccheck 是本人、取消审核 ccheck 空、签字 ccashier 是本人、
        // 取消签字 ccashier 空、删除没有行；各行不一致一律不算。
        static void CheckReached()
        {
            Expect("void", GlOps.Reached("void", Head(1, "", ""), "张三") && !GlOps.Reached("void", Head(0, "", ""), "张三"));
            Expect("unvoid", GlOps.Reached("unvoid", Head(0, "", ""), "张三") && !GlOps.Reached("unvoid", Head(1, "", ""), "张三"));
            Expect("verify", GlOps.Reached("verify", Head(0, "张三", ""), "张三") && !GlOps.Reached("verify", Head(0, "李四", ""), "张三")
                && !GlOps.Reached("verify", Head(0, "", ""), "张三"));
            Expect("unverify", GlOps.Reached("unverify", Head(0, "", ""), "张三") && !GlOps.Reached("unverify", Head(0, "张三", ""), "张三"));
            Expect("sign", GlOps.Reached("sign", Head(0, "", "张三"), "张三") && !GlOps.Reached("sign", Head(0, "", ""), "张三"));
            Expect("unsign", GlOps.Reached("unsign", Head(0, "", ""), "张三") && !GlOps.Reached("unsign", Head(0, "", "张三"), "张三"));
            Expect("delete", GlOps.Reached("delete", null, "张三") && !GlOps.Reached("delete", Head(1, "", ""), "张三"));
            GlHead mixed = Head(1, "", "");
            mixed.Mixed = true;
            Expect("mixed", !GlOps.Reached("void", mixed, "张三") && !GlOps.Reached("void", null, "张三"));
        }

        static void CheckBudget()
        {
            long now = 1000L * TimeSpan.TicksPerSecond;
            Expect("budget config", GlOpsSvc.Budget(60, 0, now) == 60 && GlOpsSvc.Budget(60, now + 100 * TimeSpan.TicksPerSecond, now) == 60);
            Expect("budget left", GlOpsSvc.Budget(60, now + 40 * TimeSpan.TicksPerSecond, now) == 30);
            Expect("budget floor", GlOpsSvc.Budget(60, now + 3 * TimeSpan.TicksPerSecond, now) == 5);
        }

        static void CheckConfig()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            try
            {
                GlStateConfig.Load(map);
                Expect("config default", GlStateConfig.ViaService);
                map[GlStateConfig.Key] = false;
                GlStateConfig.Load(map);
                Expect("config off", !GlStateConfig.ViaService);
                map[GlStateConfig.Key] = "false";
                bool refused = false;
                try
                {
                    GlStateConfig.Load(map);
                }
                catch (InvalidOperationException)
                {
                    refused = true;
                }
                Expect("config string", refused);
            }
            finally
            {
                GlStateConfig.Load(new Dictionary<string, object>());
            }
        }

        // 预演模式不随开关：预演一律走 SQL 路径，rollback（与迁移前一致）；其他总账路由不受影响。
        static void CheckDryRun()
        {
            try
            {
                DryModes(DryRunModes.Rollback);
                Dictionary<string, object> map = new Dictionary<string, object>();
                map[GlStateConfig.Key] = false;
                GlStateConfig.Load(map);
                DryModes(DryRunModes.Rollback);
                Expect("dry other", DryRunModes.Lookup("gl/vouchers/create", "", "", "") == DryRunModes.Validate
                    && DryRunModes.Lookup("/u8co/v1/gl/vouchers/void", "", "", "") == DryRunModes.Rollback);
            }
            finally
            {
                GlStateConfig.Load(new Dictionary<string, object>());
            }
        }

        static void DryModes(string mode)
        {
            foreach (string op in Ops)
            {
                Expect("dry " + mode + " " + op, DryRunModes.Lookup("gl/vouchers/" + op, "", "gl_" + op, "") == mode
                    && (string)MetaDryRun.Routes()["gl/vouchers/" + op] == mode);
            }
        }

        // 锁键：凭证键之外另锁结账、记账、本期整理；预演（走 SQL）和修改等其他单张凭证路由只锁凭证键。
        static void CheckLocks()
        {
            foreach (string op in Ops)
            {
                string keys = string.Join("|", DocLocks.KeysOf(LockItem(op)));
                Expect("locks " + op, keys.IndexOf("gl:2026:11:转:5|period:gl|gl:post|gl:compact:2026-11", StringComparison.Ordinal) >= 0);
                WorkItem dry = LockItem(op);
                dry.DryRun = true;
                string[] dk = DocLocks.KeysOf(dry);
                Expect("locks dry " + op, Array.IndexOf(dk, "gl:2026:11:转:5") >= 0 && Array.IndexOf(dk, "period:gl") < 0);
            }
            string[] update = DocLocks.KeysOf(LockItem("update"));
            Expect("locks update", Array.IndexOf(update, "gl:2026:11:转:5") >= 0 && Array.IndexOf(update, "period:gl") < 0);
        }

        static WorkItem LockItem(string op)
        {
            WorkItem item = new WorkItem();
            item.Config = new BridgeConfig();
            item.Path = Requests.GlRoot + op;
            item.Date = "2026-11-29";
            item.Body = new Dictionary<string, object>();
            item.Body["period"] = 11;
            item.Body["sign"] = "转";
            item.Body["no"] = 5;
            return item;
        }

        // 删除前的第二次读：仍是已作废、未记账才交给服务。
        static void CheckDeletable()
        {
            GlOpsSvc.StillDeletable(Head(1, "", ""));
            GlHead posted = Head(1, "", "");
            posted.Posted = true;
            GlHead mixed = Head(1, "", "");
            mixed.Mixed = true;
            GlHead[] bad = new GlHead[] { null, Head(0, "", ""), posted, mixed };
            foreach (GlHead head in bad)
            {
                bool refused = false;
                try
                {
                    GlOpsSvc.StillDeletable(head);
                }
                catch (BridgeException ex)
                {
                    refused = ex.Status == 409;
                }
                Expect("deletable", refused);
            }
        }

        // 凭证类别不存在：真实执行（走服务）也先 400，与预演、迁移前一致；类别存在才进服务路径（这里无登录对象 → 500）。
        static void CheckSignFirst()
        {
            Func<WorkContext, string, int> keep = GlOps.SignSeqOf;
            try
            {
                GlStateConfig.Load(new Dictionary<string, object>());
                GlOps.SignSeqOf = delegate(WorkContext c, string sign) { throw GlReq.Bad("凭证类别 " + sign + " 不存在"); };
                foreach (string op in Ops)
                {
                    Expect("sign first " + op, RunStatus(op) == "400 bad_request");
                }
                GlOps.SignSeqOf = delegate(WorkContext c, string sign) { return 1; };
                Expect("sign then service", RunStatus("void") == "500 internal");
            }
            finally
            {
                GlOps.SignSeqOf = keep;
            }
        }

        static string RunStatus(string op)
        {
            try
            {
                GlOps.Run(new WorkContext(), Key(), op);
                return "ok";
            }
            catch (BridgeException ex)
            {
                return ex.Status.ToString(CultureInfo.InvariantCulture) + " " + ex.Code;
            }
        }

        static string Verdict(string op, bool sent, int status, string body, bool readOk, bool reached)
        {
            BridgeException ex = GlOpsSvc.Verdict(Key(), op, Reply(sent, status, body), readOk, reached);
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

        static GlKey Key()
        {
            GlKey key = new GlKey();
            key.Year = 2026;
            key.Period = 11;
            key.Sign = "转";
            key.No = 5;
            return key;
        }

        static GlHead Head(int flag, string checker, string cashier)
        {
            GlHead head = new GlHead();
            head.Lines = 2;
            head.Maker = "张三";
            head.Checker = checker;
            head.AuditDate = checker.Length > 0 ? "2026-11-29" : "";
            head.Cashier = cashier;
            head.Flag = flag;
            head.OutSys = "";
            head.OutNo = "";
            head.Date = "2026-11-29";
            return head;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("glops " + name);
            }
        }
    }
}
