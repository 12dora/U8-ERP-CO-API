using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 按 U8 制单的规则拼分录（已在测试账套逐项核对）。只拼「科目、方向、金额、来源」，辅助核算、合并、排序在 ArapVoucherLines。
    // 往来科目一律取审核时登记在往来明细上的 cCode（U8 按控制科目设置写好的），不另查。
    // 销售发票：往来（借）= 明细 iDAmount；收入（贷）按表体 iNatMoney、销项税（贷）按 iNatTax，科目查对方科目设置 → 基本科目；
    // 收入科目可按表体行用 income_accounts 改写（ArapVoucherIncome）。
    // 采购发票：采购科目（借）按表体 iMoney、进项税（借）按 iTaxPrice，往来（贷）= 明细 iCAmount。
    // 收付款单：明细 iFlag=6 是结算行（现金、银行、票据科目），iFlag=0 是往来行，iFlag=3 是票据登记行（不出分录，只回写）。
    // 退款单同收付款单，往来行红字（负数）、结算行翻到对方记正数，往来行在前（同 U8）。
    // 应收单 / 应付单：往来 = 明细；对方 = 表体 Ap_Vouchs.cCode（不含税 iNoTaxAmount），税额 iNatTax 走税金科目。
    // 数量（同 U8）：发票的收入 / 采购分录带表体数量（销售 iQuantity、采购 iPBVQuantity，主计量单位原样），税金、往来分录不带；
    // 写不写进凭证看最终科目有没有计量单位（ArapVoucherLines.Row），合并时数量随金额相加（ArapVoucherPlan.Merge）。
    internal static class ArapVoucherBuild
    {
        public const string DwPart = "dw";
        public const string SettlePart = "settle";
        public const string OppPart = "opp";

        // 销售发票表体（iname 只给凭证重做的响应用，ArapVoucherRedoKeep）。
        internal const string SaleBody = "select convert(varchar(20), b.AutoID) as aid, b.cInvCode, isnull(i.cInvCCode,N'') as invc, "
            + "isnull(i.cInvName,N'') as iname, {m} as m, {t} as t, {mf} as mf, {tf} as tf, {r} as r, {q} as q, "
            + "isnull(b.cItem_class,N'') as ic, isnull(b.cItemCode,N'') as ico from SaleBillVouchs b "
            + "left join Inventory i on i.cInvCode=b.cInvCode where b.SBVID=? order by b.AutoID";
        internal const string BuyBody = "select convert(varchar(20), b.ID) as aid, b.cInvCode, isnull(i.cInvCCode,N'') as invc, "
            + "isnull(i.cInvName,N'') as iname, {m} as m, {t} as t, {mf} as mf, {tf} as tf, {r} as r, {q} as q, "
            + "isnull(b.cItem_class,N'') as ic, isnull(b.cItemCode,N'') as ico from PurBillVouchs b "
            + "left join Inventory i on i.cInvCode=b.cInvCode where b.PBVID=? order by b.ID";
        internal const string SaleBizSql = "select isnull(cSTCode,N'') from SaleBillVouch where SBVID=?";
        internal const string BuyBizSql = "select isnull(cPTCode,N'') from PurBillVouch where PBVID=?";
        internal const string BillBody = "select convert(varchar(20), b.Auto_ID) as aid, isnull(b.cCode,N'') as ccode, {a} as a, {t} as t, {n} as n, "
            + "{af} as af, {tf} as tf, {nf} as nf, {r} as r, "
            + "isnull(b.cDeptCode,N'') as dept, isnull(b.cPerson,N'') as person, isnull(b.cItem_Class,N'') as ic, "
            + "isnull(b.cItemCode,N'') as ico from Ap_Vouchs b where b.cLink=(select h.cLink from Ap_Vouch h where h.Auto_ID=?) "
            + "order by b.Auto_ID";

        public static List<VoucherPart> Parts(object conn, VoucherDoc doc, int year)
        {
            switch (doc.DocKind)
            {
                case "sale_invoice":
                    return Invoice(conn, doc, year, true);
                case "purchase_invoice":
                    return Invoice(conn, doc, year, false);
                case "ar_receipt":
                case "ap_payment":
                case "ar_refund":
                case "ap_refund":
                    return Receipt(doc);
                default:
                    return Bill(conn, doc, year);
            }
        }

        // 往来明细上的往来行（iFlag 0）：金额在借方（应收）或贷方（应付），明细行自己的部门、业务员作辅助核算来源。
        // 方向跟明细的列走、金额带符号：红字单据与退款单的负数登记行照记红字分录（同 U8）。
        static void AddDw(List<VoucherPart> parts, VoucherDoc doc, Dictionary<string, object> row)
        {
            VoucherPart part = DetailLine(doc, row);
            ApplyFx(part, doc, WriteoffSql.Num(CoRows.Col(row, part.Debit ? "dmf" : "cmf")));
            AttachDwSrc(part, doc, row);
            AddNonZero(parts, part);
        }

        // 一行往来明细拼出的分录行（科目、方向、本币金额、辅助核算来源；金额为 0 的不出分录）：制单拼分录与凭证重做认明细行
        // （ArapVoucherRedoMap）只用这一处取法。收付款单按 iFlag 分往来行 0、结算行 6，票据登记行 3 不出分录、返回 null；
        // 其余单据都是往来行。
        internal static VoucherPart DetailLine(VoucherDoc doc, Dictionary<string, object> row)
        {
            string flag = CoRows.Col(row, "iflag");
            if (!ArapVoucherDoc.IsReceipt(doc.DocKind) || flag == "0")
            {
                return DwLine(doc, row);
            }
            if (flag == "3")
            {
                return null;
            }
            if (flag != "6")
            {
                throw ArapVoucherDoc.Refuse("往来明细有无法识别的行（iFlag=" + flag + "），请在 U8 客户端制单");
            }
            return SettleLine(doc, row);
        }

        static VoucherPart DwLine(VoucherDoc doc, Dictionary<string, object> row)
        {
            decimal dm = WriteoffSql.Num(CoRows.Col(row, "dm"));
            decimal cm = WriteoffSql.Num(CoRows.Col(row, "cm"));
            bool debit = dm != 0;
            VoucherPart part = Line(CoRows.Col(row, "cCode"), debit, debit ? dm : cm, DwPart);
            part.Aid = CoRows.Col(row, "aid");
            part.Ctx = doc.HeadCtx().With(CoRows.Col(row, "cDeptCode"), CoRows.Col(row, "cPerson"),
                CoRows.Col(row, "cItem_Class"), CoRows.Col(row, "cItemCode"), CoRows.Col(row, "cInvCode"));
            part.Ctx.Dw = CoRows.Col(row, "cDwCode").Length > 0 ? CoRows.Col(row, "cDwCode") : doc.Dw;
            return part;
        }

        // 发票的往来明细 iBVid 是表体主键，收付款单的 iCoClosesID 是表体行主键（没有时用 Auto_ID），按行摘要用。
        static void AttachDwSrc(VoucherPart part, VoucherDoc doc, Dictionary<string, object> row)
        {
            string bvid = CoRows.Col(row, "bvid");
            if ((doc.DocKind == "sale_invoice" || doc.DocKind == "purchase_invoice") && CoRows.AsId(bvid) > 0)
            {
                part.Src = bvid;
                return;
            }
            if (!ArapVoucherDoc.IsReceipt(doc.DocKind))
            {
                return;
            }
            string cid = CoRows.Col(row, "cid");
            part.Src = RecordReceiptSrc(doc, cid, part.Aid);
        }

        // 收付款单按行摘要键：有 iCoClosesID 用之，否则退回 Auto_ID；分别登记来源以检测同名键冲突。
        static string RecordReceiptSrc(VoucherDoc doc, string cid, string aid)
        {
            bool hasCid = CoRows.AsId(cid) > 0;
            string src = hasCid ? cid : aid;
            if (src.Length > 0)
            {
                if (hasCid)
                {
                    doc.DigestCidKeys.Add(src);
                }
                else
                {
                    doc.DigestAidKeys.Add(src);
                }
                if (!doc.DigestLines.Contains(src))
                {
                    doc.DigestLines.Add(src);
                }
            }
            return src;
        }

        static void ApplyFx(VoucherPart part, VoucherDoc doc, decimal fc)
        {
            if (doc.Currency.Length > 0 && doc.Local.Length > 0 && doc.Currency != doc.Local)
            {
                part.Currency = doc.Currency;
                part.Rate = doc.Rate;
                part.Fc = decimal.Round(fc, 2, MidpointRounding.AwayFromZero);
            }
        }

        static VoucherPart Part(List<VoucherPart> parts, string account, bool debit, decimal amount, string kind)
        {
            VoucherPart part = Line(account, debit, amount, kind);
            AddNonZero(parts, part);
            return part;
        }

        static VoucherPart Line(string account, bool debit, decimal amount, string kind)
        {
            VoucherPart part = new VoucherPart();
            part.Account = account;
            part.Debit = debit;
            part.Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
            part.Kind = kind;
            return part;
        }

        // 金额为 0 的行不出分录。
        static void AddNonZero(List<VoucherPart> parts, VoucherPart part)
        {
            if (part.Amount != 0)
            {
                parts.Add(part);
            }
        }

        static List<VoucherPart> Invoice(object conn, VoucherDoc doc, int year, bool sale)
        {
            List<VoucherPart> parts = new List<VoucherPart>();
            foreach (Dictionary<string, object> row in doc.Rows)
            {
                AddDw(parts, doc, row);
            }
            OppKeys partner = Partner(conn, doc, sale ? SaleBizSql : BuyBizSql);
            List<Dictionary<string, object>> body = LineCap.QueryLines(conn, BodySql(sale), new object[] { doc.Id });
            if (body.Count == 0)
            {
                throw ArapVoucherDoc.Refuse("发票没有表体");
            }
            List<VoucherPart> taxes = new List<VoucherPart>();
            foreach (Dictionary<string, object> line in body)
            {
                InvoiceLine(conn, doc, year, partner, line, new List<VoucherPart>[] { parts, taxes });
            }
            parts.AddRange(taxes);
            return parts;
        }

        // 发票的一行表体：收入 / 采购分录进 lists[0]（记下表体主键，支持 income_accounts / line_digests），税金分录进 lists[1]。
        static void InvoiceLine(object conn, VoucherDoc doc, int year, OppKeys partner, Dictionary<string, object> line,
            List<VoucherPart>[] lists)
        {
            bool sale = doc.DocKind == "sale_invoice";
            OppKeys keys = ArapVoucherAcct.Line(partner, CoRows.Col(line, "cInvCode"), CoRows.Col(line, "invc"),
                WriteoffSql.Num(CoRows.Col(line, "r")));
            decimal money = WriteoffSql.Num(CoRows.Col(line, "m"));
            decimal taxed = WriteoffSql.Num(CoRows.Col(line, "t"));
            decimal moneyF = WriteoffSql.Num(CoRows.Col(line, "mf"));
            decimal taxedF = WriteoffSql.Num(CoRows.Col(line, "tf"));
            VoucherCtx ctx = doc.HeadCtx().With("", "", CoRows.Col(line, "ic"), CoRows.Col(line, "ico"), keys.Inv);
            string lineId = CoRows.Col(line, "aid");
            if (lineId.Length > 0 && money != 0)
            {
                doc.BodyLines.Add(lineId);
                doc.DigestLines.Add(lineId);
            }
            if (money != 0)
            {
                VoucherPart part = Part(lists[0], "", !sale, money, OppPart);
                ApplyFx(part, doc, moneyF);
                part.Ctx = ctx;
                part.BillLine = lineId;
                part.Src = lineId;
                part.Qty = Qty(line);
                ArapVoucherIncome.Assign(conn, doc, year, sale ? ArapVoucherAcct.SaleIncome : ArapVoucherAcct.BuyCost, keys, part);
            }
            if (taxed != 0)
            {
                string tax = sale ? ArapVoucherAcct.SaleTax : ArapVoucherAcct.BuyTax;
                VoucherPart part = Part(lists[1], ArapVoucherAcct.Need(conn, doc.Flag, year, tax, keys), !sale, taxed, OppPart);
                ApplyFx(part, doc, taxedF);
                part.Ctx = ctx;
                part.Src = lineId;
            }
        }

        // 发票表体的查询（本币与原币金额、税额两位，税率四位，数量六位小数）。
        internal static string BodySql(bool sale)
        {
            return (sale ? SaleBody : BuyBody).Replace("{m}", WriteoffSql.Dec(sale ? "b.iNatMoney" : "b.iMoney", 2))
                .Replace("{t}", WriteoffSql.Dec(sale ? "b.iNatTax" : "b.iTaxPrice", 2))
                .Replace("{mf}", WriteoffSql.Dec(sale ? "b.iMoney" : "b.iOriMoney", 2))
                .Replace("{tf}", WriteoffSql.Dec(sale ? "b.iTax" : "b.iOriTaxPrice", 2))
                .Replace("{r}", WriteoffSql.Dec("b.iTaxRate", 4))
                .Replace("{q}", WriteoffSql.Dec(sale ? "b.iQuantity" : "b.iPBVQuantity", 6));
        }

        // 表体数量（六位小数）：蓝字正数、红字负数照常带入；0 不写数量。
        internal static decimal Qty(Dictionary<string, object> line)
        {
            return WriteoffSql.Num(CoRows.Col(line, "q"));
        }

        internal static OppKeys Partner(object conn, VoucherDoc doc, string bizSql)
        {
            OppKeys partner = ArapVoucherAcct.Partner(conn, doc.Flag, doc.Dw, CoRows.Col(doc.Head, "cur"));
            partner.BizType = bizSql == null ? "" : (Rows.Scalar(conn, bizSql, new object[] { doc.Id }) ?? "").Trim();
            return partner;
        }

        static List<VoucherPart> Receipt(VoucherDoc doc)
        {
            List<VoucherPart> settle = new List<VoucherPart>();
            List<VoucherPart> dw = new List<VoucherPart>();
            foreach (Dictionary<string, object> row in doc.Rows)
            {
                VoucherPart part = DetailLine(doc, row);
                if (part == null)
                {
                    continue;
                }
                if (part.Kind == DwPart)
                {
                    AddDw(dw, doc, row);
                    continue;
                }
                AddSettle(settle, doc, row, part);
                part.Settle = CoRows.Col(row, "cSSCode");
                part.DocNo = doc.NoteNo.Trim();
                part.DocDate = doc.VDate;
                string cid = CoRows.Col(row, "cid");
                part.Src = RecordReceiptSrc(doc, cid, part.Aid);
            }
            if (settle.Count == 0 || dw.Count == 0)
            {
                throw ArapVoucherDoc.Refuse("收付款单的往来明细缺结算行或往来行，请在 U8 客户端制单");
            }
            // 退款单：往来（红字）在前、结算在后（同 U8 生成的退款凭证）；收付款单结算在前。
            if (ArapVoucherRule.IsRefund(doc.DocKind))
            {
                dw.AddRange(settle);
                return dw;
            }
            settle.AddRange(dw);
            return settle;
        }

        // 结算行（iFlag 6）按借贷差定方向、金额取正：收付款单与原来相同；退款单的负数登记行翻到对方、记正数
        // （供应商退款借银行、客户退款贷银行，同 U8）。
        static void AddSettle(List<VoucherPart> settle, VoucherDoc doc, Dictionary<string, object> row, VoucherPart part)
        {
            decimal netF = WriteoffSql.Num(CoRows.Col(row, "dmf")) - WriteoffSql.Num(CoRows.Col(row, "cmf"));
            ApplyFx(part, doc, Math.Abs(netF));
            AddNonZero(settle, part);
        }

        static VoucherPart SettleLine(VoucherDoc doc, Dictionary<string, object> row)
        {
            decimal net = WriteoffSql.Num(CoRows.Col(row, "dm")) - WriteoffSql.Num(CoRows.Col(row, "cm"));
            VoucherPart part = Line(CoRows.Col(row, "cCode"), net > 0, Math.Abs(net), SettlePart);
            part.Aid = CoRows.Col(row, "aid");
            part.Ctx = doc.HeadCtx().With(CoRows.Col(row, "cDeptCode"), CoRows.Col(row, "cPerson"),
                CoRows.Col(row, "cItem_Class"), CoRows.Col(row, "cItemCode"), "");
            return part;
        }

        // 应收单 / 应付单的对方分录不带数量（Ap_Vouchs 没有可靠的数量来源），Qty 保持 0；支持红字负数、外币、income_accounts、line_digests。
        static List<VoucherPart> Bill(object conn, VoucherDoc doc, int year)
        {
            List<VoucherPart> parts = new List<VoucherPart>();
            bool debit = false;
            foreach (Dictionary<string, object> row in doc.Rows)
            {
                AddDw(parts, doc, row);
                debit = WriteoffSql.Num(CoRows.Col(row, "dm")) != 0;
            }
            OppKeys partner = Partner(conn, doc, null);
            List<Dictionary<string, object>> body = LineCap.QueryLines(conn, BillBodySql(), new object[] { doc.Id });
            List<VoucherPart> taxes = new List<VoucherPart>();
            BillScope scope = new BillScope(conn, doc, year, partner, debit, new List<VoucherPart>[] { parts, taxes });
            for (int i = 0; i < body.Count; i++)
            {
                BillLine(scope, body[i], i + 1);
            }
            if (body.Count == 0)
            {
                throw ArapVoucherDoc.Refuse("单据没有表体");
            }
            parts.AddRange(taxes);
            return parts;
        }

        internal static string BillBodySql()
        {
            return BillBody.Replace("{a}", WriteoffSql.Dec("b.iAmount", 2)).Replace("{t}", WriteoffSql.Dec("b.iNatTax", 2))
                .Replace("{n}", "convert(varchar(40), convert(decimal(28,2), b.iNoTaxAmount))")
                .Replace("{af}", WriteoffSql.Dec("b.iAmount_f", 2)).Replace("{tf}", WriteoffSql.Dec("b.iTax", 2))
                .Replace("{nf}", "convert(varchar(40), convert(decimal(28,2), b.iNoTaxAmount_f))")
                .Replace("{r}", WriteoffSql.Dec("b.iTaxRate", 4));
        }

        sealed class BillScope
        {
            public readonly object Conn;
            public readonly VoucherDoc Doc;
            public readonly int Year;
            public readonly OppKeys Partner;
            public readonly bool Debit;
            public readonly string TaxCol;
            public readonly List<VoucherPart>[] Lists;

            public BillScope(object conn, VoucherDoc doc, int year, OppKeys partner, bool debit, List<VoucherPart>[] lists)
            {
                Conn = conn;
                Doc = doc;
                Year = year;
                Partner = partner;
                Debit = debit;
                TaxCol = doc.Flag == "AP" ? ArapVoucherAcct.BuyTax : ArapVoucherAcct.SaleTax;
                Lists = lists;
            }
        }

        static void BillLine(BillScope s, Dictionary<string, object> line, int index)
        {
            decimal taxed = WriteoffSql.Num(CoRows.Col(line, "t"));
            decimal amount = BillNet(line, "a", "n", taxed);
            decimal taxedF = WriteoffSql.Num(CoRows.Col(line, "tf"));
            decimal amountF = BillNet(line, "af", "nf", taxedF);
            VoucherCtx ctx = s.Doc.HeadCtx().With(CoRows.Col(line, "dept"), CoRows.Col(line, "person"), CoRows.Col(line, "ic"),
                CoRows.Col(line, "ico"), "");
            string lineId = CoRows.Col(line, "aid");
            if (lineId.Length > 0 && amount != 0)
            {
                s.Doc.BodyLines.Add(lineId);
                s.Doc.DigestLines.Add(lineId);
            }
            if (amount != 0)
            {
                VoucherPart opp = Part(s.Lists[0], "", !s.Debit, amount, OppPart);
                ApplyFx(opp, s.Doc, amountF);
                opp.Ctx = ctx;
                opp.BillLine = lineId;
                opp.Src = lineId;
                ArapVoucherIncome.AssignBill(s.Doc, CoRows.Col(line, "ccode"), opp, index);
            }
            if (taxed != 0)
            {
                OppKeys keys = ArapVoucherAcct.Line(s.Partner, "", "", WriteoffSql.Num(CoRows.Col(line, "r")));
                VoucherPart tax = Part(s.Lists[1], ArapVoucherAcct.Need(s.Conn, s.Doc.Flag, s.Year, s.TaxCol, keys), !s.Debit, taxed, OppPart);
                ApplyFx(tax, s.Doc, taxedF);
                tax.Ctx = ctx;
                tax.Src = lineId;
            }
        }

        static decimal BillNet(Dictionary<string, object> line, string grossKey, string netKey, decimal taxed)
        {
            if (taxed == 0)
            {
                return WriteoffSql.Num(CoRows.Col(line, grossKey));
            }
            string net = CoRows.Col(line, netKey);
            return net.Length > 0 ? WriteoffSql.Num(net) : WriteoffSql.Num(CoRows.Col(line, grossKey)) - taxed;
        }
    }
}
