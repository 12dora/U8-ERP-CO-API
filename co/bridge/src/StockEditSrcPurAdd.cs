using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 有来源的采购入库单（采购订单、采购到货单、采购退货单的红字）修改时新增参照来源的行（规则表和公共步骤见 StockEditSrcAdd）。
    // source_line_id 是采购订单行（PO_Podetails.ID）或到货单、退货单行（PU_ArrivalVouchs.Autoid），来源单据的核对见 StockEditSrcPurHead；
    // iquantity 必填大于 0，可带单价/税率覆盖（PuPriceOverride）、批号、生产与失效日期、保质期、货位、备注与自定义项 22–37。
    // 保质期存货：订单来源必须给生产、失效日期（保质期缺省取档案）；到货单、退货单来源见 StampArrShelf。
    // 新增行的汇率与缺省税率取目标采购入库单表头。
    internal static partial class StockEditSrc
    {
        static readonly string PurAddPoLineSql = "select d.ID, d.cInvCode, convert(varchar(40), isnull(d.iQuantity,0)) as iQuantity,"
            + " convert(varchar(40), isnull(d.iReceivedQTY,0)) as iReceivedQTY,"
            + " convert(varchar(40), d.iUnitPrice) as iUnitPrice, convert(varchar(40), d.iTaxPrice) as iTaxPrice,"
            + " convert(varchar(40), d.iPerTaxRate) as iPerTaxRate, convert(varchar(5), isnull(d.bTaxCost,0)) as bTaxCost,"
            + " d.cbCloser, " + StockUnits.SourceUnitCols("d") + ","
            + " convert(varchar(5), isnull(i.bPropertyCheck,0)) as PropCheck,"
            + " convert(varchar(5), isnull(i.bInvBatch,0)) as InvBatch,"
            + " convert(varchar(5), isnull(i.bInvQuality,0)) as InvQuality,"
            + " d.cFree1 as cfree1, d.cFree2 as cfree2, d.cFree3 as cfree3, d.cFree4 as cfree4, d.cFree5 as cfree5,"
            + " d.cFree6 as cfree6, d.cFree7 as cfree7, d.cFree8 as cfree8, d.cFree9 as cfree9, d.cFree10 as cfree10"
            + " from PO_Podetails d left join Inventory i on i.cInvCode=d.cInvCode where d.ID=? and d.POID=?";
        static readonly string PurAddArrLineSql = "select convert(varchar(20), s.Autoid) as LineId, s.cInvCode,"
            + " s.cbcloser as LineCloser, s.cBatch as SrcBatch,"
            + " convert(varchar(5), isnull(s.bGsp,0)) as bGsp, convert(varchar(5), isnull(i.bPropertyCheck,0)) as PropCheck,"
            + " convert(varchar(5), isnull(i.bInvBatch,0)) as InvBatch,"
            + " convert(varchar(5), isnull(i.bInvQuality,0)) as InvQuality,"
            + " " + StockUnits.SourceUnitCols("s") + ","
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

        static readonly string[] PurAddShelf = new string[] { "dmadedate", "dvdate", "imassdate", "cmassunit" };

        // 新增行另收的保质期字段。
        // 新增行可带的批次日期键：采购入库按入库方向收，材料出库只用来指明结存里的哪一组。
        static bool AddShelfKey(VoucherKind kind, string low)
        {
            return (kind.Name == "purchase_in" && Array.IndexOf(PurAddShelf, low) >= 0)
                || (kind.Name == "material_out" && StockLotDates.StatedKey(low));
        }

        // 请求给的批次日期写进行，没给的保质期、单位取存货档案。
        static void StampPurShelf(LineRun run, object row, Dictionary<string, object> line)
        {
            CopyCols(run.Dom, row, line, PurAddShelf, run.Schema);
            StockDom.PurShelfDefaults(run.Conn, run.Dom, row, run.Schema);
        }

        static void AddFromPo(LineRun run, List<object> rows, Dictionary<string, object> line, decimal qty)
        {
            int poLineId = SourceLineOf(line);
            StockPurIn.CheckPrices(line);
            Dictionary<string, object> po = MatchPoHead(run, rows, poLineId);
            int poid = CoRows.AsId(CoRows.Col(po, "POID"));
            Dictionary<string, object> src = Rows.One(run.Conn, PurAddPoLineSql, new object[] { poLineId, poid });
            if (src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源采购订单行不存在");
            }
            if (CoRows.Col(src, "cbCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "来源采购订单行已关闭");
            }
            if (CoRows.Col(src, "PropCheck") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "该存货需来料检验，不能直接入库");
            }
            StockInvSwap.CheckLot(ErrorInv(run, "purchase_order", poid, src), CoRows.Col(src, "InvBatch") == "1",
                CoRows.Col(src, "InvQuality") == "1", line, true);
            object row = CloneAddRow(run, rows[0]);
            try
            {
                StampPoAdd(run, MakeArg(row, po, src, line, poLineId, qty));
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
            run.Adds.Add(new SrcNewLine(qty).To("iPOsID", poLineId));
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
            StampExtras(run, arg.Row, arg.Line, "");
            StampPurShelf(run, arg.Row, arg.Line);
            FinishAdd(run, arg.Row, arg.Src);
        }

        static void AddFromArr(LineRun run, List<object> rows, Dictionary<string, object> line, decimal qty)
        {
            AddArrLine(run, rows, line, qty);
        }

        // 参照采购退货单的红字：请求数量为正，写成负数；退货行的数量和剩余都是负数。
        static void AddFromRet(LineRun run, List<object> rows, Dictionary<string, object> line, decimal qty)
        {
            AddArrLine(run, rows, line, -qty);
        }

        // 到货单行、退货单行同表（PU_ArrivalVouchs）；qty 带符号，负数是参照退货单。
        static void AddArrLine(LineRun run, List<object> rows, Dictionary<string, object> line, decimal qty)
        {
            int arrLineId = SourceLineOf(line);
            StockPurIn.CheckPrices(line);
            Dictionary<string, object> arr = MatchArrHead(run, rows, arrLineId);
            int arrId = CoRows.AsId(CoRows.Col(arr, "ArrId"));
            Dictionary<string, object> src = Rows.One(run.Conn, PurAddArrLineSql, new object[] { arrLineId, arrId });
            RequireArrLine(src, qty < 0m);
            string lot = CoRows.Col(line, "cbatch");
            string named = ErrorInv(run, qty < 0m ? "purchase_return" : "arrival", arrId, src);
            StockInvSwap.CheckBatch(named, CoRows.Col(src, "InvBatch") == "1",
                CoRows.Col(src, "InvQuality") == "1", lot.Length > 0 ? lot : CoRows.Col(src, "SrcBatch"));
            object row = CloneAddRow(run, rows[0]);
            try
            {
                PurAddArg arg = MakeArg(row, arr, src, line, arrLineId, qty);
                arg.Hidden = named.Length == 0;
                StampArrAdd(run, arg);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
            run.Adds.Add(new SrcNewLine(qty).To("iArrsId", arrLineId).To("iPOsID", CoRows.AsId(CoRows.Col(src, "PoLine"))));
        }

        // 报错里用的来源行存货编码。操作员读不了来源单据时为空串（StockInvSwap.NameOf）：正式写入不因此拒绝，报错不带来源的内容。
        static string ErrorInv(LineRun run, string kindName, int id, Dictionary<string, object> src)
        {
            bool seen = PermRead.CanRead(run.Conn, PermCheck.Of(run.Ctx), Kinds.Find(kindName), id);
            return seen ? CoRows.Col(src, "cInvCode") : "";
        }

        // 退货单行退的是已到货的货，不按来料检验拒绝（同生单）。剩余数量按本单全部改动合计，在事务里核对（SrcGuard.CheckCaps）。
        internal static void RequireArrLine(Dictionary<string, object> src, bool red)
        {
            string name = red ? "采购退货单" : "到货单";
            if (src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源" + name + "行不存在");
            }
            if (CoRows.Col(src, "LineCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", name + "行已关闭");
            }
            if (!red && (CoRows.Col(src, "bGsp") == "1" || CoRows.Col(src, "PropCheck") == "1"))
            {
                throw new BridgeException(409, "state_mismatch", "到货单的存货需要来料检验，请先报检、检验后参照检验单入库");
            }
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
            CopyCols(dom, arg.Row, arg.Src, PurAddFreeCols, schema);
            StampPurAmounts(run, arg);
            StampExtras(run, arg.Row, arg.Line, CoRows.Col(arg.Src, "SrcBatch"));
            StampArrShelf(run, arg);
            FinishAdd(run, arg.Row, arg.Src);
        }

        // 保质期各列：到货单来源沿用来源行，请求给了用请求的。退货单来源是出库方向，按结存带日期（StockLotDates）：
        // 请求给的日期用来在结存里挑，没给时来源行的日期只作优先。
        static void StampArrShelf(LineRun run, PurAddArg arg)
        {
            if (arg.Qty > 0m)
            {
                CopyCols(run.Dom, arg.Row, arg.Src, PurAddArrCopy, run.Schema);
                StampPurShelf(run, arg.Row, arg.Line);
                return;
            }
            bool stated = CoRows.Col(arg.Line, "dmadedate").Length > 0 || CoRows.Col(arg.Line, "dvdate").Length > 0;
            string[] kept = Array.FindAll(PurAddArrCopy, delegate(string name)
            {
                return !StockLotDates.LotDate(name) || (!stated && StockLotDates.SameLot(CoRows.Col(arg.Src, "SrcBatch"), CoRows.Col(arg.Line, "cbatch")));
            });
            CopyCols(run.Dom, arg.Row, arg.Src, kept, run.Schema);
            CopyCols(run.Dom, arg.Row, arg.Line, PurAddShelf, run.Schema);
            StockLotDates.AddedRed(run.Conn, run.Dom, arg.Row, DomRows.Get(run.HeadRow, "cWhCode").Trim(),
                stated ? LotFill.Stated : LotFill.Carried, arg.Hidden);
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
            // 来源单据操作员读不了：报错不带来源行的存货、批号。
            public bool Hidden;
        }
    }
}
