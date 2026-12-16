using System;
using System.Collections.Generic;
using System.Xml;

namespace U8Co
{
    // --selftest 的核销部分：外币核销报文的币种、汇率和本币金额，自动核销按币种配对，
    // include_prepay 的请求校验，外币核销批次的取消闸门。只跑纯函数，不连库、不建 COM。
    internal static class ArapWriteoffSelfTest
    {
        public static void Run()
        {
            CheckFxXml();
            CheckFxTail();
            CheckHomeXml();
            CheckRefundXml();
            CheckAllocate();
            CheckRuleMask();
            CheckRuleXml();
            CheckRuleSql();
            CheckPrepayFlag();
            CheckUnwriteoffFx();
            CheckUnwriteoffExtended();
        }

        // 样例：收款单美元汇率 7.1235（发票汇率与收款单不同时 U8 照样按收款单汇率核销）；10.50 + 30.50 = 41.00，
        // 本币合计 292.06，逐个折算 74.80 + 217.27 比合计多 0.01，尾差并到第一个 vouch（74.79）。
        static void CheckFxXml()
        {
            WriteoffPlan plan = Plan("美元", 7.1235000000m, new decimal[] { 10.50m, 30.50m });
            XmlElement close = Close(plan);
            Expect("writeoff fx close", Attr(close, "cexchname") == "美元" && Attr(close, "iexchrate") == "7.1235"
                && Attr(close, "ijsdhxamount_f") == "41.00" && Attr(close, "ijsdhxamount") == "292.06");
            XmlNodeList vouch = close.SelectNodes("vouch");
            Expect("writeoff fx vouch count", vouch.Count == 2);
            XmlElement first = (XmlElement)vouch[0];
            XmlElement second = (XmlElement)vouch[1];
            Expect("writeoff fx vouch 1", Attr(first, "cexchname") == "美元" && Attr(first, "iexchrate") == "7.1235"
                && Attr(first, "icancelamount_f") == "10.50" && Attr(first, "icancelamount") == "74.79");
            Expect("writeoff fx vouch 2", Attr(second, "icancelamount_f") == "30.50" && Attr(second, "icancelamount") == "217.27");
        }

        // 样例：收款单汇率 7.1065；12.50 + 3.50 + 100.50 = 116.50，本币合计 827.91；逐个折算 88.83、24.87、714.20
        // 比合计少 0.01（第一项 88.83125 舍成 .83），尾差补到第一项得 88.84。
        static void CheckFxTail()
        {
            XmlElement close = Close(Plan("美元", 7.1065m, new decimal[] { 12.50m, 3.50m, 100.50m }));
            XmlNodeList vouch = close.SelectNodes("vouch");
            Expect("writeoff fx tail close", Attr(close, "ijsdhxamount") == "827.91" && Attr(close, "iexchrate") == "7.1065");
            Expect("writeoff fx tail vouch", vouch.Count == 3 && Attr((XmlElement)vouch[0], "icancelamount") == "88.84"
                && Attr((XmlElement)vouch[1], "icancelamount") == "24.87"
                && Attr((XmlElement)vouch[2], "icancelamount") == "714.20");
        }

        // 本位币汇率 1：本币等于原币，汇率写 "1"。
        static void CheckHomeXml()
        {
            WriteoffPlan plan = Plan("人民币", 1m, new decimal[] { 6m, 0.5m });
            XmlElement close = Close(plan);
            XmlElement first = (XmlElement)close.SelectSingleNode("vouch");
            Expect("writeoff home close", Attr(close, "iexchrate") == "1" && Attr(close, "ijsdhxamount") == "6.50"
                && Attr(close, "ijsdhxamount_f") == "6.50");
            Expect("writeoff home vouch", Attr(first, "iexchrate") == "1" && Attr(first, "icancelamount") == "6.00");
            Expect("writeoff rate text", WriteoffXml.Rate(7.1000000000m) == "7.1" && WriteoffXml.Home(0.125m, 1m) == 0.13m);
        }

        // 退款单核销红字单据（ar_refund / ap_refund）：报文金额一律写负数。
        static void CheckRefundXml()
        {
            WriteoffPlan plan = Plan("人民币", 1m, new decimal[] { 60m });
            plan.Refund = true;
            plan.ReceiptKind = "ar_refund";
            plan.ReceiptType = "49";
            XmlElement close = Close(plan);
            XmlElement first = (XmlElement)close.SelectSingleNode("vouch");
            Expect("writeoff refund close", Attr(close, "ijsdhxamount_f") == "-60.00" && Attr(close, "ijsdhxamount") == "-60.00");
            Expect("writeoff refund vouch", Attr(first, "icancelamount_f") == "-60.00" && Attr(first, "icancelamount") == "-60.00");
        }

