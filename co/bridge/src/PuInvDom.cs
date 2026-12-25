using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购发票的 CO 会话、空白 DOM 与保存事务。表头表体属性见 PuInvBody。
    internal static partial class PuInv
    {
        const string BilledSql = "select convert(varchar(40), isnull(iSumBillQuantity,0)) from rdrecords01 where AutoID=?";

        // Info_PU.Init(login, "普通采购", pt) 引用 {0}；VoucherCO_PU.Init(vt, login, conn, info, true, bill, "普通采购", 0, "", pt)
        // 引用 {1..7}；pt 是采购类型编码（PuSession.InitType）；bOutTrans=true，事务由桥管。发票 vt 4 + PuBillType.Key，到货单 vt 2 + "0"。
        internal static void Open(WorkContext ctx, int vt, string bill, out object info, out object co)
        {
            Open(ctx, vt, bill, true, out info, out co);
        }

        // 同上，bPositive 由调用方给：红字采购发票（PuInvRed）传 false。
        internal static void Open(WorkContext ctx, int vt, string bill, bool positive, out object info, out object co)
        {
            info = ComUtil.Create("Info_PU.ClsS_Infor");
            co = ComUtil.Create("VoucherCO_PU.clsVoucherCO_PU");
            if (info == null || co == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 组件未注册");
            }
            object login = ctx.Session.Login;
            string pt = PuSession.InitType(ctx);
            object[] infoArgs = new object[] { login, "普通采购", pt };
            object infoRet = ComUtil.CallRef(info, "Init", infoArgs, new int[] { 0 });
            CoRows.LoginBack(ctx, login, infoArgs[0]);
            string infoMsg = Values.Text(infoRet).Trim();
            if (infoMsg.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", infoMsg);
            }
            object[] args = new object[] { vt, login, ctx.Conn, info, positive, bill, "普通采购", 0, "", pt };
            ComUtil.CallRef(co, "Init", args, new int[] { 1, 2, 3, 4, 5, 6, 7 });
            if (args[2] != null && !object.ReferenceEquals(ctx.Conn, args[2]))
            {
                CoRows.Note(ctx.Item, "Init 更换了连接");
            }
            CoRows.LoginBack(ctx, login, args[1]);
            CoRows.ReleaseIfNew(ctx.Conn, args[2]);
            CoRows.ReleaseIfNew(info, args[3]);
            ComUtil.Set(co, "bOutTrans", true);
        }

        static ApiResult Save(InvJob job)
        {
            WorkContext ctx = job.Ctx;
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                ctx.PuInitType = PuGenHead.Pick(job.Head, "cptcode", CoRows.Col(job.Rd, "cPTCode"));
                Open(ctx, 4, PuBillType.Key(job.BillType), job.Red ? RedGenPositive : true, out info, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                ReadBlank(co, doms, ctx.Item);
                StampHead(job, doms[0]);
                if (job.Red)
                {
                    MarkRedHead(doms[0]);
                }
                FillBody(job, doms[1]);
                int id = SaveTran(job, co, doms);
                return AfterSaved(job, id);
            }
            finally
            {
                ComUtil.Final(doms[1]);
                ComUtil.Final(doms[0]);
                ComUtil.Final(co);
                ComUtil.Final(info);
            }
        }

        // GetVoucherDataById(h, b, "", 0, "") 引用 {0,1,4}：只回 schema、没有 z:row。不要用视图 where 1=2 的空白，
        // 那样 VoucherSave2 报「类型不匹配」。
        internal static void ReadBlank(object co, object[] doms, WorkItem item)
        {
            object[] args = new object[] { doms[0], doms[1], "", 0, "" };
            object ret = ComUtil.CallRef(co, "GetVoucherDataById", args, new int[] { 0, 1, 4 });
            CoRows.Swap(doms, 0, args[0]);
            CoRows.Swap(doms, 1, args[1]);
            CoRows.Note(item, "GetVoucherDataById 0 " + Values.Text(ret));
            if (DomRows.Schema(doms[0]).Count == 0 || DomRows.Schema(doms[1]).Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有返回单据模板");
            }
        }

        // VoucherSave2(h, b, 2, curId) 引用 {3}：返回空为成功，curId 是新 PBVID。提交前在同一事务里核对入库行累计开票数量。
        static int SaveTran(InvJob job, object co, object[] doms)
        {
            WorkContext ctx = job.Ctx;
            bool open = false;
            try
            {
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                ReadBilled(ctx.Conn, job);
                int max = SavedVoucher.MaxBefore(ctx.Conn, job.Kind.Name);
                object[] args = new object[] { doms[0], doms[1], (short)2, "" };
                object ret = ComUtil.CallRef(co, "VoucherSave2", args, new int[] { 3 });
                ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
                string msg = Values.Text(ret).Trim();
                CoRows.Note(ctx.Item, "VoucherSave2 " + (msg.Length == 0 ? "ok" : msg));
                if (msg.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", msg);
                }
                SavedAsk saved = SavedVoucher.ConfirmInvoice(ctx, job.BillType, args[3], doms[0], max);
                job.Code = saved.SavedCode;
                StockCall.AfterCheck(ctx, delegate(object conn) { RequireBilled(conn, job, saved.Id); }, "发票号 " + job.Code);
                DocMark.Created(ctx.Conn, job.Kind, saved.Id, saved.SavedCode);
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
                return saved.Id;
            }
            catch (Exception)
            {
                CoRows.CatchTran(ctx.Conn, ctx.Item, open);
                throw;
            }
        }

        // 保存前在同一事务里重读累计开票数量与订单行累计开票数量作核对基准，并再查一次剩余可开票数量。
        static void ReadBilled(object conn, InvJob job)
        {
            job.PoInvBefore = new Dictionary<int, decimal>();
            job.PoInvDelta = new Dictionary<int, decimal>();
            PuSrcLock locks = new PuSrcLock();
            for (int i = 0; i < job.Lines.Count; i++)
            {
                locks.Add(PuSrcLock.Receipt, job.Lines[i].RdsId)
                    .Add(PuSrcLock.Order, CoRows.AsId(CoRows.Col(job.Lines[i].Src, "PoLine")));
            }
            locks.Take(conn);
            for (int i = 0; i < job.Lines.Count; i++)
            {
                InvLine line = job.Lines[i];
                if (line.RdsId > 0)
                {
                    line.Billed = Num(Rows.Scalar(conn, BilledSql, new object[] { line.RdsId }));
                    RequireLeft(line);
                }
                int poLine = CoRows.AsId(CoRows.Col(line.Src, "PoLine"));
                if (poLine > 0)
                {
                    if (!job.PoInvBefore.ContainsKey(poLine))
                    {
                        job.PoInvBefore[poLine] = Num(Rows.Scalar(conn, PoInvSql, new object[] { poLine }));
                    }
                    AddPos(job.PoInvDelta, poLine, line.Qty);
                }
            }
        }

        // U8 没把本次数量加到 iSumBillQuantity / PO_Podetails.iInvQTY 就不提交，免得留下删不回去的发票。
        static void RequireBilled(object conn, InvJob job, int id)
        {
            if (job.Source == null)
            {
                RequireFree(conn, job, id);
                return;
            }
            for (int i = 0; i < job.Lines.Count; i++)
            {
                InvLine line = job.Lines[i];
                if (line.RdsId <= 0)
                {
                    continue;
                }
                decimal now = Num(Rows.Scalar(conn, BilledSql, new object[] { line.RdsId }));
                if (!StockUnits.QtySame(now - line.Billed, line.Qty))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 没有回写入库单累计开票数量");
                }
            }
            foreach (KeyValuePair<int, decimal> kv in job.PoInvDelta)
            {
                decimal now = Num(Rows.Scalar(conn, PoInvSql, new object[] { kv.Key }));
                decimal want = job.PoInvBefore[kv.Key] + kv.Value;
                if (!StockUnits.QtySame(now, want))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 没有回写采购订单行累计开票数量");
                }
            }
        }

        // 已提交。主键在提交前已认定（SavedVoucher）；回读失败是 504。
        static ApiResult AfterSaved(InvJob job, int id)
        {
            WorkContext ctx = job.Ctx;
            try
            {
                return EditMsg.Saved(ctx, job.Kind, id, job.Source, job.RdId);
            }
            catch (Exception ex)
            {
                string text = "已保存但未能确定单据标识，发票号 " + job.Code;
                text = text + "，标识 " + id.ToString(CultureInfo.InvariantCulture);
                throw EditMsg.Lost(ctx, ex, text);
            }
        }

        static void Copy(object dom, object row, List<string> schema, string name, string value)
        {
            if (value == null || value.Length == 0)
            {
                return;
            }
            Put(dom, row, schema, name, value);
        }

        static void Put(object dom, object row, List<string> schema, string name, string value)
        {
            StockDom.SetCell(dom, row, name, value ?? "", schema);
        }

        static string Or(string value, string fallback)
        {
            return value != null && value.Length > 0 ? value : fallback;
        }
    }
}
