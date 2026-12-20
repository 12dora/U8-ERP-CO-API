using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的销售发票行税额拆分修正部分（vouchers/tax_fix）：请求解析与拒绝（行数、键、重复 id、金额位数）、类型闸门、
    // 状态判断（红字、已作废、已应收审核、已有应收明细、表体已制单、汇率无效；复核不拦）、逐行计划（expect 不符含未变行、
    // 行不属于发票、范围、本币越界、汇率为 1 与不为 1 的本币计算、已是目标值跳过）、回读核对、响应形状，以及写分类 / 写闸门 / 预演模式 / 权限规则 /
    // 单据锁 / 只读例外表 / 策略词表的登记。不连库。
    internal static class VoucherTaxFixSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckParseRejects();
            CheckGuard();
            CheckState();
            CheckPeriod();
            CheckPlan();
            CheckPlanRefuse();
            CheckSame();
            CheckBody();
            CheckWiring();
        }

        static void CheckParse()
        {
            TaxFixAsk ask = VoucherTaxFix.Parse(Body(Line(11, 1000.01m, 1000.00m), Line(12, 0.5, 0.49)));
            Expect("parse count", ask.Lines.Count == 2 && ask.Lines[0].Id == 11 && ask.Lines[1].Id == 12);
            Expect("parse amounts", ask.Lines[0].Money == 1000.01m && ask.Lines[0].Expect == 1000.00m
                && ask.Lines[1].Money == 0.5m && ask.Lines[1].Expect == 0.49m);
            Expect("parse negative", VoucherTaxFix.Parse(Body(Line(3, -10.01m, -10m))).Lines[0].Money == -10.01m);
            Expect("parse long id", VoucherTaxFix.Parse(Body(Line(7L, 1, 1))).Lines[0].Id == 7);
        }

        static void CheckParseRejects()
        {
            Bad("no lines", Body(), "lines");
            Dictionary<string, object> notList = Body();
            notList["lines"] = Line(1, 1, 1);
            Bad("lines not list", notList, "lines");
            object[] many = new object[VoucherTaxFix.MaxLines + 1];
            for (int i = 0; i < many.Length; i++)
            {
                many[i] = Line(i + 1, 1, 1);
            }
            Bad("too many", Body(many), "lines");
            Bad("line not object", Body("x"), "lines.0");
            Bad("duplicate id", Body(Line(5, 1, 1), Line(5, 2, 2)), "lines.1.id");
            Bad("id zero", Body(Line(0, 1, 1)), "lines.0.id");
            Bad("id text", Body(Line("5", 1, 1)), "lines.0.id");
            Bad("three decimals", Body(Line(5, 1.005m, 1)), "lines.0.imoney");
            Bad("expect decimals", Body(Line(5, 1, 1.001m)), "lines.0.expect.imoney");
            Bad("text amount", Body(Line(5, "1.00", 1)), "lines.0.imoney");
            Bad("bool amount", Body(Line(5, true, 1)), "lines.0.imoney");
            Bad("nan", Body(Line(5, double.NaN, 1)), "lines.0.imoney");
            Bad("huge", Body(Line(5, 1000000000000.01m, 1)), "lines.0.imoney");
            Dictionary<string, object> extra = Line(5, 1, 1);
            extra["itax"] = 1;
            Bad("unknown key", Body(extra), "lines.0.itax");
            Dictionary<string, object> noExpect = Line(5, 1, 1);
            noExpect.Remove("expect");
            Bad("no expect", Body(noExpect), "lines.0.expect");
            Dictionary<string, object> wrongExpect = Line(5, 1, 1);
            ((Dictionary<string, object>)wrongExpect["expect"])["itax"] = 1;
            Bad("expect extra", Body(wrongExpect), "lines.0.expect.itax");
            Dictionary<string, object> emptyExpect = Line(5, 1, 1);
            emptyExpect["expect"] = new Dictionary<string, object>();
            Bad("expect empty", Body(emptyExpect), "lines.0.expect.imoney");
        }

        static void CheckGuard()
        {
            VoucherTaxFix.GuardKind(Kinds.Find("sale_invoice"));
            BadKind("dispatch", Kinds.Find("dispatch"));
            BadKind("purchase invoice", Kinds.Find("purchase_invoice"));
            BadKind("null", null);
        }

        // 复核过的蓝字发票（cChecker 有值）可以修；红字、已作废、已应收审核、已有应收明细、表体已制单、汇率无效 409。
        static void CheckState()
        {
            TaxFixPlan.CheckState(Head("0", "", "1"), false);
            TaxFixPlan.CheckState(Head("False", "", "6.5"), false);
            Refuse("red", Head("1", "", "1"), false, "红字");
            Refuse("ar verified", Head("0", "op001", "1"), false, "应收审核");
            Refuse("ar detail", Head("0", "", "1"), true, "应收明细");
            Dictionary<string, object> voided = Head("0", "", "1");
            voided["invalider"] = "op001";
            Refuse("voided", voided, false, "作废");
            Dictionary<string, object> vouchered = Head("0", "", "1");
            vouchered["vouchered"] = "1";
            Refuse("vouchered", vouchered, false, "制单");
            vouchered["vouchered"] = "0";
            TaxFixPlan.CheckState(vouchered, false);
            Refuse("rate empty", Head("0", "", ""), false, "汇率");
            Refuse("rate zero", Head("0", "", "0"), false, "汇率");
            Expect("rate parse", TaxFixPlan.Rate(Head("0", "", "6.8000000000")) == 6.8m);
        }

        // 表头单据日期解析、HeadSql 读取 dDate，以及 CheckGates 顺序（先状态门槛，再销售管理结账 409 period_closed）。
        static void CheckPeriod()
        {
            Expect("head sql ddate", VoucherTaxFixSql.HeadSql.IndexOf("CONVERT(varchar(10), dDate, 23) AS ddate",
                StringComparison.Ordinal) >= 0);
            Expect("head date plain", TaxFixPlan.HeadDate(HeadDate("2026-02-03")) == "2026-02-03");
            Expect("head date time", TaxFixPlan.HeadDate(HeadDate("2026-02-03 00:00:00")) == "2026-02-03");
            Expect("head date none", TaxFixPlan.HeadDate(Head("0", "", "1")) == null);
            Expect("head date empty", TaxFixPlan.HeadDate(HeadDate("")) == null);
            Expect("head date bad", TaxFixPlan.HeadDate(HeadDate("not-a-date")) == null);
            // 状态门槛先于结账检查：红字且缺日期时仍报 409 state_mismatch。
            RefuseGate("order state first", Head("1", "", "1"), false, "state_mismatch", null);
            // 状态通过但日期缺失或无效时 fail closed 报 409 period_closed（field=id）。
            RefuseGate("closed missing date", Head("0", "", "1"), false, StockPosClear.PeriodCode, "id");
            RefuseGate("closed bad date", HeadDate("bad"), false, StockPosClear.PeriodCode, "id");
        }

        static Dictionary<string, object> HeadDate(string date)
        {
            Dictionary<string, object> head = Head("0", "", "1");
            head["ddate"] = date;
            return head;
        }

        static void RefuseGate(string name, Dictionary<string, object> head, bool hasAr, string code, string field)
        {
            try
            {
                VoucherTaxFixSql.CheckGates(null, "801", head, hasAr);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Code == code && (field == null || ex.Field == field));
                return;
            }
            throw new InvalidOperationException("tax_fix gate " + name);
        }

        // 人民币：本币同原币；外币：本币无税金额 = 无税金额 × 汇率（2 位），本币税额 = 本币价税合计 − 本币无税金额。
        static void CheckPlan()
        {
            TaxFixAsk ask = Ask(Pair(11, 1000.01m, 1000.00m), Pair(12, 100m, 100m));
            TaxFixPlan.Fill(ask, Rows(Row(11, "1000.0000", "130.0000", "1130.0000", "1000.0000", "130.0000", "1130.0000"),
                Row(12, "100.0000", "13.0000", "113.0000", "100.0000", "13.0000", "113.0000")), 1m);
            TaxFixLine a = ask.Lines[0];
            Planned("plan rmb", a, 129.99m, 1000.01m, 129.99m);
            Expect("plan sum kept", a.Money + a.NewTax == a.Sum);
            Expect("plan idle", !ask.Lines[1].Changes);
            Expect("plan changing", TaxFixPlan.Changing(ask).Count == 1);
            Planned("plan fx", One(1000.01m, 1000m, 6.8m, "1000", "130", "1130", "6800", "884", "7684"), 129.99m, 6800.07m, 883.93m);
            Planned("plan fx round", One(10.05m, 10m, 7.3071m, "10", "1.3", "11.3", "73.07", "9.50", "82.57"), 1.25m, 73.44m, 9.13m);
            Planned("plan negative", One(-100.01m, -100m, 1m, "-100", "-13", "-113", "-100", "-13", "-113"), -12.99m, -100.01m, -12.99m);
            // 原币已是目标值、本币不一致：照计划写本币。
            Planned("plan nat twin differs", One(100m, 100m, 1m, "100", "13", "113", "99.99", "13.01", "113"), 13m, 100m, 13m);
            Planned("plan edge sum", One(113m, 100m, 1m, "100", "13", "113", "100", "13", "113"), 0m, 113m, 0m);
            Planned("plan edge zero", One(0m, 100m, 1m, "100", "13", "113", "100", "13", "113"), 113m, 0m, 113m);
            // 已是目标值的行不看 expect（同一请求重发）：expect 仍是改前的值也不报错，changed=false。
            Expect("plan repeat", !One(100.01m, 100m, 1m, "100.01", "12.99", "113", "100.01", "12.99", "113").Changes);
            TaxFixAsk repeat = Ask(Pair(11, 100.01m, 100m), Pair(12, 50.01m, 50m));
            TaxFixPlan.Fill(repeat, Rows(Row(11, "100.01", "12.99", "113", "100.01", "12.99", "113"),
                Row(12, "50.01", "6.49", "56.5", "50.01", "6.49", "56.5")), 1m);
            Expect("plan repeat all", TaxFixPlan.Changing(repeat).Count == 0);
        }

        // 一行的计划：cols 同 Row。
        static TaxFixLine One(decimal money, decimal expect, decimal rate, params string[] cols)
        {
            TaxFixAsk ask = Ask(Pair(9, money, expect));
            TaxFixPlan.Fill(ask, Rows(Row(9, cols)), rate);
            return ask.Lines[0];
        }

        static void Planned(string name, TaxFixLine line, decimal tax, decimal natMoney, decimal natTax)
        {
            Expect(name, line.Changes && line.NewTax == tax && line.NewNatMoney == natMoney && line.NewNatTax == natTax);
        }

        static void CheckPlanRefuse()
        {
            Dictionary<int, Dictionary<string, object>> rows = Rows(Row(11, "100", "13", "113", "100", "13", "113"));
            FillFails("foreign line", Ask(Pair(11, 100.01m, 100m), Pair(99, 1m, 1m)), rows, 400, "lines.1.id");
            FillFails("expect", Ask(Pair(11, 100.01m, 100.02m)), rows, 409, null);
            // 有行要写时，已是目标值的行 expect 也要核对（并发改过的行不能被忽略）。
            FillFails("expect idle line", Ask(Pair(11, 100.01m, 100m), Pair(15, 50.01m, 50m)), Rows(Row(11, "100", "13", "113",
                "100", "13", "113"), Row(15, "50.01", "6.49", "56.5", "50.01", "6.49", "56.5")), 409, null);
            // 外币取整后本币无税金额超过本币价税合计：400。
            FillFailsAt("nat above", Ask(Pair(16, 100m, 99m)), Rows(Row(16, "99", "1", "100", "705.22", "7.12", "712.34")),
                7.12345m, 400, "lines.0.imoney");
            FillFails("above sum", Ask(Pair(11, 113.01m, 100m)), rows, 400, "lines.0.imoney");
            FillFails("below zero", Ask(Pair(11, -0.01m, 100m)), rows, 400, "lines.0.imoney");
            Dictionary<int, Dictionary<string, object>> negRows = Rows(Row(12, "-100", "-13", "-113", "-100", "-13", "-113"));
            FillFails("negative positive", Ask(Pair(12, 0.01m, -100m)), negRows, 400, "lines.0.imoney");
            FillFails("negative below", Ask(Pair(12, -113.01m, -100m)), negRows, 400, "lines.0.imoney");
            Dictionary<int, Dictionary<string, object>> zero = Rows(Row(13, "0", "0", "0", "0", "0", "0"));
            FillFails("zero sum", Ask(Pair(13, 0.01m, 0m)), zero, 400, "lines.0.imoney");
            try
            {
                TaxFixPlan.Fill(Ask(Pair(11, 1m, 99m), Pair(14, 0.5m, 2m)), Rows(Row(11, "100", "13", "113", "100", "13", "113"),
                    Row(14, "1", "0", "1", "1", "0", "1")), 1m);
                Expect("expect all listed", false);
            }
            catch (BridgeException ex)
            {
                Expect("expect all listed", ex.Code == "expect_mismatch" && ex.Message.IndexOf("行 11", StringComparison.Ordinal) >= 0
                    && ex.Message.IndexOf("行 14", StringComparison.Ordinal) >= 0);
            }
        }

        static void CheckSame()
        {
            TaxFixAsk ask = Ask(Pair(11, 100.01m, 100m));
            TaxFixPlan.Fill(ask, Rows(Row(11, "100", "13", "113", "100", "13", "113")), 1m);
            TaxFixLine line = ask.Lines[0];
            Expect("same ok", TaxFixPlan.Same(line, Row(11, "100.0100", "12.9900", "113.0000", "100.01", "12.99", "113")));
            Expect("same tax", !TaxFixPlan.Same(line, Row(11, "100.01", "13", "113", "100.01", "12.99", "113")));
            Expect("same sum", !TaxFixPlan.Same(line, Row(11, "100.01", "12.99", "113.01", "100.01", "12.99", "113")));
            Expect("same nat", !TaxFixPlan.Same(line, Row(11, "100.01", "12.99", "113", "100", "12.99", "113")));
            Expect("same missing", !TaxFixPlan.Same(line, null));
        }

        static void CheckBody()
        {
            TaxFixAsk ask = Ask(Pair(11, 100.01m, 100m), Pair(12, 50m, 50m));
            TaxFixPlan.Fill(ask, Rows(Row(11, "100", "13", "113", "100", "13", "113"),
                Row(12, "50", "6.5", "56.5", "50", "6.5", "56.5")), 1m);
            ask.Id = 7;
            Dictionary<string, object> body = VoucherTaxFix.Body(ask, "INV0001", true);
            List<object> lines = (List<object>)body["lines"];
            Dictionary<string, object> first = (Dictionary<string, object>)lines[0];
            Expect("body head", (bool)body["ok"] && (string)body["type"] == "sale_invoice" && (int)body["id"] == 7);
            Expect("body code", (string)body["code"] == "INV0001");
            Expect("body changed", (bool)body["changed"]);
            Expect("body lines", lines.Count == 2 && (bool)first["changed"] && !(bool)((Dictionary<string, object>)lines[1])["changed"]);
            Expect("body after", Four(first, "after", "imoney") == 100.01m && Four(first, "after", "itax") == 12.99m);
            Expect("body before", Four(first, "before", "imoney") == 100m && Four(first, "before", "inattax") == 13m);
            Expect("body idle after", Four((Dictionary<string, object>)lines[1], "after", "itax") == 6.5m);
            Dictionary<string, object> dry = VoucherTaxFix.DryBody(ask, "INV0001", true);
            Dictionary<string, object> detail = (Dictionary<string, object>)dry["detail"];
            Expect("dry body", (bool)dry["dry_run"] && (string)dry["mode"] == DryRunModes.Validate);
            Expect("dry detail", (bool)detail["changed"] && ((List<object>)detail["lines"]).Count == 2);
        }

        static decimal Four(Dictionary<string, object> line, string side, string key)
        {
            return (decimal)((Dictionary<string, object>)line[side])[key];
        }

        static void CheckWiring()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["type"] = "sale_invoice";
            WriteRequestInfo info = WriteClass.Of(VoucherTaxFix.Path, body);
            Expect("wiring class", info != null && info.Type == "sale_invoice" && info.Op == VoucherTaxFix.Op);
            Expect("wiring op class", WriteClass.IsOp(VoucherTaxFix.Op));
            Expect("wiring op policy", Array.IndexOf(WritePolicySnapshot.OpNames, VoucherTaxFix.Op) >= 0);
            Expect("wiring write gate", WriteGate.IsWrite(VoucherTaxFix.Path));
            Expect("wiring dry accepts", DryRunReq.Accepts(VoucherTaxFix.Path));
            Expect("wiring dry mode", DryRunModes.Mode("vouchers/tax_fix", Kinds.Find("sale_invoice"), VoucherTaxFix.Op, "") == "validate");
            Expect("wiring dry other", DryRunModes.Mode("vouchers/tax_fix", Kinds.Find("dispatch"), VoucherTaxFix.Op, "") == "refuse");
            Expect("wiring lock", Array.IndexOf(DocLocks.KeysOf(Item(VoucherTaxFix.Path)), "sale_invoice:7") >= 0);
            Expect("wiring lock update", Array.IndexOf(DocLocks.KeysOf(Item("/u8co/v1/vouchers/update")), "sale_invoice:7") >= 0);
            Expect("wiring spec", VoucherTaxFix.Spec[0] == VoucherTaxFix.Path && VoucherTaxFix.Spec.Length == 4);
            CheckWiringPerm();
            CheckWiringTable();
        }

        // 专用发票 26、普通发票 27 各自的「修改」功能 id，其它发票类型没有规则。
        static void CheckWiringPerm()
        {
            PermRule special = PermRegistry.ForKey(VoucherTaxFix.RuleKey("26"));
            PermRule plain = PermRegistry.ForKey(VoucherTaxFix.RuleKey("27"));
            Expect("wiring perm rules", special != null && plain != null && special.Objs.Length == 4);
            Expect("wiring perm special", special.Auths.Length == 1 && special.Auths[0] == "SA03030202");
            Expect("wiring perm plain", plain.Auths.Length == 1 && plain.Auths[0] == "SA03030302");
            Expect("wiring perm other", PermRegistry.ForKey(VoucherTaxFix.RuleKey("28")) == null);
        }

        static void CheckWiringTable()
        {
            ReadOnlyVoucherOps.Row row = ReadOnlyVoucherOps.Find(VoucherTaxFix.Op);
            Expect("wiring readonly row", row != null && row.Fixed && row.Kinds.Length == 1 && row.Kinds[0] == VoucherTaxFix.Kind);
            Expect("wiring readonly path", ReadOnlyVoucherOps.Root + ReadOnlyVoucherOps.RouteOf(row) == VoucherTaxFix.Path);
            Expect("wiring readonly operators only", Array.IndexOf(ConfigRulesReadOnly.CallerOps, VoucherTaxFix.Op) < 0);
        }

        static WorkItem Item(string path)
        {
            WorkItem item = new WorkItem();
            item.Path = path;
            item.Type = Kinds.Find("sale_invoice");
            item.HasId = true;
            item.Id = 7;
            return item;
        }

        static Dictionary<string, object> Head(string red, string verifier, string rate)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["red"] = red;
            head["ar_verifier"] = verifier;
            if (rate.Length > 0)
            {
                head["rate"] = rate;
            }
            head["vt"] = "26";
            return head;
        }

        // 一行发票：cols 依次是 imoney、itax、isum、inatmoney、inattax、inatsum 的读出值。
        static Dictionary<string, object> Row(int id, params string[] cols)
        {
            string[] keys = new string[] { "imoney", "itax", "isum", "inatmoney", "inattax", "inatsum" };
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["id"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            for (int i = 0; i < keys.Length; i++)
            {
                row[keys[i]] = cols[i];
            }
            return row;
        }

        static Dictionary<int, Dictionary<string, object>> Rows(params Dictionary<string, object>[] rows)
        {
            Dictionary<int, Dictionary<string, object>> map = new Dictionary<int, Dictionary<string, object>>();
            for (int i = 0; i < rows.Length; i++)
            {
                map[GlSql.Int(rows[i], "id")] = rows[i];
            }
            return map;
        }

        static TaxFixLine Pair(int id, decimal money, decimal expect)
        {
            TaxFixLine line = new TaxFixLine();
            line.Id = id;
            line.Money = money;
            line.Expect = expect;
            return line;
        }

        static TaxFixAsk Ask(params TaxFixLine[] lines)
        {
            TaxFixAsk ask = new TaxFixAsk();
            ask.Lines.AddRange(lines);
            return ask;
        }

        static Dictionary<string, object> Line(object id, object money, object expect)
        {
            Dictionary<string, object> exp = new Dictionary<string, object>();
            exp["imoney"] = expect;
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["id"] = id;
            line["imoney"] = money;
            line["expect"] = exp;
            return line;
        }

        static Dictionary<string, object> Body(params object[] lines)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["type"] = "sale_invoice";
            body["id"] = 7;
            if (lines.Length > 0)
            {
                body["lines"] = lines;
            }
            return body;
        }

        static void Refuse(string name, Dictionary<string, object> head, bool hasAr, string text)
        {
            try
            {
                TaxFixPlan.CheckState(head, hasAr);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Code == "state_mismatch" && ex.Message.IndexOf(text, StringComparison.Ordinal) >= 0);
                return;
            }
            throw new InvalidOperationException("tax_fix state " + name);
        }

        static void FillFails(string name, TaxFixAsk ask, Dictionary<int, Dictionary<string, object>> rows, int status, string field)
        {
            FillFailsAt(name, ask, rows, 1m, status, field);
        }

        static void FillFailsAt(string name, TaxFixAsk ask, Dictionary<int, Dictionary<string, object>> rows, decimal rate, int status,
            string field)
        {
            try
            {
                TaxFixPlan.Fill(ask, rows, rate);
            }
            catch (BridgeException ex)
            {
                Expect(name + " (" + ex.Field + ")", ex.Status == status && (field == null || ex.Field == field)
                    && (status != 409 || ex.Code == "expect_mismatch"));
                return;
            }
            throw new InvalidOperationException("tax_fix plan " + name);
        }

        static void Bad(string name, Dictionary<string, object> body, string field)
        {
            try
            {
                VoucherTaxFix.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name + " (" + ex.Field + ")", ex.Status == 400 && ex.Code == "bad_request" && (field == null || ex.Field == field));
                return;
            }
            throw new InvalidOperationException("tax_fix " + name);
        }

        static void BadKind(string name, VoucherKind kind)
        {
            try
            {
                VoucherTaxFix.GuardKind(kind);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request");
                return;
            }
            throw new InvalidOperationException("tax_fix guard " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("tax_fix " + name);
            }
        }
    }
}
