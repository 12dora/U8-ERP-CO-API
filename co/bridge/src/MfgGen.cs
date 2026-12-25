using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 材料出库参照生产订单子件、产成品入库参照产品检验单或产品不良品处理单（MfgGenRej）：空白 DOM 手工填好后
    // VoucherCO.Insert（11 / 10），U8 自己回写 mom_moallocate.IssQty、mom_orderdetail.QualifiedInQty、QMCHECKVOUCHER.FsumQuantity。
    internal static partial class MfgGen
    {
        const string CheckSource = "qm_product_check";
        const string MoSource = "production_order";

        // 参照生产订单（id 是 MoId）；一张或多张来源（GenSources）同一条路径。
        public static ApiResult MaterialOut(WorkContext ctx, int sourceId, Dictionary<string, object> head, object[] lines)
        {
            string source = SourceOf(ctx, MoSource);
            // 参照领料申请单（MaterialAppOut，id 是申请单 ID）。
            if (source == U8Co.MaterialApp.KindName)
            {
                return OutFromApp(ctx, sourceId, head, lines);
            }
            MfgJob job = NewJob(ctx, NeedKind("material_out"), head, source, sourceId);
            TakeSources(job, lines);
            LoadAll(job, LoadMo);
            Settle(job, false);
            GuardOut(job);
            return Insert(job);
        }

        // 参照产品检验单、产品不良品处理单（MfgGenRej）或生产订单（MfgGenMo）。
        public static ApiResult ProductIn(WorkContext ctx, int sourceId, Dictionary<string, object> head, object[] lines)
        {
            string source = SourceOf(ctx, CheckSource);
            MfgJob job = NewJob(ctx, NeedKind("product_in"), head, source, sourceId);
            TakeSources(job, lines);
            job.Capped = !job.Red && !OverAllowed(ctx.Conn);
            LoadAll(job, InLoader(source));
            Settle(job, true);
            GuardIn(job, job.Capped);
            return Insert(job);
        }

        static LoadSource InLoader(string source)
        {
            if (source == RejSrc.Product.Source)
            {
                return LoadReject;
            }
            return source == MoSource ? new LoadSource(LoadMoLines) : LoadCheck;
        }

        static string SourceOf(WorkContext ctx, string fallback)
        {
            return ctx.Item != null && ctx.Item.Source != null && ctx.Item.Source.Name != null ? ctx.Item.Source.Name : fallback;
        }

        static void TakeSources(MfgJob job, object[] lines)
        {
            WorkItem item = job.Ctx.Item;
            job.Multi = item != null && item.GenSources != null;
            job.Sources = GenSources.Of(item, job.SourceId, lines);
            MfgReq.CheckSources(job.Kind, job.Head, job.Sources, job.Multi, job.Source.Name);
            job.Red = StockCo.RedHead(job.Head);
        }

        // 收发类别、部门（缺省取第一行的订单部门）和档案。
        static void Settle(MfgJob job, bool inbound)
        {
            job.RdCode = MfgReq.NeedRd(job.Head, inbound);
            job.DeptCode = Or(MfgReq.Text(job.Head, "cdepcode"), CoRows.Col(job.Src, "MDeptCode"));
            CheckArchives(job.Ctx.Conn, job, inbound);
        }

        static MfgJob NewJob(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, string source, int sourceId)
        {
            MfgJob job = new MfgJob();
            job.Ctx = ctx;
            job.Kind = kind;
            job.Head = head;
            job.Source = NeedKind(source);
            job.SourceId = sourceId;
            job.Lines = new List<MfgLine>();
            string date = MfgReq.Text(head, "ddate");
            if (date.Length == 0)
            {
                date = ctx.Item == null || ctx.Item.Date == null ? "" : ctx.Item.Date.Trim();
            }
            job.Date = date;
            return job;
        }

        static ApiResult Insert(MfgJob job)
        {
            WorkContext ctx = job.Ctx;
            // 领料申请单没有货位。
            if (!U8Co.MaterialApp.Handles(job.Kind))
            {
                CheckPositions(ctx.Conn, job);
            }
            object co = null;
            object domH = null;
            object domB = null;
            object pos = null;
            object msg = null;
            try
            {
                domH = Blank(ctx.Conn, job.Kind, true);
                domB = Blank(ctx.Conn, job.Kind, false);
                StampAll(job, domH, domB);
                StockProject.Stamp(ctx, domB, GenSources.AllLines(ctx.Item));
                pos = Rows.NewDom();
                msg = Rows.NewDom();
                co = StockCall.OpenCo(ctx);
                string code = StockCall.NewCode(ctx, co, job.Kind, HeadSeeds(domH));
                StockDom.SetHeadValue(domH, "cCode", code);
                int[] refs;
                object[] args = StockCall.InsertArgs(job.Kind, StockCall.Forms(domH, domB, pos, ctx.Conn, msg), out refs);
                StockAt at = StockCall.AtFor("Insert", args, refs, null);
                at.Before = job.Before;
                at.After = job.After;
                TouchSources(job);
                return RunSaved(job, co, StockPosLines.WrapNew(ctx, co, job.Kind, at), domH);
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

        static void TouchSources(MfgJob job)
        {
            DryRun.Touched(job.Source, job.SourceId);
            for (int i = 1; job.Sources != null && i < job.Sources.Length; i++)
            {
                DryRun.Touched(job.Source, job.Sources[i].Id);
            }
        }

        static object Blank(object conn, VoucherKind kind, bool head)
        {
            string view = StockDom.ViewName(kind.StType, head);
            if (view == null)
            {
                throw new BridgeException(500, "internal", "单据类型配置无效");
            }
            string alias = head ? "m" : "d";
            string sql = "select '' as editprop, " + alias + ".* from " + view + " " + alias + " with(nolock) where 1=2";
            return DomRows.Blank(conn, sql);
        }

        // 编号种子取填好后的表头（cVouchType、cBusType、dDate 等）。
        static Dictionary<string, object> HeadSeeds(object dom)
        {
            List<Dictionary<string, object>> rows = Rows.FromDom(dom, 1);
            if (rows == null || rows.Count == 0)
            {
                throw new BridgeException(500, "internal", "表头模板没有行");
            }
            return rows[0];
        }

        // 执行 Insert。提交前先认定新单（SavedVoucher.Settle：主键只认 U8 给的，单号按主键读回），再做 at 上原有的核对；
        // 核对、预演、幂等登记和响应都用认定的主键和单号。提交后按主键在新连接上回读。
        static ApiResult RunSaved(MfgJob job, object co, StockAt at, object domH)
        {
            StockCheck before = at.Before;
            StockCheck after = at.After;
            int max = -1;
            at.Before = delegate(object conn)
            {
                max = SavedVoucher.MaxBefore(conn, job.Kind.Name);
                if (before != null)
                {
                    before(conn);
                }
            };
            at.After = delegate(object conn)
            {
                SettleNew(job, conn, SavedVoucher.Ask(job.Kind.Name, at.Args[6], domH, job.Kind.IdColumn, max));
                at.Args[6] = job.NewId;
                if (after != null)
                {
                    after(conn);
                }
            };
            StockCall.RunAt(job.Ctx, co, at);
            return AfterSaved(job, job.NewId, job.NewCode);
        }

        static void SettleNew(MfgJob job, object conn, SavedAsk ask)
        {
            job.NewId = SavedVoucher.Settle(conn, job.Ctx.Item, ask);
            job.NewCode = ask.SavedCode;
            IdemMark.Result(job.Kind.Name, job.NewId, job.NewCode);
        }

        static int FreshId(WorkContext ctx, VoucherKind kind, int id)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                string sql = "select convert(varchar(20), " + kind.IdColumn + ") from " + kind.HeadTable
                    + " where " + kind.IdColumn + "=?";
                List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { id }, 2);
                if (rows == null || rows.Count != 1)
                {
                    return 0;
                }
                foreach (object value in rows[0].Values)
                {
                    return CoRows.AsId(value);
                }
                return 0;
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        static ApiResult AfterSaved(MfgJob job, int id, string code)
        {
            try
            {
                ApiResult saved = EditMsg.Saved(job.Ctx, job.Kind, id, job.Source, job.SourceId);
                if (job.Multi)
                {
                    saved.Body["source_ids"] = GenSources.Ids(job.Sources);
                }
                return saved;
            }
            catch (Exception ex)
            {
                BridgeException bridge = ex as BridgeException;
                if (bridge != null && bridge.Code == "outcome_unknown")
                {
                    throw;
                }
                CoRows.Note(job.Ctx.Item, "Saved " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", Unknown(id, code));
            }
        }

        static string Unknown(int id, string code)
        {
            string msg = "已保存但未能确定单据标识";
            string no = code == null ? "" : code.Trim();
            if (no.Length > 0)
            {
                msg = msg + "，单号 " + no;
            }
            if (id > 0)
            {
                msg = msg + "，标识 " + id.ToString(CultureInfo.InvariantCulture);
            }
            return msg;
        }

        static VoucherKind NeedKind(string name)
        {
            VoucherKind kind = Kinds.Find(name);
            if (kind == null)
            {
                throw new BridgeException(500, "internal", "单据类型配置无效");
            }
            return kind;
        }

        static string Or(string value, string fallback)
        {
            if (value != null && value.Length > 0)
            {
                return value;
            }
            return fallback ?? "";
        }

        sealed class MfgJob
        {
            public WorkContext Ctx;
            public VoucherKind Kind;
            public Dictionary<string, object> Head;
            public VoucherKind Source;
            public int SourceId;
            public string Date;
            public string RdCode;
            public string DeptCode;
            public Dictionary<string, object> Src;
            public List<MfgLine> Lines;
            // 本次参照的来源；Multi 表示请求用的是 sources。
            public GenSource[] Sources;
            public bool Multi;
            // 红字（退料、退回产成品）：请求数量为正，写入时取负。
            public bool Red;
            // 产成品入库按来源剩余拦（MfgGenGuard 的超量规则）。
            public bool Capped;
            // 参照领料申请单的材料出库（MaterialAppOut）：来源申请单的表头。
            public Dictionary<string, object> App;
            // 事务里的回写核对，为空则不核对。
            public StockCheck Before;
            public StockCheck After;
            // 提交前认定的新单主键和单号（RunSaved），事务里的核对（AppGuard、SubGuard）按它找新单据。
            public int NewId;
            public string NewCode;

            public int Sign
            {
                get { return Red ? -1 : 1; }
            }
        }

        internal sealed class MfgLine
        {
            public int Id;
            public decimal Qty;
            public string Batch;
            public string Pos;
            public string Memo;
            // 该行的来源：子件 / 检验单 / 处理单各列，加上该行自己的生产订单（MoId、MoCode）和订单行（MoDId、MoSeq）。
            public Dictionary<string, object> Src;
            public int SourceId;
            // 请求里的位置（lines.<j> 或 sources.<i>.lines.<j>），报错用。
            public string At;
            // 合并检验的来源行（MfgGenMerge）。
            public bool Merged;
            // 出库存货是替代料时的 mom_moallocatesub 主键。
            public string Sub;
            // 替代料出库时被替代的子件数量（SubstitutedQty）。
            public decimal Replaced;
        }
    }
}
