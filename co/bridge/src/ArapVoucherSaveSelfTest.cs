using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // --selftest 的应收 / 应付凭证保存（ArapVoucherSave）：
    // 合并两张单据的 GlCarry（每行各自的来源单据类型、单号、单据日期、业务员）、受控 / 非受控行锁标志、
    // AR 新增（自动编号与指定编号）与重做替换的 GlSaveDto.Json 形态，以及 409 / 502 / 504 错误映射。不连库、不建 COM。
    internal static class ArapVoucherSaveSelfTest
    {
        const string PzId = "AR0000000000001";

        public static void Run()
        {
            CheckMergedCarry();
            CheckExplicitSources();
            CheckControlFlags();
            CheckInsertJson();
            CheckRedoJson();
            CheckErrorMapping();
        }

        // 两张销售发票合并制单：4 行分录按 plan.Bills 各带各自单据的 VType / Code / VDate 及业务员。
        static void CheckMergedCarry()
        {
            VoucherPlan plan = MergedPlan(0);
            GlCarry carry = ArapVoucherSave.Carry(plan, "801");
            Expect("avs head", All(carry.OutSys == "AR", carry.OutSign == "AR", carry.OutAccSet == "801",
                carry.OutYear == 2026, carry.OutPeriod == 9, carry.AddOrDele, !carry.MoneyHold,
                carry.IsArap, carry.FromModule));
            CheckCarryLine("avs line1", carry.DetailAt(1, "1122", ""), "26", "SV001", "2026-09-20", "张三");
            CheckCarryLine("avs line2", carry.DetailAt(2, "1122", ""), "26", "SV002", "2026-09-22", "-");
            CheckCarryLine("avs line3", carry.DetailAt(3, "6001", ""), "26", "SV001", "2026-09-20", "");
            CheckCarryLine("avs line4", carry.DetailAt(4, "6001", ""), "26", "SV002", "2026-09-22", "");
        }

        static void CheckCarryLine(string name, GlCarryLine det, string vtype, string code, string vdate, string op)
        {
            Expect(name, All(det.BillType == vtype, det.BillId == code, det.OutBillDate == "2026-09-30",
                det.OutDate == vdate, det.Op == op));
        }

        // 显式按行 Sources（处理制单 / 制单引擎）：优先使用 Sources[i]，不再退回单一 Doc。
        static void CheckExplicitSources()
        {
            VoucherPlan plan = MergedPlan(0);
            plan.Bills.Clear();
            plan.Sources.Add(new string[] { "01", "PI001" });
            plan.Sources.Add(new string[] { "26", "SI002" });
            plan.Sources.Add(new string[] { "R0", "AR003" });
            plan.Sources.Add(new string[] { "50", "NOTE004" });
            GlCarry carry = ArapVoucherSave.Carry(plan, "801");
            Expect("avs src 1", carry.DetailAt(1, "1122", "").BillType == "01" && carry.DetailAt(1, "1122", "").BillId == "PI001");
            Expect("avs src 2", carry.DetailAt(2, "1122", "").BillType == "26" && carry.DetailAt(2, "1122", "").BillId == "SI002");
            Expect("avs src 3", carry.DetailAt(3, "6001", "").BillType == "R0" && carry.DetailAt(3, "6001", "").BillId == "AR003");
            Expect("avs src 4", carry.DetailAt(4, "6001", "").BillType == "50" && carry.DetailAt(4, "6001", "").BillId == "NOTE004");
        }

        // 受控科目行（AR / AP）与非受控科目行的编辑锁标志。
        static void CheckControlFlags()
        {
            VoucherPlan plan = MergedPlan(0);
            plan.Controls[2] = " ap ";
            GlCarry carry = ArapVoucherSave.Carry(plan, "801");
            GlCarryLine ar = carry.DetailAt(1, "1122", "");
            GlCarryLine ap = carry.DetailAt(2, "1122", "");
            GlCarryLine free = carry.DetailAt(3, "6001", "");
            Expect("avs ctrl ar", All(!ar.ValueEdit, ar.CodeControl == "AR", !ar.PcsEdit, !ar.CusSupInput,
                ar.CodeEdit, ar.VouchEdit, ar.IsControlled));
            Expect("avs ctrl ap", All(!ap.ValueEdit, ap.CodeControl == "AP", !ap.PcsEdit, !ap.CusSupInput,
                ap.IsControlled));
            Expect("avs free line", All(free.ValueEdit, free.CodeControl == ArapVoucherParity.Uncontrolled,
                free.PcsEdit, free.CusSupInput, free.CodeEdit, free.VouchEdit, !free.IsControlled));
        }

        // AR 新增的 GlSaveDto.Json：自动编号不带 ino_id，指定凭证号带 ino_id 与 Known=true；来源列与锁标志齐全。
        static void CheckInsertJson()
        {
            GlSaveAsk autoAsk = ArapVoucherSave.Ask(MergedPlan(0), "op001", "801", false);
            Expect("avs auto ask", All(!autoAsk.Update, !autoAsk.Known, autoAsk.OutNo == PzId));
            Dictionary<string, object> autoHead = Parse(GlSaveDto.Json(autoAsk));
            CheckCommonHead(autoHead, "Insert", "op001");
            Expect("avs auto no key", All(!autoHead.ContainsKey("id"), !autoHead.ContainsKey("ino_id")));
            CheckInsertDetails(autoHead);
            GlSaveAsk fixedAsk = ArapVoucherSave.Ask(MergedPlan(21), "op001", "801", false);
            Expect("avs fixed ask", All(!fixedAsk.Update, fixedAsk.Known));
            Dictionary<string, object> fixedHead = Parse(GlSaveDto.Json(fixedAsk));
            Expect("avs fixed ino_id", All(!fixedHead.ContainsKey("id"), Int(fixedHead["ino_id"]) == 21));
        }

        static void CheckInsertDetails(Dictionary<string, object> head)
        {
            object[] details = (object[])head["details"];
            Expect("avs insert count", details.Length == 4);
            Dictionary<string, object> l1 = (Dictionary<string, object>)details[0];
            Dictionary<string, object> l2 = (Dictionary<string, object>)details[1];
            Dictionary<string, object> l3 = (Dictionary<string, object>)details[2];
            Expect("avs l1 src", All(Str(l1["_status"]) == "Insert", Str(l1["coutbillsign"]) == "26",
                Str(l1["coutid"]) == "SV001", Str(l1["doutbilldate"]) == "2026-09-30T00:00:00",
                Str(l1["doutdate"]) == "2026-09-20T00:00:00", Str(l1["cname"]) == "张三"));
            Expect("avs l1 locks", All(!(bool)l1["bvalueedit"], (bool)l1["bcodeedit"], (bool)l1["bvouchedit"],
                !(bool)l1["bPCSedit"], !(bool)l1["bCusSupInput"], Str(l1["ccodecontrol"]) == "AR"));
            Expect("avs l2 src", All(Str(l2["coutid"]) == "SV002", Str(l2["doutdate"]) == "2026-09-22T00:00:00",
                Str(l2["cname"]) == "-"));
            Expect("avs l3 free", All(Str(l3["coutid"]) == "SV001", !l3.ContainsKey("cname"),
                (bool)l3["bvalueedit"], (bool)l3["bPCSedit"], (bool)l3["bCusSupInput"],
                Str(l3["ccodecontrol"]) == ArapVoucherParity.Uncontrolled));
        }

        // 重做原号替换的 GlSaveDto.Json：_status=Update、带 id 与原 ino_id、原制单人与原外部业务号、全部分录 _status=Update。
        static void CheckRedoJson()
        {
            VoucherPlan plan = MergedPlan(12);
            GlSaveAsk ask = ArapVoucherSave.Ask(plan, "op002", "801", true);
            Expect("avs redo ask", All(ask.Update, ask.Known, ask.Maker == "op002", ask.OutNo == PzId));
            Dictionary<string, object> head = Parse(GlSaveDto.Json(ask));
            CheckCommonHead(head, "Update", "op002");
            Expect("avs redo id", All(Str(head["id"]) == "202609-3-12", Int(head["ino_id"]) == 12));
            object[] details = (object[])head["details"];
            Dictionary<string, object> l1 = (Dictionary<string, object>)details[0];
            Dictionary<string, object> l4 = (Dictionary<string, object>)details[3];
            Expect("avs redo l1", All(Str(l1["_status"]) == "Update", Str(l1["coutid"]) == "SV001",
                !(bool)l1["bvalueedit"], Str(l1["ccodecontrol"]) == "AR"));
            Expect("avs redo l4", All(Str(l4["_status"]) == "Update", Str(l4["coutid"]) == "SV002",
                (bool)l4["bvalueedit"], Str(l4["ccodecontrol"]) == ArapVoucherParity.Uncontrolled));
        }

        static void CheckCommonHead(Dictionary<string, object> head, string status, string maker)
        {
            Expect("avs head status", All(Str(head["_status"]) == status, Str(head["cbill"]) == maker,
                Int(head["iyear"]) == 2026, Int(head["iperiod"]) == 9, Int(head["iYPeriod"]) == 202609,
                Str(head["csign"]) == "转", Int(head["isignseq"]) == 3, Int(head["idoc"]) == 2));
            Expect("avs head carry", All(Str(head["coutsysname"]) == "AR", Str(head["coutsign"]) == "AR",
                Str(head["coutaccset"]) == "801", Int(head["ioutyear"]) == 2026, Int(head["ioutperiod"]) == 9,
                (bool)head["bvouchAddordele"], !(bool)head["bvouchmoneyhold"], Str(head["coutno_id"]) == PzId,
                !head.ContainsKey("ctext1"), !head.ContainsKey("ctext2")));
        }

        // 错误映射：409 u8_rejected / 409 state_mismatch / 502 u8_service_error 原样透传；504 转为带外部业务号的单据提示。
        static void CheckErrorMapping()
        {
            VoucherPlan plan = MergedPlan(12);
            BridgeException rej = ArapVoucherSave.MapError(plan, new BridgeException(409, "u8_rejected", "凭证日期不序时"));
            Expect("avs map 409 rej", All(rej.Status == 409, rej.Code == "u8_rejected", rej.Message == "凭证日期不序时"));
            BridgeException st = ArapVoucherSave.MapError(plan, new BridgeException(409, "state_mismatch", "本请求剩余时间不足"));
            Expect("avs map 409 state", All(st.Status == 409, st.Code == "state_mismatch", st.Message == "本请求剩余时间不足"));
            BridgeException svc = ArapVoucherSave.MapError(plan, new BridgeException(502, "u8_service_error", "无法连接本机 U8 应用服务"));
            Expect("avs map 502", All(svc.Status == 502, svc.Code == "u8_service_error", svc.Message == "无法连接本机 U8 应用服务"));
            BridgeException unk = ArapVoucherSave.MapError(plan, new BridgeException(504, "outcome_unknown", "U8 应用服务未按时应答"));
            Expect("avs map 504", All(unk.Status == 504, unk.Code == "outcome_unknown",
                unk.Message.Contains(PzId), unk.Message.Contains("不要直接重试"),
                unk.Message.Contains("未能确认 U8 的保存结果")));
            CheckRedoErrorMapping(plan);
        }

        static void CheckRedoErrorMapping(VoucherPlan plan)
        {
            RedoWork work = new RedoWork();
            work.Ask = new VoucherRedoAsk();
            work.Ask.Flag = "AR";
            work.Ask.PzId = PzId;
            work.Key = plan.Key;
            BridgeException rej = ArapVoucherSave.MapRedoError(work, new BridgeException(409, "u8_rejected", "科目已封存"));
            Expect("avs redo 409", All(rej.Status == 409, rej.Code == "u8_rejected", rej.Message == "科目已封存"));
            BridgeException svc = ArapVoucherSave.MapRedoError(work, new BridgeException(502, "u8_service_error", "原凭证未改动，未保存"));
            Expect("avs redo 502", All(svc.Status == 502, svc.Code == "u8_service_error", svc.Message == "原凭证未改动，未保存"));
            BridgeException unk = ArapVoucherSave.MapRedoError(work, new BridgeException(504, "outcome_unknown", "凭证已有改动"));
            Expect("avs redo 504", All(unk.Status == 504, unk.Code == "outcome_unknown",
                unk.Message.Contains(PzId), !unk.Message.Contains("repair: true"), unk.Message.Contains("新的幂等键"),
                unk.Message.Contains("未能确认 U8 的保存结果")));
        }

        static VoucherPlan MergedPlan(int no)
        {
            VoucherDoc d1 = Doc("26", "SV001", "2026-09-20");
            VoucherDoc d2 = Doc("26", "SV002", "2026-09-22");
            VoucherPlan plan = new VoucherPlan();
            plan.Doc = d1;
            plan.Docs.Add(d1);
            plan.Docs.Add(d2);
            plan.Bills = new List<int> { 0, 1, 0, 1 };
            plan.Key.Year = 2026;
            plan.Key.Period = 9;
            plan.Key.Sign = "转";
            plan.Key.No = no;
            plan.Seq = 3;
            plan.Date = "2026-09-30";
            plan.OutSign = "AR";
            plan.PzId = PzId;
            plan.Draft.Attachments = 2;
            plan.Draft.Lines.Add(Line("1122", 113m, 0m, "C900001"));
            plan.Draft.Lines.Add(Line("1122", 226m, 0m, "C900002"));
            plan.Draft.Lines.Add(Line("6001", 0m, 113m, ""));
            plan.Draft.Lines.Add(Line("6001", 0m, 226m, ""));
            plan.Operators[1] = "张三";
            plan.Operators[2] = "-";
            plan.Controls[1] = "AR";
            plan.Controls[2] = "AR";
            return plan;
        }

        static VoucherDoc Doc(string vtype, string code, string vdate)
        {
            VoucherDoc doc = new VoucherDoc();
            doc.Flag = "AR";
            doc.VType = vtype;
            doc.Code = code;
            doc.VDate = vdate;
            return doc;
        }

        static GlLine Line(string account, decimal debit, decimal credit, string customer)
        {
            GlLine line = new GlLine();
            line.Account = account;
            line.Debit = debit;
            line.Credit = credit;
            line.Digest = "销售";
            line.Customer = customer;
            return line;
        }

        static Dictionary<string, object> Parse(string json)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(json));
        }

        static string Str(object value)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        static int Int(object value)
        {
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        static bool All(params bool[] checks)
        {
            foreach (bool ok in checks)
            {
                if (!ok)
                {
                    return false;
                }
            }
            return true;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
