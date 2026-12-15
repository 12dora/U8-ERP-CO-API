using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest：销售单据写后一致性规则（P01–P05、P07）、红字与修改子集、warn 模式 parity_warnings、config.json 逃生阀与路由。
    internal static class SaleParitySelfTest
    {
        public static void Run()
        {
            CheckP01Dispatch();
            CheckP01Invoice();
            CheckP02OutLink();
            CheckP03Bank();
            CheckP04Names();
            CheckP05TaxPrice();
            CheckP07();
            CheckModesAndWarn();
            CheckConfig();
            CheckRoute();
            CheckVersion();
        }

        static void CheckP01Dispatch()
        {
            CreditTerms ship = Terms("P0", 0, true, 3, 30);
            CreditTerms inv = Terms("P1", 1, true, 3, 60);
            ParityDoc ok = DispDoc("P0", "2026-06-01", "1", "2026-06-04", "30", "2026-07-04");
            Expect("p01 disp ship ok", SaleParityRules.CheckP01Dispatch(ok, ship).Count == 0);
            ParityDoc bad = DispDoc("P0", "2026-06-01", "0", "", "", "");
            Expect("p01 disp ship miss", HasRuleCol(SaleParityRules.CheckP01Dispatch(bad, ship), "P01", "bcredit"));
            ParityDoc invPlan = DispDoc("P1", "2026-06-01", "0", "", "", "");
            Expect("p01 disp invPlan ok", SaleParityRules.CheckP01Dispatch(invPlan, inv).Count == 0);
            ParityDoc invBad = DispDoc("P1", "2026-06-01", "1", "2026-06-04", "60", "2026-08-03");
            Expect("p01 disp invPlan bad", HasRuleCol(SaleParityRules.CheckP01Dispatch(invBad, inv), "P01", "bcredit"));
            ParityDoc none = DispDoc("", "2026-06-01", "0", "", "", "");
            Expect("p01 disp no plan ok", SaleParityRules.CheckP01Dispatch(none, null).Count == 0);
            // 非纯天数协议由 SaleCredit 拒绝，P01 报 cgatheringplan 违规。
            CreditTerms month = Terms("PM", 0, false, 0, 0);
            Expect("p01 disp non-plain fails", HasRuleCol(SaleParityRules.CheckP01Dispatch(ok, month), "P01", "cgatheringplan"));
        }

        static void CheckP01Invoice()
        {
            CreditTerms inv = Terms("P1", 1, true, 3, 60);
            CreditTerms ship = Terms("P0", 0, true, 3, 30);
            ParityDoc ok = InvDoc("P1", "2026-06-10", "1", "2026-06-13", "60", "2026-08-12");
            ok.SourceDispatches.Add(SrcDisp(101, "P1", false, "2026-06-01"));
            Expect("p01 inv credit ok", SaleParityRules.CheckP01Invoice(ok, inv).Count == 0);
            ParityDoc badDate = InvDoc("P1", "2026-06-10", "1", "2026-06-10", "60", "2026-08-09");
            badDate.SourceDispatches.Add(SrcDisp(101, "P1", false, "2026-06-01"));
            Expect("p01 inv bad start", HasRuleCol(SaleParityRules.CheckP01Invoice(badDate, inv), "P01", "dcreditstart"));
            ParityDoc dbl = InvDoc("P1", "2026-06-10", "1", "2026-06-13", "60", "2026-08-12");
            dbl.SourceDispatches.Add(WithDates(SrcDisp(101, "P0", true, "2026-06-01"), "2026-06-04", "30", "2026-07-04"));
            Expect("p01 inv double credit", HasRuleCol(SaleParityRules.CheckP01Invoice(dbl, inv), "P01", "bcredit"));
            ParityDoc keep = InvDoc("P0", "2026-06-10", "0", "2026-06-04", "30", "2026-07-04");
            keep.SourceDispatches.Add(WithDates(SrcDisp(101, "P0", true, "2026-06-01"), "2026-06-04", "30", "2026-07-04"));
            Expect("p01 inv keep disp dates ok", SaleParityRules.CheckP01Invoice(keep, ship).Count == 0);
            // 多来源且 HeadIndex 选中第 2 张（at != 0，dueCopied=false）：按第 2 张发货日期重算。
            ParityDoc multi = InvDoc("P0", "2026-06-10", "0", "2026-06-05", "30", "2026-07-05");
            multi.SourceDispatches.Add(SrcDisp(100, "", false, "2026-06-01"));
            multi.SourceDispatches.Add(WithDates(SrcDisp(200, "P0", false, "2026-06-02"), "2026-06-01", "15", "2026-06-16"));
            Expect("p01 inv multi dueCopied false", SaleParityRules.CheckP01Invoice(multi, ship).Count == 0);
            // 无来源先开票带协议：按发票自身日期算。
            ParityDoc free = InvDoc("P1", "2026-06-10", "1", "2026-06-13", "60", "2026-08-12");
            Expect("p01 inv sourceless plan ok", SaleParityRules.CheckP01Invoice(free, inv).Count == 0);
        }

        static void CheckP02OutLink()
        {
            ParityDoc doc = InvDoc("", "2026-06-10", "0", "", "", "");
            doc.CreateTime = "2026-06-10 10:00:00";
            doc.SaleOutCode = "OUT001";
            doc.Lines.Add(InvLine(1, 501, 10m, 901, "OUT001"));
            Dictionary<int, List<OutLink>> outs = new Dictionary<int, List<OutLink>>();
            outs[501] = new List<OutLink> { MakeOut(901, "OUT001", 10m, 0m, "2026-06-09 09:00:00", "2026-06-09") };
            Expect("p02 linked ok", SaleParityRules.CheckP02(doc, outs, true).Count == 0);
            // 首行未关联、第 2 行关联：遵循 SaleOutLink.HeadCode 口径，表头 csaleout 可为空。
            ParityDoc secondOnly = InvDoc("", "2026-06-10", "0", "", "", "");
            secondOnly.SaleOutCode = "";
            secondOnly.Lines.Add(InvLine(1, 502, 10m, 0, ""));
            secondOnly.Lines.Add(InvLine(2, 501, 10m, 901, "OUT001"));
            Expect("p02 first unlinked head empty ok", SaleParityRules.CheckP02(secondOnly, outs, true).Count == 0);
            // 首行有关联但表头单号不符（写路径精确比对；只读路径只要求非空）。
            ParityDoc headDiff = InvDoc("", "2026-06-10", "0", "", "", "");
            headDiff.SaleOutCode = "OUT999";
            headDiff.Lines.Add(InvLine(1, 501, 10m, 901, "OUT001"));
            Expect("p02 inTx head mismatch", HasRuleCol(SaleParityRules.CheckP02(headDiff, outs, true), "P02", "csaleout"));
            Expect("p02 readonly head non-empty ok", SaleParityRules.CheckP02(headDiff, outs, false).Count == 0);
            ParityDoc unlinked = InvDoc("", "2026-06-10", "0", "", "", "");
            unlinked.CreateTime = "2026-06-10 10:00:00";
            unlinked.Lines.Add(InvLine(1, 501, 10m, 0, ""));
            List<ParityViolation> v = SaleParityRules.CheckP02(unlinked, outs, true);
            Expect("p02 unlinked line+head", HasRuleCol(v, "P02", "isaleoutid") && HasRuleCol(v, "P02", "csaleout"));
            // 先开票后出库（只读校验按制单时间过滤掉保存之后才建的出库单）：不误报。
            Dictionary<int, List<OutLink>> later = new Dictionary<int, List<OutLink>>();
            later[501] = new List<OutLink> { MakeOut(902, "OUT002", 10m, 0m, "2026-06-11 08:00:00", "2026-06-11") };
            Expect("p02 later out read-only ok", SaleParityRules.CheckP02(unlinked, later, false).Count == 0);
            // 混合正负蓝字发票的负数量行按红字出库行关联校验；挂对红字出库行通过，挂错原蓝字出库行报 P02。
            outs[503] = new List<OutLink> { MakeOut(999, "OUTNEG", -5m, -5m, "2026-06-09 09:30:00", "2026-06-09") };
            ParityDoc mixed = InvDoc("", "2026-06-10", "0", "", "", "");
            mixed.SaleOutCode = "OUTNEG";
            mixed.Lines.Add(InvLine(1, 503, -5m, 999, "OUTNEG"));
            mixed.Lines.Add(InvLine(2, 501, 10m, 901, "OUT001"));
            Expect("p02 mixed negative line ok", SaleParityRules.CheckP02(mixed, outs, false).Count == 0);
            mixed.Lines[0].SaleOutId = 901;
            mixed.Lines[0].SaleOutCode = "";
            Expect("p02 mixed negative wrong out flagged", HasRuleCol(SaleParityRules.CheckP02(mixed, outs, false), "P02", "isaleoutid"));
        }

        static void CheckP03Bank()
        {
            ParityDoc so = new ParityDoc();
            so.Kind = "sale_order";
            so.BankCode = "";
            Expect("p03 so empty bank table ok", SaleParityRules.CheckP03(so, "").Count == 0);
            Expect("p03 so missing bank", HasRuleCol(SaleParityRules.CheckP03(so, "01"), "P03", "cbcode"));
            so.BankCode = "01";
            Expect("p03 so has bank ok", SaleParityRules.CheckP03(so, "01").Count == 0);

            // 蓝字发货单参照订单：等于来源（来源为空时保持为空不违规）。
            ParityDoc dl = new ParityDoc();
            dl.Kind = "dispatch";
            dl.BankCode = "";
            dl.SourceBanks.Add("");
            Expect("p03 disp null source ok", SaleParityRules.CheckP03(dl, "01").Count == 0);
            dl.SourceBanks[0] = "01";
            Expect("p03 disp mismatch so", HasRuleCol(SaleParityRules.CheckP03(dl, "01"), "P03", "cbcode"));
            dl.BankCode = "01";
            Expect("p03 disp match so ok", SaleParityRules.CheckP03(dl, "01").Count == 0);

            // 无来源发货单 / 退货单 / 发票 / 红字退货 / 红字发票：均按 SaleBank.Pick(source, active)。
            ParityDoc freeDl = new ParityDoc();
            freeDl.Kind = "dispatch";
            freeDl.BankCode = "";
            Expect("p03 free disp needs active", HasRuleCol(SaleParityRules.CheckP03(freeDl, "01"), "P03", "cbcode"));
            freeDl.BankCode = "01";
            Expect("p03 free disp ok", SaleParityRules.CheckP03(freeDl, "01").Count == 0);

            ParityDoc ret = new ParityDoc();
            ret.Kind = "sale_return";
            ret.IsRed = true;
            ret.BankCode = "";
            ret.SourceBanks.Add("");
            Expect("p03 red disp pick fallback miss", HasRuleCol(SaleParityRules.CheckP03(ret, "01"), "P03", "cbcode"));
            ret.BankCode = "01";
            Expect("p03 red disp pick fallback ok", SaleParityRules.CheckP03(ret, "01").Count == 0);
            ret.SourceBanks[0] = "02";
            Expect("p03 red disp prefers source bank", HasRuleCol(SaleParityRules.CheckP03(ret, "01"), "P03", "cbcode"));
            ret.BankCode = "02";
            Expect("p03 red disp match source bank ok", SaleParityRules.CheckP03(ret, "01").Count == 0);
        }

        static void CheckP04Names()
        {
            ParityDoc so = new ParityDoc();
            so.Kind = "sale_order";
            so.CusCode = "C900001";
            so.CusName = "";
            ParityLine line = new ParityLine();
            line.LineId = 10;
            line.InvCode = "I0001";
            line.InvName = "";
            line.ItemCode = "I0001";
            line.ItemName = "";
            so.Lines.Add(line);
            List<ParityViolation> v = SaleParityRules.CheckP04(so);
            Expect("p04 so create cus/inv/item", HasRuleCol(v, "P04", "ccusname")
                && HasRuleCol(v, "P04", "cinvname") && HasRuleCol(v, "P04", "citemname"));
            so.CusName = "客户甲";
            line.InvName = "示例存货";
            line.ItemName = "示例存货";
            Expect("p04 so create ok", SaleParityRules.CheckP04(so).Count == 0);

            // 发货单 / 发票 / 红字：按来源比对；来源为空时保持为空不违规，来源非空时缺失违规。
            ParityDoc dl = new ParityDoc();
            dl.Kind = "dispatch";
            dl.CusCode = "C900001";
            dl.CusName = "客户甲";
            dl.ArchiveCusName = "客户乙";
            dl.SourceCusNames.Add("客户甲");
            ParityLine dlLine = new ParityLine();
            dlLine.LineId = 20;
            dlLine.SrcLineId = 10;
            dlLine.InvCode = "I0001";
            dlLine.InvName = "示例存货";
            dlLine.SrcInvName = "示例存货";
            dlLine.ItemCode = "I0001";
            dlLine.ItemName = "";
            dlLine.SrcItemName = "";
            dl.Lines.Add(dlLine);
            Expect("p04 copy null src item ok", SaleParityRules.CheckP04(dl).Count == 0);
            dlLine.SrcItemName = "示例存货";
            Expect("p04 copy non-empty src item missing fails", HasRuleCol(SaleParityRules.CheckP04(dl), "P04", "citemname"));
            dlLine.ItemName = "示例存货";
            dlLine.ArchiveInvName = "示例存货新名";
            dlLine.InvName = "示例存货新名";
            dl.CusName = "客户乙";
            Expect("p04 copy renamed archive cus/inv ok", SaleParityRules.CheckP04(dl).Count == 0);
            dl.CusName = "";
            Expect("p04 copy missing cusname fails", HasRuleCol(SaleParityRules.CheckP04(dl), "P04", "ccusname"));
        }

        static void CheckP05TaxPrice()
        {
            ParityDoc so = new ParityDoc();
            so.Kind = "sale_order";
            ParityLine l1 = new ParityLine();
            l1.LineId = 1;
            l1.SalePriceFlag = "";
            so.Lines.Add(l1);
            Expect("p05 so null fails", HasRuleCol(SaleParityRules.CheckP05(so, "1"), "P05", "bsaleprice"));
            l1.SalePriceFlag = "1";
            Expect("p05 so ok", SaleParityRules.CheckP05(so, "1").Count == 0);

            // 参照行：来源有值照抄；来源 NULL 时参照视图落 0（U8 客户端同样），不经视图的路径由 Keep 取账套选项，二者都通过。
            ParityDoc dl = new ParityDoc();
            dl.Kind = "dispatch";
            ParityLine l2 = new ParityLine();
            l2.LineId = 2;
            l2.SrcLineId = 1;
            l2.HasTaxPrice = true;
            l2.SrcSalePriceFlag = "";
            l2.SalePriceFlag = "1";
            dl.Lines.Add(l2);
            Expect("p05 disp null src keep opt ok", SaleParityRules.CheckP05(dl, "1").Count == 0);
            l2.SalePriceFlag = "0";
            Expect("p05 disp null src view 0 ok", SaleParityRules.CheckP05(dl, "1").Count == 0);
            l2.SalePriceFlag = "";
            Expect("p05 disp null src null stored ok", SaleParityRules.CheckP05(dl, "1").Count == 0);
            l2.HasTaxPrice = false;
            l2.SalePriceFlag = "1";
            Expect("p05 disp null src no price skips", SaleParityRules.CheckP05(dl, "1").Count == 0);
            l2.HasTaxPrice = true;
            l2.SrcSalePriceFlag = "0";
            l2.SalePriceFlag = "0";
            Expect("p05 disp explicit 0 ok", SaleParityRules.CheckP05(dl, "1").Count == 0);
            l2.SalePriceFlag = "1";
            Expect("p05 disp explicit 0 mismatch", HasRuleCol(SaleParityRules.CheckP05(dl, "1"), "P05", "bsaleprice"));

            CheckP05FromQuote();
        }

        static void CheckP05FromQuote()
        {
            // 订单行带报价单来源：按参照行核对（报价单标志 0 照抄，不按账套选项判）。
            ParityDoc fromQuote = new ParityDoc();
            fromQuote.Kind = "sale_order";
            ParityLine l3 = new ParityLine();
            l3.LineId = 3;
            l3.SrcLineId = 7;
            l3.HasTaxPrice = true;
            l3.SrcSalePriceFlag = "0";
            l3.SalePriceFlag = "0";
            fromQuote.Lines.Add(l3);
            Expect("p05 so from quote copies source", SaleParityRules.CheckP05(fromQuote, "1").Count == 0);
            l3.SalePriceFlag = "1";
            Expect("p05 so from quote mismatch", HasRuleCol(SaleParityRules.CheckP05(fromQuote, "1"), "P05", "bsaleprice"));
            Expect("p05 owner kept null->0", SaleTaxFlag.Kept(SaleTaxFlag.ViewCopy(""), true, "1") == "0");
        }

        static void CheckP07()
        {
            ParityDoc inv = InvDoc("", "2026-06-10", "0", "", "", "");
            inv.ExchName = "人民币";
            inv.TaxRate = "13";
            ParitySourceDispatch src = SrcDisp(10, "", false, "2026-06-01");
            src.ExchName = "美元";
            src.TaxRate = "0";
            inv.SourceDispatches.Add(src);
            List<ParityViolation> v7 = SaleParityRules.CheckP07(inv);
            Expect("p07 exch+tax mismatch", HasRuleCol(v7, "P07", "cexch_name") && HasRuleCol(v7, "P07", "itaxrate"));
            inv.ExchName = "美元";
            inv.TaxRate = "0.00";
            Expect("p07 match ok", SaleParityRules.CheckP07(inv).Count == 0);
        }

        static void CheckModesAndWarn()
        {
            // modifyOnly 不跑 P03/P04/P05，只跑蓝字发货/发票的 P01。
            ParityDoc so = new ParityDoc();
            so.Kind = "sale_order";
            so.BankCode = "";
            so.CusCode = "C900001";
            so.CusName = "";
            ParityLine l = new ParityLine();
            l.LineId = 1;
            l.InvCode = "I0001";
            l.InvName = "";
            l.SalePriceFlag = "0";
            so.Lines.Add(l);
            ParitySettings st = new ParitySettings();
            st.ActiveBank = "01";
            st.SalePriceTaxed = "1";
            Expect("modify so skips p03/p04/p05", SaleParityRules.Evaluate(so, st, null, true, true).Count == 0);
            Expect("create so catches p03/p04/p05", SaleParityRules.Evaluate(so, st, null, true, false).Count >= 4);

            // warn 模式写入 parity_warnings，绝不写入字符串数组 warnings。
            WorkContext ctx = new WorkContext();
            ctx.ParityWarnings = SaleParity.ToMaps(SaleParityRules.Evaluate(so, st, null, true, false));
            Dictionary<string, object> body = new Dictionary<string, object>();
            List<object> strWarnings = new List<object>();
            strWarnings.Add("locks_held");
            body["warnings"] = strWarnings;
            SaleParity.AttachBodyWarnings(ctx, body);
            Expect("warn keeps string warnings intact", ((List<object>)body["warnings"]).Count == 1);
            Expect("warn writes parity_warnings", body.ContainsKey("parity_warnings")
                && ((List<object>)body["parity_warnings"]).Count == ctx.ParityWarnings.Count);
        }

        static void CheckConfig()
        {
            string[] allowed = new string[] { "801", "802" };
            Dictionary<string, ParityRuleConfig> map = SaleParityConfig.Load(
                Json("{\"parity\":{\"801\":{\"mode\":\"warn\",\"skipRules\":[\"P03\"]},\"*\":{\"mode\":\"off\"}}}"),
                allowed);
            BridgeConfig cfg = new BridgeConfig();
            cfg.Parity = map;
            ParityRuleConfig a = SaleParityConfig.For(cfg, "801");
            Expect("cfg 801 warn", a.Mode == "warn" && a.SkipRules.Contains("P03"));
            Expect("cfg 802 wildcard off", SaleParityConfig.For(cfg, "802").Mode == "off");
            Expect("cfg default enforce", SaleParityConfig.For(new BridgeConfig(), "801").Mode == "enforce");
            BadConfig("{\"parity\":{\"801\":{\"mode\":\"bad\"}}}", allowed);
            BadConfig("{\"parity\":{\"801\":{\"skipRules\":[\"P06\"]}}}", allowed);
            BadConfig("{\"parity\":{\"801\":{\"skipRules\":[\"P99\"]}}}", allowed);
            BadConfig("{\"parity\":{\"803\":{\"mode\":\"off\"}}}", allowed);
            BadConfig("{\"parity\":{\"801\":{\"extra\":1}}}", allowed);
        }

        static void CheckRoute()
        {
            VoucherKind so = Kinds.Find("sale_order");
            VoucherKind po = Kinds.Find("purchase_order");
            Expect("parse 200 ok", SaleParityRoute.Parse(so, IdsBody(200)).Length == 200);
            BadRoute(so, IdsBody(201), "ids");
            BadRoute(so, Json("{\"ids\":[1,1]}"), FieldPath.Item("ids", 1));
            BadRoute(po, IdsBody(1), "type");
            WorkItem item = new WorkItem();
            item.Path = SaleParityRoute.Path;
            item.Type = so;
            Expect("route sql read", RouteClass.IsSqlRead(item));
            Expect("route perm", PermRegistry.IsRead(SaleParityRoute.Path) && PermRegistry.Find(item) != null);
            Expect("route not write", !WriteGate.IsWrite(SaleParityRoute.Path));
            Expect("route no locks", DocLocks.KeysOf(item).Length == 0);
        }

        static void CheckVersion()
        {
            Expect("ver pair", SaleParitySql.FormatVersion("0000000000001A2B", "0000000000001A3C")
                == "0000000000001a2b.0000000000001a3c");
            Expect("ver no body", SaleParitySql.FormatVersion("0x0000000000002B4D", "")
                == "0000000000002b4d.0000000000000000");
            Expect("ver empty head", SaleParitySql.FormatVersion("", "0000000000001a3c") == "");
            string soCols = SaleParitySql.VersionSelectCols(ListKinds.Find("sale_order"));
            Expect("ver so sql", soCols.Contains("h.ufts") && soCols.Contains("SO_SODetails")
                && soCols.Contains("max(d.dufts)") && soCols.Contains("as head_ufts") && soCols.Contains("as body_ufts"));
            string[] headOnly = new string[] { "dispatch", "sale_return", "sale_invoice" };
            for (int i = 0; i < headOnly.Length; i++)
            {
                string cols = SaleParitySql.VersionSelectCols(ListKinds.Find(headOnly[i]));
                Expect("ver " + headOnly[i], cols.Contains("h.ufts") && cols.Contains("'' as body_ufts"));
            }
        }

        static void BadConfig(string json, string[] allowed)
        {
            try
            {
                SaleParityConfig.Load(Json(json), allowed);
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("parity cfg expected throw: " + json);
        }

        static void BadRoute(VoucherKind kind, Dictionary<string, object> body, string field)
        {
            try
            {
                SaleParityRoute.Parse(kind, body);
            }
            catch (BridgeException ex)
            {
                if (ex.Status == 400 && ex.Field == field)
                {
                    return;
                }
            }
            throw new InvalidOperationException("parity route expected 400 field=" + field);
        }

        static CreditTerms Terms(string code, int basis, bool plain, int offset, int days)
        {
            CreditTerms t = new CreditTerms();
            t.Code = code;
            t.Found = true;
            t.Basis = basis;
            t.Plain = plain;
            t.Offset = offset;
            t.Days = days;
            return t;
        }

        static ParityDoc DispDoc(string plan, string date, string bc, string start, string days, string due)
        {
            ParityDoc d = new ParityDoc();
            d.Kind = "dispatch";
            d.Plan = plan;
            d.Date = date;
            d.CreditFlag = bc;
            d.CreditStart = start;
            d.CreditDays = days;
            d.GatheringDate = due;
            return d;
        }

        static ParityDoc InvDoc(string plan, string date, string bc, string start, string days, string due)
        {
            ParityDoc d = DispDoc(plan, date, bc, start, days, due);
            d.Kind = "sale_invoice";
            return d;
        }

        static ParitySourceDispatch SrcDisp(int dlId, string plan, bool bc, string date)
        {
            ParitySourceDispatch s = new ParitySourceDispatch();
            s.DlId = dlId;
            s.Plan = plan;
            s.DispCredit = bc;
            s.DispDate = date;
            return s;
        }

        static ParitySourceDispatch WithDates(ParitySourceDispatch s, string start, string days, string due)
        {
            s.DispStart = start;
            s.DispDays = days;
            s.DispDue = due;
            return s;
        }

        static ParityLine InvLine(int id, int srcId, decimal qty, int outId, string outCode)
        {
            ParityLine l = new ParityLine();
            l.LineId = id;
            l.SrcLineId = srcId;
            l.Qty = qty;
            l.SaleOutId = outId;
            l.SaleOutCode = outCode;
            return l;
        }

        static OutLink MakeOut(int autoId, string code, decimal qty, decimal settled, string makeTime, string outDate)
        {
            OutLink o = new OutLink();
            o.AutoId = autoId;
            o.Code = code;
            o.Qty = qty;
            o.Settled = settled;
            o.MakeTime = makeTime;
            o.OutDate = outDate;
            return o;
        }

        static Dictionary<string, object> IdsBody(int count)
        {
            object[] ids = new object[count];
            for (int i = 0; i < count; i++)
            {
                ids[i] = i + 1;
            }
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["ids"] = ids;
            return map;
        }

        static Dictionary<string, object> Json(string text)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
        }

        static bool HasRuleCol(List<ParityViolation> list, string rule, string col)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Rule == rule && list[i].Column == col)
                {
                    return true;
                }
            }
            return false;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("SaleParitySelfTest: " + name);
            }
        }
    }
}