        static void CheckRuleMask()
        {
            Expect("rule mask 0", AutoWriteoffSql.ParseRuleMask("0", "AR") == 0 && AutoWriteoffSql.ParseRuleMask("", "AP") == 0);
            Expect("rule mask ar 63", AutoWriteoffSql.ParseRuleMask("63", "AR") == 63);
            Expect("rule mask ar 64 bad", MaskStatus("64", "AR") == 409);
            Expect("rule mask ap 1", AutoWriteoffSql.ParseRuleMask("1", "AP") == 1);
            Expect("rule mask ap 31", AutoWriteoffSql.ParseRuleMask("31", "AP") == 31);
            Expect("rule mask ap 32 bad", MaskStatus("32", "AP") == 409
                && MaskMsg("32", "AP") == "应付账套核销规则 iHxRule=32 含 U8 应付不支持的条件");
            Expect("rule mask ap 33 bad", MaskStatus("33", "AP") == 409);
            Expect("rule mask ap 63 bad", MaskStatus("63", "AP") == 409);
            Expect("rule mask ap 64 bad", MaskStatus("64", "AP") == 409);
            Dictionary<string, object> a = new Dictionary<string, object>();
            a["cur"] = "人民币";
            a["r_dept"] = "D01";
            a["r_order"] = "SO01";
            a["r_item"] = "00|IT01";
            Dictionary<string, object> b = new Dictionary<string, object>(a);
            b["r_dept"] = "D02";
            Expect("rule key diff dept", ArapAutoWriteoffPlan.KeyOf(a, "人民币", "+", 1) != ArapAutoWriteoffPlan.KeyOf(b, "人民币", "+", 1));
            Expect("rule key same order", ArapAutoWriteoffPlan.KeyOf(a, "人民币", "+", 8) == ArapAutoWriteoffPlan.KeyOf(b, "人民币", "+", 8));
            Expect("rule key sign", ArapAutoWriteoffPlan.KeyOf(a, "人民币", "+", 0) != ArapAutoWriteoffPlan.KeyOf(a, "人民币", "-", 0));
            Dictionary<string, string> f1 = RuleSample(new string[] { "D01", "P01", "HT1", "PO1", "00", "IT01", "DL1" });
            Dictionary<string, string> f2 = RuleSample(new string[] { "d01", "P02", "HT1", "PO1", "00", "it01", "DL2" });
            Expect("manual rule key dept match", ArapAutoWriteoffPlan.RuleKey(f1, 1) == ArapAutoWriteoffPlan.RuleKey(f2, 1));
            Expect("manual rule key person diff", ArapAutoWriteoffPlan.RuleKey(f1, 2) != ArapAutoWriteoffPlan.RuleKey(f2, 2));
            Expect("manual rule key item match", ArapAutoWriteoffPlan.RuleKey(f1, 16) == ArapAutoWriteoffPlan.RuleKey(f2, 16));
            Expect("manual rule key mask 29 match", ArapAutoWriteoffPlan.RuleKey(f1, 29) == ArapAutoWriteoffPlan.RuleKey(f2, 29));
            Expect("manual rule key mask 31 diff", ArapAutoWriteoffPlan.RuleKey(f1, 31) != ArapAutoWriteoffPlan.RuleKey(f2, 31));
        }

        // AP（1–31）与 AR（1–63）共用 WriteoffRuleSpec 位表，报文只在 <vouch> 写 U8 Save 实际读取的属性名，<close> 不写规则属性。
        static void CheckRuleXml()
        {
            Dictionary<string, string> rf = RuleSample(new string[] { "D01", "P01", "HT1", "PO1", "00", "IT01", "DL1" });
            CheckRuleXmlAp(rf);
            CheckRuleXmlAr(rf);
        }

