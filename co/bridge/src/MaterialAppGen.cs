using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 领料申请单参照生产订单（vouchers/generate，type=material_app，id 是 MoId，source_line_id 是子件 AllocateId）：
    // 同材料出库参照生产订单，子件须属于同一订单行、为领料方式，订单已审核未关闭（MfgGenSrc）；
    // 空白 DOM 手工填好后 VoucherCO.Insert("64")。行上写 impoids（子件 AllocateId）与订单号、行号、工序，
    // 仓库取调用方给的 cwhcode，没给取子件的仓库。表头没有仓库、收发类别可空。
    internal static partial class MfgGen
    {
        const string AllocWhSql = "select WhCode from mom_moallocate where AllocateId=?";

        public static ApiResult AppFromMo(WorkContext ctx, int moId, Dictionary<string, object> head, object[] lines)
        {
            VoucherKind kind = NeedKind(MaterialApp.KindName);
            CheckAppRequest(head, lines);
            MfgJob job = NewJob(ctx, kind, head, "production_order", moId);
            job.Sources = GenSources.Of(null, moId, lines);
            LoadAll(job, LoadMo);
            job.Src = OneDetail(job.Lines);
            job.RdCode = MfgReq.Text(head, "crdcode");
            job.DeptCode = Or(MfgReq.Text(head, "cdepcode"), CoRows.Col(job.Src, "MDeptCode"));
            AppArchives(ctx.Conn, job);
            return Insert(job);
        }

        // 登录前校验：表头只收 MfgReq.HeadKey 的字段（仓库可空，写到每一行），表体只收 source_line_id、quantity、cbatch、cbmemo。
        internal static void CheckAppRequest(Dictionary<string, object> head, object[] lines)
        {
            if (head != null)
            {
                foreach (KeyValuePair<string, object> kv in head)
                {
                    string low = kv.Key == null ? "" : kv.Key.ToLowerInvariant();
                    if (!MfgReq.HeadKey(low))
                    {
                        throw BridgeException.BadField(FieldPath.Join("head", kv.Key), "不能设置字段 " + kv.Key)
                            .WithHint(FieldPath.WritableHint);
                    }
                    if (!MfgReq.Plain(kv.Value))
                    {
                        throw BridgeException.BadField(FieldPath.Join("head", kv.Key), "字段 " + kv.Key + " 的值只能是字符串、数字或布尔");
                    }
                }
            }
            string date = MfgReq.Text(head, "ddate");
            if (date.Length > 0 && !MfgReq.IsDate(date))
            {
                throw BridgeException.BadField("head.ddate", "单据日期必须是 yyyy-MM-dd");
            }
            CheckAppLines(lines);
        }

        // 领料申请单的所有子件须同一订单行（表头写该行的订单数量）。
        static Dictionary<string, object> OneDetail(List<MfgLine> lines)
        {
            for (int i = 1; i < lines.Count; i++)
            {
                if (CoRows.Col(lines[i].Src, "MoDId") != CoRows.Col(lines[0].Src, "MoDId"))
                {
                    throw new BridgeException(400, "bad_request", "明细须属于同一生产订单行");
                }
            }
            return lines[0].Src;
        }

        static void CheckAppLines(object[] lines)
        {
            if (lines == null || lines.Length < 1 || lines.Length > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.BodyRange(1));
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    Dictionary<string, object> line = MfgReq.LineOf(lines[i], false);
                    if (!seen.Add(MfgReq.LineId(line)))
                    {
                        throw BridgeException.BadField("lines.source_line_id", "来源明细重复");
                    }
                    MfgReq.LineQty(line);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        // 仓库（给了才查）、收发类别（给了才查：出库类、末级）、部门。
        static void AppArchives(object conn, MfgJob job)
        {
            string wh = MfgReq.Text(job.Head, "cwhcode");
            if (wh.Length > 0 && Rows.One(conn, WhSql, new object[] { wh }) == null)
            {
                throw new BridgeException(400, "bad_request", "仓库不存在");
            }
            if (job.RdCode.Length > 0)
            {
                Dictionary<string, object> rd = Rows.One(conn, RdSql, new object[] { job.RdCode });
                if (rd == null || CoRows.Col(rd, "flag") != "0" || CoRows.Col(rd, "leaf") != "1")
                {
                    throw new BridgeException(400, "bad_request", "收发类别无效");
                }
            }
            if (job.DeptCode.Length > 0 && Rows.One(conn, DeptSql, new object[] { job.DeptCode }) == null)
            {
                throw new BridgeException(400, "bad_request", "部门不存在");
            }
        }

        // Insert 的表头、表体：领料申请单、参照领料申请单的材料出库（MaterialAppOut）、其余（MfgGenDom）。
        static void StampAll(MfgJob job, object domH, object domB)
        {
            if (MaterialApp.Handles(job.Kind))
            {
                AppHead(job, domH);
                AppBody(job, domB);
                return;
            }
            StampHead(job, domH);
            if (job.App != null)
            {
                OutAppHead(job, domH);
                OutAppBody(job, domB);
                return;
            }
            FillBody(job, domB);
        }

        static void AppHead(MfgJob job, object dom)
        {
            object row = DomRows.AddRow(dom);
            try
            {
                List<string> schema = DomRows.Schema(dom);
                string maker = job.Ctx.Session == null || job.Ctx.Session.OperatorName == null
                    ? "" : job.Ctx.Session.OperatorName.Trim();
                Put(dom, row, schema, "editprop", "A");
                Put(dom, row, schema, "id", "");
                Put(dom, row, schema, "ccode", "");
                Put(dom, row, schema, "ddate", job.Date);
                Copy(dom, row, schema, "crdcode", job.RdCode);
                Copy(dom, row, schema, "cdepcode", job.DeptCode);
                Copy(dom, row, schema, "cpersoncode", MfgReq.Text(job.Head, "cpersoncode"));
                Put(dom, row, schema, "iverifystate", "0");
                Put(dom, row, schema, "iswfcontrolled", "0");
                Put(dom, row, schema, "cmaker", maker);
                Put(dom, row, schema, "vt_id", MetaFieldsVt.Stamp(job.Ctx.Conn, job.Kind));
                Put(dom, row, schema, "csource", MaterialApp.MoSource);
                Put(dom, row, schema, "imquantity", CoRows.Col(job.Src, "MoQty"));
                Copy(dom, row, schema, "cmemo", MfgReq.Text(job.Head, "cmemo"));
                for (int n = 1; n <= 16; n++)
                {
                    string key = "cdefine" + n.ToString(CultureInfo.InvariantCulture);
                    Copy(dom, row, schema, key, MfgReq.Text(job.Head, key));
                }
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        // 行上的生产订单关联与材料出库参照生产订单相同（impoids / ipesodid = AllocateId，imoseq / ipesoseq = 订单行 SortSeq）。
        static void AppBody(MfgJob job, object dom)
        {
            List<string> schema = DomRows.Schema(dom);
            string wh = MfgReq.Text(job.Head, "cwhcode");
            for (int i = 0; i < job.Lines.Count; i++)
            {
                object row = DomRows.AddRow(dom);
                try
                {
                    MfgLine line = job.Lines[i];
                    Put(dom, row, schema, "editprop", "A");
                    Put(dom, row, schema, "autoid", "");
                    Put(dom, row, schema, "irowno", (i + 1).ToString(CultureInfo.InvariantCulture));
                    Put(dom, row, schema, "iquantity", line.Qty.ToString("0.######", CultureInfo.InvariantCulture));
                    Copy(dom, row, schema, "cwhcode", wh.Length > 0 ? wh : AllocWh(job.Ctx.Conn, line.Id));
                    Copy(dom, row, schema, "cbatch", line.Batch);
                    Copy(dom, row, schema, "cbmemo", line.Memo);
                    MoLink(job, line, dom, row, schema);
                    ApplyQty(job.Ctx.Conn, dom, row, schema);
                }
                finally
                {
                    ComUtil.ReleaseOne(row);
                }
            }
        }

        static void MoLink(MfgJob job, MfgLine line, object dom, object row, List<string> schema)
        {
            string alloc = line.Id.ToString(CultureInfo.InvariantCulture);
            Put(dom, row, schema, "cinvcode", CoRows.Col(line.Src, "InvCode"));
            Put(dom, row, schema, "impoids", alloc);
            Put(dom, row, schema, "cmocode", CoRows.Col(job.Src, "MoCode"));
            Put(dom, row, schema, "imoseq", CoRows.Col(job.Src, "MoSeq"));
            Put(dom, row, schema, "iopseq", CoRows.Col(line.Src, "OpSeq"));
            Put(dom, row, schema, "invcode", CoRows.Col(job.Src, "ProdCode"));
            Put(dom, row, schema, "ipesodid", alloc);
            Put(dom, row, schema, "ipesotype", "7");
            Put(dom, row, schema, "cpesocode", CoRows.Col(job.Src, "MoCode"));
            Put(dom, row, schema, "ipesoseq", CoRows.Col(job.Src, "MoSeq"));
        }

        static string AllocWh(object conn, int allocId)
        {
            string wh = Rows.Scalar(conn, AllocWhSql, new object[] { allocId });
            return wh == null ? "" : wh.Trim();
        }
    }
}
