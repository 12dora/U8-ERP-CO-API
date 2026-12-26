using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购入库参照来料不良品处理单（QM05），可多张（GenSources，合单条件见 PuGenSame）：id 是不良品处理单 ID，lines 的 source_line_id 是它的表体 AUTOID（QMREJECTVOUCHERS），
    // 同一张不良品处理单的 1 到 LineCap.MaxLines 行可生成一张入库单。只接处理流程为 2（降级 / 让步接收，见 RejSrc）的行，数量须等于该行剩余的
    // 处理后数量（FDIMQUANTITY，U8 不接受部分入库），入库存货取处理后存货。USERPCO VoucherCO.Insert("01")，csource=来料不良品处理单，
    // 表体 irejectids / crejectcode / icheckidbaks / iarrsid / iposid 挂不良品处理单、检验单、到货行和订单行，单价取采购订单行。
    // 来源规则与产成品入库参照产品不良品处理单共用（RejSrc）。
    internal static partial class StockGen
    {
        public static ApiResult PurchaseInRej(WorkContext ctx, VoucherKind kind, int rejectId,
            Dictionary<string, object> head, object[] lines)
        {
            CheckRej(ctx.Item, head, GenSources.Of(ctx.Item, rejectId, lines));
            RejInJob job = LoadRej(ctx, head, GenSources.Of(ctx.Item, rejectId, lines));
            List<string> codes = new List<string>();
            for (int i = 0; i < job.Lines.Count; i++)
            {
                codes.Add(job.Lines[i].Pos);
            }
            CheckGenPositions(ctx, job.Wh, codes);
            return InsertRej(ctx, kind, job);
        }

        // 登录前校验：表头同参照来料检验单（必须有仓库），表体 1 到 LineCap.MaxLines 行，收 source_line_id、quantity、cbatch、cbmemo、cposition、项目，以及批次日期（StockLotDates.ReceivedKey）。
        internal static void CheckRej(WorkItem item, Dictionary<string, object> head, GenSource[] sources)
        {
            CheckInHead(head);
            GenSources.Each(item, sources, delegate(GenSource one) { MfgReq.CheckLines(one.Lines, LineCap.MaxLines, StockLotDates.ReceivedKey); });
        }

        static RejInJob LoadRej(WorkContext ctx, Dictionary<string, object> head, GenSource[] sources)
        {
            RejInJob job = new RejInJob();
            job.Sources = sources;
            job.Head = head;
            job.Wh = Text(head, "cwhcode");
            GenSources.Each(ctx.Item, sources, delegate(GenSource one)
            {
                RejInDoc doc = LoadRejDoc(ctx.Conn, one.Id);
                SameOf(job.Lines.Count == 0 ? doc : job.Lines[0].Doc).Require(SameOf(doc), PuGenSame.FirstSource);
                for (int i = 0; i < one.Lines.Length; i++)
                {
                    try
                    {
                        job.Lines.Add(RejInLineOf(ctx.Conn, doc, one.Id, one.Lines[i]));
                    }
                    catch (BridgeException ex)
                    {
                        throw FieldPath.Index(ex, "lines", i);
                    }
                }
            });
            return job;
        }

        static PuGenSame SameOf(RejInDoc doc)
        {
            return PuGenSame.Of(RejVendor(doc), CoRows.Col(doc.Arr, "cexch_name"), CoRows.Col(doc.Arr, "nflat"), CoRows.Col(doc.Arr, "cBusType"));
        }

        static string RejVendor(RejInDoc doc)
        {
            return Or(CoRows.Col(doc.Rej, "CVENCODE"), CoRows.Col(doc.Arr, "cVenCode"));
        }

        // 一张处理单和它的到货行、订单行。
        static RejInDoc LoadRejDoc(object conn, int rejectId)
        {
            RejInDoc job = new RejInDoc();
            job.Rej = RejSrc.Head(conn, RejSrc.Incoming, rejectId);
            if (CoRows.Col(job.Rej, "CSOURCE") != "到货单" || AsId(CoRows.Col(job.Rej, "ArrLine")) <= 0)
            {
                throw new BridgeException(409, "state_mismatch", "不良品处理单来源不是到货单");
            }
            job.Arr = Rows.One(conn, ArrSql, new object[] { AsId(CoRows.Col(job.Rej, "ArrLine")) });
            if (job.Arr == null)
            {
                throw new BridgeException(409, "state_mismatch", "不良品处理单对应的到货单不存在");
            }
            if (CoRows.Col(job.Arr, "ArrCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "到货单行已关闭");
            }
            int poLine = AsId(CoRows.Col(job.Arr, "PoLine"));
            job.Po = poLine > 0 ? Rows.One(conn, PoLineSql, new object[] { poLine }) : null;
            if (job.Po == null || CoRows.Col(job.Arr, "cPOID").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "不良品处理单没有对应的采购订单行");
            }
            return job;
        }

        static RejInLine RejInLineOf(object conn, RejInDoc doc, int rejectId, object raw)
        {
            Dictionary<string, object> rej = doc.Rej;
            Dictionary<string, object> line = MfgReq.LineOf(raw, true, StockLotDates.ReceivedKey);
            RejInLine item = new RejInLine();
            item.Doc = doc;
            item.Id = MfgReq.LineId(line);
            item.Qty = MfgReq.LineQty(line);
            item.Src = RejSrc.Line(conn, rej, rejectId, item.Id);
            RejSrc.CheckQty(conn, RejSrc.Incoming, item.Src, item.Id, item.Qty);
            item.Batch = Or(Text(line, "cbatch"), Or(CoRows.Col(item.Src, "DimBatch"), RejHeadBatch(rej, item.Src)));
            item.Memo = Text(line, "cbmemo");
            item.Pos = Text(line, "cposition");
            item.Raw = line;
            return item;
        }

        // 处理单表头批号只属于检验时的存货；降级到别的存货时不沿用。
        static string RejHeadBatch(Dictionary<string, object> rej, Dictionary<string, object> src)
        {
            return SameInv(rej, src) ? CoRows.Col(rej, "CBATCH") : "";
        }

        static bool SameInv(Dictionary<string, object> rej, Dictionary<string, object> src)
        {
            return string.Compare(CoRows.Col(src, "InvCode"), CoRows.Col(rej, "CINVCODE"), true, CultureInfo.InvariantCulture) == 0;
        }

        static ApiResult InsertRej(WorkContext ctx, VoucherKind kind, RejInJob job)
        {
            VoucherKind source = Kinds.Find(RejSrc.Incoming.Source);
            object co = null;
            object domH = null;
            object domB = null;
            object pos = null;
            object msg = null;
            try
            {
                domH = Blank(ctx.Conn, true);
                domB = Blank(ctx.Conn, false);
                StampRejHead(ctx, domH, job);
                FillRejBody(ctx.Conn, domB, job);
                StockProject.Stamp(ctx, domB, GenSources.AllLines(ctx.Item));
                pos = Rows.NewDom();
                msg = Rows.NewDom();
                co = StockCall.OpenCo(ctx);
                string code = StockCall.NewCode(ctx, co, kind, HeadMap(domH), domB);
                StockDom.SetHeadValue(domH, "cCode", code);
                int[] refs;
                object[] args = StockCall.InsertArgs(kind, StockCall.Forms(domH, domB, pos, ctx.Conn, msg), out refs);
                StockAt at = StockCall.AtFor("Insert", args, refs, null);
                RejInGuard guard = new RejInGuard(job.Lines);
                at.Before = guard.Before;
                at.After = guard.After;
                GenSources.Touched(source, job.Sources);
                SavedAsk saved = RunNew(ctx, co, kind, at, domH);
                return GenSources.WithIds(ctx.Item, AfterSaved(ctx, kind, saved.Id, saved.SavedCode, source, job.Sources[0].Id));
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(pos);
                ComUtil.Final(domB);
                ComUtil.Final(domH);
                ComUtil.Final(co);
            }
        }

        // 表头：供应商取不良品处理单，部门、业务类型、币种、税率取到货单（多张时取第一张）；
        // 订单号、到货单号、检验单号只在各行相同时写（同参照多张来料检验单）。
        static void StampRejHead(WorkContext ctx, object dom, RejInJob job)
        {
            Dictionary<string, object> head = job.Head;
            RejInDoc doc = job.Lines[0].Doc;
            Dictionary<string, object> arr = doc.Arr;
            string date = Or(Text(head, "ddate"), ctx.Item.Date == null ? "" : ctx.Item.Date.Trim());
            string maker = ctx.Session.OperatorName == null ? "" : ctx.Session.OperatorName.Trim();
            object row = DomRows.AddRow(dom);
            try
            {
                List<string> schema = DomRows.Schema(dom);
                Put(dom, row, schema, "id", "");
                Put(dom, row, schema, "editprop", "A");
                Put(dom, row, schema, "ddate", date);
                Put(dom, row, schema, "cwhcode", job.Wh);
                Put(dom, row, schema, "crdcode", StockPurIn.GenRd(ctx.Conn, head, CoRows.Col(arr, "cPTCode")));
                Copy(dom, row, schema, "cdepcode", Or(Text(head, "cdepcode"), CoRows.Col(arr, "cDepCode")));
                Copy(dom, row, schema, "cpersoncode", Or(Text(head, "cpersoncode"), CoRows.Col(arr, "cPersonCode")));
                Copy(dom, row, schema, "cvencode", RejVendor(doc));
                Copy(dom, row, schema, "cptcode", CoRows.Col(arr, "cPTCode"));
                Copy(dom, row, schema, "cbustype", CoRows.Col(arr, "cBusType"));
                Copy(dom, row, schema, "cexch_name", CoRows.Col(arr, "cexch_name"));
                Put(dom, row, schema, "iexchrate", Rate(CoRows.Col(arr, "nflat")).ToString("0.##########", CultureInfo.InvariantCulture));
                Copy(dom, row, schema, "itaxrate", CoRows.Col(arr, "iTaxRate"));
                Put(dom, row, schema, "csource", RejSrc.Incoming.Title);
                string arrCode = OnePo(job.Lines.ConvertAll(delegate(RejInLine one) { return CoRows.Col(one.Doc.Arr, "ArrCode"); }));
                Copy(dom, row, schema, "cordercode", OnePo(job.Lines.ConvertAll(delegate(RejInLine one) { return CoRows.Col(one.Doc.Arr, "cPOID"); })));
                Copy(dom, row, schema, "carvcode", arrCode);
                Copy(dom, row, schema, "darvdate", arrCode.Length == 0 ? "" : CoRows.Col(arr, "ArrDate"));
                Copy(dom, row, schema, "cchkcode", OnePo(job.Lines.ConvertAll(delegate(RejInLine one) { return CoRows.Col(one.Doc.Rej, "CCHECKCODE"); })));
                Put(dom, row, schema, "vt_id", MetaFieldsVt.Stamp(ctx.Conn, "purchase_in"));
                Put(dom, row, schema, "brdflag", "1");
                Put(dom, row, schema, "cvouchtype", "01");
                Put(dom, row, schema, "cmaker", maker);
                Copy(dom, row, schema, "cmemo", Text(head, "cmemo"));
                CopyDefines(dom, row, head, schema);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        static void FillRejBody(object conn, object dom, RejInJob job)
        {
            CurrencyCalc fx = FxOf(conn, job.Lines[0].Doc.Arr);
            List<string> schema = DomRows.Schema(dom);
            for (int i = 0; i < job.Lines.Count; i++)
            {
                object row = DomRows.AddRow(dom);
                try
                {
                    RejInDoc doc = job.Lines[i].Doc;
                    StampRejLine(dom, row, schema, job.Lines[i]);
                    CarryShelf(conn, dom, row, schema, SameInv(doc.Rej, job.Lines[i].Src) ? doc.Arr : null, job.Lines[i].Raw);
                    if (job.Sources.Length > 1)
                    {
                        // 表头到货单号可能为空，行上写明各自的到货单。
                        Put(dom, row, schema, "cbarvcode", CoRows.Col(doc.Arr, "ArrCode"));
                        Copy(dom, row, schema, "dbarvdate", CoRows.Col(doc.Arr, "ArrDate"));
                    }
                    PutAmounts(dom, row, schema, Amounts(doc.Po, job.Lines[i].Qty, fx, CoRows.Col(doc.Arr, "iTaxRate")));
                    Put(dom, row, schema, "irowno", (i + 1).ToString(CultureInfo.InvariantCulture));
                    ApplyQty(conn, dom, row, schema);
                }
                finally
                {
                    ComUtil.ReleaseOne(row);
                }
            }
        }

        // 行上照 U8 自己生成的入库行写 irejectids（表体 AUTOID）、crejectcode、检验单、到货行、订单行。
        static void StampRejLine(object dom, object row, List<string> schema, RejInLine line)
        {
            Dictionary<string, object> rej = line.Doc.Rej;
            Dictionary<string, object> arr = line.Doc.Arr;
            string qty = line.Qty.ToString("0.######", CultureInfo.InvariantCulture);
            Put(dom, row, schema, "autoid", "");
            Put(dom, row, schema, "id", "");
            Put(dom, row, schema, "editprop", "A");
            Put(dom, row, schema, "cinvcode", CoRows.Col(line.Src, "InvCode"));
            Put(dom, row, schema, "iquantity", qty);
            Put(dom, row, schema, "inquantity", qty);
            Put(dom, row, schema, "iposid", CoRows.Col(arr, "PoLine"));
            Put(dom, row, schema, "cpoid", CoRows.Col(arr, "cPOID"));
            Put(dom, row, schema, "iarrsid", CoRows.Col(rej, "ArrLine"));
            Put(dom, row, schema, "irejectids", line.Id.ToString(CultureInfo.InvariantCulture));
            Put(dom, row, schema, "crejectcode", CoRows.Col(rej, "CREJECTCODE"));
            Copy(dom, row, schema, "icheckidbaks", CoRows.Col(rej, "CheckId"));
            Copy(dom, row, schema, "ccheckcode", CoRows.Col(rej, "CCHECKCODE"));
            Copy(dom, row, schema, "ccheckpersoncode", CoRows.Col(rej, "CCHECKPERSON"));
            Copy(dom, row, schema, "dcheckdate", CoRows.Col(rej, "CheckDate"));
            Copy(dom, row, schema, "cbatch", line.Batch);
            Copy(dom, row, schema, "cposition", line.Pos);
            Copy(dom, row, schema, "cbmemo", line.Memo);
        }

        // 删除来源为来料不良品处理单的采购入库：U8 回退 BFLAG 未经实测，所以在同一事务里核对，没退就回滚（RejReverse）。
        internal static void GuardRejUndo(StockAt at, int rdId)
        {
            RejReverse undo = new RejReverse(RejSrc.Incoming, rdId);
            at.Before = delegate(object conn)
            {
                undo.Before(conn);
                new PuSrcLock().Add(PuSrcLock.Reject, undo.Lines).Take(conn);
            };
            at.After = undo.After;
        }

        // Insert 前后在同一事务里先锁来源行，再逐行核对（RejLineGuard）：剩余没有变，已入库数量加了本次数量，入库满额时不良品处理单行 BFLAG 为 1。
        sealed class RejInGuard
        {
            readonly List<RejLineGuard> _lines = new List<RejLineGuard>();
            readonly PuSrcLock _locks = new PuSrcLock();

            public RejInGuard(List<RejInLine> lines)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    _locks.Add(PuSrcLock.Reject, lines[i].Id);
                    _locks.Add(PuSrcLock.Arrival, AsId(CoRows.Col(lines[i].Doc.Rej, "ArrLine")));
                    _locks.Add(PuSrcLock.Order, AsId(CoRows.Col(lines[i].Doc.Arr, "PoLine")));
                    _lines.Add(new RejLineGuard(RejSrc.Incoming, lines[i].Id, lines[i].Qty, Num(CoRows.Col(lines[i].Src, "BaseQty"))));
                }
            }

            public void Before(object conn)
            {
                _locks.Take(conn);
                for (int i = 0; i < _lines.Count; i++)
                {
                    _lines[i].Before(conn);
                }
            }

            public void After(object conn)
            {
                for (int i = 0; i < _lines.Count; i++)
                {
                    _lines[i].After(conn);
                }
            }
        }

        sealed class RejInJob
        {
            public GenSource[] Sources;
            public string Wh;
            public Dictionary<string, object> Head;
            // 各张处理单的行依次接续。
            public readonly List<RejInLine> Lines = new List<RejInLine>();
        }

        sealed class RejInDoc
        {
            public Dictionary<string, object> Rej;
            public Dictionary<string, object> Arr;
            public Dictionary<string, object> Po;
        }

        sealed class RejInLine
        {
            public RejInDoc Doc;
            public int Id;
            public decimal Qty;
            public string Batch;
            public string Memo;
            public string Pos;
            public Dictionary<string, object> Raw;
            public Dictionary<string, object> Src;
        }
    }
}