        static void CheckRuleXmlAp(Dictionary<string, string> rf)
        {
            WriteoffPlan ap = Plan("人民币", 1m, new decimal[] { 10m });
            ap.Flag = "AP";
            ap.RuleMask = 31;
            ap.RuleFields = rf;
            ap.Targets[0].RuleFields = rf;
            XmlElement apClose = Close(ap);
            XmlElement apVouch = (XmlElement)apClose.SelectSingleNode("vouch");
            Expect("rule xml ap close clean", !apClose.HasAttribute("cdeptcode") && !apClose.HasAttribute("cperson"));
            Expect("rule xml ap attrs", Attr(apVouch, "cdeptcode") == "D01" && Attr(apVouch, "cperson") == "P01"
                && Attr(apVouch, "ccontractid") == "HT1" && Attr(apVouch, "corderno") == "PO1"
                && Attr(apVouch, "citem_class") == "00" && Attr(apVouch, "citemcode") == "IT01"
                && !apVouch.HasAttribute("cdlcode") && !apVouch.HasAttribute("cdepcode"));
        }

        static void CheckRuleXmlAr(Dictionary<string, string> rf)
        {
            WriteoffPlan ar = Plan("人民币", 1m, new decimal[] { 10m });
            ar.Flag = "AR";
            ar.RuleMask = 63;
            ar.RuleFields = rf;
            ar.Targets[0].RuleFields = rf;
            XmlElement arClose = Close(ar);
            XmlElement arVouch = (XmlElement)arClose.SelectSingleNode("vouch");
            Expect("rule xml ar close clean", !arClose.HasAttribute("cdeptcode") && !arClose.HasAttribute("cdlcode"));
            Expect("rule xml ar dl", Attr(arVouch, "cdlcode") == "DL1" && Attr(arVouch, "cdeptcode") == "D01");
        }

        // 由 WriteoffRuleSpec 派生的 SQL 片段须与旧字面量逐字节一致，保证 AR 行为零漂移。
        static void CheckRuleSql()
        {
            const string oldReceiptSql = "select top (?) convert(varchar(20), h.iID) as id, convert(varchar(20), b.ID) as line, "
                + "h.cVouchType as vtype, h.cVouchID as code, convert(varchar(10), h.dVouchDate, 23) as vdate, {rem} as rem, "
                + "isnull(h.cexch_name,N'') as cur, "
                + "coalesce(nullif(ltrim(rtrim(b.cDepCode)),N''), ltrim(rtrim(isnull(h.cDeptCode,N'')))) as r_dept, "
                + "coalesce(nullif(ltrim(rtrim(b.cPersonCode)),N''), ltrim(rtrim(isnull(h.cPerson,N'')))) as r_person, "
                + "coalesce(nullif(ltrim(rtrim(b.cConID)),N''), ltrim(rtrim(isnull(h.cContractID,N'')))) as r_contract, "
                + "coalesce(nullif(ltrim(rtrim(b.cOrderID)),N''), ltrim(rtrim(isnull(h.cOrderNo,N'')))) as r_order, "
                + "coalesce(nullif(ltrim(rtrim(b.cXmClass)),N''), ltrim(rtrim(isnull(h.cItem_Class,N''))))+N'|'+"
                + "coalesce(nullif(ltrim(rtrim(b.cXm)),N''), ltrim(rtrim(isnull(h.cItemCode,N'')))) as r_item, "
                + "coalesce(nullif(ltrim(rtrim(b.cDLCode)),N''), ltrim(rtrim(isnull(h.sDLCode,N'')))) as r_dl "
                + "from Ap_CloseBill h inner join Ap_CloseBills b on b.iID=h.iID "
                + "where h.cFlag=? and {vtypes} and h.cDwCode=? and b.iRAmt_f>0{prepay} "
                + "and ltrim(rtrim(isnull(h.cCheckMan,N'')))<>N'' and {fx} and isnull(h.IsWfControlled,0)=0 "
                + "and h.dVouchDate<=cast(convert(date, ?, 23) as datetime)";
            Expect("rule sql receipt", AutoWriteoffSql.BuildReceiptSql() == oldReceiptSql);
            const string oldO1 = "max(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cDeptCode,N''))) end) as r_dept, "
                + "min(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cDeptCode,N''))) end) as r_dept_min, "
                + "max(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cPerson,N''))) end) as r_person, "
                + "min(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cPerson,N''))) end) as r_person_min, "
                + "max(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cContractID,N''))) end) as r_contract, "
                + "min(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cContractID,N''))) end) as r_contract_min, "
                + "max(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cOrderNo,N''))) end) as r_order, "
                + "min(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cOrderNo,N''))) end) as r_order_min, "
                + "max(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cItem_Class,N'')))+N'|'+ltrim(rtrim(isnull(d.cItemCode,N''))) end) as r_item, "
                + "min(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cItem_Class,N'')))+N'|'+ltrim(rtrim(isnull(d.cItemCode,N''))) end) as r_item_min, "
                + "max(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cDLCode,N''))) end) as r_dl, "
                + "min(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cDLCode,N''))) end) as r_dl_min";
            Expect("rule sql o1", WriteoffRuleSpec.RuleColsO1() == oldO1);
            CheckRuleSqlMore();
        }

