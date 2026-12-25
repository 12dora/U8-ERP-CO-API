using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 退货单（sale_return）和销售发票（sale_invoice，蓝字 / 参照退货单红字）修改新增行（op=add）。
    // 1. 仅允许新增本单已有来源单据（DLID）的行，并执行与生单一致的客户、业务类型、币种、汇率、税率与重复立账校验。
    // 2. 退货单新增行复用 SaleReturnLine 的唯一属主（GetNegaVouchData 红字模板 + PrepareReturnRow + PinReturnLink）。
    // 3. 销售发票新增行复用 SaleGenInv 的唯一属主（BuildInvRefLine 含单据画像跳过列 + PinInvLine 含 SaleOutLink）。
    internal static partial class SaleEditMore
    {
        const string DispSelfHeadSql = "select cCusCode as cus, isnull(cBusType,'') as bus, isnull(cexch_name,'') as exch, "
            + "convert(varchar(40), isnull(iExchRate,1)) as rate, convert(varchar(40), isnull(iTaxRate,0)) as tax, "
            + "isnull(bCredit,0) as credit from DispatchList where DLID=?";
        const string InvSelfHeadSql = "select cCusCode as cus, isnull(cBusType,'') as bus, isnull(cexch_name,'') as exch, "
            + "convert(varchar(40), isnull(iExchRate,1)) as rate, convert(varchar(40), isnull(iTaxRate,0)) as tax, "
            + "isnull(bCredit,0) as credit from SaleBillVouch where SBVID=?";
        const string RetOwnSourcesSql = "select distinct d.DLID as dlid from DispatchLists d "
            + "inner join DispatchLists r on r.iCorID=d.iDLsID where r.DLID=?";
        const string InvOwnSourcesSql = "select distinct d.DLID as dlid from DispatchLists d "
            + "inner join SaleBillVouchs b on b.iDLsID=d.iDLsID where b.SBVID=?";
        const string AddDispLineSql = "select d.DLID as dlid, isnull(d.iSOsID,0) as so, d.cInvCode as inv, d.cWhCode as wh, "
            + "isnull(d.cSOCode,'') as socode, convert(varchar(20), isnull(d.iOrderRowNo,0)) as sorow, "
            + "d.cSCloser as lcloser, h.cDLCode as code, h.cCusCode as cus, isnull(h.cBusType,'') as bus, "
            + "isnull(h.cexch_name,'') as exch, convert(varchar(40), isnull(h.iExchRate,1)) as rate, "
            + "convert(varchar(40), isnull(h.iTaxRate,0)) as tax, isnull(h.bCredit,0) as credit, "
            + "h.cVerifier as verifier, h.cCloser as closer, h.cVouchType as vt, isnull(h.bReturnFlag,0) as red, "
            + "isnull(h.bFirst,0) as bfirst, isnull(h.bneedbill,0) as needbill "
            + "from DispatchLists d inner join DispatchList h on h.DLID=d.DLID where d.iDLsID=?";

        static void CheckMoreAdds(object conn, SaleEditPlan plan, List<SaleEditRow> adds)
        {
            Dictionary<string, object> selfHead = Rows.One(conn, plan.Invoice ? InvSelfHeadSql : DispSelfHeadSql, new object[] { plan.Id });
            HashSet<int> ownSources = OwnSourcesOf(conn, plan);
            HashSet<int> existingSrc = ExistingSrcLines(plan);
            for (int i = 0; i < adds.Count; i++)
            {
                try
                {
                    CheckMoreAdd(conn, plan, adds[i], selfHead, ownSources, existingSrc);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", adds[i].At);
                }
            }
        }

        static HashSet<int> OwnSourcesOf(object conn, SaleEditPlan plan)
        {
            HashSet<int> set = new HashSet<int>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, plan.Invoice ? InvOwnSourcesSql : RetOwnSourcesSql,
                new object[] { plan.Id });
            for (int i = 0; i < rows.Count; i++)
            {
                int id = CoRows.AsId(CoRows.Col(rows[i], "dlid"));
                if (id > 0)
                {
                    set.Add(id);
                }
            }
            if (set.Count == 0)
            {
                throw BridgeException.BadField("lines.source_line_id",
                    plan.Red ? "退货单没有来源蓝字发货单，不能新增行"
                        : (plan.RedInvoice ? "红字销售发票没有来源退货单，不能新增行" : "销售发票没有来源发货单，不能新增行"));
            }
            return set;
        }

        static HashSet<int> ExistingSrcLines(SaleEditPlan plan)
        {
            HashSet<int> set = new HashSet<int>();
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow r = plan.Rows[i];
                if (!r.Added && !r.Deleted && r.Src > 0)
                {
                    set.Add(r.Src);
                }
            }
            return set;
        }

        static void CheckMoreAdd(object conn, SaleEditPlan plan, SaleEditRow row, Dictionary<string, object> selfHead,
            HashSet<int> ownSources, HashSet<int> existingSrc)
        {
            if (plan.Invoice && existingSrc.Contains(row.Src))
            {
                throw BridgeException.BadField("lines.source_line_id", "该来源行已在本发票中，请直接修改原行数量");
            }
            Dictionary<string, object> found = Rows.One(conn, AddDispLineSql, new object[] { row.Src });
            if (found == null)
            {
                throw BridgeException.BadField("lines.source_line_id",
                    plan.RedInvoice ? "退货单行不存在" : "发货单行不存在");
            }
            CheckAddSourceShape(plan, found, selfHead, ownSources);
            row.OrigDocId = CoRows.AsId(CoRows.Col(found, "dlid"));
            row.Inv = CoRows.Col(found, "inv");
            row.SoLine = CoRows.AsId(CoRows.Col(found, "so"));
            row.SoCode = CoRows.Col(found, "socode");
            row.OrderRow = CoRows.Col(found, "sorow");
            row.OrigCode = CoRows.Col(found, "code");
            row.Wh = CoRows.Col(found, "wh");
            row.Old = 0m;
        }

        static void CheckAddSourceShape(SaleEditPlan plan, Dictionary<string, object> found,
            Dictionary<string, object> selfHead, HashSet<int> ownSources)
        {
            CheckAddSourceKind(plan, found);
            CheckAddSourceOwner(plan, found, ownSources);
            CheckAddSourceState(found, selfHead);
            CheckAddSourceGroup(plan, found, selfHead);
        }

        static void CheckAddSourceKind(SaleEditPlan plan, Dictionary<string, object> found)
        {
            if (CoRows.Col(found, "vt") != "05" || CoRows.FlagOf(found, "red") != plan.RedInvoice)
            {
                throw BridgeException.BadField("lines.source_line_id",
                    plan.RedInvoice ? "红字销售发票只能新增参照退货单的行" : "只能新增参照蓝字发货单的行");
            }
            if (CoRows.FlagOf(found, "bfirst"))
            {
                throw new BridgeException(409, "state_mismatch", "不支持期初发货单");
            }
            if (plan.RedInvoice && !CoRows.FlagOf(found, "needbill"))
            {
                throw new BridgeException(400, SaleGen.ErrReturnNotBillable, "退货单是未开票退货（bneedbill=0），不开红字发票");
            }
        }

        static void CheckAddSourceOwner(SaleEditPlan plan, Dictionary<string, object> found, HashSet<int> ownSources)
        {
            int srcDlid = CoRows.AsId(CoRows.Col(found, "dlid"));
            if (!ownSources.Contains(srcDlid))
            {
                throw BridgeException.BadField("lines.source_line_id",
                    plan.Red ? "只能新增本退货单来源蓝字发货单的行"
                        : (plan.RedInvoice ? "只能新增本红字销售发票来源退货单的行" : "只能新增本销售发票来源发货单的行"));
            }
        }

        static void CheckAddSourceState(Dictionary<string, object> found, Dictionary<string, object> selfHead)
        {
            string cus = CoRows.Col(selfHead, "cus");
            if (!string.Equals(CoRows.Col(found, "cus"), cus, StringComparison.OrdinalIgnoreCase))
            {
                throw BridgeException.BadField("lines.source_line_id", "来源单据的客户与本单不同");
            }
            if (CoRows.Col(found, "verifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "来源单据未审核");
            }
            if (CoRows.Col(found, "closer").Length > 0 || CoRows.Col(found, "lcloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "来源单据已关闭");
            }
        }

        static void CheckAddSourceGroup(SaleEditPlan plan, Dictionary<string, object> found, Dictionary<string, object> selfHead)
        {
            if (!string.Equals(CoRows.Col(found, "bus"), CoRows.Col(selfHead, "bus"), StringComparison.OrdinalIgnoreCase))
            {
                throw BridgeException.BadField("lines.source_line_id", "来源单据的业务类型与本单不同");
            }
            if (!string.Equals(CoRows.Col(found, "exch"), CoRows.Col(selfHead, "exch"), StringComparison.OrdinalIgnoreCase)
                || Math.Abs(PuInv.Num(CoRows.Col(found, "rate")) - PuInv.Num(CoRows.Col(selfHead, "rate"))) > 0.000001m)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源单据的币种或汇率与本单不同");
            }
            if (Math.Abs(PuInv.Num(CoRows.Col(found, "tax")) - PuInv.Num(CoRows.Col(selfHead, "tax"))) > 0.000001m)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源单据的税率与本单不同");
            }
            if (plan.Invoice && CoRows.FlagOf(selfHead, "credit") && CoRows.FlagOf(found, "credit"))
            {
                throw new BridgeException(409, "state_mismatch", "重复立账：来源发货单已立账，不能加入已立账的销售发票");
            }
        }

        static void AddOneLine(WorkContext ctx, object co, object[] doms, SaleEditPlan plan, SaleEditRow row, int rowNo)
        {
            List<string> schema = DomRows.Schema(doms[1]);
            if (plan.Invoice)
            {
                SaleGen.EditAddInvoiceLine(ctx, co, doms, plan, row, rowNo);
                FinishAddDocId(doms[1], schema, "sbvid", plan.Id, row);
                return;
            }
            if (plan.Red)
            {
                SaleGen.EditAddReturnLine(ctx, co, doms, row, rowNo);
                FinishAddDocId(doms[1], schema, "dlid", plan.Id, row);
                return;
            }
            SaleGen.EditAddLine(ctx, co, doms, row, rowNo);
            FinishAddDocId(doms[1], schema, "dlid", plan.Id, row);
        }

        static void FinishAddDocId(object body, List<string> schema, string fk, int id, SaleEditRow row)
        {
            List<object> rows = DomRows.RowsOf(body);
            object node = rows[rows.Count - 1];
            SetIf(body, node, schema, fk, id.ToString(CultureInfo.InvariantCulture));
            CaptureExpect(node, row);
        }

        internal static int FindNewByPlan(SaleEditPlan plan, List<Dictionary<string, object>> now, HashSet<int> taken, SaleEditRow add)
        {
            string col = plan.Invoice ? "dl" : (plan.Red ? "orig" : "so");
            int wantSrc = plan.Invoice || plan.Red ? add.Src : add.SoLine;
            for (int i = 0; i < now.Count; i++)
            {
                int id = CoRows.AsId(CoRows.Col(now[i], "id"));
                if (taken.Contains(id) || CoRows.AsId(CoRows.Col(now[i], col)) != wantSrc)
                {
                    continue;
                }
                if (StockUnits.QtySame(PuInv.Num(CoRows.Col(now[i], "q")), add.New))
                {
                    return id;
                }
            }
            return 0;
        }
    }

    internal static partial class SaleGen
    {
        // 退货单修改新增行：复用 SaleReturnLine 唯一属主（GetNegaVouchData 红字行 + PrepareReturnRow + PinReturnLink）。
        internal static void EditAddReturnLine(WorkContext ctx, object co, object[] doms, SaleEditRow row, int rowNo)
        {
            int at = AppendNegaReturnRow(ctx, co, doms, row.OrigDocId, row.Src);
            List<string> schema = DomRows.Schema(doms[1]);
            PrepareReturnRow(ctx, co, doms, At(doms[1], at), Math.Abs(row.New), schema);
            FinishAddReturn(co, doms, at, row, rowNo, schema);
        }

        static void FinishAddReturn(object co, object[] doms, int at, SaleEditRow row, int rowNo, List<string> schema)
        {
            object node = At(doms[1], at);
            ApplyAddFields(doms[1], node, row.Fields, schema);
            if (SaleEditMore.HasAnyPrice(row.Fields))
            {
                SaleEditMore.RunPriceChecks(co, doms, node, row.Fields, schema);
                node = At(doms[1], at);
            }
            string wh = "";
            if (row.Fields == null || !row.Fields.TryGetValue("cwhcode", out wh) || wh.Trim().Length == 0)
            {
                wh = row.Wh ?? "";
            }
            if (wh.Length > 0)
            {
                DomRows.Set(doms[1], node, "cwhcode", wh, schema);
            }
            RetLinkPin pin = new RetLinkPin();
            pin.OrigLineId = row.Src;
            pin.OrigCode = row.OrigCode;
            pin.SoLine = row.SoLine;
            pin.SoCode = row.SoCode;
            pin.SoRow = row.OrderRow;
            pin.RowNo = rowNo;
            PinReturnLink(doms[1], node, pin, schema);
        }

        // 销售发票（蓝字 / 参照退货单红字）修改新增行：复用 SaleGenInv 唯一属主（BuildInvRefLine 含单据画像跳过列 + PinInvLine 含 SaleOutLink）。
        internal static void EditAddInvoiceLine(WorkContext ctx, object co, object[] doms, SaleEditPlan plan, SaleEditRow row, int rowNo)
        {
            InvLinePin spec = new InvLinePin();
            spec.SrcLineId = row.Src;
            spec.DlCode = row.OrigCode;
            spec.RowNo = rowNo;
            spec.SignedQty = row.New;
            spec.UseParity = !plan.RedInvoice;
            int at = BuildInvRefLine(ctx, co, doms, spec, "参照视图没有该来源行");
            object node = At(doms[1], at);
            List<string> schema = DomRows.Schema(doms[1]);
            ApplyAddFields(doms[1], node, row.Fields, schema);
            if (SaleEditMore.HasAnyPrice(row.Fields))
            {
                SaleEditMore.RunPriceChecks(co, doms, node, row.Fields, schema);
                node = At(doms[1], at);
            }
            OutLink link = PinInvLine(ctx, doms[1], node, spec);
            row.OutLink = link;
            plan.AddSrcLines.Add(row.Src);
            if (link != null)
            {
                plan.AddOuts.Add(link);
            }
        }

        static void ApplyAddFields(object body, object node, Dictionary<string, string> fields, List<string> schema)
        {
            if (fields == null)
            {
                return;
            }
            foreach (KeyValuePair<string, string> pair in fields)
            {
                if (SaleEditMore.IsPriceKey(pair.Key))
                {
                    continue;
                }
                DomRows.Set(body, node, pair.Key, pair.Value, schema);
            }
        }
    }
}
