using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库按来源行新增（u8-notes §8「销售出库单参照发货单的直接新增」）：每个出库仓库组装一张新单，
    // 用 USERPCO.Insert("32") 保存，全部在 RunSaleOut 的事务里。只送要出的行，同一发货单的其他行有没有库存不影响。
    // 提交前核对：来源行累计出库 = 基线 + 应出；每条出库行与请求行的数量、批号、日期、货位一致，有货位的行 InvPosition 有记录，
    // 指定了批号的行批次属性与 AA_BatchProperty 一致。
    internal static partial class StockGen
    {
        static readonly string OutRowsSql = "select convert(varchar(20), b.ID) as id, convert(varchar(20), b.AutoID) as autoid,"
            + " convert(varchar(20), b.iDLsID) as line, convert(varchar(20), isnull(b.irowno,0)) as rowno,"
            + " convert(varchar(40), isnull(b.iQuantity,0)) as qty,"
            + " isnull(b.cBatch,'') as batch, isnull(b.cPosition,'') as pos,"
            + " isnull(convert(varchar(10), b.dMadeDate, 23),'') as made, isnull(convert(varchar(10), b.dVDate, 23),'') as valid,"
            + " (select count(*) from InvPosition p where p.RdID=b.ID and p.RdsID=b.AutoID and p.cvouchtype='32'"
            + " and p.cPosCode=b.cPosition) as binned, " + PropOkExpr() + " as propok from rdrecords32 b where b.ID=? order by b.irowno, b.AutoID";

        // 一张保存后的出库行。
        sealed class OutRow
        {
            public int Id;
            public string Auto;
            public string Line;
            public int RowNo;
            public decimal Qty;
            public string Batch;
            public string Pos;
            public string Made;
            public string Valid;
            public bool Binned;
            public bool PropOk;
        }

        sealed class OutPair
        {
            // MakeOutVouch 整单生成的行没有请求行，为 null。
            public readonly OutSpec Spec;
            public readonly OutRow Row;

            public OutPair(OutSpec spec, OutRow row)
            {
                Spec = spec;
                Row = row;
            }
        }

        // 要新增的一张单据：出库仓库和它的行（行号从 1 起）。
        sealed class OutDoc
        {
            public string Wh;
            public string SrcUfts;
            public List<OutSpec> Specs = new List<OutSpec>();
            public object Head;
            public object Body;

            public void Release()
            {
                ComUtil.Final(Body);
                ComUtil.Final(Head);
            }
        }

        // 出库行的顺序与 MakeOutVouch 相同：按来源行，同一来源行拆成多行时按请求顺序。
        static List<OutSpec> InSourceOrder(OutAsk ask, IEnumerable<int> lines)
        {
            List<OutSpec> all = new List<OutSpec>();
            foreach (int line in lines)
            {
                List<OutSpec> specs;
                if (ask.ByLine.TryGetValue(line, out specs))
                {
                    all.AddRange(specs);
                }
            }
            return all;
        }

        // 按出库仓库分单，仓库、行都按给出的顺序。
        static List<OutDoc> GroupDocs(List<OutSpec> specs)
        {
            List<OutDoc> docs = new List<OutDoc>();
            foreach (OutSpec spec in specs)
            {
                OutDoc doc = docs.Find(delegate(OutDoc d) { return SameText(d.Wh, spec.Wh); });
                if (doc == null)
                {
                    doc = new OutDoc();
                    doc.Wh = spec.Wh;
                    docs.Add(doc);
                }
                doc.Specs.Add(spec);
            }
            return docs;
        }

        static void InsertRows(OutPart job, object co)
        {
            List<OutDoc> docs = GroupDocs(InSourceOrder(job.Ask, job.Before.Keys));
            RefuseManyCodes(job.Head.Keep, docs.Count);
            OutSource source = OutSource.Read(job);
            foreach (OutDoc doc in docs)
            {
                try
                {
                    InsertDoc(job, source, doc, co);
                }
                finally
                {
                    doc.Release();
                }
            }
            job.Made.Sort();
            StockCall.AfterCheck(job.Ctx, delegate(object conn) { CheckLines(job, conn); }, OutLabel(job));
            SaveBins(job, co);
            SaveSerials(job);
        }

        static void InsertDoc(OutPart job, OutSource source, OutDoc doc, object co)
        {
            WorkContext ctx = job.Ctx;
            object pos = Rows.NewDom();
            object msg = Rows.NewDom();
            try
            {
                StampOutDoc(job, source, doc);
                SetHeadCode(doc.Head, OutCode(job, doc, co));
                OutCost(ctx, co, doc);
                int[] refs;
                object[] args = StockCall.InsertArgs(job.Kind, StockCall.Forms(doc.Head, doc.Body, pos, ctx.Conn, msg), out refs);
                StockAt at = StockCall.AtFor("Insert", args, refs, null);
                SavedAsk saved = SavedVoucher.Track(at, ctx.Item, job.Kind, doc.Head, false);
                StockCall.RunIn(ctx, co, at);
                job.Wrote = true;
                job.Made.Add(saved.Id);
                CodeKeep.RequireSaved(job.Head.Keep, saved.SavedCode);
                PairRows(job, doc, saved.Id);
                SettleNewHead(job, saved.Id, doc.Head);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(pos);
            }
        }

        // 新单的单号。自动编号与 MakeOutVouch 相同：规则里的日期取登录日期，不取请求的 ddate。
        // 指定的单号流水号还没有用过时，先按规则取一个号，正好是它就用；否则按改单号的核对处理。
        static string OutCode(OutPart job, OutDoc doc, object co)
        {
            WorkContext ctx = job.Ctx;
            CodeKeepAsk keep = job.Head.Keep;
            if (keep == null || CodeKeep.Unissued(ctx.Conn, keep))
            {
                Dictionary<string, object> head = HeadMap(doc.Head);
                head["ddate"] = ctx.Item.Date == null ? "" : ctx.Item.Date.Trim();
                string next = StockCall.TakeCode(ctx, co, job.Kind, head);
                if (keep == null || string.Equals(next, keep.Code, StringComparison.Ordinal))
                {
                    return next;
                }
            }
            CodeKeep.ForNew(ctx.Conn, keep);
            return keep.Code;
        }

        // 单位成本、金额由 U8 按库存选项 ST.bAutoPriceSaleOut 填；关闭时它留空。
        static void OutCost(WorkContext ctx, object co, OutDoc doc)
        {
            object[] args = new object[] { "32", doc.Head, doc.Body, "" };
            object ret = ComUtil.CallRef(co, "GetUnitCostSrv", args, new int[] { 1, 2, 3 });
            doc.Head = TakeDom(doc.Head, args[1]);
            doc.Body = TakeDom(doc.Body, args[2]);
            string err = Values.Text(args[3]).Trim();
            if (err.Length > 0)
            {
                CoRows.Note(ctx.Item, "GetUnitCostSrv " + err);
            }
            if (!Values.Flag(ret) && err.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", err);
            }
        }

        static object TakeDom(object mine, object given)
        {
            if (given == null || object.ReferenceEquals(mine, given))
            {
                return mine;
            }
            ComUtil.Final(mine);
            return given;
        }

        // 保存后的行按行号对应请求行，逐行核对。
        static void PairRows(OutPart job, OutDoc doc, int id)
        {
            List<OutRow> rows = ReadOutRows(job.Ctx.Conn, id, job.Sign);
            string miss = rows.Count == doc.Specs.Count ? "" : "行数";
            for (int i = 0; i < doc.Specs.Count && miss.Length == 0; i++)
            {
                miss = RowMiss(rows[i], doc.Specs[i], i + 1);
                job.Pairs.Add(new OutPair(doc.Specs[i], rows[i]));
            }
            if (miss.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存的销售出库单" + miss + "与请求不符");
            }
        }

        // 与请求不符的项；都相符时为空串。批号、日期、货位请求给了才比，批次属性指定了批号才比。
        static string RowMiss(OutRow row, OutSpec spec, int no)
        {
            if (row.RowNo != no || CoRows.AsId(row.Line) != spec.Line)
            {
                return "行";
            }
            if (!StockUnits.QtySame(row.Qty, spec.Qty))
            {
                return "数量";
            }
            string lot = LotMiss(row, spec);
            if (lot.Length > 0)
            {
                return lot;
            }
            bool bin = spec.Pos.Length == 0 || SameText(row.Pos, spec.Pos);
            return bin && (row.Pos.Length == 0 || row.Binned) ? "" : "货位";
        }

        static string LotMiss(OutRow row, OutSpec spec)
        {
            if (spec.Batch.Length > 0 && (!SameText(row.Batch, spec.Batch) || !row.PropOk))
            {
                return "批号或批次属性";
            }
            if ((spec.Made.Length > 0 && row.Made != spec.Made) || (spec.Valid.Length > 0 && row.Valid != spec.Valid))
            {
                return "批次日期";
            }
            return "";
        }

        // 数量按出库方向（OutQty，红字取反），与请求的正数比较。
        static List<OutRow> ReadOutRows(object conn, int id, int sign)
        {
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, OutRowsSql, new object[] { id });
            List<OutRow> list = new List<OutRow>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                OutRow row = new OutRow();
                row.Id = CoRows.AsId(CoRows.Col(rows[i], "id"));
                row.Auto = CoRows.Col(rows[i], "autoid");
                row.Line = CoRows.Col(rows[i], "line");
                row.RowNo = CoRows.AsId(CoRows.Col(rows[i], "rowno"));
                row.Qty = OutQty(DecOf(CoRows.Col(rows[i], "qty")), sign);
                row.Batch = CoRows.Col(rows[i], "batch");
                row.Pos = CoRows.Col(rows[i], "pos");
                row.Made = CoRows.Col(rows[i], "made");
                row.Valid = CoRows.Col(rows[i], "valid");
                row.Binned = DecOf(CoRows.Col(rows[i], "binned")) > 0m;
                row.PropOk = DecOf(CoRows.Col(rows[i], "propok")) > 0m;
                list.Add(row);
            }
            return list;
        }
    }
}