        static void CheckRuleSqlMore()
        {
            const string oldDiff = "(case when isnull(min(r_dept_min),N'')<>isnull(max(r_dept),N'') then 1 else 0 end"
                + " + case when isnull(min(r_person_min),N'')<>isnull(max(r_person),N'') then 2 else 0 end"
                + " + case when isnull(min(r_contract_min),N'')<>isnull(max(r_contract),N'') then 4 else 0 end"
                + " + case when isnull(min(r_order_min),N'')<>isnull(max(r_order),N'') then 8 else 0 end"
                + " + case when isnull(min(r_item_min),N'|')<>isnull(max(r_item),N'|') then 16 else 0 end"
                + " + case when isnull(min(r_dl_min),N'')<>isnull(max(r_dl),N'') then 32 else 0 end)";
            Expect("rule sql diff", WriteoffRuleSpec.DiffMaskExpr() == oldDiff);
            const string oldO = "isnull(max(r_dept),N'') as r_dept, isnull(max(r_person),N'') as r_person, "
                + "isnull(max(r_contract),N'') as r_contract, isnull(max(r_order),N'') as r_order, "
                + "isnull(max(r_item),N'|') as r_item, isnull(max(r_dl),N'') as r_dl, " + oldDiff + " as r_diff";
            Expect("rule sql o", WriteoffRuleSpec.RuleColsO() == oldO);
            Expect("rule sql rowcols x", WriteoffRuleSpec.RowCols("x") == "x.r_dept, x.r_person, x.r_contract, x.r_order, x.r_item, x.r_dl");
            Expect("rule sql rowcols o", WriteoffRuleSpec.RowCols("o") == "o.r_dept, o.r_person, o.r_contract, o.r_order, o.r_item, o.r_dl");
            const string oldRcptFields = "select "
                + "coalesce(nullif(ltrim(rtrim(b.cDepCode)),N''), ltrim(rtrim(isnull(h.cDeptCode,N'')))) as dept, "
                + "coalesce(nullif(ltrim(rtrim(b.cPersonCode)),N''), ltrim(rtrim(isnull(h.cPerson,N'')))) as person, "
                + "coalesce(nullif(ltrim(rtrim(b.cConID)),N''), ltrim(rtrim(isnull(h.cContractID,N'')))) as contract, "
                + "coalesce(nullif(ltrim(rtrim(b.cOrderID)),N''), ltrim(rtrim(isnull(h.cOrderNo,N'')))) as ord, "
                + "coalesce(nullif(ltrim(rtrim(b.cXmClass)),N''), ltrim(rtrim(isnull(h.cItem_Class,N'')))) as item_class, "
                + "coalesce(nullif(ltrim(rtrim(b.cXm)),N''), ltrim(rtrim(isnull(h.cItemCode,N'')))) as item_code, "
                + "coalesce(nullif(ltrim(rtrim(b.cDLCode)),N''), ltrim(rtrim(isnull(h.sDLCode,N'')))) as dl "
                + "from Ap_CloseBill h inner join Ap_CloseBills b on b.iID=h.iID where h.iID=? and b.ID=?";
            Expect("rule sql rcpt fields", WriteoffSql.ReceiptRuleFieldsSql() == oldRcptFields);
            const string oldTargetRows = "select ltrim(rtrim(isnull(d.cDeptCode,N''))) as dept, "
                + "ltrim(rtrim(isnull(d.cPerson,N''))) as person, ltrim(rtrim(isnull(d.cContractID,N''))) as contract, "
                + "ltrim(rtrim(isnull(d.cOrderNo,N''))) as ord, ltrim(rtrim(isnull(d.cItem_Class,N''))) as item_class, "
                + "ltrim(rtrim(isnull(d.cItemCode,N''))) as item_code, ltrim(rtrim(isnull(d.cDLCode,N''))) as dl "
                + "from Ar_Detail d where d.cFlag=? and d.cVouchType=? and d.cVouchID=? and d.cDwCode=? "
                + "and d.cProcStyle=d.cVouchType order by d.Auto_ID";
            Expect("rule sql target rows", WriteoffSql.TargetRuleRowsSql("AR") == oldTargetRows);
            Expect("rule sql all keys", string.Join(",", WriteoffRuleSpec.AllKeys()) == "dept,person,contract,ord,item_class,item_code,dl");
        }

