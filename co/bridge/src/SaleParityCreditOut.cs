using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售单据写后一致性规则（P01 立账 + P02 出库关联）：全部调用 SaleCredit / SaleOutLink 属主，不重写业务规则。
    internal static partial class SaleParityRules
    {
        // P01：立账。直接调用 SaleCredit（ForDispatch / DecideInvoice / DoubleCredit）。
        public static List<ParityViolation> CheckP01(ParityDoc doc, CreditTerms terms)
        {
            if (doc.Kind == "dispatch")
            {
                return CheckP01Dispatch(doc, terms);
            }
            return doc.Kind == "sale_invoice" ? CheckP01Invoice(doc, terms) : new List<ParityViolation>();
        }

        public static List<ParityViolation> CheckP01Dispatch(ParityDoc doc, CreditTerms terms)
        {
            List<ParityViolation> list = new List<ParityViolation>();
            string plan = Trim(doc.Plan);
            CreditDecision want;
            try
            {
                want = SaleCredit.ForDispatch(plan, terms, doc.Date);
            }
            catch (BridgeException)
            {
                list.Add(V("P01", "cgatheringplan", "head", "有效的纯天数收付款协议", plan));
                return list;
            }
            CompareDecision(list, doc, want, null);
            return list;
        }

        public static List<ParityViolation> CheckP01Invoice(ParityDoc doc, CreditTerms terms)
        {
            List<ParityViolation> list = new List<ParityViolation>();
            List<CreditSource> srcs = ToCreditSources(doc.SourceDispatches);
            CreditSource chosen;
            CreditDecision want;
            try
            {
                want = SaleCredit.DecideInvoice(doc.Plan, doc.Date, srcs, terms, out chosen);
            }
            catch (BridgeException)
            {
                list.Add(V("P01", "cgatheringplan", "head", "有效的纯天数收付款协议", Trim(doc.Plan)));
                return list;
            }
            CompareDecision(list, doc, want, doc.SourceDispatches);
            if (srcs.Count > 0 && SaleCredit.DoubleCredit(want, srcs).Length > 0)
            {
                list.Add(V("P01", "bcredit", "head", "0（来源发货单已立账）", Trim(doc.CreditFlag)));
            }
            return list;
        }

        // P02：销售发票出库关联（蓝字行 + 混开 / 独立红字发票的退货行，跳过红冲蓝字发票行 FromBlueInvoice）。
        // 明细行复用 SaleOutLink.Pick（带符号），表头 csaleout 复用 SaleOutLink.HeadCode 口径
        // （首行未关联时写路径要求为空、只读路径容忍历史单；首行有关联时写路径精确比对首行出库单号，只读路径要求非空）。
        public static List<ParityViolation> CheckP02(ParityDoc doc, Dictionary<int, List<OutLink>> outsByDlLine, bool inTx)
        {
            List<ParityViolation> list = new List<ParityViolation>();
            if (AllFromBlueInvoice(doc))
            {
                return list;
            }
            List<OutLink> links = new List<OutLink>(doc.Lines.Count);
            for (int i = 0; i < doc.Lines.Count; i++)
            {
                links.Add(CheckP02Line(list, doc, doc.Lines[i], i, outsByDlLine, inTx));
            }
            CheckP02Head(list, doc, SaleOutLink.HeadCode(links), inTx);
            return list;
        }

        static bool AllFromBlueInvoice(ParityDoc doc)
        {
            if (doc.Lines.Count == 0)
            {
                return false;
            }
            for (int i = 0; i < doc.Lines.Count; i++)
            {
                if (!doc.Lines[i].FromBlueInvoice)
                {
                    return false;
                }
            }
            return true;
        }

        static bool FirstIsDispatch(ParityDoc doc)
        {
            return doc.Lines.Count > 0 && !doc.Lines[0].FromBlueInvoice && doc.Lines[0].SrcLineId > 0;
        }

        static void CheckP02Head(List<ParityViolation> list, ParityDoc doc, string wantHead, bool inTx)
        {
            string got = Trim(doc.SaleOutCode);
            if (wantHead.Length == 0)
            {
                if (inTx && FirstIsDispatch(doc) && got.Length > 0)
                {
                    list.Add(V("P02", "csaleout", "head", "", got));
                }
                return;
            }
            if (inTx)
            {
                if (!string.Equals(got, wantHead, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(V("P02", "csaleout", "head", wantHead, got));
                }
                return;
            }
            if (got.Length == 0)
            {
                list.Add(V("P02", "csaleout", "head", "非空（关联销售出库单号）", ""));
            }
        }

        static OutLink CheckP02Line(
            List<ParityViolation> list, ParityDoc doc, ParityLine line, int index,
            Dictionary<int, List<OutLink>> outsByDlLine, bool inTx)
        {
            if (line.FromBlueInvoice || line.SrcLineId <= 0 || line.Qty == 0m)
            {
                return line.SaleOutId > 0 ? LinkOf(line.SaleOutId, Trim(line.SaleOutCode)) : null;
            }
            List<OutLink> outs = OutsFor(outsByDlLine, line.SrcLineId);
            string row = RowId(line.LineId, index);
            if (line.SaleOutId > 0)
            {
                return CheckP02Linked(list, line, row, outs);
            }
            return CheckP02Unlinked(list, doc, line, row, outs, inTx);
        }

        static OutLink CheckP02Unlinked(
            List<ParityViolation> list, ParityDoc doc, ParityLine line, string row, List<OutLink> outs, bool inTx)
        {
            List<OutLink> avail = inTx ? outs : OutsAtSave(outs, doc.CreateTime, doc.Date);
            OutLink picked = SaleOutLink.Pick(CloneOuts(avail), line.Qty);
            if (picked != null)
            {
                list.Add(V("P02", "isaleoutid", row,
                    picked.AutoId.ToString(CultureInfo.InvariantCulture) + " (" + picked.Code + ")", ""));
                return picked;
            }
            string code = Trim(line.SaleOutCode);
            if (code.Length > 0)
            {
                list.Add(V("P02", "cbsaleout", row, "", code));
            }
            return null;
        }

        static OutLink CheckP02Linked(List<ParityViolation> list, ParityLine line, string row, List<OutLink> outs)
        {
            OutLink matched = FindOut(outs, line.SaleOutId, line.Qty);
            if (matched == null)
            {
                string expect = line.Qty < 0m ? "来源退货行对应的红字销售出库行" : "来源发货行对应的销售出库行";
                list.Add(V("P02", "isaleoutid", row, expect, line.SaleOutId.ToString(CultureInfo.InvariantCulture)));
                return LinkOf(line.SaleOutId, Trim(line.SaleOutCode));
            }
            if (!string.Equals(Trim(line.SaleOutCode), Trim(matched.Code), StringComparison.OrdinalIgnoreCase))
            {
                list.Add(V("P02", "cbsaleout", row, matched.Code, Trim(line.SaleOutCode)));
            }
            return matched;
        }

        static OutLink LinkOf(int autoId, string code)
        {
            OutLink link = new OutLink();
            link.AutoId = autoId;
            link.Code = code ?? "";
            return link;
        }

        static void CompareDecision(
            List<ParityViolation> list, ParityDoc doc, CreditDecision want, List<ParitySourceDispatch> sources)
        {
            string gotFlag = Bit01(doc.CreditFlag);
            if (gotFlag != want.Flag)
            {
                list.Add(V("P01", "bcredit", "head", want.Flag, gotFlag));
            }
            if (want.Action == CreditAction.Clear)
            {
                ExpectEmpty(list, "dcreditstart", doc.CreditStart);
                ExpectEmpty(list, "icreditdays", doc.CreditDays);
                ExpectEmpty(list, "dgatheringdate", doc.GatheringDate);
                return;
            }
            if (want.Action == CreditAction.Set)
            {
                ExpectEq(list, "dcreditstart", want.Start, doc.CreditStart);
                ExpectEq(list, "icreditdays", want.Days, doc.CreditDays);
                ExpectEq(list, "dgatheringdate", want.Due, doc.GatheringDate);
                return;
            }
            if (want.Action == CreditAction.Keep && sources != null && sources.Count > 0)
            {
                CompareKeptDates(list, doc, sources);
            }
        }

        static void CompareKeptDates(List<ParityViolation> list, ParityDoc doc, List<ParitySourceDispatch> sources)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                ParitySourceDispatch src = sources[i];
                if (Trim(doc.CreditStart) == Trim(src.DispStart)
                    && Trim(doc.CreditDays) == Trim(src.DispDays)
                    && Trim(doc.GatheringDate) == Trim(src.DispDue))
                {
                    return;
                }
            }
            ParitySourceDispatch head = HeadDispatch(sources);
            ExpectEq(list, "dcreditstart", head.DispStart, doc.CreditStart);
            ExpectEq(list, "icreditdays", head.DispDays, doc.CreditDays);
            ExpectEq(list, "dgatheringdate", head.DispDue, doc.GatheringDate);
        }

        static List<CreditSource> ToCreditSources(List<ParitySourceDispatch> dispatches)
        {
            List<CreditSource> list = new List<CreditSource>();
            if (dispatches == null)
            {
                return list;
            }
            for (int i = 0; i < dispatches.Count; i++)
            {
                ParitySourceDispatch s = dispatches[i];
                CreditSource cs = new CreditSource();
                cs.DlId = s.DlId;
                cs.IsReturn = s.IsReturn;
                cs.Plan = s.Plan;
                cs.DispCredit = s.DispCredit;
                cs.DispDate = s.DispDate;
                cs.DispDue = s.DispDue;
                list.Add(cs);
            }
            return list;
        }

        static List<OutLink> OutsFor(Dictionary<int, List<OutLink>> map, int dlLineId)
        {
            List<OutLink> found;
            if (map != null && map.TryGetValue(dlLineId, out found) && found != null)
            {
                return found;
            }
            return new List<OutLink>();
        }

        static OutLink FindOut(List<OutLink> outs, int autoId, decimal qty)
        {
            for (int i = 0; i < outs.Count; i++)
            {
                if (outs[i].AutoId == autoId && SaleOutLink.SameSign(outs[i].Qty, qty))
                {
                    return outs[i];
                }
            }
            return null;
        }

        static List<OutLink> OutsAtSave(List<OutLink> outs, string invCreateTime, string invDate)
        {
            List<OutLink> kept = new List<OutLink>();
            string ct = Trim(invCreateTime);
            string dt = Trim(invDate);
            for (int i = 0; i < outs.Count; i++)
            {
                OutLink o = outs[i];
                string mt = Trim(o.MakeTime);
                string od = Trim(o.OutDate);
                if (ct.Length > 0 && mt.Length > 0)
                {
                    if (string.CompareOrdinal(mt, ct) <= 0)
                    {
                        kept.Add(o);
                    }
                    continue;
                }
                if (dt.Length > 0 && od.Length > 0 && string.CompareOrdinal(od, dt) > 0)
                {
                    continue;
                }
                kept.Add(o);
            }
            return kept;
        }

        static List<OutLink> CloneOuts(List<OutLink> outs)
        {
            List<OutLink> copy = new List<OutLink>(outs.Count);
            for (int i = 0; i < outs.Count; i++)
            {
                OutLink o = new OutLink();
                o.AutoId = outs[i].AutoId;
                o.Code = outs[i].Code;
                o.Qty = outs[i].Qty;
                o.Settled = outs[i].Settled;
                copy.Add(o);
            }
            return copy;
        }

        static void ExpectEmpty(List<ParityViolation> list, string col, string actual)
        {
            string got = Trim(actual);
            if (got.Length > 0)
            {
                list.Add(V("P01", col, "head", "", got));
            }
        }

        static void ExpectEq(List<ParityViolation> list, string col, string expected, string actual)
        {
            string want = Trim(expected);
            string got = Trim(actual);
            if (!string.Equals(want, got, StringComparison.Ordinal))
            {
                list.Add(V("P01", col, "head", want, got));
            }
        }
    }
}
