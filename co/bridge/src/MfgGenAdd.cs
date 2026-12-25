using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 修改材料出库单、产成品入库单时新增的来源行（StockEditSrcMfgAdd 调用）：把一行换成生单的来源行，走同一个来源校验和写行。
    internal static partial class MfgGen
    {
        const string OrderOfLineSql = "select convert(varchar(20), MoId) from mom_orderdetail where MoDId=?";
        const string OrderOfAllocSql = "select convert(varchar(20), d.MoId) from mom_moallocate a"
            + " join mom_orderdetail d on d.MoDId=a.MoDId where a.AllocateId=?";
        // 本单各行的来源订单，列名同生单的来源行（HeadSrc 用）。
        const string KeptOutSql = "select convert(varchar(20), b.AutoID) as AutoID, convert(varchar(20), o.MoId) as MoId, o.MoCode,"
            + " d.InvCode as ProdCode, convert(varchar(40), d.Qty) as MoQty, '0' as MergeId from rdrecords11 b"
            + " join mom_moallocate a on a.AllocateId=b.iMPoIds join mom_orderdetail d on d.MoDId=a.MoDId"
            + " join mom_order o on o.MoId=d.MoId where b.ID=? order by b.irowno, b.AutoID";
        const string KeptInSql = "select convert(varchar(20), b.AutoID) as AutoID, convert(varchar(20), o.MoId) as MoId, o.MoCode,"
            + " d.InvCode as ProdCode, convert(varchar(40), d.Qty) as MoQty,"
            + " convert(varchar(20), isnull(b.imergecheckautoid,0)) as MergeId from rdrecords10 b"
            + " join mom_orderdetail d on d.MoDId=b.iMPoIds join mom_order o on o.MoId=d.MoId"
            + " where b.ID=? order by b.irowno, b.AutoID";

        // 一次修改里新增行共用的上下文。
        internal sealed class MfgAddCtx
        {
            internal MfgJob Job;
        }

        internal sealed class MfgAdded
        {
            internal MfgLine Line;
            // 行指向的各来源行和带符号的数量，交给回写核对。
            internal SrcNewLine Plan;
        }

        // source 是表头 cSource。红字单据（各行数量都为负）新增的行也写负数。
        internal static MfgAddCtx AddContext(WorkContext ctx, VoucherKind kind, int id, string source)
        {
            MfgAddCtx add = new MfgAddCtx();
            add.Job = NewJob(ctx, kind, new Dictionary<string, object>(), source == MoSourceTitle ? MoSource : CheckSource, 0);
            add.Job.Red = StockCo.IsReturnOut(ctx.Conn, kind, id);
            return add;
        }

        internal static MfgAdded LoadAdded(MfgAddCtx add, Dictionary<string, object> line, int lineId, decimal qty)
        {
            MfgJob job = add.Job;
            GenSource source = new GenSource();
            source.Id = AddedSource(job, line, lineId);
            source.Lines = new object[] { GenLine(line, lineId, qty) };
            LoadSource load = job.Kind.StType == "11" ? new LoadSource(LoadMo) : InLoader(job.Source.Name);
            try
            {
                load(job, source);
            }
            catch (BridgeException ex)
            {
                throw LineError(ex);
            }
            MfgAdded added = new MfgAdded();
            added.Line = job.Lines[job.Lines.Count - 1];
            added.Line.SourceId = source.Id;
            added.Plan = PlanOf(job, added.Line);
            DocMark.Source(job.Source.Name, source.Id);
            return added;
        }

        // 新增行的产品检验单主键：行上的 source_id；不填时与 source_line_id 相同（非合并检验）。给了就须是有效主键。
        internal static int CheckOf(Dictionary<string, object> line, int lineId)
        {
            if (!StockPurIn.Sent(line, "source_id"))
            {
                return lineId;
            }
            int check = CoRows.AsId(MfgReq.Raw(line, "source_id"));
            if (check <= 0)
            {
                throw BridgeException.BadField("lines.source_id", "source_id 必须是检验单主键");
            }
            return check;
        }

        // 来源单据主键：生产订单由来源行查出；产品检验单见 CheckOf。
        static int AddedSource(MfgJob job, Dictionary<string, object> line, int lineId)
        {
            if (job.Source.Name == CheckSource)
            {
                return CheckOf(line, lineId);
            }
            string sql = job.Kind.StType == "11" ? OrderOfAllocSql : OrderOfLineSql;
            int order = CoRows.AsId(Rows.Scalar(job.Ctx.Conn, sql, new object[] { lineId }));
            if (order <= 0)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源明细行不存在");
            }
            return order;
        }

        // 换成生单的行（MfgReq.LineOf 的键）；项目、自定义项由 StockEditSrc 的公共步骤写。
        internal static Dictionary<string, object> GenLine(Dictionary<string, object> line, int lineId, decimal qty)
        {
            Dictionary<string, object> gen = new Dictionary<string, object>();
            gen["source_line_id"] = lineId;
            gen["quantity"] = qty;
            foreach (string name in new string[] { "cbatch", "cposition", "cbmemo", "dmadedate", "dvdate" })
            {
                string text = MfgReq.Text(line, name);
                if (text.Length > 0)
                {
                    gen[name] = text;
                }
            }
            return gen;
        }

        // 装载器按一张来源给出 lines.0.x；这里只有一行，去掉下标，由修改的行循环补上请求里的下标。
        // 没有这张检验单多半是合并来源没带 source_id，指明字段。
        static BridgeException LineError(BridgeException ex)
        {
            if (ex.Status == 404)
            {
                return BridgeException.BadField("lines.source_id", "来源检验单不存在；合并检验的来源行要在 source_id 填检验单主键");
            }
            string field = ex.Field ?? "";
            string head = FieldPath.Item("lines", 0) + ".";
            return field.StartsWith(head, System.StringComparison.Ordinal) ? ex.WithField("lines." + field.Substring(head.Length)) : ex;
        }

        static SrcNewLine PlanOf(MfgJob job, MfgLine line)
        {
            SrcNewLine plan = new SrcNewLine(job.Sign * line.Qty);
            if (job.Kind.StType == "11")
            {
                return plan.To("iMPoIds", line.Id);
            }
            plan.To("iMPoIds", CoRows.AsId(CoRows.Col(line.Src, "MoDId")));
            if (job.Source.Name != CheckSource)
            {
                return plan;
            }
            return plan.To("iCheckIdBaks", line.SourceId).To("imergecheckautoid", line.Merged ? line.Id : 0);
        }

        internal static void StampAdded(MfgAddCtx add, MfgAdded added, object dom, object row, List<string> schema)
        {
            StampLine(add.Job, added.Line, dom, row, schema);
        }

        // 行的来源有增减时表头来源列的新值，按 HeadSrc 取（保留的原有行在前、新增行在后），只含修改前后算出的值不同的列，值可以是空串（清空）。
        // plan 是改了数量或删掉（0）的行。
        internal static Dictionary<string, string> HeadChange(MfgAddCtx add, int id, Dictionary<string, decimal> plan)
        {
            bool outbound = add.Job.Kind.StType == "11";
            List<MfgLine> was = new List<MfgLine>();
            List<MfgLine> now = new List<MfgLine>();
            foreach (Dictionary<string, object> row in LineCap.QueryLines(add.Job.Ctx.Conn, outbound ? KeptOutSql : KeptInSql, new object[] { id }))
            {
                MfgLine line = new MfgLine();
                line.Src = row;
                line.Merged = CoRows.AsId(CoRows.Col(row, "MergeId")) > 0;
                was.Add(line);
                decimal qty;
                if (!plan.TryGetValue(CoRows.AsId(CoRows.Col(row, "AutoID")).ToString(CultureInfo.InvariantCulture), out qty) || qty != 0m)
                {
                    now.Add(line);
                }
            }
            now.AddRange(add.Job.Lines);
            return HeadDiff(was, now, outbound);
        }

        // 修改前没有一行能查到来源的，按全部为空算；修改后没有的不动表头。
        internal static Dictionary<string, string> HeadDiff(List<MfgLine> was, List<MfgLine> now, bool outbound)
        {
            Dictionary<string, string> diff = new Dictionary<string, string>();
            if (now.Count == 0)
            {
                return diff;
            }
            Dictionary<string, string> old = HeadCells(was.Count == 0 ? new Dictionary<string, object>() : HeadSrc(was, false), outbound);
            foreach (KeyValuePair<string, string> kv in HeadCells(HeadSrc(now, false), outbound))
            {
                if (kv.Value != old[kv.Key])
                {
                    diff[kv.Key] = kv.Value;
                }
            }
            return diff;
        }

        internal static Dictionary<string, string> HeadCells(Dictionary<string, object> src, bool outbound)
        {
            Dictionary<string, string> cells = new Dictionary<string, string>();
            cells["cMPoCode"] = CoRows.Col(src, "MoCode");
            if (outbound)
            {
                cells["cPsPcode"] = CoRows.Col(src, "ProdCode");
                cells["iMQuantity"] = CoRows.Col(src, "MoQty");
                cells["iProOrderId"] = CoRows.Col(src, "MoId");
            }
            return cells;
        }
    }
}