        static Dictionary<string, string> RuleSample(string[] vals)
        {
            string[] keys = WriteoffRuleSpec.AllKeys();
            Dictionary<string, string> f = new Dictionary<string, string>();
            for (int i = 0; i < keys.Length && i < vals.Length; i++)
            {
                f[keys[i]] = vals[i];
            }
            return f;
        }

        static int MaskStatus(string raw, string flag)
        {
            try
            {
                AutoWriteoffSql.ParseRuleMask(raw, flag);
                return 200;
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
        }

        static string MaskMsg(string raw, string flag)
        {
            try
            {
                AutoWriteoffSql.ParseRuleMask(raw, flag);
                return "";
            }
            catch (BridgeException ex)
            {
                return ex.Message ?? "";
            }
        }

        // 美元行只冲美元单据（单据汇率不比），人民币行只冲人民币单据；上限按原币累计。
        static void CheckAllocate()
        {
            List<AutoBatch> plan = ArapAutoWriteoffPlan.Allocate(Receipts(), Targets(), 0m);
            Expect("auto fx batches", Describe(plan) == "1:T2=4,T3=6;2:T1=3");
            plan = ArapAutoWriteoffPlan.Allocate(Receipts(), Targets(), 5m);
            Expect("auto fx cap", Describe(plan) == "1:T2=4,T3=1");
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["cur"] = "";
            Expect("auto key home", ArapAutoWriteoffPlan.KeyOf(row, "人民币") == "人民币");
        }

        static List<AutoBatch> Receipts()
        {
            List<AutoBatch> list = new List<AutoBatch>();
            list.Add(Batch(1, "美元", 10m));
            list.Add(Batch(2, "人民币", 5m));
            return list;
        }

        static List<AutoCandidate> Targets()
        {
            List<AutoCandidate> list = new List<AutoCandidate>();
            list.Add(Candidate("T1", "人民币", 3m));
            list.Add(Candidate("T2", "美元", 4m));
            list.Add(Candidate("T3", "美元", 8m));
            return list;
        }

        static void CheckPrepayFlag()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["flag"] = "AR";
            body["partner"] = "C001";
            Expect("auto prepay default", !ArapAutoWriteoffReq.Parse(body).IncludePrepay);
            body["include_prepay"] = true;
            Expect("auto prepay on", ArapAutoWriteoffReq.Parse(body).IncludePrepay);
            body["include_prepay"] = "true";
            Expect("auto prepay bad", Status(body) == 400);
        }

        // 美元 7.1 的一批通过 FromRows；混汇率、合同、跨期继续 409 拒绝。
        static void CheckUnwriteoffFx()
        {
            UnwriteoffAsk ask = new UnwriteoffAsk();
            ask.Flag = "AR";
            ask.CancelNo = "HXAR0000000000001";
            List<UnwriteoffRow> rows = new List<UnwriteoffRow>();
            rows.Add(Row("27", "SOZP0000000001", 11, 0, 7.1m, 6m));
            rows.Add(Row("48", "SK0000000001", 0, 21, 7.1m, -6m));
            UnwriteoffPlan plan = ArapUnwriteoffGate.FromRows(ask, rows, "人民币");
            Expect("unwriteoff fx", plan.Targets.Count == 1 && plan.Lines.Count == 1 && plan.Lines[0].Back == 6m);
            rows[1].Rate = 7.2m;
            Expect("unwriteoff fx mixed refused", UnwriteoffStatus(ask, rows) == 409);
            rows[1].Rate = 7.1m;
            rows[0].Contract = "CT-A";
            Expect("unwriteoff contract refused", UnwriteoffStatus(ask, rows) == 409);
            rows[0].Contract = "";
            rows[1].Period = 10;
            Expect("unwriteoff cross period refused", UnwriteoffStatus(ask, rows) == 409);
        }

