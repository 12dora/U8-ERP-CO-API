using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的蓝字销售发票并入红字退货行 & 多来源红字发票部分：
    // 带符号余量（SaleGen.InvoiceRemain）、符号与余量校验（SignMatches / WithinRemain）、整单净额检查（CheckNet）、
    // 红字行负价税合计 isum（LineSum / SumKept / SumProblem）、保存与删除回写判定（RedMoveDeltaOk / RedDeleteRestoredOk / RedDeleteNumOk）、
    // 事务内退货表头重核（CheckReturnHeadOpen）、蓝红混开表头与立账排除退货（SaleCredit.HeadIndex / DecideInvoice）、
    // 单来源红字兼容（NeedsRedPins）、allowMixedReturnInvoices 开关与 capabilities、双锁键与 meta。不连库。
    internal static class SaleInvMixedSelfTest
    {
        public static void Run()
        {
            CheckRemain();
            CheckSignAndRoom();
            CheckNet();
            CheckSourceKind();
            CheckRedSum();
            CheckWriteback();
            CheckReturnHead();
            CheckCreditOrder();
            CheckLocksAndFlag();
            CheckRedPinsAndMeta();
            CheckDeleteGuardsAndStaleSql();
        }

        static void CheckRemain()
        {
            Expect("blue remain plain", SaleGen.InvoiceRemain(false, 100m, 20m, 0m) == 80m);
            Expect("blue remain wkp", SaleGen.InvoiceRemain(false, 100m, 20m, 15m) == 65m);
            Expect("blue remain clamp", SaleGen.InvoiceRemain(false, 100m, 90m, 20m) == 0m);
            Expect("red remain full", SaleGen.InvoiceRemain(true, -120m, 0m, 0m) == -120m);
            Expect("red remain partial", SaleGen.InvoiceRemain(true, -120m, -40m, 0m) == -80m);
            Expect("red remain done", SaleGen.InvoiceRemain(true, -120m, -120m, 0m) == 0m);
            Expect("red remain clamp", SaleGen.InvoiceRemain(true, -100m, -120m, 0m) == 0m);
            Expect("red ignores wkp", SaleGen.InvoiceRemain(true, -100m, -20m, 10m) == -80m);
            Expect("scaled blue", SaleGen.ScaledSum(100m, 1150m, 50m) == 575m);
            Expect("scaled red", SaleGen.ScaledSum(-100m, -1150m, -50m) == -575m);
            Expect("scaled zero", SaleGen.ScaledSum(0m, 100m, 10m) == 0m);
        }

        static void CheckSignAndRoom()
        {
            Expect("sign blue ok", SaleGen.SignMatches(false, 1m));
            Expect("sign blue bad", !SaleGen.SignMatches(false, -1m) && !SaleGen.SignMatches(false, 0m));
            Expect("sign red ok", SaleGen.SignMatches(true, -1m));
            Expect("sign red bad", !SaleGen.SignMatches(true, 1m) && !SaleGen.SignMatches(true, 0m));
            Expect("room blue ok", SaleGen.WithinRemain(false, 10m, 10m) && SaleGen.WithinRemain(false, 5m, 10m));
            Expect("room blue over", !SaleGen.WithinRemain(false, 10.01m, 10m) && !SaleGen.WithinRemain(false, -5m, 10m));
            Expect("room red ok", SaleGen.WithinRemain(true, -10m, -10m) && SaleGen.WithinRemain(true, -5m, -10m));
            Expect("room red over", !SaleGen.WithinRemain(true, -10.01m, -10m) && !SaleGen.WithinRemain(true, 5m, -10m));
            Expect("room red zero", !SaleGen.WithinRemain(true, -1m, 0m));
            Expect("round qty 6dp", SaleGen.RoundQty(-1.2345678m) == -1.234568m);
            Expect("round qty sub 6dp", SaleGen.RoundQty(-0.0000004m) == 0m);
            List<OutLink> outs = new List<OutLink>();
            OutLink o = new OutLink();
            o.AutoId = 1;
            o.Qty = 10m;
            o.Settled = 10m;
            outs.Add(o);
            Expect("out link skips blue for red", SaleOutLink.Pick(outs, -5m) == null);
            OutLink r = new OutLink();
            r.AutoId = 2;
            r.Code = "XSR-1";
            r.Qty = -5m;
            r.Settled = 0m;
            outs.Add(r);
            OutLink pickedRed = SaleOutLink.Pick(outs, -5m);
            Expect("out link picks red", pickedRed != null);
            Expect("out link picks red id", pickedRed.AutoId == 2);
            Expect("out link picks red take", pickedRed.Take == -5m);
        }

        static void CheckNet()
        {
            // 纯蓝字含 0 金额行不拦截。
            SaleGen.CheckNet(new bool[] { false }, new decimal[] { 10m }, new decimal[] { 0m });
            SaleGen.CheckNet(new bool[] { false, false }, new decimal[] { 5m, 5m }, new decimal[] { 0m, 0m });
            SaleGen.CheckNet(new bool[] { false, true }, new decimal[] { 33m, -15m }, new decimal[] { 379.5m, -172.5m });
            Code("red only", 400, SaleGen.ErrRedOnly, delegate
            {
                SaleGen.CheckNet(new bool[] { true }, new decimal[] { -10m }, new decimal[] { -100m });
            });
            Code("net qty zero", 400, SaleGen.ErrNetNotPositive, delegate
            {
                SaleGen.CheckNet(new bool[] { false, true }, new decimal[] { 10m, -10m }, new decimal[] { 200m, -100m });
            });
            Code("net qty neg", 400, SaleGen.ErrNetNotPositive, delegate
            {
                SaleGen.CheckNet(new bool[] { false, true }, new decimal[] { 10m, -12m }, new decimal[] { 200m, -100m });
            });
            Code("net sum zero", 400, SaleGen.ErrNetNotPositive, delegate
            {
                SaleGen.CheckNet(new bool[] { false, true }, new decimal[] { 20m, -10m }, new decimal[] { 100m, -100m });
            });
            Code("net sum neg", 400, SaleGen.ErrNetNotPositive, delegate
            {
                SaleGen.CheckNet(new bool[] { false, true }, new decimal[] { 20m, -10m }, new decimal[] { 100m, -150m });
            });
        }

        // 预演按来源单据的实际类型核对读取权限。
        static void CheckSourceKind()
        {
            VoucherKind blue = Kinds.Find("dispatch");
            Expect("source return", SaleGen.SourceKind(blue, Map("red", "1")).Name == "sale_return");
            Expect("source blue", SaleGen.SourceKind(blue, Map("red", "0")) == blue && SaleGen.SourceKind(blue, null) == blue);
            VoucherKind other = Kinds.Find("sale_order");
            Expect("source other", SaleGen.SourceKind(null, other, 1) == other);
        }

        static void CheckRedSum()
        {
            Expect("red sum ok", SaleGen.LineSum(-173.5m, true, "sources.1.lines.0.isum") == -173.5m);
            Expect("red sum null", SaleGen.LineSum(null, true, "sources.1.lines.0.isum") == 0m);
            BadField("red sum pos", "sources.1.lines.0.isum", delegate { SaleGen.LineSum(10m, true, "sources.1.lines.0.isum"); });
            BadField("red sum zero", "sources.1.lines.0.isum", delegate { SaleGen.LineSum(0m, true, "sources.1.lines.0.isum"); });
            BadField("red sum dp", "sources.1.lines.0.isum", delegate { SaleGen.LineSum(-1.005m, true, "sources.1.lines.0.isum"); });
            Expect("red sum kept", SaleGen.SumKept("-173.50", "-15.000000", -173.5m, -15m));
            List<InvPinLine> want = new List<InvPinLine>();
            want.Add(PinLine(11, 33m, 379.5m));
            want.Add(PinLine(21, -15m, -172.5m));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Map("AutoID", "9001", "iDLsID", "11", "q", "33.000000", "s", "379.500000"));
            rows.Add(Map("AutoID", "9002", "iDLsID", "21", "q", "-15.000000", "s", "-172.500000"));
            Dictionary<int, int> map = new Dictionary<int, int>();
            Expect("mixed match", SalePins.MatchInvoice(rows, want, map) == "" && map[21] == 9002);
            Expect("mixed sum ok", SalePins.SumProblem(rows, want) == "");
            rows[1]["s"] = "-170.000000";
            Expect("mixed sum mismatch", SalePins.SumProblem(rows, want).Length > 0);
        }

        static void CheckWriteback()
        {
            Expect("save delta ok", SaleGen.RedMoveDeltaOk(0m, -15m, -15m, 0m, -172.5m, -172.5m));
            Expect("save delta partial", SaleGen.RedMoveDeltaOk(-5m, -15m, -10m, -57.5m, -172.5m, -115m));
            // 保存时 iSettleNum 未变（留待复核才写）容忍；一旦变化必须匹配保存后的 iSum。
            Expect("save num unchanged ok", SaleGen.RedMoveDeltaOk(0m, -15m, -15m, 0m, 0m, -172.5m));
            Expect("save delta >6dp rounded", SaleGen.RedMoveDeltaOk(0m, -1.234568m, -1.2345678m, 0m, -12.35m, -12.35m));
            Expect("save delta qty bad", !SaleGen.RedMoveDeltaOk(0m, 0m, -15m, 0m, -172.5m, -172.5m));
            Expect("save delta num bad", !SaleGen.RedMoveDeltaOk(0m, -15m, -15m, 0m, -170m, -172.5m));
            Expect("del restore ok", SaleGen.RedDeleteRestoredOk(-15m, 0m, -15m));
            Expect("del restore partial", SaleGen.RedDeleteRestoredOk(-15m, -5m, -10m));
            Expect("del restore >6dp", SaleGen.RedDeleteRestoredOk(-1.234568m, 0m, -1.2345678m));
            Expect("del restore stuck", !SaleGen.RedDeleteRestoredOk(-15m, -15m, -15m));
            Expect("del num zero restored", SaleGen.RedDeleteNumOk(0m, -172.5m, 0m, -172.5m));
            Expect("del num never written", SaleGen.RedDeleteNumOk(0m, 0m, 0m, -172.5m));
            Expect("del num stuck at zero qty", !SaleGen.RedDeleteNumOk(0m, -172.5m, -172.5m, -172.5m));
            Expect("del num partial restored", SaleGen.RedDeleteNumOk(-5m, -172.5m, -57.5m, -115m));
            Expect("del num partial unchanged", SaleGen.RedDeleteNumOk(-5m, -57.5m, -57.5m, -115m));
            Expect("del num partial wrong", !SaleGen.RedDeleteNumOk(-5m, -172.5m, -100m, -115m));
        }

        static void CheckReturnHead()
        {
            SaleGen.CheckReturnHeadOpen(Map("bReturnFlag", "1", "bneedbill", "1", "cVerifier", "op001", "cCloser", ""));
            Code("head missing", 409, "state_mismatch", delegate { SaleGen.CheckReturnHeadOpen(null); });
            Code("head unverified", 409, "state_mismatch", delegate
            {
                SaleGen.CheckReturnHeadOpen(Map("bReturnFlag", "1", "bneedbill", "1", "cVerifier", "", "cCloser", ""));
            });
            Code("head closed", 409, "state_mismatch", delegate
            {
                SaleGen.CheckReturnHeadOpen(Map("bReturnFlag", "1", "bneedbill", "1", "cVerifier", "op001", "cCloser", "op001"));
            });
            Code("head unbillable", 409, "state_mismatch", delegate
            {
                SaleGen.CheckReturnHeadOpen(Map("bReturnFlag", "1", "bneedbill", "0", "cVerifier", "op001", "cCloser", ""));
            });
        }

        static void CheckCreditOrder()
        {
            CreditSource blueA = Credit(100, false, "P07", false);
            CreditSource blueB = Credit(200, false, "P09", false);
            CreditSource retHigh = Credit(900, true, "P99", true);
            List<CreditSource> retFirst = new List<CreditSource>(new CreditSource[] { retHigh, blueA });
            List<CreditSource> blueFirst = new List<CreditSource>(new CreditSource[] { blueA, retHigh });
            Expect("credit ret first picks blue", SaleCredit.HeadIndex(retFirst) == 1 && SaleCredit.FirstHeadIndex(retFirst) == 1);
            Expect("credit blue first picks blue", SaleCredit.HeadIndex(blueFirst) == 0 && SaleCredit.FirstHeadIndex(blueFirst) == 0);
            List<CreditSource> twoBlue = new List<CreditSource>(new CreditSource[] { retHigh, blueA, blueB });
            Expect("credit skips ret picks newest blue", SaleCredit.HeadIndex(twoBlue) == 2 && SaleCredit.FirstHeadIndex(twoBlue) == 1);
            CreditDecision invCredit = new CreditDecision();
            invCredit.Flag = "1";
            Expect("double credit skips ret", SaleCredit.DoubleCredit(invCredit, retFirst) == "");
            List<CreditSource> allRet = new List<CreditSource>(new CreditSource[] { Credit(901, true, "P07", false), retHigh });
            Expect("credit all ret fallback", SaleCredit.HeadIndex(allRet) == 0 && SaleCredit.FirstHeadIndex(allRet) == 0);
        }

        static void CheckLocksAndFlag()
        {
            VoucherKind inv = Kinds.Find("sale_invoice");
            ArrayList mixed = Sources(Source(801, Line(11, 33)), Source(802, Line(21, -15)));
            GenSource[] got = GenSources.Parse(mixed, inv, true);
            Expect("mixed parse", got.Length == 2 && got[1].Id == 802);
            BadField("red sources neg", "sources.1.lines.0.quantity", delegate { GenSources.Parse(mixed, inv, false); });
            CheckDualLocks(inv, got);
            CheckConfigFlag(inv);
        }

        static void CheckDualLocks(VoucherKind inv, GenSource[] mixedSources)
        {
            WorkItem mixedItem = new WorkItem();
            mixedItem.Type = inv;
            mixedItem.Source = Kinds.Find("dispatch");
            mixedItem.GenSources = mixedSources;
            Expect("mixed dual locks", string.Join(",", GenSources.LockKeys(mixedItem, GenSources.Find("sale_invoice")))
                == "dispatch:801,dispatch:802,sale_return:802,new:sale_invoice");
            WorkItem single = new WorkItem();
            single.Config = new BridgeConfig();
            single.Config.SerializeWrites = false;
            single.Path = "/u8co/v1/vouchers/generate";
            single.Type = inv;
            single.Source = Kinds.Find("dispatch");
            single.HasId = true;
            single.Id = 802;
            single.Lines = new object[] { Line(21, -15) };
            Expect("single neg dual locks", string.Join(",", DocLocks.KeysOf(single))
                == "dispatch:802,sale_return:802,new:sale_invoice");
            WorkItem redItem = new WorkItem();
            redItem.Config = FlagCfg(true);
            redItem.Type = inv;
            redItem.Source = Kinds.Find("sale_return");
            redItem.GenSources = GenSources.Parse(Sources(Source(901, Line(31, 5)), Source(902, Line(32, 3))), inv, false);
            GenSources.CheckSource(redItem);
            Expect("red src locks", string.Join(",", GenSources.LockKeys(redItem, GenSources.Find("sale_invoice")))
                == "sale_return:901,sale_return:902,new:sale_invoice");
        }

        static void CheckConfigFlag(VoucherKind inv)
        {
            Expect("flag default false", !new BridgeConfig().AllowMixedReturnInvoices);
            Dictionary<string, object> rawCfg = Map("allowMixedReturnInvoices", true);
            BridgeConfig.CheckKeys(rawCfg);
            Expect("flag parse true", ConfigRules.OptionalBool(rawCfg, "allowMixedReturnInvoices", false));
            CheckFlagOffOldErrors(inv);
            CheckFlagOnDisp(inv);
            SaleGen.ConfigureMixedReturn(false);
            Dictionary<string, object> featOff = MetaHook.MetaFeatures();
            Expect("meta cap off", !(bool)featOff["sale_invoice_mixed_return"] && !(bool)featOff["sale_invoice_red_sources"]);
            SaleGen.ConfigureMixedReturn(true);
            Dictionary<string, object> featOn = MetaHook.MetaFeatures();
            Expect("meta cap on", (bool)featOn["sale_invoice_mixed_return"] && (bool)featOn["sale_invoice_red_sources"]);
            SaleGen.ConfigureMixedReturn(false);
        }

        static void CheckFlagOffOldErrors(VoucherKind inv)
        {
            const string oldQtyMsg = "quantity 必须是大于 0 且不超过 1000000000000 的数";
            WorkItem offItem = new WorkItem();
            offItem.Config = FlagCfg(false);
            offItem.Type = inv;
            offItem.Source = Kinds.Find("dispatch");
            Dictionary<string, object> retDisp = Map(
                "cVouchType", "05", "bReturnFlag", "1", "bneedbill", "1", "bFirst", "0", "cVerifier", "op001", "cCloser", "");
            BadMsg("flag off return disp", 400, "bad_request", "仅支持蓝字发货单", delegate
            {
                SaleGen.CheckInvDisp(offItem, retDisp, "id");
            });
            BadMsg("flag off neg single", 400, "bad_request", oldQtyMsg, delegate
            {
                Json.GenerateLines(Map("lines", new ArrayList(new object[] { Line(21, -15) })), inv, false, false);
            });
            ArrayList mixed = Sources(Source(801, Line(11, 33)), Source(802, Line(21, -15)));
            BadMsg("flag off neg sources", 400, "bad_request", oldQtyMsg, delegate
            {
                GenSources.Apply(Map("sources", mixed), offItem, null);
            });
            WorkItem redOff = new WorkItem();
            redOff.Config = FlagCfg(false);
            redOff.Type = inv;
            redOff.Source = Kinds.Find("sale_return");
            redOff.GenSources = GenSources.Parse(Sources(Source(901, Line(31, 5))), inv, false);
            BadMsg("flag off red sources", 400, "bad_request", "sources 只用于参照发货单生成销售发票", delegate
            {
                GenSources.CheckSource(redOff);
            });
        }

        static void CheckFlagOnDisp(VoucherKind inv)
        {
            WorkItem onItem = new WorkItem();
            onItem.Config = FlagCfg(true);
            onItem.Type = inv;
            onItem.Source = Kinds.Find("dispatch");
            ArrayList mixed = Sources(Source(801, Line(11, 33)), Source(802, Line(21, -15)));
            GenSources.Apply(Map("sources", mixed), onItem, null);
            Expect("flag on neg sources ok", onItem.GenSources != null && onItem.GenSources.Length == 2);
            Dictionary<string, object> billable = Map(
                "cVouchType", "05", "bReturnFlag", "1", "bneedbill", "1", "bFirst", "0", "cVerifier", "op001", "cCloser", "");
            SaleGen.CheckInvDisp(onItem, billable, "sources.1.id");
            Dictionary<string, object> unbillable = Map(
                "cVouchType", "05", "bReturnFlag", "1", "bneedbill", "0", "bFirst", "0", "cVerifier", "op001", "cCloser", "");
            Code("flag on unbillable", 400, SaleGen.ErrReturnNotBillable, delegate
            {
                SaleGen.CheckInvDisp(onItem, unbillable, "sources.1.id");
            });
        }

        static void CheckDeleteGuardsAndStaleSql()
        {
            string[] invTable = SaleExtraRead.FindName("sale_invoice");
            Expect("extra head exists sql", SaleExtraDrop.HeadExistsSql(invTable)
                == "SELECT TOP 1 1 FROM [SaleBillVouch_extradefine] WHERE [SBVID]=?");
            Expect("extra present lines sql", SaleExtraDrop.PresentLinesSql(invTable)
                == "SELECT e.[AutoID] FROM [SaleBillVouchs_extradefine] e INNER JOIN [SaleBillVouchs] b ON b.[AutoID]=e.[AutoID] WHERE b.[SBVID]=?");
            Expect("rinv stale sql abs for pos", SaleGen.RInvStaleSql.IndexOf("else abs(isnull(l.fVeriBillQty,0))", StringComparison.Ordinal) >= 0
                && SaleGen.RInvStaleSql.IndexOf("else abs(v.vsum)", StringComparison.Ordinal) >= 0);
            Expect("rinv stale sql signed for neg", SaleGen.RInvStaleSql.IndexOf("then -isnull(l.fVeriBillQty,0)", StringComparison.Ordinal) >= 0
                && SaleGen.RInvStaleSql.IndexOf("then -v.vsum", StringComparison.Ordinal) >= 0);
        }

        static void CheckRedPinsAndMeta()
        {
            Dictionary<string, object> plainHead = Map("cVouchType", "26", "cMemo", "文本A", "cDefine10", "DEMO-001");
            Dictionary<string, object>[] plainLines = new Dictionary<string, object>[] { Map("source_line_id", 31, "quantity", 5) };
            Expect("red single plain no pins", !SaleGen.NeedsRedPins(plainHead, plainLines, false));
            Expect("red multi needs pins", SaleGen.NeedsRedPins(plainHead, plainLines, true));
            Expect("red head extra needs pins", SaleGen.NeedsRedPins(Map("chdefine1", "文本A"), plainLines, false));
            Dictionary<string, object>[] extraLines = new Dictionary<string, object>[] { Map("source_line_id", 31, "quantity", 5, "cbdefine5", "文本A") };
            Expect("red line extra needs pins", SaleGen.NeedsRedPins(plainHead, extraLines, false));
            VoucherKind inv = Kinds.Find("sale_invoice");
            Expect("red return head extra", SaleGen.RedReturnInvoiceHead("chdefine1") && SaleGen.RedReturnInvoiceHead("cdefine10"));
            Expect("red return line extra", SaleGen.RedReturnInvoiceLine("cbdefine5") && !SaleGen.RedReturnInvoiceLine("isum"));
            Dictionary<string, object> retMeta = MetaGenerate.Of("sale_invoice", "sale_return");
            Dictionary<string, object> flushMeta = MetaGenerate.Of("sale_invoice", "sale_invoice");
            Expect("meta ret extra", HasSpan(retMeta["head"], "chdefine") && HasSpan(retMeta["lines"], "cbdefine"));
            Expect("meta flush no extra", !HasSpan(flushMeta["head"], "chdefine") && !HasSpan(flushMeta["lines"], "cbdefine"));
            MetaFieldsAsk ask = new MetaFieldsAsk();
            ask.Kind = inv;
            ask.Op = "generate";
            ask.Source = Kinds.Find("sale_return");
            KeepScope keep = MetaFieldsKeep.Of(ask);
            Expect("keep ret pins", keep != null && keep.HeadPin == SalePins.Invoice && keep.LinePin == SalePins.Invoice);
        }

        static BridgeConfig FlagCfg(bool on)
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.AllowMixedReturnInvoices = on;
            return cfg;
        }

        static CreditSource Credit(int dlId, bool isReturn, string plan, bool dispCredit)
        {
            CreditSource src = new CreditSource();
            src.DlId = dlId;
            src.IsReturn = isReturn;
            src.Plan = plan;
            src.DispCredit = dispCredit;
            return src;
        }

        static bool HasSpan(object sideObj, string prefix)
        {
            Dictionary<string, object> side = sideObj as Dictionary<string, object>;
            object[] spans = side == null ? null : side["spans"] as object[];
            for (int i = 0; spans != null && i < spans.Length; i++)
            {
                Dictionary<string, object> one = spans[i] as Dictionary<string, object>;
                if (one != null && (string)one["prefix"] == prefix)
                {
                    return true;
                }
            }
            return false;
        }

        static InvPinLine PinLine(int src, decimal qty, decimal sum)
        {
            InvPinLine line = new InvPinLine();
            line.SrcLine = src;
            line.Qty = qty;
            line.Sum = sum;
            line.Fields = new Dictionary<string, object>();
            return line;
        }

        static ArrayList Sources(params Dictionary<string, object>[] items)
        {
            return new ArrayList(items);
        }

        static Dictionary<string, object> Source(int id, params Dictionary<string, object>[] lines)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["id"] = id;
            map["lines"] = new ArrayList(lines);
            return map;
        }

        static Dictionary<string, object> Line(int src, int qty)
        {
            return Map("source_line_id", src, "quantity", qty);
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        delegate void Act();

        static void Code(string name, int status, string code, Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " status=" + ex.Status + " code=" + ex.Code, ex.Status == status && ex.Code == code);
                return;
            }
            throw new InvalidOperationException("sale_inv_mixed " + name);
        }

        static void BadMsg(string name, int status, string code, string message, Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " got=" + ex.Status + "/" + ex.Code + "/" + ex.Message,
                    ex.Status == status && ex.Code == code && ex.Message == message);
                return;
            }
            throw new InvalidOperationException("sale_inv_mixed " + name);
        }

        static void BadField(string name, string field, Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " field=" + ex.Field, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("sale_inv_mixed " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sale_inv_mixed " + name);
            }
        }
    }
}
