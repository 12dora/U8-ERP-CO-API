using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售单据写后一致性校验的数据库读取（纯 SELECT；每次调用现读 U8 设置，不跨请求缓存）。
    // 立账协议复用 SaleCredit.ReadTerms，开户银行复用 SaleBank.Lowest，含税报价选项复用 AccDefaults.SalePriceTaxed，
    // 出库关联复用 SaleOutLink.ReadOuts。
    internal static class SaleParitySql
    {
        const string SoHeadSelect = "select h.ID, h.cSOCode, convert(varchar(10), h.dDate, 23) as dDate, "
            + "h.cCusCode, h.cCusName, h.cBCode";
        const string SoHeadFrom = " from SO_SOMain h where h.ID=?";
        const string SoLinesSql = "select d.iSOsID, d.cInvCode, d.cInvName, d.cItemCode, d.cItemName, d.bSalePrice, "
            + "convert(varchar(40), isnull(d.iTaxUnitPrice, 0)) as iTaxUnitPrice, "
            + "isnull(d.iQuoID, 0) as iQuoID, q.bSalePrice as quo_bsaleprice "
            + "from SO_SODetails d left join SA_QuoDetails q on q.AutoID = d.iQuoID and isnull(d.iQuoID, 0) > 0 "
            + "where d.ID=? order by d.iRowNo, d.iSOsID";

        const string DispHeadSelect = "select h.DLID, h.cDLCode, convert(varchar(10), h.dDate, 23) as dDate, "
            + "isnull(h.bReturnFlag, 0) as bReturnFlag, h.cCusCode, h.cCusName, c.cCusName as arc_cusname, "
            + "h.cBCode, h.cGatheringPlan, isnull(h.bCredit, 0) as bCredit, "
            + "convert(varchar(10), h.dCreditStart, 23) as dCreditStart, "
            + "convert(varchar(20), h.iCreditDays) as iCreditDays, "
            + "convert(varchar(10), h.dGatheringDate, 23) as dGatheringDate";
        const string DispHeadFrom = " from DispatchList h left join Customer c on c.cCusCode = h.cCusCode "
            + "where h.DLID=? and isnull(h.bReturnFlag, 0)=?";
        const string DispLinesSql = "select d.iDLsID, isnull(d.iSOsID, 0) as iSOsID, isnull(d.iCorID, 0) as iCorID, "
            + "d.cInvCode, d.cInvName, inv.cInvName as arc_invname, d.cItemCode, d.cItemName, d.bSalePrice, "
            + "convert(varchar(40), isnull(d.iTaxUnitPrice, 0)) as iTaxUnitPrice, "
            + "corh.cBCode as cor_cbcode, corh.cCusName as cor_cusname, cor.cInvName as cor_invname, "
            + "cor.cItemName as cor_itemname, cor.bSalePrice as cor_bsaleprice, "
            + "soh.cBCode as so_cbcode, soh.cCusName as so_cusname, sol.cInvName as so_invname, "
            + "sol.cItemName as so_itemname, sol.bSalePrice as so_bsaleprice "
            + "from DispatchLists d "
            + "left join Inventory inv on inv.cInvCode = d.cInvCode "
            + "left join DispatchLists cor on cor.iDLsID = d.iCorID and isnull(d.iCorID, 0) > 0 "
            + "left join DispatchList corh on corh.DLID = cor.DLID "
            + "left join SO_SODetails sol on sol.iSOsID = d.iSOsID and isnull(d.iSOsID, 0) > 0 "
            + "left join SO_SOMain soh on soh.ID = sol.ID "
            + "where d.DLID=? order by d.iRowNo, d.iDLsID";

        const string InvHeadSelect = "select h.SBVID, h.cSBVCode, convert(varchar(10), h.dDate, 23) as dDate, "
            + "convert(varchar(19), h.dcreatesystime, 120) as dcreatesystime, isnull(h.bReturnFlag, 0) as bReturnFlag, "
            + "h.cCusCode, h.cCusName, c.cCusName as arc_cusname, h.cBCode, h.cGatheringPlan, "
            + "isnull(h.bCredit, 0) as bCredit, convert(varchar(10), h.dCreditStart, 23) as dCreditStart, "
            + "convert(varchar(20), h.iCreditDays) as iCreditDays, "
            + "convert(varchar(10), h.dGatheringDate, 23) as dGatheringDate, h.cSaleOut, h.cexch_name, "
            + "convert(varchar(40), h.iTaxRate) as iTaxRate";
        const string InvHeadFrom = " from SaleBillVouch h left join Customer c on c.cCusCode = h.cCusCode where h.SBVID=?";
        const string ZeroRowVersion = "0000000000000000";
        const string InvLinesSql = "select b.AutoID, isnull(b.iDLsID, 0) as iDLsID, isnull(b.iSBVID, 0) as iSBVID, "
            + "b.cInvCode, b.cInvName, inv.cInvName as arc_invname, b.cItemCode, b.cItemName, b.bSalePrice, "
            + "convert(varchar(40), isnull(b.iTaxUnitPrice, 0)) as iTaxUnitPrice, "
            + "convert(varchar(40), isnull(b.iQuantity, 0)) as iQuantity, "
            + "isnull(b.isaleoutid, 0) as isaleoutid, b.cbsaleout, "
            + "dls.cInvName as dl_invname, dls.cItemName as dl_itemname, dls.bSalePrice as dl_bsaleprice, "
            + "isnull(dl.DLID, 0) as src_dlid, isnull(dl.bReturnFlag, 0) as src_return, dl.cGatheringPlan as src_plan, isnull(dl.bCredit, 0) as src_bcredit, "
            + "convert(varchar(10), dl.dDate, 23) as src_ddate, convert(varchar(10), dl.dCreditStart, 23) as src_start, "
            + "convert(varchar(20), dl.iCreditDays) as src_days, convert(varchar(10), dl.dGatheringDate, 23) as src_due, "
            + "dl.cBCode as src_cbcode, dl.cCusName as dl_cusname, dl.cexch_name as src_exch, "
            + "convert(varchar(40), dl.iTaxRate) as src_taxrate, "
            + "srcb.cInvName as sb_invname, srcb.cItemName as sb_itemname, srcb.bSalePrice as sb_bsaleprice, "
            + "srch.cBCode as sb_cbcode, srch.cCusName as sb_cusname "
            + "from SaleBillVouchs b "
            + "left join Inventory inv on inv.cInvCode = b.cInvCode "
            + "left join DispatchLists dls on dls.iDLsID = b.iDLsID and isnull(b.iDLsID, 0) > 0 "
            + "left join DispatchList dl on dl.DLID = dls.DLID "
            + "left join SaleBillVouchs srcb on srcb.AutoID = b.iSBVID and isnull(b.iSBVID, 0) > 0 "
            + "left join SaleBillVouch srch on srch.SBVID = srcb.SBVID "
            + "where b.SBVID=? order by b.iRowNo, b.AutoID";

        public static ParityDoc ReadDoc(object conn, string kind, int id)
        {
            if (kind == "sale_order")
            {
                return ReadOrder(conn, id);
            }
            if (kind == "dispatch" || kind == "sale_return")
            {
                return ReadDispatch(conn, kind, id, kind == "sale_return");
            }
            if (kind == "sale_invoice")
            {
                return ReadInvoice(conn, id);
            }
            return null;
        }

        // 实时读取本单据校验所需的 U8 账套设置（不跨请求缓存）。
        public static ParitySettings ReadSettings(object conn, ParityDoc doc)
        {
            ParitySettings s = new ParitySettings();
            s.ActiveBank = SaleBank.Lowest(conn);
            s.SalePriceTaxed = AccDefaults.SalePriceTaxed(conn);
            if (doc != null && !doc.IsRed && (doc.Kind == "dispatch" || doc.Kind == "sale_invoice"))
            {
                string plan = (doc.Plan ?? "").Trim();
                if (plan.Length > 0)
                {
                    s.PlanTerms = SaleCredit.ReadTerms(conn, plan);
                }
            }
            return s;
        }

        // 销售发票（蓝字、混开与参照退货单的红字发票）来源发货 / 退货行对应的销售出库行，复用 SaleOutLink.ReadOuts。
        public static Dictionary<int, List<OutLink>> ReadOuts(object conn, ParityDoc doc)
        {
            Dictionary<int, List<OutLink>> map = new Dictionary<int, List<OutLink>>();
            if (doc == null || doc.Kind != "sale_invoice")
            {
                return map;
            }
            for (int i = 0; i < doc.Lines.Count; i++)
            {
                ParityLine line = doc.Lines[i];
                if (line.FromBlueInvoice || line.SrcLineId <= 0 || map.ContainsKey(line.SrcLineId))
                {
                    continue;
                }
                map[line.SrcLineId] = SaleOutLink.ReadOuts(conn, line.SrcLineId);
            }
            return map;
        }

        // 表头与表体最大 rowversion 列片段，表名和列名全部取自 ListKinds（唯一属主）。
        // SQL Server 的 timestamp 直接 CONVERT(varchar, ufts, 2) 会按字符截断为空，须先转 varbinary(8)。
        internal static string VersionSelectCols(ListKind lk)
        {
            if (lk == null || !lk.Has(ListKind.Ufts))
            {
                return "'' as head_ufts, '' as body_ufts";
            }
            string headHex = RowVersionHex("h." + lk[ListKind.Ufts]);
            string bodyHex = lk.HasBodyUfts
                ? "isnull((select " + RowVersionHex("max(d." + lk[ListKind.BodyUfts] + ")")
                    + " from " + lk[ListKind.Body] + " d where d." + lk[ListKind.BodyFk] + "=h." + lk[ListKind.Id] + "), '')"
                : "''";
            return headHex + " as head_ufts, " + bodyHex + " as body_ufts";
        }

        static string RowVersionHex(string expr)
        {
            return "lower(convert(varchar(16), convert(varbinary(8), " + expr + "), 2))";
        }

        static string HeadSql(string selectPrefix, string kind, string fromWhere)
        {
            return selectPrefix + ", " + VersionSelectCols(ListKinds.Find(kind)) + fromWhere;
        }

        internal static string FormatVersion(string headHex, string bodyHex)
        {
            string head = CleanHex(headHex);
            if (head.Length == 0)
            {
                return "";
            }
            string body = CleanHex(bodyHex);
            return head + "." + (body.Length == 0 ? ZeroRowVersion : body);
        }

        static string CleanHex(string text)
        {
            string s = (text ?? "").Trim().ToLowerInvariant();
            if (s.StartsWith("0x", StringComparison.Ordinal))
            {
                s = s.Substring(2);
            }
            return s;
        }

        static ParityDoc ReadOrder(object conn, int id)
        {
            string sql = HeadSql(SoHeadSelect, "sale_order", SoHeadFrom);
            Dictionary<string, object> head = Rows.One(conn, sql, new object[] { id });
            if (head == null)
            {
                return null;
            }
            ParityDoc doc = BaseDoc("sale_order", id, head, "cSOCode");
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, SoLinesSql, new object[] { id });
            for (int i = 0; i < rows.Count; i++)
            {
                ParityLine line = ParseBaseLine(rows[i], "iSOsID");
                int quoId = CoRows.AsId(CoRows.Col(rows[i], "iQuoID"));
                if (quoId > 0)
                {
                    line.SrcLineId = quoId;
                    line.SrcSalePriceFlag = SaleParityRules.FlagOrEmpty(CoRows.Col(rows[i], "quo_bsaleprice"));
                }
                doc.Lines.Add(line);
            }
            return doc;
        }

        static ParityDoc ReadDispatch(object conn, string kind, int id, bool isRed)
        {
            string sql = HeadSql(DispHeadSelect, kind, DispHeadFrom);
            Dictionary<string, object> head = Rows.One(conn, sql, new object[] { id, isRed ? 1 : 0 });
            if (head == null)
            {
                return null;
            }
            ParityDoc doc = BaseDoc(kind, id, head, "cDLCode");
            doc.IsRed = isRed;
            doc.ArchiveCusName = CoRows.Col(head, "arc_cusname").Trim();
            FillCredit(doc, head);
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, DispLinesSql, new object[] { id });
            HashSet<string> banks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Count; i++)
            {
                AddDispatchLine(doc, rows[i], isRed, banks, names);
            }
            return doc;
        }

        static void AddDispatchLine(
            ParityDoc doc, Dictionary<string, object> row, bool isRed, HashSet<string> banks, HashSet<string> names)
        {
            ParityLine line = ParseBaseLine(row, "iDLsID");
            int corId = isRed ? CoRows.AsId(CoRows.Col(row, "iCorID")) : 0;
            int soId = CoRows.AsId(CoRows.Col(row, "iSOsID"));
            if (corId > 0)
            {
                ApplyLineSource(line, row, corId, "cor_");
                AddDistinct(doc.SourceBanks, banks, CoRows.Col(row, "cor_cbcode").Trim());
                AddDistinct(doc.SourceCusNames, names, CoRows.Col(row, "cor_cusname").Trim());
            }
            else if (soId > 0)
            {
                ApplyLineSource(line, row, soId, "so_");
                AddDistinct(doc.SourceBanks, banks, CoRows.Col(row, "so_cbcode").Trim());
                AddDistinct(doc.SourceCusNames, names, CoRows.Col(row, "so_cusname").Trim());
            }
            doc.Lines.Add(line);
        }

        static ParityDoc ReadInvoice(object conn, int id)
        {
            string sql = HeadSql(InvHeadSelect, "sale_invoice", InvHeadFrom);
            Dictionary<string, object> head = Rows.One(conn, sql, new object[] { id });
            if (head == null)
            {
                return null;
            }
            ParityDoc doc = BaseDoc("sale_invoice", id, head, "cSBVCode");
            doc.IsRed = CoRows.FlagOf(head, "bReturnFlag");
            doc.ArchiveCusName = CoRows.Col(head, "arc_cusname").Trim();
            doc.CreateTime = CoRows.Col(head, "dcreatesystime").Trim();
            doc.SaleOutCode = CoRows.Col(head, "cSaleOut").Trim();
            doc.ExchName = CoRows.Col(head, "cexch_name").Trim();
            doc.TaxRate = CoRows.Col(head, "iTaxRate").Trim();
            FillCredit(doc, head);
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, InvLinesSql, new object[] { id });
            HashSet<int> seenDl = new HashSet<int>();
            HashSet<string> banks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Count; i++)
            {
                AddInvoiceLine(doc, rows[i], seenDl, banks, names);
            }
            return doc;
        }

        static void AddInvoiceLine(
            ParityDoc doc, Dictionary<string, object> row, HashSet<int> seenDl,
            HashSet<string> banks, HashSet<string> names)
        {
            ParityLine line = ParseBaseLine(row, "AutoID");
            line.Qty = Num(CoRows.Col(row, "iQuantity"));
            line.SaleOutId = CoRows.AsId(CoRows.Col(row, "isaleoutid"));
            line.SaleOutCode = CoRows.Col(row, "cbsaleout").Trim();
            int sbId = doc.IsRed ? CoRows.AsId(CoRows.Col(row, "iSBVID")) : 0;
            int dlLineId = CoRows.AsId(CoRows.Col(row, "iDLsID"));
            if (sbId > 0)
            {
                line.FromBlueInvoice = true;
                ApplyLineSource(line, row, sbId, "sb_");
                AddDistinct(doc.SourceBanks, banks, CoRows.Col(row, "sb_cbcode").Trim());
                AddDistinct(doc.SourceCusNames, names, CoRows.Col(row, "sb_cusname").Trim());
            }
            else if (dlLineId > 0)
            {
                ApplyLineSource(line, row, dlLineId, "dl_");
                AddDistinct(doc.SourceBanks, banks, CoRows.Col(row, "src_cbcode").Trim());
                AddDistinct(doc.SourceCusNames, names, CoRows.Col(row, "dl_cusname").Trim());
                AddSourceDispatch(doc.SourceDispatches, seenDl, row);
            }
            doc.Lines.Add(line);
        }

        static ParityDoc BaseDoc(string kind, int id, Dictionary<string, object> head, string codeCol)
        {
            ParityDoc doc = new ParityDoc();
            doc.Kind = kind;
            doc.Id = id;
            doc.Code = CoRows.Col(head, codeCol).Trim();
            doc.Version = FormatVersion(CoRows.Col(head, "head_ufts"), CoRows.Col(head, "body_ufts"));
            doc.Date = CoRows.Col(head, "dDate").Trim();
            doc.CusCode = CoRows.Col(head, "cCusCode").Trim();
            doc.CusName = CoRows.Col(head, "cCusName").Trim();
            doc.BankCode = CoRows.Col(head, "cBCode").Trim();
            return doc;
        }

        static void FillCredit(ParityDoc doc, Dictionary<string, object> head)
        {
            doc.Plan = CoRows.Col(head, "cGatheringPlan").Trim();
            doc.CreditFlag = SaleParityRules.Bit01(CoRows.Col(head, "bCredit"));
            doc.CreditStart = CoRows.Col(head, "dCreditStart").Trim();
            doc.CreditDays = CoRows.Col(head, "iCreditDays").Trim();
            doc.GatheringDate = CoRows.Col(head, "dGatheringDate").Trim();
        }

        static ParityLine ParseBaseLine(Dictionary<string, object> row, string idCol)
        {
            ParityLine line = new ParityLine();
            line.LineId = CoRows.AsId(CoRows.Col(row, idCol));
            line.InvCode = CoRows.Col(row, "cInvCode").Trim();
            line.InvName = CoRows.Col(row, "cInvName").Trim();
            line.ArchiveInvName = CoRows.Col(row, "arc_invname").Trim();
            line.ItemCode = CoRows.Col(row, "cItemCode").Trim();
            line.ItemName = CoRows.Col(row, "cItemName").Trim();
            line.SalePriceFlag = SaleParityRules.FlagOrEmpty(CoRows.Col(row, "bSalePrice"));
            line.HasTaxPrice = Num(CoRows.Col(row, "iTaxUnitPrice")) != 0m;
            return line;
        }

        static void ApplyLineSource(ParityLine line, Dictionary<string, object> row, int srcLineId, string prefix)
        {
            line.SrcLineId = srcLineId;
            line.SrcInvName = CoRows.Col(row, prefix + "invname").Trim();
            line.SrcItemName = CoRows.Col(row, prefix + "itemname").Trim();
            line.SrcSalePriceFlag = SaleParityRules.FlagOrEmpty(CoRows.Col(row, prefix + "bsaleprice"));
        }

        static void AddDistinct(List<string> list, HashSet<string> seen, string value)
        {
            if (seen.Add(value))
            {
                list.Add(value);
            }
        }

        static void AddSourceDispatch(List<ParitySourceDispatch> list, HashSet<int> seen, Dictionary<string, object> row)
        {
            int dlId = CoRows.AsId(CoRows.Col(row, "src_dlid"));
            if (dlId <= 0 || !seen.Add(dlId))
            {
                return;
            }
            ParitySourceDispatch s = new ParitySourceDispatch();
            s.DlId = dlId;
            s.IsReturn = CoRows.FlagOf(row, "src_return");
            s.Plan = CoRows.Col(row, "src_plan").Trim();
            s.DispCredit = CoRows.FlagOf(row, "src_bcredit");
            s.DispDate = CoRows.Col(row, "src_ddate").Trim();
            s.DispStart = CoRows.Col(row, "src_start").Trim();
            s.DispDays = CoRows.Col(row, "src_days").Trim();
            s.DispDue = CoRows.Col(row, "src_due").Trim();
            s.BankCode = CoRows.Col(row, "src_cbcode").Trim();
            s.ExchName = CoRows.Col(row, "src_exch").Trim();
            s.TaxRate = CoRows.Col(row, "src_taxrate").Trim();
            list.Add(s);
        }

        static decimal Num(string text)
        {
            decimal value;
            if (text != null && decimal.TryParse(text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
            {
                return value;
            }
            return 0m;
        }
    }
}