        // 收款与客户退款对冲、多张收款单仍 409 拒绝；单张退款单核销红字应收单（cSign='F'）的取消计划与符号正确。
        static void CheckUnwriteoffExtended()
        {
            UnwriteoffAsk ask = new UnwriteoffAsk();
            ask.Flag = "AR";
            ask.CancelNo = "HXAR0000000000002";
            List<UnwriteoffRow> hedge = new List<UnwriteoffRow>();
            hedge.Add(Row("49", "TK0000000001", 0, 31, 1m, 30m));
            hedge.Add(Row("48", "SK0000000001", 0, 21, 1m, -30m));
            Expect("unwriteoff hedge refused", UnwriteoffStatus(ask, hedge) == 409);

            List<UnwriteoffRow> refund = new List<UnwriteoffRow>();
            UnwriteoffRow r1 = Row("R0", "YS0000000001", 0, 0, 1m, -60m);
            r1.VType = "49";
            r1.VCode = "TK0000000001";
            r1.Sign = "F";
            UnwriteoffRow r2 = Row("49", "TK0000000001", 0, 31, 1m, 60m);
            r2.VType = "49";
            r2.VCode = "TK0000000001";
            refund.Add(r1);
            refund.Add(r2);
            UnwriteoffPlan rp = ArapUnwriteoffGate.FromRows(ask, refund, "人民币");
            Expect("unwriteoff refund sign", rp.ReceiptKind == "ar_refund"
                && rp.Lines[0].Back == 60m && rp.Targets[0].Amount == -60m && rp.Targets[0].Raise == 60m);
        }

        static int UnwriteoffStatus(UnwriteoffAsk ask, List<UnwriteoffRow> rows)
        {
            try
            {
                ArapUnwriteoffGate.FromRows(ask, rows, "人民币");
                return 200;
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
        }

        static UnwriteoffRow Row(string coType, string coCode, int bvid, int coClose, decimal rate, decimal credit)
        {
            UnwriteoffRow r = new UnwriteoffRow();
            r.Style = "9P";
            r.Flag = "AR";
            r.VType = "48";
            r.VCode = "SK0000000001";
            r.CoType = coType;
            r.CoCode = coCode;
            r.BVid = bvid;
            r.CoClose = coClose;
            r.Period = 9;
            r.Dw = "C001";
            r.Pz = "";
            r.Contract = "";
            r.Cur = "美元";
            r.Rate = rate;
            r.CF = credit;
            return r;
        }

        static int Status(Dictionary<string, object> body)
        {
            try
            {
                ArapAutoWriteoffReq.Parse(body);
                return 200;
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
        }

        static WriteoffPlan Plan(string currency, decimal rate, decimal[] amounts)
        {
            WriteoffPlan plan = new WriteoffPlan();
            plan.Flag = "AR";
            plan.Dw = "C001";
            plan.ReceiptCode = "SK0000000001";
            plan.ReceiptDate = "2026-09-01";
            plan.Currency = currency;
            plan.Rate = rate;
            plan.Line = 21;
            plan.Targets = new List<WriteoffTarget>();
            foreach (decimal amount in amounts)
            {
                WriteoffTarget t = new WriteoffTarget();
                t.VType = "27";
                t.Code = "SOZP0000000001";
                t.Date = "2026-09-01";
                t.Line = 11 + plan.Targets.Count;
                t.Amount = amount;
                plan.Targets.Add(t);
                plan.Sum += amount;
            }
            return plan;
        }

        static XmlElement Close(WriteoffPlan plan)
        {
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(WriteoffXml.Build(plan, "2026-09-28"));
            return (XmlElement)doc.DocumentElement.SelectSingleNode("close");
        }

        static string Attr(XmlElement e, string name)
        {
            return e == null ? null : e.GetAttribute(name);
        }

        static AutoBatch Batch(int id, string key, decimal remain)
        {
            AutoBatch b = new AutoBatch();
            b.ReceiptId = id;
            b.Key = key;
            b.Remain = remain;
            return b;
        }

        static AutoCandidate Candidate(string code, string key, decimal balance)
        {
            AutoCandidate t = new AutoCandidate();
            t.Code = code;
            t.Key = key;
            t.Balance = balance;
            t.Left = balance;
            return t;
        }

        static string Describe(List<AutoBatch> plan)
        {
            List<string> parts = new List<string>();
            foreach (AutoBatch b in plan)
            {
                List<string> pieces = new List<string>();
                foreach (AutoPiece p in b.Pieces)
                {
                    pieces.Add(p.Target.Code + "=" + p.Amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                }
                parts.Add(b.ReceiptId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + string.Join(",", pieces.ToArray()));
            }
            return string.Join(";", parts.ToArray());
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
