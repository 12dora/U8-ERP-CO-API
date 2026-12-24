using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 新增库存单据时保存序列号（StockCo.Create、无来源材料出库 MfgGen.InsertFree）。
    // Precheck（取单号 StockCall.NewCode 之前，被拒的请求不占单号）：账套选项、存货档案（StockSnCheck）。
    // Wrap 包住 Insert 的 StockAt，After（Insert 之后、提交之前，同一事务）：按新单主键用 U8 序列号组件 UFSTSNCO.clsUFSTSNCO 保存
    // （Init → Load 取 U8 自己按数量排好的空行 → 填 cinvsn → Save，bSelfTran=false 不自行提交），再核对明细行数。
    // 不直接写 ST_SNDetail_* / ST_SNState；审核、弃审、删除时序列号状态由 U8 自己改（见 u8-notes「序列号」）。
    internal sealed class StockSnJob
    {
        public WorkContext Ctx;
        public VoucherKind Kind;
        public StockSnSpec Spec;
        public StockSnPlan Plan;
        public object[] Lines;
        public StockAt At;
        public StockCheck InnerAfter;

        public void After(object conn)
        {
            if (InnerAfter != null)
            {
                InnerAfter(conn);
            }
            StockSnSave.Save(conn, this);
        }
    }

    internal static class StockSnSave
    {
        internal const string ProgId = "UFSTSNCO.clsUFSTSNCO";

        // 在 StockCall.NewCode 之前调；请求没带 serials 时什么也不做。
        public static void Precheck(WorkContext ctx, VoucherKind kind, object[] lines)
        {
            StockSnPlan plan = PlanOf(ctx, kind, lines);
            if (plan != null)
            {
                StockSnCheck.Run(ctx.Conn, plan, lines);
            }
        }

        // 请求没带 serials 时原样返回 at。
        public static StockAt Wrap(WorkContext ctx, VoucherKind kind, object[] lines, StockAt at)
        {
            StockSnPlan plan = PlanOf(ctx, kind, lines);
            if (plan == null)
            {
                return at;
            }
            StockSnJob job = new StockSnJob();
            job.Ctx = ctx;
            job.Kind = kind;
            job.Spec = StockSn.Find(kind);
            job.Plan = plan;
            job.Lines = lines;
            job.At = at;
            job.InnerAfter = at.After;
            at.After = job.After;
            return at;
        }

        static StockSnPlan PlanOf(WorkContext ctx, VoucherKind kind, object[] lines)
        {
            StockSnPlan plan = ctx == null || ctx.Item == null ? null : ctx.Item.Serials;
            if (plan != null && (StockSn.Find(kind) == null || lines == null || plan.Lines.Length != lines.Length))
            {
                throw new BridgeException(400, "bad_request", "该单据类型新增时不能填 serials");
            }
            return plan;
        }

        internal static void Save(object conn, StockSnJob job)
        {
            int id = StockCall.NewId(job.Ctx, job.At.Args[6]);
            if (id <= 0)
            {
                throw new BridgeException(409, "u8_rejected", "未能确定新单主键，序列号没有保存");
            }
            List<int> lineIds = LineIds(conn, job.Spec, id, job.Lines.Length);
            object sn = null;
            object head = null;
            object body = null;
            object snDom = null;
            try
            {
                sn = Open(job.Ctx, conn);
                head = AdoXml.LoadDom(conn, "select * from " + job.Spec.HeadView + " where id=?", id);
                body = AdoXml.LoadDom(conn, "select * from " + job.Spec.BodyView + " where id=?", id);
                snDom = StockSnDom.Build(job, sn, conn, head, body, lineIds);
                Call(job, sn, conn, head, body, snDom);
            }
            finally
            {
                ComUtil.Final(snDom);
                ComUtil.Final(body);
                ComUtil.Final(head);
                ComUtil.Final(sn);
            }
            Confirm(conn, job.Spec, id, job.Plan.Count);
        }

        // 新单表体主键按主键排序，与请求明细行一一对应（StockDom 按请求顺序逐行追加）。行数不符不保存。
        static List<int> LineIds(object conn, StockSnSpec spec, int id, int expected)
        {
            string sql = "select " + spec.BodyKey + " as k from " + spec.BodyTable + " where " + spec.BodyFk + "=? order by " + spec.BodyKey;
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, sql, new object[] { id });
            List<int> ids = new List<int>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                ids.Add(CoRows.AsId(CoRows.Col(rows[i], "k")));
            }
            if (ids.Count != expected)
            {
                throw new BridgeException(409, "state_mismatch", "新单表体行数与请求不符，序列号没有保存");
            }
            return ids;
        }

        // Init(login, cn, err)，by-ref {0,1,2}。
        static object Open(WorkContext ctx, object conn)
        {
            object sn = ComUtil.Create(ProgId);
            if (sn == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 序列号组件未注册");
            }
            object[] args = new object[] { ctx.Session.Login, conn, "" };
            try
            {
                object ret = ComUtil.CallRef(sn, "Init", args, new int[] { 0, 1, 2 });
                string err = Values.Text(args[2]).Trim();
                if (!Values.Flag(ret) || err.Length > 0)
                {
                    StockCall.AddDetail(ctx, "SN Init " + err);
                    throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "初始化序列号组件失败");
                }
                object keep = sn;
                sn = null;
                return keep;
            }
            finally
            {
                StockCall.SeenConn(ctx, conn, args, 1);
                ComUtil.Final(sn);
            }
        }

        // Save(cn, 单据类型, 操作, 表头, 表体, 序列号, err, bSelfTran=false)，by-ref {0..7}。操作串实测不影响结果，按 editprop 增删。
        static void Call(StockSnJob job, object sn, object conn, object head, object body, object snDom)
        {
            WorkContext ctx = job.Ctx;
            object[] args = new object[] { conn, job.Spec.StType, "add", head, body, snDom, "", false };
            try
            {
                object ret = ComUtil.CallRef(sn, "Save", args, new int[] { 0, 1, 2, 3, 4, 5, 6, 7 });
                string err = Values.Text(args[6]).Trim();
                if (!Values.Flag(ret) || err.Length > 0)
                {
                    StockCall.AddDetail(ctx, "SN Save " + err);
                    throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "U8 拒绝保存序列号");
                }
            }
            finally
            {
                StockCall.SeenConn(ctx, conn, args, 0);
                Release(args, 3, head);
                Release(args, 4, body);
                Release(args, 5, snDom);
            }
        }

        // 删除单据前清掉它的序列号（StockSnDel）：Save_Batch(cn, 短码, "del", 主键, ufts, err, false)，by-ref {0..6}。
        internal static void DropAll(WorkContext ctx, object conn, StockSnSpec spec, int id, string ufts)
        {
            object sn = Open(ctx, conn);
            object[] args = new object[] { conn, spec.StType, "del", id.ToString(CultureInfo.InvariantCulture), ufts, "", false };
            try
            {
                object ret = ComUtil.CallRef(sn, "Save_Batch", args, new int[] { 0, 1, 2, 3, 4, 5, 6 });
                string err = Values.Text(args[5]).Trim();
                if (!Values.Flag(ret) || err.Length > 0)
                {
                    StockCall.AddDetail(ctx, "SN del " + err);
                    throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "U8 删除序列号失败");
                }
            }
            finally
            {
                StockCall.SeenConn(ctx, conn, args, 0);
                ComUtil.Final(sn);
            }
        }

        // 序列号明细行数等于请求的序列号个数，否则回滚。
        static void Confirm(object conn, StockSnSpec spec, int id, int count)
        {
            string got = Rows.Scalar(conn, "select count(*) from " + spec.Detail + " where iVouchID=?", new object[] { id });
            int n;
            if (!int.TryParse((got ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n != count)
            {
                throw new BridgeException(409, "state_mismatch", "序列号保存后回读行数不符（应为 "
                    + count.ToString(CultureInfo.InvariantCulture) + "）");
            }
        }

        internal static void Release(object[] args, int at, object original)
        {
            object seen = args[at];
            if (seen != null && !object.ReferenceEquals(seen, original))
            {
                ComUtil.Final(seen);
                args[at] = original;
            }
        }
    }
}
