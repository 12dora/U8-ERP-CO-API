using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售单据写后一致性规则（纯决策，不连 COM、不查库，全部覆盖于 SaleParitySelfTest）。
    // P01 立账与 P02 出库关联在 SaleParityCreditOut.cs；本文件承载 Evaluate 入口与 P03/P04/P05/P07：
    // P03 本单位开户银行：订单新增在 Bank 有未停用行时非空；蓝字发货单参照订单等于来源；
    //     发票、退货单、红字发票、蓝冲红及无来源发货/退货/发票等于 SaleBank.Pick(来源, 首个未停用银行)；修改路径不跑 P03；
    // P04 名称：订单新增要求客户/存货/项目名称非空；发货单/退货单/发票要求等于来源（来源为空或客户改名时兼容参照视图当前档案名）；修改路径不跑 P04；
    // P05 含税报价：直接调用 SaleTaxFlag.Expected 属主决策（新增取账套选项，参照有值照抄，来源 NULL 取视图值 0 或账套选项）；
    // P07 发票币种税率一致：蓝字发票币种与税率等于来源发货单；汇率不比（开票月份的记账汇率可与发货单不同，SaleInvRate）。
    internal static partial class SaleParityRules
    {
        static readonly Dictionary<string, string> RuleTitles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "P01", "立账" },
            { "P02", "出库关联" },
            { "P03", "本单位开户银行" },
            { "P04", "名称" },
            { "P05", "含税报价" },
            { "P07", "币种税率" }
        };

        public static List<ParityViolation> Evaluate(
            ParityDoc doc, ParitySettings settings, Dictionary<int, List<OutLink>> outsByDlLine, bool inTx, bool modifyOnly)
        {
            List<ParityViolation> list = new List<ParityViolation>();
            if (doc == null)
            {
                return list;
            }
            ParitySettings cfg = settings ?? new ParitySettings();
            if (!doc.IsRed && (doc.Kind == "dispatch" || doc.Kind == "sale_invoice"))
            {
                AddRange(list, CheckP01(doc, cfg.PlanTerms));
            }
            // 修改路径：客户端不补填银行（P03）也不补填名称（P04），仅校验立账（P01）。
            if (modifyOnly)
            {
                return list;
            }
            AddRange(list, CheckP03(doc, cfg.ActiveBank));
            AddRange(list, CheckP04(doc));
            AddRange(list, CheckP05(doc, cfg.SalePriceTaxed));
            if (doc.Kind == "sale_invoice")
            {
                AddRange(list, CheckP02(doc, outsByDlLine, inTx));
                if (!doc.IsRed)
                {
                    AddRange(list, CheckP07(doc));
                }
            }
            return list;
        }

        // P03：本单位开户银行 cBCode。调用 SaleBank.Pick。
        public static List<ParityViolation> CheckP03(ParityDoc doc, string activeBank)
        {
            List<ParityViolation> list = new List<ParityViolation>();
            string active = Trim(activeBank);
            string got = Trim(doc.BankCode);
            if (doc.Kind == "sale_order")
            {
                if (active.Length > 0 && got.Length == 0)
                {
                    list.Add(V("P03", "cbcode", "head", "非空（缺省 " + active + "）", ""));
                }
                return list;
            }
            if (!doc.IsRed && doc.Kind == "dispatch" && doc.SourceBanks.Count > 0)
            {
                CheckP03EqualsSource(list, doc.SourceBanks, got);
                return list;
            }
            CheckP03Pick(list, doc.SourceBanks, got, active);
            return list;
        }

        // P04：名称。销售订单新增检查非空；发货单 / 退货单 / 发票检查与来源一致（来源为空时兼容 NULL 与参照视图当前档案名）。
        public static List<ParityViolation> CheckP04(ParityDoc doc)
        {
            if (doc.Kind == "sale_order")
            {
                return CheckP04OrderCreate(doc);
            }
            return CheckP04CopyFromSource(doc);
        }

        // P05：含税报价标志 bSalePrice。可接受值由 SaleTaxFlag.Expected 属主给出（与 Keep 同一决策，含参照视图把 NULL 取为 0）；
        // 订单行带报价单来源（SrcLineId > 0）时按参照行核对。
        public static List<ParityViolation> CheckP05(ParityDoc doc, string optSalePrice)
        {
            List<ParityViolation> list = new List<ParityViolation>();
            for (int i = 0; i < doc.Lines.Count; i++)
            {
                ParityLine line = doc.Lines[i];
                bool hasSource = line.SrcLineId > 0;
                List<string> want = SaleTaxFlag.Expected(hasSource, line.SrcSalePriceFlag, line.HasTaxPrice, optSalePrice);
                if (want.Count == 0)
                {
                    continue;
                }
                string got = hasSource ? Bit01(line.SalePriceFlag) : line.SalePriceFlag;
                if (!want.Contains(got))
                {
                    list.Add(V("P05", "bsaleprice", RowId(line.LineId, i), string.Join(" / ", want.ToArray()), got));
                }
            }
            return list;
        }

        // P07：蓝字发票币种与税率 = 来源发货单。
        public static List<ParityViolation> CheckP07(ParityDoc doc)
        {
            List<ParityViolation> list = new List<ParityViolation>();
            ParitySourceDispatch head = HeadDispatch(doc.SourceDispatches);
            if (head == null)
            {
                return list;
            }
            string wantExch = Trim(head.ExchName);
            string gotExch = Trim(doc.ExchName);
            if (wantExch.Length > 0 && !string.Equals(gotExch, wantExch, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(V("P07", "cexch_name", "head", wantExch, gotExch));
            }
            if (Trim(head.TaxRate).Length > 0 && !SameDecimal(doc.TaxRate, head.TaxRate))
            {
                list.Add(V("P07", "itaxrate", "head", Trim(head.TaxRate), Trim(doc.TaxRate)));
            }
            return list;
        }

        public static List<ParityViolation> FilterSkipped(List<ParityViolation> list, HashSet<string> skipRules)
        {
            if (list == null || list.Count == 0 || skipRules == null || skipRules.Count == 0)
            {
                return list ?? new List<ParityViolation>();
            }
            List<ParityViolation> kept = new List<ParityViolation>();
            for (int i = 0; i < list.Count; i++)
            {
                if (!skipRules.Contains(list[i].Rule))
                {
                    kept.Add(list[i]);
                }
            }
            return kept;
        }

        // 409 的简短中文摘要（不含主键和 SQL）。
        public static string Summary(List<ParityViolation> list)
        {
            if (list == null || list.Count == 0)
            {
                return "";
            }
            List<string> labels = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
            {
                string rule = list[i].Rule ?? "";
                if (seen.Add(rule))
                {
                    string title;
                    labels.Add(RuleTitles.TryGetValue(rule, out title) ? rule + "（" + title + "）" : rule);
                }
            }
            return "单据保存后未通过一致性校验：" + string.Join("、", labels.ToArray())
                + "，共 " + list.Count.ToString(CultureInfo.InvariantCulture) + " 项，事务已回滚";
        }

        static void CheckP03EqualsSource(List<ParityViolation> list, List<string> sourceBanks, string got)
        {
            for (int i = 0; i < sourceBanks.Count; i++)
            {
                if (string.Equals(got, Trim(sourceBanks[i]), StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            list.Add(V("P03", "cbcode", "head", Trim(sourceBanks[0]), got));
        }

        static void CheckP03Pick(List<ParityViolation> list, List<string> sourceBanks, string got, string active)
        {
            if (sourceBanks.Count == 0)
            {
                string wantFree = SaleBank.Pick("", active);
                if (wantFree.Length > 0 && !string.Equals(got, wantFree, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(V("P03", "cbcode", "head", wantFree, got));
                }
                return;
            }
            for (int i = 0; i < sourceBanks.Count; i++)
            {
                string pick = SaleBank.Pick(sourceBanks[i], active);
                if (pick.Length == 0 || string.Equals(got, pick, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            string want = SaleBank.Pick(sourceBanks[0], active);
            if (want.Length > 0)
            {
                list.Add(V("P03", "cbcode", "head", want, got));
            }
        }

        static List<ParityViolation> CheckP04OrderCreate(ParityDoc doc)
        {
            List<ParityViolation> list = new List<ParityViolation>();
            if (Trim(doc.CusCode).Length > 0 && Trim(doc.CusName).Length == 0)
            {
                list.Add(V("P04", "ccusname", "head", "非空", ""));
            }
            for (int i = 0; i < doc.Lines.Count; i++)
            {
                ParityLine line = doc.Lines[i];
                string row = RowId(line.LineId, i);
                if (Trim(line.InvCode).Length > 0 && Trim(line.InvName).Length == 0)
                {
                    list.Add(V("P04", "cinvname", row, "非空", ""));
                }
                if (Trim(line.ItemCode).Length > 0 && Trim(line.ItemName).Length == 0)
                {
                    list.Add(V("P04", "citemname", row, "非空", ""));
                }
            }
            return list;
        }

        static List<ParityViolation> CheckP04CopyFromSource(ParityDoc doc)
        {
            List<ParityViolation> list = new List<ParityViolation>();
            CheckP04HeadCopy(list, doc);
            for (int i = 0; i < doc.Lines.Count; i++)
            {
                ParityLine line = doc.Lines[i];
                if (line.SrcLineId <= 0)
                {
                    continue;
                }
                string row = RowId(line.LineId, i);
                CheckP04LineCol(list, "cinvname", row, line.SrcInvName, line.InvName, line.ArchiveInvName);
                CheckP04LineCol(list, "citemname", row, line.SrcItemName, line.ItemName, "");
            }
            return list;
        }

        static void CheckP04HeadCopy(List<ParityViolation> list, ParityDoc doc)
        {
            if (doc.SourceCusNames.Count == 0)
            {
                return;
            }
            string got = Trim(doc.CusName);
            if (ContainsExact(doc.SourceCusNames, got) || MatchesArchive(got, doc.ArchiveCusName))
            {
                return;
            }
            string first = FirstNonEmpty(doc.SourceCusNames);
            if (first.Length > 0)
            {
                list.Add(V("P04", "ccusname", "head", first, got));
            }
        }

        static bool ContainsExact(List<string> items, string value)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(value, Trim(items[i]), StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        static bool MatchesArchive(string got, string archiveName)
        {
            string arc = Trim(archiveName);
            return got.Length > 0 && arc.Length > 0 && string.Equals(got, arc, StringComparison.Ordinal);
        }

        static string FirstNonEmpty(List<string> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                string text = Trim(items[i]);
                if (text.Length > 0)
                {
                    return text;
                }
            }
            return "";
        }

        static void CheckP04LineCol(
            List<ParityViolation> list, string col, string row, string srcVal, string gotVal, string archiveVal)
        {
            string want = Trim(srcVal);
            string got = Trim(gotVal);
            if (want.Length == 0 || string.Equals(got, want, StringComparison.Ordinal) || MatchesArchive(got, archiveVal))
            {
                return;
            }
            list.Add(V("P04", col, row, want, got));
        }

        static ParitySourceDispatch HeadDispatch(List<ParitySourceDispatch> dispatches)
        {
            if (dispatches == null || dispatches.Count == 0)
            {
                return null;
            }
            return dispatches[SaleCredit.HeadIndex(ToCreditSources(dispatches))];
        }

        static ParityViolation V(string rule, string col, string row, string expected, string actual)
        {
            ParityViolation item = new ParityViolation();
            item.Rule = rule;
            item.Column = col;
            item.Row = row;
            item.Expected = expected ?? "";
            item.Actual = actual ?? "";
            return item;
        }

        static void AddRange(List<ParityViolation> dst, List<ParityViolation> src)
        {
            for (int i = 0; src != null && i < src.Count; i++)
            {
                dst.Add(src[i]);
            }
        }

        static string RowId(int lineId, int index)
        {
            return lineId > 0
                ? lineId.ToString(CultureInfo.InvariantCulture)
                : "line:" + index.ToString(CultureInfo.InvariantCulture);
        }

        static bool SameDecimal(string a, string b)
        {
            decimal da;
            decimal db;
            if (decimal.TryParse(Trim(a), NumberStyles.Any, CultureInfo.InvariantCulture, out da)
                && decimal.TryParse(Trim(b), NumberStyles.Any, CultureInfo.InvariantCulture, out db))
            {
                return da == db;
            }
            return string.Equals(Trim(a), Trim(b), StringComparison.OrdinalIgnoreCase);
        }

        internal static string Bit01(string text)
        {
            return SaleTaxFlag.IsOn(text) ? "1" : "0";
        }

        internal static string FlagOrEmpty(string text)
        {
            string t = Trim(text);
            if (t.Length == 0)
            {
                return "";
            }
            return SaleTaxFlag.IsOn(t) ? "1" : "0";
        }

        static string Trim(string text)
        {
            return text == null ? "" : text.Trim();
        }
    }
}
