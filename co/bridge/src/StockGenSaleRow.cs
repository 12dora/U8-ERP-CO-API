using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 按来源行组装销售出库单的表头、表体 DOM。存货、单位、项目、订单关联只取来源行，不收请求的；
    // 请求只决定数量、仓库、批号、货位和自定义项。各列与 MakeOutVouch 写的相同（u8-notes §8）。
    internal static partial class StockGen
    {
        const string OutHeadSrcSql = "select h.*, convert(varchar(10), h.cDefine4, 23) as D4, convert(varchar(10), h.cDefine6, 23) as D6,"
            + " t.cRdCode as TypeRd from DispatchList h left join SaleType t on t.cSTCode=h.cSTCode where h.DLID=?";
        const string OutHeadExtraSql = "select * from [DispatchList_extradefine] where [DLID]=?";
        static readonly string OutRowSrcSql = "select d.*, " + StockUnits.SourceUnitCols("d") + ","
            + " convert(varchar(40), convert(decimal(28,10), d.iInvExchRate)) as Rate, convert(varchar(10), d.dMDate, 23) as Made,"
            + " convert(varchar(10), d.dvDate, 23) as Valid, convert(varchar(10), d.dExpirationdate, 23) as Expire,"
            + " convert(varchar(19), d.cBatchProperty10, 126) as P10, convert(varchar(10), d.cDefine36, 23) as D36,"
            + " convert(varchar(10), d.cDefine37, 23) as D37, convert(varchar(20), s.iRowNo) as SoRow, s.cSOCode as SoCode"
            + " from DispatchLists d left join SO_SODetails s on s.iSOsID=d.iSOsID where d.DLID=?";
        const string OutSrcUftsSql = "select ltrim(rtrim(convert(varchar(40), convert(money, ufts), 2))) from DispatchList where DLID=?";
        // 出库单列 → 来源列；来源为空的不写。
        static readonly string[][] OutHeadCols = new string[][]
        {
            new string[] { "cbustype", "cBusType" }, new string[] { "cbuscode", "cDLCode" }, new string[] { "ccuscode", "cCusCode" },
            new string[] { "cdepcode", "cDepCode" }, new string[] { "cpersoncode", "cPersonCode" }, new string[] { "cstcode", "cSTCode" },
            new string[] { "cshipaddress", "cShipAddress" }, new string[] { "caddcode", "caddcode" },
            new string[] { "cinvoicecompany", "cinvoicecompany" }, new string[] { "cmemo", "cMemo" }
        };
        static readonly string[][] OutRowCols = new string[][]
        {
            new string[] { "cinvcode", "cInvCode" }, new string[] { "cassunit", "SrcUnit" }, new string[] { "iinvexchrate", "Rate" },
            new string[] { "citem_class", "cItem_class" }, new string[] { "citemcode", "cItemCode" },
            new string[] { "cname", "cItemName" }, new string[] { "citemcname", "cItem_CName" }, new string[] { "cbmemo", "cMemo" },
            new string[] { "cvmivencode", "cvmivencode" }
        };
        static readonly string[][] OutLotCols = new string[][]
        {
            new string[] { "cbatch", "cBatch" }, new string[] { "dmadedate", "Made" }, new string[] { "dvdate", "Valid" },
            new string[] { "imassdate", "iMassDate" }, new string[] { "cexpirationdate", "cExpirationdate" },
            new string[] { "dexpirationdate", "Expire" }, new string[] { "cbatchproperty10", "P10" }
        };
        static readonly string[] OutRowZero = new string[]
        {
            "iflag", "bvmiused", "blpusefree", "irsrowno", "ioritrackid", "gcsourceid"
        };
        static readonly string[] OutRowOne = new string[] { "bcosting", "bneedbill", "bsaleoutcreatebill", "biacreatebill" };

        // 来源单据的一次快照（事务内、锁定来源行之后读）。
        sealed class OutSource
        {
            public Dictionary<string, object> Head;
            public Dictionary<string, string> HeadExtra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<int, Dictionary<string, object>> Lines = new Dictionary<int, Dictionary<string, object>>();
            public OutExtraState Extra;

            public static OutSource Read(OutPart job)
            {
                object conn = job.Ctx.Conn;
                OutSource all = new OutSource();
                all.Head = Rows.One(conn, OutHeadSrcSql, new object[] { job.DlId });
                foreach (Dictionary<string, object> row in LineCap.QueryLines(conn, OutRowSrcSql, new object[] { job.DlId }))
                {
                    all.Lines[CoRows.AsId(CoRows.Col(row, "iDLsID"))] = row;
                }
                if (SaleExtraRead.Exists(conn, OutExtraHead) && SaleExtraRead.Exists(conn, "DispatchList_extradefine"))
                {
                    Dictionary<string, object> extra = Rows.One(conn, OutHeadExtraSql, new object[] { job.DlId });
                    Dictionary<string, string> skipped = new Dictionary<string, string>();
                    CopyExtras(extra ?? new Dictionary<string, object>(), ExtraCatalog(conn, "DispatchList_extradefine", "chdefine"),
                        ExtraCatalog(conn, OutExtraHead, "chdefine"), all.HeadExtra, skipped);
                    foreach (KeyValuePair<string, string> kv in skipped)
                    {
                        CoRows.Note(job.Ctx.Item, "销售出库表头扩展自定义项跳过 " + kv.Key + "：" + kv.Value);
                    }
                }
                all.Extra = BuildExtraState(job);
                return all;
            }
        }

        static void StampOutDoc(OutPart job, OutSource source, OutDoc doc)
        {
            object conn = job.Ctx.Conn;
            doc.Head = StockDomLoad.Blank(conn, job.Kind, true);
            doc.Body = StockDomLoad.Blank(conn, job.Kind, false);
            StampRow(doc.Head, OutHeadCells(job, source, doc.Wh));
            // U8 用 corufts 核对来源单据表头的 ufts。同一事务里前一张出库单已经改了它，所以每张单据重读。
            doc.SrcUfts = Values.Text(Rows.Scalar(conn, OutSrcUftsSql, new object[] { job.DlId })).Trim();
            for (int i = 0; i < doc.Specs.Count; i++)
            {
                StampOutRow(job, source, doc, i);
            }
            StockLotDates.Rows(conn, job.Kind, job.Sign < 0, doc.Head, doc.Body, delegate(object row)
            {
                OutSpec spec = doc.Specs[CoRows.AsId(DomRows.Get(row, "irowno")) - 1];
                return LotMode(spec, CoRows.Col(source.Lines[spec.Line], "cBatch"));
            });
        }

        static void StampRow(object dom, Dictionary<string, string> cells)
        {
            object row = DomRows.AddRow(dom);
            try
            {
                List<string> schema = DomRows.Schema(dom);
                foreach (KeyValuePair<string, string> kv in cells)
                {
                    PutKnown(dom, row, schema, kv.Key, kv.Value);
                }
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        // 视图里没有的列不写（不同版本、没有扩展表的账套）。
        static void PutKnown(object dom, object row, List<string> schema, string name, string value)
        {
            string col = MatchCol(schema, name);
            if (col != null)
            {
                Copy(dom, row, schema, col, value);
            }
        }

        static Dictionary<string, string> NewCells(Dictionary<string, object> src, string[][] cols)
        {
            Dictionary<string, string> cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            cells["editprop"] = "A";
            TakeCells(cells, src, cols);
            return cells;
        }

        static void TakeCells(Dictionary<string, string> cells, Dictionary<string, object> src, string[][] cols)
        {
            for (int i = 0; i < cols.Length; i++)
            {
                cells[cols[i][0]] = CoRows.Col(src, cols[i][1]);
            }
        }

        // 连续编号的列 from 到 to；日期型的自定义项取来源查询里转成 yyyy-MM-dd 的别名列（D4 之类）。
        static void TakeSpan(Dictionary<string, string> cells, Dictionary<string, object> src, string prefix, int from, int to)
        {
            for (int n = from; n <= to; n++)
            {
                string no = n.ToString(CultureInfo.InvariantCulture);
                bool date = prefix == "cDefine" && (n == 4 || n == 6 || n == 36 || n == 37);
                cells[prefix + no] = CoRows.Col(src, date ? "D" + no : prefix + no);
            }
        }

        // 表头：来源的值，再由请求表头覆盖。
        static Dictionary<string, string> OutHeadCells(OutPart job, OutSource source, string wh)
        {
            Dictionary<string, string> cells = NewCells(source.Head, OutHeadCols);
            TakeSpan(cells, source.Head, "cDefine", 1, 16);
            foreach (KeyValuePair<string, string> kv in source.HeadExtra)
            {
                cells[kv.Key] = kv.Value;
            }
            cells["cvouchtype"] = "32";
            cells["brdflag"] = "0";
            cells["vt_id"] = MetaFieldsVt.Stamp(job.Ctx.Conn, job.Kind);
            cells["csource"] = "发货单";
            cells["cdlcode"] = job.DlId.ToString(CultureInfo.InvariantCulture);
            cells["cwhcode"] = wh;
            cells["crdcode"] = Or(CoRows.Col(source.Head, "cRdCode"), CoRows.Col(source.Head, "TypeRd"));
            cells["ddate"] = OutDate(job);
            cells["cmaker"] = job.Ctx.Session.OperatorName == null ? "" : job.Ctx.Session.OperatorName.Trim();
            cells["bisstqc"] = "0";
            cells["bomfirst"] = "0";
            foreach (KeyValuePair<string, string> kv in job.Head.Dom)
            {
                cells[kv.Key] = kv.Value;
            }
            foreach (KeyValuePair<string, object> kv in job.Head.PinFields)
            {
                PinCell(cells, kv.Key, ExtraCell(kv.Value));
            }
            return cells;
        }

        // 固定自定义项已随 Dom 写入；扩展自定义项给空值算没给，沿用来源的。
        static void PinCell(Dictionary<string, string> cells, string name, string value)
        {
            if (value.Length > 0 && (!cells.ContainsKey(name) || SalePins.HeadEditExtra(SalePins.SaleOut, name)))
            {
                cells[name] = value;
            }
        }

        // 请求的 ddate，没给是登录日期。
        static string OutDate(OutPart job)
        {
            return job.Head.Date ?? (job.Ctx.Item.Date == null ? "" : job.Ctx.Item.Date.Trim());
        }

        static void StampOutRow(OutPart job, OutSource source, OutDoc doc, int index)
        {
            object conn = job.Ctx.Conn;
            OutSpec spec = doc.Specs[index];
            Dictionary<string, object> src = source.Lines[spec.Line];
            object row = DomRows.AddRow(doc.Body);
            try
            {
                List<string> schema = DomRows.Schema(doc.Body);
                Dictionary<string, string> cells = OutRowCells(source.Head, src, spec, index + 1, job.Sign);
                TrackCells(cells, job.Info[spec.Line]);
                cells["corufts"] = doc.SrcUfts;
                cells["cposition"] = OutPos(src, spec);
                if (source.Extra != null)
                {
                    foreach (KeyValuePair<string, string> kv in WantedExtras(source.Extra, spec, spec.Line, new Dictionary<string, string>()))
                    {
                        cells[kv.Key] = kv.Value;
                    }
                }
                foreach (KeyValuePair<string, string> kv in cells)
                {
                    PutKnown(doc.Body, row, schema, kv.Key, kv.Value);
                }
                if (OwnLot(spec, CoRows.Col(src, "cBatch")))
                {
                    foreach (KeyValuePair<string, string> kv in LotProps(conn, row, spec.Batch))
                    {
                        PutKnown(doc.Body, row, schema, kv.Key, kv.Value);
                    }
                }
                TakeQty(conn, doc.Body, row, spec, job);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        // 表体：先按整行抄来源（数量、件数也是整行的），本次数量随后由 TakeQty 改。
        static Dictionary<string, string> OutRowCells(Dictionary<string, object> head, Dictionary<string, object> src, OutSpec spec, int no, int sign)
        {
            Dictionary<string, string> cells = NewCells(src, OutRowCols);
            TakeSpan(cells, src, "cDefine", 22, 37);
            TakeSpan(cells, src, "cFree", 1, FreeCount);
            foreach (string name in OutRowZero)
            {
                cells[name] = "0";
            }
            foreach (string name in OutRowOne)
            {
                cells[name] = "1";
            }
            string qty = CoRows.Col(src, "UnitQty");
            string num = DecOf(CoRows.Col(src, "UnitNum")) == 0m ? "" : CoRows.Col(src, "UnitNum");
            cells["iquantity"] = qty;
            cells["inquantity"] = qty;
            cells["inum"] = num;
            cells["innum"] = num;
            if (DecOf(cells["iinvexchrate"]) == 0m)
            {
                cells["iinvexchrate"] = "";
            }
            cells["irowno"] = no.ToString(CultureInfo.InvariantCulture);
            cells["idlsid"] = spec.Line.ToString(CultureInfo.InvariantCulture);
            cells["cbdlcode"] = CoRows.Col(head, "cDLCode");
            OrderCells(cells, src, sign);
            LotCells(cells, src, spec);
            return cells;
        }

        // 订单行；蓝字的需求来源（ipeso*）与订单行相同，红字只写 ipesotype=0。
        static void OrderCells(Dictionary<string, string> cells, Dictionary<string, object> src, int sign)
        {
            string id = CoRows.Col(src, "iSOsID");
            bool order = CoRows.AsId(id) > 0 && CoRows.Col(src, "SoCode").Length > 0;
            if (order)
            {
                cells["iorderdid"] = id;
                cells["iordertype"] = "1";
                cells["iordercode"] = CoRows.Col(src, "SoCode");
                cells["iorderseq"] = CoRows.Col(src, "SoRow");
            }
            cells["ipesotype"] = order && sign > 0 ? "1" : "0";
            if (order && sign > 0)
            {
                cells["ipesodid"] = id;
                cells["cpesocode"] = CoRows.Col(src, "SoCode");
                cells["ipesoseq"] = CoRows.Col(src, "SoRow");
            }
        }

        // 需求跟踪方式和跟踪号照抄来源行，没有的为 0 和空；按需求跟踪管理库存的存货（StockLotKey 的 tracked）不写需求来源 ipeso*（同 MakeOutVouch）。
        static void TrackCells(Dictionary<string, string> cells, Dictionary<string, object> info)
        {
            cells["isotype"] = Or(CoRows.Col(info, "iDemandType"), "0");
            cells["isodid"] = CoRows.Col(info, "cDemandId");
            if (CoRows.FlagOf(info, "tracked"))
            {
                cells["ipesotype"] = "";
                cells["ipesodid"] = "";
                cells["cpesocode"] = "";
                cells["ipesoseq"] = "";
            }
        }

        // 请求另指定了批号，或指明了批号的生产、失效日期：批次列不抄来源。
        static bool OwnLot(OutSpec spec, string batch)
        {
            return spec.Batch.Length > 0 && (spec.Dated || !SameText(spec.Batch, batch));
        }

        static void LotCells(Dictionary<string, string> cells, Dictionary<string, object> src, OutSpec spec)
        {
            if (OwnLot(spec, CoRows.Col(src, "cBatch")))
            {
                cells["cbatch"] = spec.Batch;
                cells["dmadedate"] = spec.Made;
                cells["dvdate"] = spec.Valid;
                return;
            }
            TakeSpan(cells, src, "cBatchProperty", 1, LotPropCount);
            TakeCells(cells, src, OutLotCols);
            cells["cmassunit"] = CoRows.Col(src, "cMassUnit") == "0" ? "" : CoRows.Col(src, "cMassUnit");
            cells["iexpiratdatecalcu"] = Or(CoRows.Col(src, "iExpiratDateCalcu"), "0");
        }

        // 批次日期：另指定批号的按出库仓库的结存带；换了仓库、批号不变的按新仓库的结存换；其余照来源行。
        static LotFill LotMode(OutSpec spec, string batch)
        {
            if (OwnLot(spec, batch))
            {
                return LotFill.Stated;
            }
            return spec.Moved && batch.Length > 0 ? LotFill.Carried : LotFill.Skip;
        }

        // 货位：请求的；分到多个货位（positions）的保存后再写；没给时同一仓库取来源行的。红字来源行没有货位时留空，有批号的也一样，不找原出库行的（同 MakeOutVouch）。
        static string OutPos(Dictionary<string, object> src, OutSpec spec)
        {
            return spec.Pos.Length > 0 || spec.Bins != null || spec.Moved ? spec.Pos : CoRows.Col(src, "cPosition");
        }

        // 本次数量。先按来源行本次合计算件数：与整行相同时就是来源的件数，不同时重算（浮动换算按整行折算）；
        // 同一发货行拆成多行时，件数按数量累计比例分到各行，合计不差。应发数量不拆行时是整行的，拆行时各写各的。
        static void TakeQty(object conn, object dom, object row, OutSpec spec, OutPart job)
        {
            List<string> schema = DomRows.Schema(dom);
            Dictionary<string, string> before = StockUnits.Before(row);
            decimal total = job.Want[spec.Line];
            if (!StockUnits.QtySame(OutQty(DecOf(DomRows.Get(row, "iQuantity")), job.Sign), total))
            {
                Put(dom, row, schema, "iQuantity", StockUnits.Price(OutQty(total, job.Sign)));
                StockUnits.ApplyDom(conn, dom, row, UnitJobOf("iQuantity", "iNum", schema, before));
            }
            List<OutSpec> specs = job.Ask.ByLine[spec.Line];
            if (specs.Count == 1)
            {
                return;
            }
            string qty = StockUnits.Price(OutQty(spec.Qty, job.Sign));
            Put(dom, row, schema, "iQuantity", qty);
            Put(dom, row, schema, "iNQuantity", qty);
            decimal num = DecOf(DomRows.Get(row, "iNum"));
            if (HasNum(num, DomRows.Get(row, "iNNum")))
            {
                string part = StockUnits.Price(SplitNums(specs, num)[specs.IndexOf(spec)]);
                Put(dom, row, schema, "iNum", part);
                Put(dom, row, schema, "iNNum", part);
            }
        }

        // 拆行要不要写件数：来源行有件数（整行的应发件数 due 不为 0）时，本次件数舍入后为 0 也要写，否则每行都留着整行的应发件数。
        static bool HasNum(decimal num, string due)
        {
            return num != 0m || DecOf(due) != 0m;
        }

        // 同一发货行拆成的各行的件数，num 为合计（带符号）。
        static decimal[] SplitNums(List<OutSpec> specs, decimal num)
        {
            return StockUnits.Shares(num, specs.ConvertAll(delegate(OutSpec s) { return s.Qty; }).ToArray(), null);
        }

        static StockUnits.UnitJob UnitJobOf(string qty, string num, List<string> schema, Dictionary<string, string> before)
        {
            StockUnits.UnitJob unit = new StockUnits.UnitJob();
            unit.QtyName = qty;
            unit.NumName = num;
            unit.Force = true;
            unit.Schema = schema;
            unit.Before = before;
            return unit;
        }
    }
}
