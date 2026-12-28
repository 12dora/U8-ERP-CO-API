using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的结转部分（gl/transfer/pnl、gl/transfer/custom）：请求校验、锁键、公式解析与计算、QM 取数、CE 差额、
    // 期间损益定义对、回读核对、写入分类与测试账套登记。不连库。由 GlPostSelfTest.Run 调用。
    internal static class GlTransferSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckConfirm();
            CheckFormula();
            CheckQm();
            CheckRequiredAux();
            CheckPnl();
            CheckCompare();
            CheckRegistry();
            // 结转补充：数据权限、前后依赖、期间损益已做过（GlTransferFixSelfTest）。
            GlTransferFixSelfTest.Run();
            // 期间损益结转经 U8 组件生成、U8 应用服务保存（GlPnlSelfTest）。
            GlPnlSelfTest.Run();
        }

        static void CheckParse()
        {
            Dictionary<string, object> body = Body(2025, 6);
            GlTransferAsk ask = GlTransferReq.Parse(GlTransferReq.PnlPath, body, false, 2025);
            Expect("parse pnl", ask.Pnl && ask.Year == 2025 && ask.Period == 6 && ask.Date == "" && !ask.Exclude);
            Expect("last day", GlTransferReq.LastDay(2025, 6) == "2025-06-30" && GlTransferReq.LastDay(2024, 2) == "2024-02-29");
            body["exclude_existing"] = true;
            Expect("exclude needs dry", Code(GlTransferReq.PnlPath, body, false, 0) == "exclude_existing");
            Expect("exclude dry", GlTransferReq.Parse(GlTransferReq.PnlPath, body, true, 0).Exclude);
            body = Body(2025, 6);
            body["voucher_date"] = "2025-07-01";
            Expect("date outside period", Code(GlTransferReq.PnlPath, body, false, 0) == "voucher_date");
            body["voucher_date"] = "2025-06-15";
            Expect("date inside", GlTransferReq.Parse(GlTransferReq.PnlPath, body, false, 0).Date == "2025-06-15");
            Expect("login year", Code(GlTransferReq.PnlPath, Body(2025, 6), false, 2026) == "fiscal_year");
            body = Body(2025, 13);
            Expect("period range", Code(GlTransferReq.PnlPath, body, false, 0) == "period");
            body = Body(2025, 6);
            body["tran_id"] = "T001";
            Expect("custom tran", GlTransferReq.Parse(GlTransferReq.CustomPath, body, false, 0).TranId == "T001");
            body["tran_id"] = "00 1";
            Expect("custom tran bad", Code(GlTransferReq.CustomPath, body, false, 0) == "tran_id");
            body.Remove("fiscal_year");
            Expect("year required", Code(GlTransferReq.PnlPath, body, false, 0) == "fiscal_year");
            string[] keys = GlTransferReq.LockKeys(Body(2025, 6));
            Expect("keys", keys[0] == "gl:transfer:2025-6" && keys[1] == "gl:post" && Array.IndexOf(keys, GlLocks.New) > 0);
            Expect("paths", GlTransferReq.IsPath(GlTransferReq.CustomPath) && !GlTransferReq.IsPath(Requests.GlRoot + "create")
                && GlTransferReq.ActionOf(GlTransferReq.PnlPath) == "gl_transfer_pnl");
        }

        // confirm_unposted 不是期间损益结转的字段（同 12f4f11，400）；yyyyMM 给 U8 BalanceRule。
        static void CheckConfirm()
        {
            Dictionary<string, object> body = Body(2025, 6);
            GlTransferAsk ask = GlTransferReq.Parse(GlTransferReq.PnlPath, body, false, 2025);
            Expect("year month", ask.YearMonth == "202506");
            Expect("no confirm field", Array.IndexOf(GlTransferReq.PnlSpec, "confirm_unposted") < 0
                && Array.IndexOf(GlTransferReq.CustomSpec, "confirm_unposted") < 0);
        }

        static void CheckFormula()
        {
            GlFormula f = GlTransferFormula.Parse("QM(4103,年,贷)*0.1", "t：");
            Expect("qm year side", f.Atoms.Count == 1 && f.Atoms[0].Year && f.Atoms[0].Side == "贷" && GlTransferFormula.UsesYear(f));
            Expect("eval mul", GlTransferFormula.Eval(f.Root, new decimal[] { 1000m }) == 100m);
            f = GlTransferFormula.Parse("QM（64019901，月，，D901）", "t：");
            Expect("qm aux", f.Atoms[0].Code == "64019901" && !f.Atoms[0].Year && f.Atoms[0].Side == "" && f.Atoms[0].Aux == "D901");
            Expect("ce", GlTransferFormula.Parse(" ce() ", "t：").Ce);
            f = GlTransferFormula.Parse("-(QM(1,月)+QM(2,月))/2-3", "t：");
            Expect("eval expr", GlTransferFormula.Eval(f.Root, new decimal[] { 10m, 4m }) == -10m);
            Expect("unsupported fn", Message("FS(6001,月,贷)").IndexOf("FS", StringComparison.Ordinal) >= 0);
            Expect("unsupported period", Message("QM(6001,季)").IndexOf("季", StringComparison.Ordinal) >= 0);
            Expect("unsupported aux2", Message("QM(6001,月,,D1,P1)").Length > 0);
            Expect("syntax", Message("QM(6001,月)+").Length > 0 && Message("QM(6001,月").Length > 0);
            Expect("save order sql", GlTransferSave.LineSql.IndexOf("ORDER BY GL_accvouch.inid", StringComparison.Ordinal) >= 0);
        }

        static void CheckQm()
        {
            GlTransferCodes codes = Codes();
            List<GlTransferBalRow> rows = new List<GlTransferBalRow>();
            rows.Add(Bal("64019901", 300m, "D901"));
            rows.Add(Bal("64019901", 200m, "D902"));
            rows.Add(Bal("6001", -800m, null));
            GlQm qm = Qm("64019901", "", "D901");
            Expect("qm dept", GlTransferCustomCalc.Qm(qm, rows, codes) == 300m);
            Expect("qm total", GlTransferCustomCalc.Qm(Qm("6401", "", ""), rows, codes) == 500m);
            Expect("qm credit nature", GlTransferCustomCalc.Qm(Qm("6001", "", ""), rows, codes) == 800m);
            Expect("qm side", GlTransferCustomCalc.Qm(Qm("6001", "贷", ""), rows, codes) == 800m
                && GlTransferCustomCalc.Qm(Qm("6001", "借", ""), rows, codes) == 0m);
            GlCustomDef def = new GlCustomDef();
            def.Rows.Add(Def("64019902", true, "CE()"));
            def.Rows.Add(Def("64019901", false, "QM(64019901,月,,D901)"));
            foreach (GlTransferDef row in def.Rows)
            {
                def.Formulas.Add(GlTransferFormula.Parse(row.Formula, "t："));
            }
            Expect("ce balance", GlTransferCustomCalc.Balance(def, new decimal[] { 0m, 300m }, 0) == 300m);
            string[] aux = GlTransferCustomCalc.LineAux(def, 1, codes);
            Expect("line aux from qm", aux != null && aux[0] == "D901");
            Expect("accounts ok", GlTransferCustomCalc.Accounts(def, codes) == null);
            def.Rows[1].Code = "6401";
            Expect("accounts non-leaf", GlTransferCustomCalc.Accounts(def, codes) != null);
        }

        // GlTransferCodes.Required 单一口径：个人往来同时要求部门与人员；GlCheck.Aux 与 GlTransferCustomCalc.LineAux 行为不变。
        static void CheckRequiredAux()
        {
            GlTransferCodes codes = new GlTransferCodes();
            Dictionary<string, object> personRow = AuxRow("801", false, true, false, "");
            Dictionary<string, object> itemRow = AuxRow("802", false, false, true, "00");
            Dictionary<string, object> deptRow = AuxRow("803", true, false, false, "");
            codes.Add(personRow);
            codes.Add(itemRow);
            codes.Add(deptRow);
            Expect("req person", ReqMask(codes.Required("801")) == "110000");
            Expect("req item", ReqMask(codes.Required("802")) == "000011");
            Expect("req dept", ReqMask(codes.Required("803")) == "100000");
            CheckGlAux(personRow, itemRow);
            CheckCustomLineAux(codes);
        }

        static string ReqMask(bool[] req)
        {
            char[] bits = new char[req.Length];
            for (int i = 0; i < req.Length; i++)
            {
                bits[i] = req[i] ? '1' : '0';
            }
            return new string(bits);
        }

        static void CheckGlAux(Dictionary<string, object> personRow, Dictionary<string, object> itemRow)
        {
            GlLine okP = MakeGlLine("801", "D1", "P1", "", "");
            GlCheck.Aux(null, okP, personRow, "第 1 行");
            Expect("gl aux person missing", AuxStatus(MakeGlLine("801", "D1", "", "", ""), personRow) == 400);
            Expect("gl aux extra cus", AuxStatus(MakeGlLine("801", "D1", "P1", "C1", ""), personRow) == 400);
            GlLine okI = MakeGlLine("802", "", "", "", "I1");
            GlCheck.Aux(null, okI, itemRow, "第 1 行");
            Expect("gl aux item class fill", okI.ItemClass == "00");
            okI.ItemClass = "99";
            Expect("gl aux item class bad", AuxStatus(okI, itemRow) == 400);
            Expect("gl aux item missing", AuxStatus(MakeGlLine("802", "", "", "", ""), itemRow) == 400);
        }

        static void CheckCustomLineAux(GlTransferCodes codes)
        {
            GlCustomDef def = new GlCustomDef();
            GlTransferDef pDef = Def("801", true, "CE()");
            pDef.Aux[1] = "P1";
            GlTransferDef iDef = Def("802", false, "CE()");
            iDef.Aux[5] = "I1";
            GlTransferDef dDef = Def("803", false, "CE()");
            def.Rows.Add(pDef);
            def.Rows.Add(iDef);
            def.Rows.Add(dDef);
            foreach (GlTransferDef row in def.Rows)
            {
                def.Formulas.Add(GlTransferFormula.Parse(row.Formula, "t："));
            }
            Expect("line aux person ok without dept", GlTransferCustomCalc.LineAux(def, 0, codes) != null);
            pDef.Aux[1] = "";
            Expect("line aux person missing", GlTransferCustomCalc.LineAux(def, 0, codes) == null);
            Expect("line aux item ok without class", GlTransferCustomCalc.LineAux(def, 1, codes) != null);
            Expect("line aux dept missing", GlTransferCustomCalc.LineAux(def, 2, codes) == null);
        }

        static Dictionary<string, object> AuxRow(string code, bool dept, bool person, bool item, string cls)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ccode"] = code;
            row["bend"] = "1";
            row["bdept"] = dept ? "1" : "0";
            row["bperson"] = person ? "1" : "0";
            row["bcus"] = "0";
            row["bsup"] = "0";
            row["bitem"] = item ? "1" : "0";
            row["cass_item"] = cls;
            return row;
        }

        static GlLine MakeGlLine(string account, string dept, string person, string cus, string item)
        {
            GlLine line = new GlLine();
            line.Account = account;
            line.Dept = dept;
            line.Person = person;
            line.Customer = cus;
            line.Supplier = "";
            line.ItemClass = "";
            line.Item = item;
            return line;
        }

        static int AuxStatus(GlLine line, Dictionary<string, object> acct)
        {
            try
            {
                GlCheck.Aux(null, line, acct, "第 1 行");
                return 0;
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
        }

        static void CheckPnl()
        {
            GlTransferCodes codes = Codes();
            GlTransferPlan plan = new GlTransferPlan();
            List<Dictionary<string, object>> defs = new List<Dictionary<string, object>>();
            defs.Add(Pair("2", 1, "6602"));
            defs.Add(Pair("2", 2, "4103"));
            defs.Add(Pair("1", 1, "6001"));
            defs.Add(Pair("1", 2, "4103"));
            defs.Add(Pair("3", 1, "671199"));
            defs.Add(Pair("3", 2, "4103"));
            defs.Add(Pair("4", 1, "6001"));
            defs.Add(Pair("4", 2, "4103"));
            defs.Add(Pair("10", 1, "64019901"));
            defs.Add(Pair("10", 2, "6602"));
            List<string[]> pairs = GlTransferPnl.Pairs(defs, plan, codes);
            // 不是末级、重复定义的跳过；本年利润科目带辅助核算（6602 有部门）允许传给 U8。
            Expect("pairs", pairs.Count == 3 && pairs[0][2] == "6001" && pairs[1][2] == "6602" && pairs[2][2] == "64019901"
                && plan.Skipped.Count == 2);
            Expect("skip reasons", plan.SkipText().IndexOf("不是末级", StringComparison.Ordinal) >= 0
                && plan.SkipText().IndexOf("重复定义", StringComparison.Ordinal) >= 0);
            CheckPnlGroups(pairs, codes);
        }

        // 分组：收入（贷方性质）在前、支出在后，每组各调一次 U8 生成；定义上没有凭证类别的跳过。
        static void CheckPnlGroups(List<string[]> pairs, GlTransferCodes codes)
        {
            List<GlPnlVoucher> groups = GlPnlCheck.Groups(pairs, codes);
            Expect("groups", groups.Count == 3 && groups[0].Pack == GlTransferPnl.Income && groups[1].Pack == GlTransferPnl.Expense
                && groups[0].Sign == "转" && groups[1].Profit == "4103" && groups[2].Pack == GlTransferPnl.Expense
                && groups[2].Profit == "6602");
            string[] args = GlTransferPnl.Codes(groups[1].Pairs);
            Expect("u8 codes", args.Length == 1 && args[0] == "6602,4103");
            string[] auxArgs = GlTransferPnl.Codes(groups[2].Pairs);
            Expect("u8 codes aux profit", auxArgs.Length == 1 && auxArgs[0] == "64019901,6602");
            List<Dictionary<string, object>> blank = new List<Dictionary<string, object>>();
            blank.Add(Pair("1", 1, "6001"));
            blank[0]["csign"] = "";
            blank.Add(Pair("1", 2, "4103"));
            blank[1]["csign"] = "";
            GlTransferPlan skipped = new GlTransferPlan();
            Expect("no sign skipped", GlTransferPnl.Pairs(blank, skipped, codes).Count == 0 && skipped.Skipped.Count == 1);
        }

        static void CheckCompare()
        {
            GlTransferPlan plan = new GlTransferPlan();
            plan.Ask = new GlTransferAsk();
            GlTransferVoucher v = new GlTransferVoucher();
            v.OutNo = "GL0000000000007";
            v.Draft = new GlDraft();
            v.Draft.Lines.Add(GlTransferLines.Line("6001", "d", true, 800m, null));
            v.Draft.Lines.Add(GlTransferLines.Line("4103", "d", false, 800m, null));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Line("6001", "800.00", "0", v.OutNo));
            rows.Add(Line("4103", "0", "800", v.OutNo));
            Expect("compare same", GlTransferSave.Compare(plan, v, rows) == null);
            rows[1]["idoc"] = "0";
            Expect("compare mark", GlTransferSave.Compare(plan, v, rows) != null);
            rows.RemoveAt(1);
            Expect("compare count", GlTransferSave.Compare(plan, v, rows) != null);
            CheckSaveJsonAndPartial();
        }

        // 自定义转账保存 JSON（coutsign、idoc=-1）与第 2 张失败的结果映射（首张保留原错，第 2 张起 504 outcome_unknown）。
        static void CheckSaveJsonAndPartial()
        {
            GlTransferPlan plan = new GlTransferPlan();
            plan.Ask = new GlTransferAsk();
            plan.Ask.Year = 2026;
            plan.Ask.Period = 9;
            plan.Date = "2026-09-30";
            plan.Maker = "op001";
            GlTransferVoucher v1 = TransferVoucher(2026, 9, 7);
            v1.OutNo = "GL0000000000001";
            GlTransferVoucher v2 = TransferVoucher(2026, 9, 0);
            plan.Vouchers.Add(v1);
            plan.Vouchers.Add(v2);
            string json = GlSaveDto.Json(GlTransferSave.Ask(plan, v2));
            Expect("transfer json sign", json.Contains("\"coutsign\":\"" + GlTransferReq.CustomSign + "\""));
            Expect("transfer json idoc", json.Contains("\"idoc\":-1") && !json.Contains("\"coutsysname\""));
            BridgeException rej = new BridgeException(409, "u8_rejected", "科目封存");
            BridgeException first = GlTransferSave.FailAt(plan, 0, rej);
            Expect("transfer fail 1st", first.Status == 409 && first.Code == "u8_rejected");
            BridgeException second = GlTransferSave.FailAt(plan, 1, rej);
            Expect("transfer fail 2nd", second.Status == 504 && second.Code == "outcome_unknown"
                && second.Message.Contains("2026年9期 转-7") && second.Message.Contains("第 2 张未保存")
                && second.Message.Contains("补救"));
        }

        static GlTransferVoucher TransferVoucher(int year, int period, int no)
        {
            GlTransferVoucher v = new GlTransferVoucher();
            v.Key = new GlKey();
            v.Key.Year = year;
            v.Key.Period = period;
            v.Key.Sign = "转";
            v.Key.No = no;
            v.Seq = 1;
            v.Draft = new GlDraft();
            v.Draft.Lines.Add(GlTransferLines.Line("6001", "d", true, 800m, null));
            v.Draft.Lines.Add(GlTransferLines.Line("4103", "d", false, 800m, null));
            return v;
        }

        static void CheckRegistry()
        {
            foreach (string path in new string[] { GlTransferReq.PnlPath, GlTransferReq.CustomPath })
            {
                WriteRequestInfo info = WriteClass.Of(path, new Dictionary<string, object>());
                Expect("class " + path, info != null && info.Type == "gl" && info.Op == "voucher" && WriteGate.IsWrite(path));
                bool listed = false;
                foreach (string[] site in WriteClassSelfTest.TestOnlySites)
                {
                    listed = listed || (site[0] == path && site[2] == GlTransferReq.TestOnlyOf(path));
                }
                Expect("test-only " + path, listed);
                Expect("dry mode " + path, DryRunModes.Lookup(path.Substring("/u8co/v1/".Length), "", "", "") == DryRunModes.Validate);
            }
        }

        static GlTransferCodes Codes()
        {
            GlTransferCodes codes = new GlTransferCodes();
            codes.Add(Code("6401", "0", "1", "", false));
            codes.Add(Code("64019901", "1", "1", "", true));
            codes.Add(Code("64019902", "1", "1", "", false));
            codes.Add(Code("6001", "1", "0", "损益", false));
            codes.Add(Code("6602", "1", "1", "损益", true));
            codes.Add(Code("4103", "1", "0", "权益", false));
            return codes;
        }

        static Dictionary<string, object> Code(string code, string end, string property, string cls, bool dept)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ccode"] = code;
            row["bend"] = end;
            row["bproperty"] = property;
            row["cclass"] = cls;
            row["bdept"] = dept ? "1" : "0";
            return row;
        }

        static GlTransferBalRow Bal(string code, decimal value, string dept)
        {
            GlTransferBalRow row = new GlTransferBalRow();
            row.Code = code;
            for (int i = 0; i < row.Aux.Length; i++)
            {
                row.Aux[i] = "";
            }
            row.Aux[0] = dept ?? "";
            row.Value = value;
            return row;
        }

        static GlQm Qm(string code, string side, string aux)
        {
            GlQm qm = new GlQm();
            qm.Code = code;
            qm.Side = side;
            qm.Aux = aux;
            return qm;
        }

        static GlTransferDef Def(string code, bool debit, string formula)
        {
            GlTransferDef def = new GlTransferDef();
            def.Inid = 1;
            def.Code = code;
            def.Debit = debit;
            def.Formula = formula;
            def.Digest = "";
            for (int i = 0; i < def.Aux.Length; i++)
            {
                def.Aux[i] = "";
            }
            return def;
        }

        static Dictionary<string, object> Pair(string id, int inid, string code)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["CTRAN_ID"] = id;
            row["inid"] = inid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            row["csign"] = "转";
            row["ccode"] = code;
            row["bd_c"] = "0";
            return row;
        }

        static Dictionary<string, object> Line(string code, string md, string mc, string outNo)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ccode"] = code;
            row["md"] = md;
            row["mc"] = mc;
            row["outsign"] = GlTransferReq.CustomSign;
            row["outno"] = outNo;
            row["idoc"] = "-1";
            return row;
        }

        static Dictionary<string, object> Body(int year, int period)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["fiscal_year"] = year;
            body["period"] = period;
            return body;
        }

        static string Code(string path, Dictionary<string, object> body, bool dry, int loginYear)
        {
            try
            {
                GlTransferReq.Parse(path, body, dry, loginYear);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex.Status == 400 ? ex.Field : "status " + ex.Status;
            }
        }

        static string Message(string formula)
        {
            try
            {
                GlTransferFormula.Parse(formula, "t：");
                return "";
            }
            catch (BridgeException ex)
            {
                return ex.Status == 400 ? ex.Message : "";
            }
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("gl transfer " + name);
            }
        }
    }
}
