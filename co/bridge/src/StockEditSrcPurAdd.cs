using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 有来源的采购入库单（采购订单、采购到货单）修改时新增参照来源的行（op=add）。
    // source_line_id 接受本单已有行引用的任一张采购订单行（PO_Podetails.ID）或到货单行（PU_ArrivalVouchs.Autoid）；
    // iquantity 必填大于 0，可带单价/税率覆盖（PuPriceOverride）、批号、货位、备注与自定义项 22–37。
    // 新增行的汇率与缺省税率取目标采购入库单表头。
    internal static partial class StockEditSrc
    {
        const string PurAddPoOfLineSql = "select convert(varchar(20), d.POID) as POID, p.cPOID"
            + " from PO_Podetails d join PO_Pomain p on p.POID=d.POID where d.ID=?";
        const string PurAddPoByCodeSql = "select convert(varchar(20), POID) as POID, cPOID from PO_Pomain where cPOID=?";
        const string PurAddPoLineSql = "select d.ID, d.cInvCode, convert(varchar(40), isnull(d.iQuantity,0)) as iQuantity,"
            + " convert(varchar(40), isnull(d.iReceivedQTY,0)) as iReceivedQTY,"
            + " convert(varchar(40), d.iUnitPrice) as iUnitPrice, convert(varchar(40), d.iTaxPrice) as iTaxPrice,"
            + " convert(varchar(40), d.iPerTaxRate) as iPerTaxRate, convert(varchar(5), isnull(d.bTaxCost,0)) as bTaxCost,"
            + " d.cbCloser, convert(varchar(5), isnull(i.bPropertyCheck,0)) as PropCheck,"
            + " convert(varchar(5), isnull(i.bInvBatch,0)) as InvBatch,"
            + " convert(varchar(5), isnull(i.bInvQuality,0)) as InvQuality,"
            + " d.cFree1 as cfree1, d.cFree2 as cfree2, d.cFree3 as cfree3, d.cFree4 as cfree4, d.cFree5 as cfree5,"
            + " d.cFree6 as cfree6, d.cFree7 as cfree7, d.cFree8 as cfree8, d.cFree9 as cfree9, d.cFree10 as cfree10"
            + " from PO_Podetails d left join Inventory i on i.cInvCode=d.cInvCode where d.ID=? and d.POID=?";
        const string PurAddArrOfLineSql = "select convert(varchar(20), h.ID) as ArrId, h.cCode as ArrCode,"
            + " convert(varchar(10), h.dDate, 23) as ArrDate from PU_ArrivalVouchs s join PU_ArrivalVouch h on h.ID=s.ID where s.Autoid=?";
        const string PurAddArrLineSql = "select convert(varchar(20), s.Autoid) as LineId, s.cInvCode,"
            + " convert(varchar(40), isnull(s.iQuantity,0) - isnull(s.fRefuseQuantity,0) - isnull(s.fValidInQuan,0) - isnull(s.fInValidInQuan,0)) as SrcLeft,"
            + " s.cbcloser as LineCloser, s.cBatch as SrcBatch,"
            + " convert(varchar(5), isnull(s.bGsp,0)) as bGsp, convert(varchar(5), isnull(i.bPropertyCheck,0)) as PropCheck,"
            + " convert(varchar(5), isnull(i.bInvBatch,0)) as InvBatch,"
            + " convert(varchar(5), isnull(i.bInvQuality,0)) as InvQuality,"
            + " convert(varchar(5), isnull(s.bTaxCost,0)) as bTaxCost, convert(varchar(40), s.iOriTaxCost) as iTaxPrice,"
            + " convert(varchar(40), s.iOriCost) as iUnitPrice, convert(varchar(40), s.iTaxRate) as iPerTaxRate,"
            + " convert(varchar(20), s.iPOsID) as PoLine, p.cPOID,"
            + " convert(varchar(10), s.dPDate, 23) as dmadedate, convert(varchar(10), s.dVDate, 23) as dvdate,"
            + " convert(varchar(20), s.imassdate) as imassdate, convert(varchar(20), s.cmassunit) as cmassunit,"
            + " s.cExpirationdate as cexpirationdate, convert(varchar(10), s.dExpirationdate, 23) as dexpirationdate,"
            + " convert(varchar(20), s.iExpiratDateCalcu) as iexpiratdatecalcu,"
            + " s.cFree1 as cfree1, s.cFree2 as cfree2, s.cFree3 as cfree3, s.cFree4 as cfree4, s.cFree5 as cfree5,"
            + " s.cFree6 as cfree6, s.cFree7 as cfree7, s.cFree8 as cfree8, s.cFree9 as cfree9, s.cFree10 as cfree10"
            + " from PU_ArrivalVouchs s left join Inventory i on i.cInvCode=s.cInvCode"
            + " left join PO_Podetails d on d.ID=s.iPOsID left join PO_Pomain p on p.POID=d.POID"
            + " where s.Autoid=? and s.ID=?";
        static readonly string[] PurAddFreeCols = new string[]
        {
            "cfree1", "cfree2", "cfree3", "cfree4", "cfree5", "cfree6", "cfree7", "cfree8", "cfree9", "cfree10"
        };
        static readonly string[] PurAddArrCopy = new string[]
        {
            "dmadedate", "dvdate", "imassdate", "cmassunit", "cexpirationdate", "dexpirationdate", "iexpiratdatecalcu"
        };

        sealed class SrcAddPlan
        {
            public string LinkCol;
            public int SourceLineId;
            public int PoLineId;
            public decimal Qty;
        }

        static bool CanAddPurLine(EditReq req)
        {
            return req.Kind != null && req.Kind.Name == "purchase_in"
                && (req.Source == "采购订单" || req.Source == "采购到货单");
        }

        static void AddPurLine(LineRun run, List<object> rows, Dictionary<string, object> line, HashSet<int> seenAdd)
        {
            if (!CanAddPurLine(run.Req))
            {
                throw BridgeException.BadField("lines.op", "该单据类型修改不能新增行");
            }
            if (rows.Count == 0)
            {
                throw new BridgeException(400, "bad_request", "没有可复制的明细行");
            }
            CheckPurAddKeys(line);
            StockPurIn.CheckPrices(line);
            int srcLineId = CoRows.AsId(Raw(line, "source_line_id"));
            if (srcLineId <= 0)
            {
                throw BridgeException.BadField("lines.source_line_id", "新增行必须指定 source_line_id");
            }
            if (!seenAdd.Add(srcLineId))
            {
                throw BridgeException.BadField("lines.source_line_id", "来源明细重复");
            }
            decimal qty;
            if (!StockUnits.Dec(Values.Text(Raw(line, "iquantity")).Trim(), out qty) || qty <= 0m)
            {
                throw BridgeException.BadField("lines.iquantity", "数量必须大于 0");
            }
            string wh = DomRows.Get(run.HeadRow, "cWhCode").Trim();
            bool pos = wh.Length > 0 && StockPurInPos.WhPos(run.Conn, wh);
            StockPurInPos.CheckLine(run.Conn, wh, pos, line, true);
            if (run.Req.Source == "采购订单")
            {
                AddFromPo(run, rows, line, srcLineId, qty);
                return;
            }
            AddFromArr(run, rows, line, srcLineId, qty);
        }

        static void CheckPurAddKeys(Dictionary<string, object> line)
        {
            foreach (KeyValuePair<string, object> kv in line)
            {
                string low = kv.Key == null ? "" : kv.Key.Trim().ToLowerInvariant();
                if (low == "op" || low == "source_line_id" || low == "cbatch" || low == "cposition"
                    || SrcField(Kinds.Find("purchase_in"), false, low))
                {
                    continue;
                }
                throw BridgeException.BadField(FieldPath.Join("lines", kv.Key), "不能设置字段 " + kv.Key)
                    .WithHint(FieldPath.WritableHint);
            }
        }

        static void AddFromPo(LineRun run, List<object> rows, Dictionary<string, object> line, int poLineId, decimal qty)
        {
            Dictionary<string, object> po = MatchPoHead(run, rows, poLineId);
            int poid = CoRows.AsId(CoRows.Col(po, "POID"));
            Dictionary<string, object> src = Rows.One(run.Conn, PurAddPoLineSql, new object[] { poLineId, poid });
            if (src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在或不属于本单来源采购订单");
            }
            if (CoRows.Col(src, "cbCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "来源采购订单行已关闭");
            }
            if (CoRows.Col(src, "PropCheck") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "该存货需来料检验，不能直接入库");
            }
            CheckAddBatch(src, CoRows.Col(line, "cbatch"), true);
            object row = ClonePurRow(run, rows[0]);
            try
            {
                StampPoAdd(run, MakeArg(row, po, src, line, poLineId, qty));
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
            SrcAddPlan plan = new SrcAddPlan();
            plan.LinkCol = "iPOsID";
            plan.SourceLineId = poLineId;
            plan.Qty = qty;
            run.Adds.Add(plan);
        }

        static Dictionary<string, object> MatchPoHead(LineRun run, List<object> rows, int poLineId)
        {
            HashSet<int> refs = CollectPoRefs(run, rows);
            if (refs.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "无法确定本单来源采购订单");
            }
            Dictionary<string, object> po = Rows.One(run.Conn, PurAddPoOfLineSql, new object[] { poLineId });
            int poid = po == null ? 0 : CoRows.AsId(CoRows.Col(po, "POID"));
            if (poid <= 0 || !refs.Contains(poid))
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在或不属于本单来源采购订单");
            }
            return po;
        }

        static HashSet<int> CollectPoRefs(LineRun run, List<object> rows)
        {
            HashSet<int> refs = new HashSet<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                int id = CoRows.AsId(DomRows.Get(rows[i], "iPOsID"));
                if (id <= 0)
                {
                    continue;
                }
                Dictionary<string, object> found = Rows.One(run.Conn, PurAddPoOfLineSql, new object[] { id });
                int poid = found == null ? 0 : CoRows.AsId(CoRows.Col(found, "POID"));
                if (poid > 0)
                {
                    refs.Add(poid);
                }
            }
            string code = DomRows.Get(run.HeadRow, "cOrderCode").Trim();
            if (code.Length > 0)
            {
                Dictionary<string, object> byCode = Rows.One(run.Conn, PurAddPoByCodeSql, new object[] { code });
                int poid = byCode == null ? 0 : CoRows.AsId(CoRows.Col(byCode, "POID"));
                if (poid > 0)
                {
                    refs.Add(poid);
                }
            }
            return refs;
        }

        static void CheckAddBatch(Dictionary<string, object> src, string effectiveBatch, bool refuseQuality)
        {
            string inv = CoRows.Col(src, "cInvCode");
            bool batch = CoRows.Col(src, "InvBatch") == "1";
            bool quality = CoRows.Col(src, "InvQuality") == "1";
            if (refuseQuality && quality)
            {
                throw new BridgeException(409, "state_mismatch", "存货 " + inv + " 启用保质期管理，订单来源采购入库修改新增行暂不支持");
            }
            StockInvSwap.CheckBatch(inv, batch, quality, effectiveBatch);
        }

        static void StampPoAdd(LineRun run, PurAddArg arg)
        {
            List<string> schema = run.Schema;
            object dom = run.Dom;
            string qtyText = arg.Qty.ToString("0.######", CultureInfo.InvariantCulture);
            StockDom.SetCell(dom, arg.Row, "cInvCode", CoRows.Col(arg.Src, "cInvCode"), schema);
            StockDom.SetCell(dom, arg.Row, "iQuantity", qtyText, schema);
            StockDom.SetCell(dom, arg.Row, "iNQuantity", qtyText, schema);
            StockDom.SetCell(dom, arg.Row, "iPOsID", arg.LineId.ToString(CultureInfo.InvariantCulture), schema);
            StockDom.SetCell(dom, arg.Row, "cPOID", CoRows.Col(arg.Head, "cPOID"), schema);
            CopyCols(dom, arg.Row, arg.Src, PurAddFreeCols, schema);
            StampPurAmounts(run, arg);
            StampPurExtras(run, arg.Row, arg.Line, "");
            FinishPurAdd(run, arg.Row);
        }

        static void AddFromArr(LineRun run, List<object> rows, Dictionary<string, object> line, int arrLineId, decimal qty)
        {
            Dictionary<string, object> arr = MatchArrHead(run, rows, arrLineId);
            int arrId = CoRows.AsId(CoRows.Col(arr, "ArrId"));
            Dictionary<string, object> src = Rows.One(run.Conn, PurAddArrLineSql, new object[] { arrLineId, arrId });
            if (src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在或不属于本单来源到货单");
            }
            if (CoRows.Col(src, "LineCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "到货单行已关闭");
            }
            if (CoRows.Col(src, "bGsp") == "1" || CoRows.Col(src, "PropCheck") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "到货单的存货需要来料检验，请先报检、检验后参照检验单入库");
            }
            string lot = CoRows.Col(line, "cbatch");
            CheckAddBatch(src, lot.Length > 0 ? lot : CoRows.Col(src, "SrcBatch"), false);
            if (qty > Dec(CoRows.Col(src, "SrcLeft")))
            {
                throw new BridgeException(409, "state_mismatch", "超过可生单数量");
            }
            object row = ClonePurRow(run, rows[0]);
            try
            {
                StampArrAdd(run, MakeArg(row, arr, src, line, arrLineId, qty));
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
            SrcAddPlan plan = new SrcAddPlan();
            plan.LinkCol = "iArrsId";
            plan.SourceLineId = arrLineId;
            plan.PoLineId = CoRows.AsId(CoRows.Col(src, "PoLine"));
            plan.Qty = qty;
            run.Adds.Add(plan);
        }

        static Dictionary<string, object> MatchArrHead(LineRun run, List<object> rows, int arrLineId)
        {
            HashSet<int> refs = CollectArrRefs(run, rows);
            if (refs.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "无法确定本单来源到货单");
            }
            Dictionary<string, object> arr = Rows.One(run.Conn, PurAddArrOfLineSql, new object[] { arrLineId });
            int arrId = arr == null ? 0 : CoRows.AsId(CoRows.Col(arr, "ArrId"));
            if (arrId <= 0 || !refs.Contains(arrId))
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在或不属于本单来源到货单");
            }
            return arr;
        }

        static HashSet<int> CollectArrRefs(LineRun run, List<object> rows)
        {
            HashSet<int> refs = new HashSet<int>();
            int headArrId = CoRows.AsId(DomRows.Get(run.HeadRow, "iPurArriveId"));
            if (headArrId > 0)
            {
                refs.Add(headArrId);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                int id = CoRows.AsId(DomRows.Get(rows[i], "iArrsId"));
                if (id <= 0)
                {
                    continue;
                }
                Dictionary<string, object> found = Rows.One(run.Conn, PurAddArrOfLineSql, new object[] { id });
                int arrId = found == null ? 0 : CoRows.AsId(CoRows.Col(found, "ArrId"));
                if (arrId > 0)
                {
                    refs.Add(arrId);
                }
            }
            return refs;
        }

        static void StampArrAdd(LineRun run, PurAddArg arg)
        {
            List<string> schema = run.Schema;
            object dom = run.Dom;
            string qtyText = arg.Qty.ToString("0.######", CultureInfo.InvariantCulture);
            StockDom.SetCell(dom, arg.Row, "cInvCode", CoRows.Col(arg.Src, "cInvCode"), schema);
            StockDom.SetCell(dom, arg.Row, "iQuantity", qtyText, schema);
            StockDom.SetCell(dom, arg.Row, "iNQuantity", qtyText, schema);
            StockDom.SetCell(dom, arg.Row, "iArrsId", arg.LineId.ToString(CultureInfo.InvariantCulture), schema);
            StockDom.SetCell(dom, arg.Row, "cBarvCode", CoRows.Col(arg.Head, "ArrCode"), schema);
            SetNonEmpty(dom, arg.Row, "dBarvDate", CoRows.Col(arg.Head, "ArrDate"), schema);
            SetNonEmpty(dom, arg.Row, "iPOsID", CoRows.Col(arg.Src, "PoLine"), schema);
            SetNonEmpty(dom, arg.Row, "cPOID", CoRows.Col(arg.Src, "cPOID"), schema);
            CopyCols(dom, arg.Row, arg.Src, PurAddArrCopy, schema);
            CopyCols(dom, arg.Row, arg.Src, PurAddFreeCols, schema);
            StampPurAmounts(run, arg);
            StampPurExtras(run, arg.Row, arg.Line, CoRows.Col(arg.Src, "SrcBatch"));
            FinishPurAdd(run, arg.Row);
        }

        static void CopyCols(object dom, object row, Dictionary<string, object> src, string[] cols, List<string> schema)
        {
            for (int i = 0; i < cols.Length; i++)
            {
                SetNonEmpty(dom, row, cols[i], CoRows.Col(src, cols[i]), schema);
            }
        }

        // 新增行汇率与缺省税率取目标采购入库单表头。
        static void StampPurAmounts(LineRun run, PurAddArg arg)
        {
            decimal exch = Dec(DomRows.Get(run.HeadRow, "iExchRate"));
            if (exch <= 0m)
            {
                exch = 1m;
            }
            CurrencyCalc fx = CurrencyCalc.Of(run.Conn, DomRows.Get(run.HeadRow, "cExch_Name"), exch);
            string headRate = DomRows.Get(run.HeadRow, "iTaxRate").Trim();
            Dictionary<string, object> priced = PuPriceOverride.Apply(arg.Src, arg.Line, fx, true);
            Dictionary<string, string> amt = StockGen.Amounts(priced, arg.Qty, fx, headRate);
            foreach (KeyValuePair<string, string> kv in amt)
            {
                StockDom.SetCell(run.Dom, arg.Row, kv.Key, kv.Value, run.Schema);
            }
            if (StockPurIn.Given(arg.Line, "iprice"))
            {
                StockDom.SetCell(run.Dom, arg.Row, "iPrice", CoRows.Col(arg.Line, "iprice"), run.Schema);
                StockDom.PurTouch(run.Conn, run.Dom, arg.Row, arg.Line, run.Schema);
            }
        }

        static PurAddArg MakeArg(object row, Dictionary<string, object> head, Dictionary<string, object> src,
            Dictionary<string, object> line, int lineId, decimal qty)
        {
            PurAddArg arg = new PurAddArg();
            arg.Row = row;
            arg.Head = head;
            arg.Src = src;
            arg.Line = line;
            arg.LineId = lineId;
            arg.Qty = qty;
            return arg;
        }

        sealed class PurAddArg
        {
            public object Row;
            public Dictionary<string, object> Head;
            public Dictionary<string, object> Src;
            public Dictionary<string, object> Line;
            public int LineId;
            public decimal Qty;
        }

        static void StampPurExtras(LineRun run, object row, Dictionary<string, object> line, string fallbackBatch)
        {
            string batch = CoRows.Col(line, "cbatch");
            SetNonEmpty(run.Dom, row, "cBatch", batch.Length > 0 ? batch : fallbackBatch, run.Schema);
            SetNonEmpty(run.Dom, row, "cPosition", CoRows.Col(line, "cposition"), run.Schema);
            SetNonEmpty(run.Dom, row, "cbMemo", CoRows.Col(line, "cbmemo"), run.Schema);
            for (int n = 22; n <= 37; n++)
            {
                string key = "cdefine" + n.ToString(CultureInfo.InvariantCulture);
                if (Sent(line, key))
                {
                    StockDom.SetCell(run.Dom, row, Canonical(run.Schema, key) ?? key, CellOf(key, Raw(line, key), "lines"), run.Schema);
                }
            }
        }

        static void FinishPurAdd(LineRun run, object row)
        {
            StockUnits.UnitJob job = new StockUnits.UnitJob();
            job.QtyName = "iQuantity";
            job.NumName = "iNum";
            job.Force = true;
            job.Schema = run.Schema;
            StockUnits.ApplyDom(run.Conn, run.Dom, row, job);
        }

        static object ClonePurRow(LineRun run, object seed)
        {
            object parent = null;
            object copy = null;
            try
            {
                parent = ComUtil.Get(seed, "parentNode");
                if (parent == null || parent is DBNull)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                copy = ComUtil.Call(seed, "cloneNode", new object[] { true });
                if (copy == null || copy is DBNull)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                ComUtil.Call(parent, "appendChild", new object[] { copy });
            }
            finally
            {
                ComUtil.Final(copy);
                ComUtil.ReleaseOne(parent);
            }
            List<object> all = DomRows.RowsOf(run.Dom);
            if (all.Count == 0)
            {
                throw new BridgeException(500, "internal", "模板没有行");
            }
            object added = all[all.Count - 1];
            all[all.Count - 1] = null;
            Release(all);
            StripAddedRow(added);
            run.NextRow = run.NextRow + 1;
            StockDom.SetCell(run.Dom, added, "id", run.Req.Id.ToString(CultureInfo.InvariantCulture), run.Schema);
            StockDom.SetCell(run.Dom, added, "autoid", "", run.Schema);
            StockDom.SetCell(run.Dom, added, "bcosting", "1", run.Schema);
            StockDom.SetCell(run.Dom, added, "irowno", run.NextRow.ToString(CultureInfo.InvariantCulture), run.Schema);
            StockDom.SetCell(run.Dom, added, "editprop", "A", run.Schema);
            return added;
        }

        static void StripAddedRow(object row)
        {
            object attrs = null;
            try
            {
                attrs = ComUtil.Get(row, "attributes");
                if (attrs == null)
                {
                    return;
                }
                int n = Convert.ToInt32(ComUtil.Get(attrs, "length"));
                List<string> drop = new List<string>();
                for (int i = 0; i < n; i++)
                {
                    object attr = ComUtil.Call(attrs, "item", new object[] { i });
                    try
                    {
                        drop.Add(Values.Text(ComUtil.Get(attr, "nodeName")));
                    }
                    finally
                    {
                        ComUtil.ReleaseOne(attr);
                    }
                }
                for (int i = 0; i < drop.Count; i++)
                {
                    ComUtil.Call(row, "removeAttribute", new object[] { drop[i] });
                }
            }
            finally
            {
                ComUtil.ReleaseOne(attrs);
            }
        }

        static void SetNonEmpty(object dom, object row, string name, string value, List<string> schema)
        {
            if (value != null && value.Length > 0)
            {
                StockDom.SetCell(dom, row, name, value, schema);
            }
        }
    }
}
