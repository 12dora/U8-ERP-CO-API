using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的销售出库单复合修改参数（SaleOutJointReq）：dispatch、reverify 的形状，别的类型 400，锁键。不连库。
    internal static class SaleOutJointSelfTest
    {
        public static void Run()
        {
            VoucherKind so = Kinds.Find("sale_out");
            SaleOutJoint none = SaleOutJointReq.Parse(new Dictionary<string, object>(), so);
            Expect("none", !none.Active && none.DispatchId == 0 && !none.Reverify);
            Dictionary<string, object> body = Body(Disp(7, Line(70, 12m), " 文本A "), true);
            SaleOutJoint joint = SaleOutJointReq.Parse(body, so);
            Expect("parse", joint.Active && joint.Reverify && joint.DispatchId == 7 && joint.DispatchLines.Length == 1
                && joint.Reason == "文本A");
            Dictionary<string, object> line = (Dictionary<string, object>)joint.DispatchLines[0];
            Expect("line", (int)line["line_id"] == 70 && (decimal)line["iquantity"] == 12m);
            Expect("reverify only", SaleOutJointReq.Parse(Body(null, true), so).Active);
            Refused("other kind", Body(null, true), Kinds.Find("dispatch"), "reverify");
            Refused("flag type", Body(null, "yes"), so, "reverify");
            Refused("disp id", Body(Disp(0, Line(70, 1m), null), null), so, "dispatch.id");
            Refused("qty", Body(Disp(7, Line(70, 0m), null), null), so, "dispatch.lines.0.iquantity");
            Dictionary<string, object> extra = Line(70, 1m);
            extra["cmemo"] = "x";
            Refused("line key", Body(Disp(7, extra, null), null), so, "dispatch.lines.0.cmemo");
            Dictionary<string, object> twice = Disp(7, Line(70, 1m), null);
            ((ArrayList)twice["lines"]).Add(Line(70, 2m));
            Refused("dup", Body(twice, null), so, "dispatch.lines.1.line_id");
            CheckDate(so);
            CheckUnverify(so);
            CheckSalePeriod();
            CheckLocks(so, body);
            CheckImplied(body);
            CheckLost();
            CheckReadOnly();
        }

        // dispatch.ddate：只改日期（不带 lines）可以；日期规整；写法不对、两样都没有 400。
        static void CheckDate(VoucherKind so)
        {
            Dictionary<string, object> disp = Disp(7, Line(70, 1m), null);
            disp["ddate"] = " 2026-02-03 ";
            SaleOutJoint both = SaleOutJointReq.Parse(Body(disp, null), so);
            Expect("date", both.DispatchDate == "2026-02-03" && both.DispatchLines.Length == 1);
            Dictionary<string, object> only = DateOnly(7, "2026-02-03");
            SaleOutJoint dated = SaleOutJointReq.Parse(Body(only, null), so);
            Expect("date only", dated.Active && dated.DispatchDate == "2026-02-03" && dated.DispatchLines.Length == 0);
            Refused("date bad", Body(DateOnly(7, "2026/02/03"), null), so, "dispatch.ddate");
            Dictionary<string, object> number = DateOnly(7, null);
            number["ddate"] = 20260203;
            Refused("date number", Body(number, null), so, "dispatch.ddate");
            Refused("date none", Body(DateOnly(7, null), null), so, "dispatch.lines");
        }

        // unverify：只弃审不再审核；与 reverify 同时为 true 400；连带写入只有 (sale_out, unverify)。
        static void CheckUnverify(VoucherKind so)
        {
            Dictionary<string, object> body = Body(DateOnly(7, "2026-02-03"), null);
            body[SaleOutJointReq.UnverifyKey] = true;
            SaleOutJoint off = SaleOutJointReq.Parse(body, so);
            Expect("unverify", off.Active && off.Unverify && !off.Reverify);
            Dictionary<string, object> only = new Dictionary<string, object>();
            only[SaleOutJointReq.UnverifyKey] = true;
            Expect("unverify only", SaleOutJointReq.Parse(only, so).Active);
            only[SaleOutJointReq.UnverifyKey] = "yes";
            Refused("unverify type", only, so, "unverify");
            only[SaleOutJointReq.UnverifyKey] = true;
            Refused("unverify other kind", only, Kinds.Find("dispatch"), "unverify");
            only[SaleOutJointReq.ReverifyKey] = true;
            Refused("unverify with reverify", only, so, "unverify");
            only[SaleOutJointReq.ReverifyKey] = false;
            Expect("unverify reverify false", SaleOutJointReq.Parse(only, so).Unverify);
            Dictionary<string, object> full = new Dictionary<string, object>(body);
            full["type"] = "sale_out";
            full["id"] = 9;
            full["acc"] = "801";
            WriteRequestInfo info = WriteClass.Of(SaleOutJointImplied.Update, full);
            List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>> got = SaleOutJointImplied.Of(info, full);
            Expect("unverify implied count", got.Count == 2);
            CheckPair("unverify implied change", got[0], "dispatch", VoucherChange.Op, VoucherChange.Path, 7);
            CheckPair("unverify implied off", got[1], "sale_out", "unverify", SaleOutJointImplied.Verify, 9);
            Expect("unverify implied action", (string)got[1].Value["action"] == "unverify");
        }

        // 销售管理结账：期间查不到、GL_mend 没有行都按已结账；表头 ddate 规整、写法不对 400。
        static void CheckSalePeriod()
        {
            int[] p = new int[] { 2026, 8 };
            Expect("sa flag holdlock", SalePeriodGate.FlagSql.IndexOf("WITH (HOLDLOCK, ROWLOCK)", StringComparison.Ordinal) >= 0);
            Expect("sa flag no lock", PeriodFlag.Sql(PeriodFlag.Sale, false)
                == "select convert(varchar(10), isnull(bflag_SA,0)) from GL_mend where iyear=? and iperiod=?");
            Expect("sa no period", SalePeriodGate.ClosedOf(null, PeriodState.Open));
            Expect("sa no row", PeriodFlag.Of(null) == PeriodState.Missing && SalePeriodGate.ClosedOf(p, PeriodState.Missing));
            Expect("sa closed", PeriodFlag.Of("1") == PeriodState.Closed && SalePeriodGate.ClosedOf(p, PeriodState.Closed));
            Expect("sa open", PeriodFlag.Of(" 0 ") == PeriodState.Open && !SalePeriodGate.ClosedOf(p, PeriodState.Open));
            Dictionary<string, string> head = new Dictionary<string, string>();
            Expect("sa head none", SalePeriodGate.HeadDate(head) == null);
            head["DDate"] = "2026-02-03 00:00:00";
            Expect("sa head", SalePeriodGate.HeadDate(head) == "2026-02-03");
            head["DDate"] = "x";
            try
            {
                SalePeriodGate.HeadDate(head);
                Expect("sa head bad", false);
            }
            catch (BridgeException ex)
            {
                Expect("sa head bad field", ex.Status == 400 && ex.Field == "head.DDate");
            }
            SalePeriodGate.RefuseMove(null, "801", "2026-02-03", "2026-02-03", "f");
            SalePeriodGate.RefuseMove(null, "801", "2026-02-03", null, "f");
            CheckRefuseClosed(null);
            CheckRefuseClosed("x");
        }

        static void CheckRefuseClosed(string date)
        {
            try
            {
                SalePeriodGate.RefuseClosed(null, "801", date, "id");
                Expect("sa closed " + (date ?? "null"), false);
            }
            catch (BridgeException ex)
            {
                Expect("sa closed code", ex.Status == 409 && ex.Code == StockPosClear.PeriodCode && ex.Field == "id"
                    && ex.Message.IndexOf("销售管理已结账", StringComparison.Ordinal) >= 0);
            }
        }

        static Dictionary<string, object> DateOnly(int id, string day)
        {
            Dictionary<string, object> disp = new Dictionary<string, object>();
            disp["id"] = id;
            if (day != null)
            {
                disp["ddate"] = day;
            }
            return disp;
        }

        // 只读例外：带 dispatch、reverify 的修改要 update + 发货单 change + 出库单 verify 三条都命中才放行。
        static void CheckReadOnly()
        {
            byte[] joint = JointBody(true);
            ReadOnlyExceptionSelfTest.ExpectAdmitBody("ro plain", Rules("update", "sale_out"), SaleOutJointImplied.Update, JointBody(false));
            ReadOnlyExceptionSelfTest.ExpectRefusedBody("ro joint update only", Rules("update", "sale_out"), SaleOutJointImplied.Update, joint);
            ReadOnlyExceptionSelfTest.ExpectRefusedBody("ro joint no verify",
                Rules("update", "sale_out", VoucherChange.Op, "dispatch"), SaleOutJointImplied.Update, joint);
            ReadOnlyExceptionSelfTest.ExpectAdmitBody("ro joint all",
                Rules("update", "sale_out", VoucherChange.Op, "dispatch", "verify", "sale_out"), SaleOutJointImplied.Update, joint);
        }

        // 成对给（op, 单据类型）。
        static BridgeConfig Rules(params string[] pairs)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            List<ReadOnlyExceptionRule> rules = new List<ReadOnlyExceptionRule>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
                rule.Accounts = new string[] { ReadOnlyGateSelfTest.Listed };
                rule.Operators = new string[] { "op009" };
                rule.Type = "vouchers";
                rule.Op = pairs[i];
                rule.Voucher = pairs[i + 1];
                rules.Add(rule);
            }
            cfg.ReadOnlyExceptions = rules.ToArray();
            return cfg;
        }

        static byte[] JointBody(bool joint)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["acc"] = ReadOnlyGateSelfTest.Listed;
            body["year"] = "2026";
            body["operator"] = "op009";
            body["date"] = "2026-01-15";
            body["password_enc"] = "not-a-ciphertext";
            body["type"] = "sale_out";
            body["id"] = 9;
            ArrayList lines = new ArrayList();
            Dictionary<string, object> line = Line(5, 3m);
            line["op"] = "update";
            lines.Add(line);
            body["lines"] = lines;
            if (joint)
            {
                body[SaleOutJointReq.DispatchKey] = Disp(7, Line(70, 3m), null);
                body[SaleOutJointReq.ReverifyKey] = true;
            }
            return Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
        }

        // 连带写入：带 dispatch → (dispatch, change)；reverify → (sale_out, unverify)、(sale_out, verify)；行数算上 dispatch.lines。
        static void CheckImplied(Dictionary<string, object> body)
        {
            Dictionary<string, object> full = new Dictionary<string, object>(body);
            full["type"] = "sale_out";
            full["id"] = 9;
            full["acc"] = "801";
            ArrayList lines = new ArrayList();
            lines.Add(Line(5, 1m));
            full["lines"] = lines;
            WriteRequestInfo info = WriteClass.Of(SaleOutJointImplied.Update, full);
            Expect("lines", info != null && info.Op == "update" && info.Lines == 2);
            List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>> got = SaleOutJointImplied.Of(info, full);
            Expect("implied count", got.Count == 3);
            CheckPair("implied change", got[0], "dispatch", VoucherChange.Op, VoucherChange.Path, 7);
            CheckPair("implied unverify", got[1], "sale_out", "unverify", SaleOutJointImplied.Verify, 9);
            CheckPair("implied verify", got[2], "sale_out", "verify", SaleOutJointImplied.Verify, 9);
            Expect("implied body", (string)got[0].Value["acc"] == "801" && (string)got[1].Value["action"] == "unverify");
            DocMonthAsk change = DocMonthGate.ImpliedAsk(got[0].Key, got[0].Value);
            Expect("implied month", change.Ids[0] == 7 && change.Joint && !got[0].Value.ContainsKey("head"));
            DocMonthAsk move = DocMonthGate.ImpliedAsk(got[2].Key, got[2].Value);
            Expect("moves date", DocMonthGate.MovesDate(move, "2026-02-01") && !DocMonthGate.MovesDate(move, null)
                && DocMonthGate.MovesDate(change, "2026-02-01") && !DocMonthGate.MovesDate(change, null));
            Dictionary<string, object> dated = new Dictionary<string, object>(full);
            Dictionary<string, object> disp = DateOnly(7, "2026-02-01");
            dated[SaleOutJointReq.DispatchKey] = disp;
            KeyValuePair<WriteRequestInfo, Dictionary<string, object>> withDate = SaleOutJointImplied.Of(info, dated)[0];
            Expect("implied head", DocMonthDates.HeadDate(withDate.Value, "dispatch") == "2026-02-01");
            DocMonthAsk plainChange = new DocMonthAsk();
            plainChange.Type = "dispatch";
            plainChange.Op = VoucherChange.Op;
            Expect("moves date plain change", !DocMonthGate.MovesDate(plainChange, "2026-02-01"));
            string[] others = new string[] { "dispatch", "sale_order", "sale_invoice", "purchase_in", "other_out" };
            for (int i = 0; i < others.Length; i++)
            {
                DocMonthAsk ask = new DocMonthAsk();
                ask.Type = others[i];
                ask.Op = "update";
                Expect("moves date other " + others[i], !DocMonthGate.MovesDate(ask, "2026-02-01"));
            }
            DocMonthAsk created = new DocMonthAsk();
            created.Type = "sale_out";
            created.Op = "create";
            Expect("moves date create", !DocMonthGate.MovesDate(created, "2026-02-01"));
            CheckNoImplied(full);
        }

        static void CheckPair(string name, KeyValuePair<WriteRequestInfo, Dictionary<string, object>> one,
            string type, string op, string path, int id)
        {
            Expect(name + " type", one.Key.Type == type && one.Key.Op == op);
            Expect(name + " path", one.Key.Path == path && CoRows.AsId(one.Value["id"]) == id);
        }

        static void CheckNoImplied(Dictionary<string, object> full)
        {
            full.Remove(SaleOutJointReq.DispatchKey);
            full[SaleOutJointReq.ReverifyKey] = false;
            Expect("implied none", SaleOutJointImplied.Of(WriteClass.Of(SaleOutJointImplied.Update, full), full).Count == 0);
            full["type"] = "dispatch";
            full[SaleOutJointReq.ReverifyKey] = true;
            Expect("implied other kind", SaleOutJointImplied.Of(WriteClass.Of(SaleOutJointImplied.Update, full), full).Count == 0);
        }

        // 丢失事务：已有一步写过、失败时 @@TRANCOUNT 为 0 或读不出 → 504；已是 504 或台账中止（503/409）照抛；事务还在照常 409。
        // 读不出 @@TRANCOUNT（这里传一个不是 ADO 连接的对象）按已丢失。
        static void CheckLost()
        {
            BridgeException refused = new BridgeException(409, "u8_rejected", "x");
            BridgeException lost = StockCall.LostOf(refused, true);
            Expect("lost", lost != null && lost.Status == 504 && lost.Code == "outcome_unknown");
            Expect("held", StockCall.LostOf(refused, false) == null);
            Expect("passed", StockCall.LostOf(new BridgeException(504, "outcome_unknown", "x"), true) == null);
            Expect("passed ledger", StockCall.LostOf(new BridgeException(503, "ledger_unavailable", "x"), true) == null);
            Expect("passed fenced", StockCall.LostOf(new BridgeException(409, "key_fenced", "x"), true) == null);
            Expect("unreadable", StockCall.TranGone(new object()));
            List<int> at = new List<int>();
            at.Add(3);
            at.Add(5);
            BridgeException bad = StockEditSrc.Reindex(BridgeException.BadField("lines.1.iquantity", "x"), at);
            Expect("reindex", bad.Field == "lines.5.iquantity");
            Expect("reindex plain", StockEditSrc.Reindex(BridgeException.BadField("lines", "x"), at).Field == "lines");
        }

        static void CheckLocks(VoucherKind so, Dictionary<string, object> body)
        {
            WorkItem item = new WorkItem();
            item.Path = "/u8co/v1/vouchers/update";
            item.Type = so;
            item.Id = 9;
            item.Body = body;
            string[] keys = SaleOutJointReq.LockKeys(item);
            Expect("locks", keys != null && keys.Length == 3 && keys[0] == "sale_out:9" && keys[1] == "dispatch:7"
                && keys[2] == "new:sale_out");
            item.Body = Body(null, true);
            string[] plain = SaleOutJointReq.LockKeys(item);
            Expect("locks plain", plain != null && plain.Length == 2 && plain[0] == "sale_out:9" && plain[1] == "new:sale_out");
            item.Type = Kinds.Find("dispatch");
            Expect("locks other", SaleOutJointReq.LockKeys(item) == null);
        }

        static void Refused(string name, Dictionary<string, object> body, VoucherKind kind, string field)
        {
            try
            {
                SaleOutJointReq.Parse(body, kind);
            }
            catch (BridgeException ex)
            {
                Expect(name + " status", ex.Status == 400 && ex.Field == field);
                return;
            }
            Expect(name + " refused", false);
        }

        static Dictionary<string, object> Body(Dictionary<string, object> disp, object flag)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            if (disp != null)
            {
                body[SaleOutJointReq.DispatchKey] = disp;
            }
            if (flag != null)
            {
                body[SaleOutJointReq.ReverifyKey] = flag;
            }
            return body;
        }

        static Dictionary<string, object> Disp(int id, Dictionary<string, object> line, string reason)
        {
            Dictionary<string, object> disp = new Dictionary<string, object>();
            disp["id"] = id;
            ArrayList lines = new ArrayList();
            lines.Add(line);
            disp["lines"] = lines;
            if (reason != null)
            {
                disp["reason"] = reason;
            }
            return disp;
        }

        static Dictionary<string, object> Line(int id, decimal qty)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["line_id"] = id;
            line["iquantity"] = qty;
            return line;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sale_out_joint " + name);
            }
        }
    }
}
