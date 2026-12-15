using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的销售发票关联出库行（SaleOutLink，含蓝字 / 红字、清空、未关联保护、删后回退、P02 退货行校验）与本单位开户银行缺省（SaleBank）纯决策部分。不连库、不建 COM。
    internal static class SaleOutLinkSelfTest
    {
        public static void Run()
        {
            CheckPick();
            CheckPickRed();
            CheckLineFields();
            CheckBank();
            CheckSettleStep();
            CheckSettleStepRed();
            CheckSettleTranGone();
            CheckForeignAndDelete();
            CheckHeadCode();
            CheckP02Red();
        }

        // 表头 csaleout 只认第一行（蓝字或红字）：第一行没关联、后面行有关联时表头留空；第一行有关联时取第一行的。
        static void CheckHeadCode()
        {
            List<OutLink> second = new List<OutLink>();
            second.Add(null);
            second.Add(One(31, "XS-D", 10m, 0m));
            Expect("head code first unlinked", SaleOutLink.HeadCode(second) == "");
            List<OutLink> first = new List<OutLink>();
            first.Add(One(32, "XS-E", 10m, 0m));
            first.Add(One(33, "XS-F", 10m, 0m));
            Expect("head code first linked", SaleOutLink.HeadCode(first) == "XS-E");
            List<OutLink> redFirst = new List<OutLink>();
            redFirst.Add(One(34, "XSR-1", -15m, 0m));
            redFirst.Add(One(35, "XS-G", 33m, 0m));
            Expect("head code red first", SaleOutLink.HeadCode(redFirst) == "XSR-1");
            List<OutLink> redUnlinkedFirst = new List<OutLink>();
            redUnlinkedFirst.Add(null);
            redUnlinkedFirst.Add(One(36, "XS-H", 33m, 0m));
            Expect("head code red unlinked first", SaleOutLink.HeadCode(redUnlinkedFirst) == "");
            Expect("head code empty", SaleOutLink.HeadCode(new List<OutLink>()) == "");
            Expect("head code null", SaleOutLink.HeadCode(null) == "");
        }

        // 保存后回读：= 保存前 + 本次 → 不写（U8 已记，不叠加）；= 保存前 → 补记；其它（别的发票同时开、取整）→ 拒绝不写。
        static void CheckSettleStep()
        {
            Expect("settle recorded by u8", SaleOutLink.SettleStep(40m, 10m, 50m) == "ok");
            Expect("settle not recorded", SaleOutLink.SettleStep(40m, 10m, 40m) == "apply");
            Expect("settle concurrent", SaleOutLink.SettleStep(40m, 10m, 45m) == "refuse");
            Expect("settle doubled", SaleOutLink.SettleStep(40m, 10m, 60m) == "refuse");
            Expect("settle decimal scale", SaleOutLink.SettleStep(40.0m, 10.50m, 50.5m) == "ok");
        }

        // 红字出库行（take < 0）保存后回读同样符号无关。
        static void CheckSettleStepRed()
        {
            Expect("red settle recorded", SaleOutLink.SettleStep(0m, -15m, -15m) == "ok");
            Expect("red settle partial recorded", SaleOutLink.SettleStep(-5m, -10m, -15m) == "ok");
            Expect("red settle not recorded", SaleOutLink.SettleStep(0m, -15m, 0m) == "apply");
            Expect("red settle partial apply", SaleOutLink.SettleStep(-5m, -10m, -5m) == "apply");
            Expect("red settle concurrent", SaleOutLink.SettleStep(0m, -15m, -8m) == "refuse");
            Expect("red settle doubled", SaleOutLink.SettleStep(0m, -15m, -30m) == "refuse");
            Expect("red settle decimal scale", SaleOutLink.SettleStep(-40.0m, -10.50m, -50.5m) == "ok");
        }

        // 补记 fSettleQty 前事务已归零（U8 可能已自行提交发票）：必须 504 outcome_unknown，不得报 409 诱导重试。
        static void CheckSettleTranGone()
        {
            BridgeException ex = SaleOutLink.SettleTranGone("XS-01");
            Expect("tran gone 504", ex.Status == 504 && ex.Code == "outcome_unknown");
            Expect("tran gone code", ex.Message.IndexOf("XS-01", StringComparison.Ordinal) >= 0);
            Expect("tran gone saved hint", ex.Message.IndexOf("可能已保存", StringComparison.Ordinal) >= 0);
            Expect("tran gone no retry", ex.Message.IndexOf("不要直接重试", StringComparison.Ordinal) >= 0);
        }

        // 未关联原蓝字出库行保护与删除后 fSettleQty 回退（含旧逻辑误挂原蓝字出库行的合法恢复）。
        static void CheckForeignAndDelete()
        {
            List<OutLink> links = new List<OutLink>();
            links.Add(One(100, "XS-B2", 33m, 0m));
            links.Add(One(200, "XSR-1", -15m, 0m));
            List<int> foreign = SaleOutLink.ForeignTargets(new int[] { 0, 50, 200, 50 }, links);
            Expect("foreign targets count", foreign.Count == 1);
            Expect("foreign target id", foreign[0] == 50);
            List<int> noneLinked = SaleOutLink.ForeignTargets(new int[] { 50 }, new List<OutLink> { null });
            Expect("foreign target when red unlinked", noneLinked.Count == 1);
            Expect("foreign unchanged ok", SaleOutLink.ForeignUnchanged(33000m, 33000m));
            Expect("foreign changed caught", !SaleOutLink.ForeignUnchanged(33000m, 17875m));
            Expect("del blue restored", SaleOutLink.DeleteRestoredOk(33m, 0m, -33m));
            Expect("del red restored", SaleOutLink.DeleteRestoredOk(-15m, 0m, 15m));
            Expect("del red partial restored", SaleOutLink.DeleteRestoredOk(-15m, -5m, 10m));
            Expect("del old bad invoice restores orig blue", SaleOutLink.DeleteRestoredOk(17875m, 33000m, 15125m));
            Expect("del stuck refused", !SaleOutLink.DeleteRestoredOk(-15m, -15m, 15m));
        }

        static OutLink One(int id, string code, decimal qty, decimal settled)
        {
            OutLink link = new OutLink();
            link.AutoId = id;
            link.Code = code;
            link.Qty = qty;
            link.Settled = settled;
            return link;
        }

        static void CheckPick()
        {
            List<OutLink> single = new List<OutLink>();
            single.Add(One(11, "XS-A", 100m, 0m));
            OutLink full = SaleOutLink.Pick(single, 100m);
            Expect("out full", full != null && full.AutoId == 11 && full.Take == 100m);
            Expect("out partial", SaleOutLink.Pick(single, 40m) != null);
            single[0].Settled = 40m;
            Expect("out remain ok", SaleOutLink.Pick(single, 60m) != null);
            Expect("out remain short", SaleOutLink.Pick(single, 61m) == null);
            Expect("out none", SaleOutLink.Pick(new List<OutLink>(), 1m) == null);
            Expect("out zero take", SaleOutLink.Pick(single, 0m) == null);
            List<OutLink> two = new List<OutLink>();
            two.Add(One(21, "XS-B", 50m, 50m));
            two.Add(One(22, "XS-C", 80m, 0m));
            OutLink second = SaleOutLink.Pick(two, 80m);
            Expect("out second", second != null && second.AutoId == 22);
        }

        static void CheckPickRed()
        {
            List<OutLink> red = new List<OutLink> { One(41, "XSR-A", -15m, 0m) };
            OutLink exact = SaleOutLink.Pick(red, -15m);
            Expect("red exact id", exact != null && exact.AutoId == 41);
            Expect("red exact take", exact != null && exact.Take == -15m);
            red[0].Settled = -5m;
            OutLink partial = SaleOutLink.Pick(red, -10m);
            Expect("red partial ok", partial != null && partial.Take == -10m);
            Expect("red partial short", SaleOutLink.Pick(red, -11m) == null);
            Expect("red none empty", SaleOutLink.Pick(new List<OutLink>(), -1m) == null);
            // 蓝字出库行对红字 take 忽略；红字出库行对蓝字 take 忽略。
            List<OutLink> blueOnly = new List<OutLink> { One(42, "XS-BLUE", 100m, 0m) };
            Expect("blue out ignored for red", SaleOutLink.Pick(blueOnly, -5m) == null);
            Expect("red out ignored for blue", SaleOutLink.Pick(red, 5m) == null);
            List<OutLink> mixed = new List<OutLink> { One(42, "XS-BLUE", 100m, 0m), One(43, "XSR-B", -20m, -20m), One(44, "XSR-C", -15m, 0m) };
            OutLink pickedRed = SaleOutLink.Pick(mixed, -15m);
            Expect("mixed picks second red", pickedRed != null && pickedRed.AutoId == 44);
            OutLink pickedBlue = SaleOutLink.Pick(mixed, 10m);
            Expect("mixed picks blue", pickedBlue != null && pickedBlue.AutoId == 42);
        }

        // 挑到出库行写 AutoID / cCode；没挑到返回 false 且两项为 null（交由 ClearLine 显式清掉 DOM 属性）。
        static void CheckLineFields()
        {
            string outId;
            string outCode;
            bool pinned = SaleOutLink.LineFields(One(51, "XSR-P", -15m, 0m), out outId, out outCode);
            Expect("line fields pin", pinned && outId == "51" && outCode == "XSR-P");
            bool cleared = SaleOutLink.LineFields(null, out outId, out outCode);
            Expect("line fields clear", !cleared && outId == null && outCode == null);
        }

        // P02 扩展到退货行与独立红字发票：坏生产发票准确报该退货行，正常红字出库关联与无红字出库通过，红冲蓝字发票跳过。
        static void CheckP02Red()
        {
            Dictionary<int, List<OutLink>> outs = new Dictionary<int, List<OutLink>>();
            outs[501] = new List<OutLink> { OutAt(901, "XS-01", 33m, 33m, "2026-06-09 09:00:00") };
            outs[502] = new List<OutLink> { OutAt(902, "XSR-01", -15m, 0m, "2026-06-09 10:00:00") };
            // 坏发票（旧逻辑）：蓝字行正常，退货行误挂原蓝字出库行 800 且 cbsaleout 为空 → 精确报退货行（AutoID 2）1 处 P02 isaleoutid。
            ParityDoc badProd = InvDoc(false, "XS-01");
            badProd.Lines.Add(InvLine(1, 501, 33m, 901, "XS-01", false));
            badProd.Lines.Add(InvLine(2, 502, -15m, 800, "", false));
            List<ParityViolation> badV = SaleParityRules.CheckP02(badProd, outs, false);
            Expect("p02 bad prod count", badV.Count == 1);
            Expect("p02 bad prod row", badV[0].Rule == "P02" && badV[0].Column == "isaleoutid" && badV[0].Row == "2");
            // 修复后的混开发票（退货行挂红字出库行 902）→ 0 违规。
            ParityDoc goodMixed = InvDoc(false, "XS-01");
            goodMixed.Lines.Add(InvLine(1, 501, 33m, 901, "XS-01", false));
            goodMixed.Lines.Add(InvLine(2, 502, -15m, 902, "XSR-01", false));
            Expect("p02 good mixed ok", SaleParityRules.CheckP02(goodMixed, outs, false).Count == 0);
            // 独立红字发票（bReturnFlag=1，参照退货单）：红字出库存在而未关联时 Evaluate 报 P02；关联正确 0 违规；无红字出库留空 0 违规。
            CheckP02SeparateRed(outs);
        }

        static void CheckP02SeparateRed(Dictionary<int, List<OutLink>> outs)
        {
            ParityDoc redMissing = InvDoc(true, "");
            redMissing.Lines.Add(InvLine(11, 502, -15m, 0, "", false));
            List<ParityViolation> missV = SaleParityRules.Evaluate(redMissing, new ParitySettings(), outs, true, false);
            Expect("p02 red missing flagged", HasP02(missV, "isaleoutid", "11"));
            ParityDoc redOk = InvDoc(true, "XSR-01");
            redOk.Lines.Add(InvLine(11, 502, -15m, 902, "XSR-01", false));
            Expect("p02 red ok", SaleParityRules.CheckP02(redOk, outs, true).Count == 0);
            ParityDoc redNoOut = InvDoc(true, "");
            redNoOut.Lines.Add(InvLine(12, 509, -15m, 0, "", false));
            Expect("p02 red no out ok", SaleParityRules.CheckP02(redNoOut, outs, true).Count == 0);
            // 红冲蓝字发票（FromBlueInvoice=true）跳过 P02。
            ParityDoc blueFlush = InvDoc(true, "XS-01");
            blueFlush.Lines.Add(InvLine(13, 701, -10m, 0, "", true));
            Expect("p02 blue flush skipped", SaleParityRules.CheckP02(blueFlush, outs, true).Count == 0);
        }

        static OutLink OutAt(int id, string code, decimal qty, decimal settled, string makeTime)
        {
            OutLink o = One(id, code, qty, settled);
            o.MakeTime = makeTime;
            o.OutDate = makeTime.Substring(0, 10);
            return o;
        }

        static ParityDoc InvDoc(bool isRed, string saleOut)
        {
            ParityDoc d = new ParityDoc();
            d.Kind = "sale_invoice";
            d.IsRed = isRed;
            d.Date = "2026-06-10";
            d.CreateTime = "2026-06-10 10:00:00";
            d.SaleOutCode = saleOut;
            return d;
        }

        static ParityLine InvLine(int id, int srcId, decimal qty, int outId, string outCode, bool fromBlue)
        {
            ParityLine l = new ParityLine();
            l.LineId = id;
            l.SrcLineId = srcId;
            l.Qty = qty;
            l.SaleOutId = outId;
            l.SaleOutCode = outCode;
            l.FromBlueInvoice = fromBlue;
            return l;
        }

        static bool HasP02(List<ParityViolation> list, string col, string row)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Rule == "P02" && list[i].Column == col && list[i].Row == row)
                {
                    return true;
                }
            }
            return false;
        }

        static void CheckBank()
        {
            Expect("bank source", SaleBank.Pick(" 04 ", "01") == "04");
            Expect("bank first active", SaleBank.Pick("", "01") == "01");
            Expect("bank null source", SaleBank.Pick(null, " 01") == "01");
            Expect("bank none", SaleBank.Pick("", null) == "");
            string sql = SaleBank.ActiveSql.ToLowerInvariant();
            Expect("bank sql filter", sql.IndexOf("where bbflag=0", StringComparison.Ordinal) >= 0);
            Expect("bank sql no order", sql.IndexOf("order by", StringComparison.Ordinal) < 0);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("SaleOutLinkSelfTest " + name);
            }
        }
    }
}
