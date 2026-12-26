using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 形态转换单（15）、组装单（13）、拆卸单（14）、调拨申请单（62）、盘点单（18）、领料申请单（64）、不合格品记录单（45）和处理单（46）的新增、审核、弃审、删除（StockMisc 分派）。
    // 同调拨单：USERPCO.VoucherCO 的 Insert 13 参、Delete / UnVerify 9 参，都在请求连接的 CoTrans 里（StockCall.RunAt）。
    // 审核：15、13、14、18、45 生成其他出入库单，走调拨同款 12 参 Verify + Scripting.Dictionary；
    // 62、46 与领料申请单（64）不生单，9 参。
    internal static partial class StockCo
    {
        static void StampProject(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, object domH)
        {
            Dictionary<string, string> cells = StockLimit.ProjectCells(new StockProject(ctx), kind, head, null);
            foreach (KeyValuePair<string, string> kv in cells ?? new Dictionary<string, string>())
            {
                StockDom.SetHeadValue(domH, kv.Key, kv.Value);
            }
        }

        internal static ApiResult MiscCreate(WorkContext ctx, VoucherKind kind,
            Dictionary<string, object> head, object[] lines)
        {
            RequireSt(kind);
            object co = null;
            object domH = null;
            object domB = null;
            object pos = null;
            object msg = null;
            try
            {
                string maker = ctx.Session.OperatorName == null ? "" : ctx.Session.OperatorName.Trim();
                string billDate = ctx.Item == null || ctx.Item.Date == null ? "" : ctx.Item.Date.Trim();
                domH = StockDom.MiscHead(ctx.Conn, kind, StockDom.KitHead(kind, head, lines), maker, billDate);
                StampProject(ctx, kind, head, domH);
                Dictionary<string, object> seeds = HeadSeeds(domH);
                string wh = StockMsg.Col(seeds, "cWhCode");
                if (kind.StType == "18")
                {
                    StockDom.RefuseOpenCheck(ctx.Conn, wh);
                }
                domB = StockDom.MiscBody(ctx.Conn, kind, lines, wh);
                StockBins.CheckNew(ctx.Conn, kind, domH, domB);
                pos = Rows.NewDom();
                msg = Rows.NewDom();
                co = StockCall.OpenCo(ctx);
                string code = StockCall.NewCode(ctx, co, kind, seeds, domB);
                StockDom.SetHeadValue(domH, kind.CodeColumn, code);
                int[] refs;
                object[] args = StockCall.InsertArgs(kind, StockCall.Forms(domH, domB, pos, ctx.Conn, msg), out refs);
                return InsertNew(ctx, co, kind, StockCall.AtFor("Insert", args, refs, null), domH);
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

        internal static ApiResult MiscVerify(WorkContext ctx, VoucherKind kind, int id, string action)
        {
            RequireSt(kind);
            if (action != "verify" && action != "unverify")
            {
                throw new BridgeException(400, "bad_request", "action 只能是 verify 或 unverify");
            }
            bool undo = action == "unverify";
            Dictionary<string, object> before = StockMisc.Head(ctx.Conn, kind, id);
            if (before == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            RefuseBefore(before, action, kind);
            if (undo)
            {
                StockMisc.RefuseUndo(ctx.Conn, kind, before);
            }
            else
            {
                StockMisc.RefuseNoCheckType(kind, before);
            }
            Gate(ctx.Conn, kind, before);
            string ufts = StockCall.Ufts(ctx.Conn, kind, id);
            string code = StockMsg.Col(before, kind.CodeColumn);
            if (!undo && StockMisc.MakesVouch(kind.StType))
            {
                return MiscMake(ctx, kind, id, ufts, code);
            }
            return MiscPlain(ctx, kind, id, action, ufts, code);
        }

        // 12 参 Verify：MakeWheres 槽传 DispatchWrapper(null)，字典的键是生成的 09/08 主键（同调拨）；不合格品记录单的生成单在事务里按库认定，响应和预演都用它。
        static ApiResult MiscMake(WorkContext ctx, VoucherKind kind, int id, string ufts, string code)
        {
            object co = null;
            object msg = null;
            object dict = null;
            object made = null;
            object wheres = null;
            try
            {
                co = StockCall.OpenCo(ctx);
                msg = Rows.NewDom();
                int[] refs;
                object[] args = StockCall.TransferVerifyArgs(kind, id, ctx.Conn, ufts, msg, out refs);
                dict = args[11];
                wheres = args[9];
                StockAt at = StockCall.AtFor("Verify", args, refs, ufts);
                if (kind.StType == StockScrap.RecordSt)
                {
                    at.After = delegate(object conn)
                    {
                        at.Made = StockMisc.Made(conn, kind, code, false);
                        StockScrap.RequireMade(at.Made);
                    };
                }
                StockCall.RunAt(ctx, co, at);
                made = args[11];
                wheres = args[9];
                List<Dictionary<string, object>> generated = at.Made != null ? StockCall.Generated(at.Made)
                    : ReadGenerated(ctx, made == null ? dict : made);
                return MiscDone(ctx, kind, id, "verify", generated);
            }
            finally
            {
                ReleaseSlot(wheres, ctx.Conn);
                if (made != null && !object.ReferenceEquals(made, dict))
                {
                    ComUtil.Final(made);
                }
                ComUtil.Final(dict);
                ComUtil.Final(msg);
                ComUtil.Final(co);
            }
        }

        static ApiResult MiscPlain(WorkContext ctx, VoucherKind kind, int id, string action, string ufts, string code)
        {
            object co = null;
            object msg = null;
            try
            {
                co = StockCall.OpenCo(ctx);
                msg = Rows.NewDom();
                int[] refs;
                object[] args = StockCall.VerifyArgs(kind, id, ctx.Conn, ufts, msg, out refs);
                StockAt at = StockCall.AtFor(action == "verify" ? "Verify" : "UnVerify", args, refs, ufts);
                if (action == "unverify" && StockMisc.MakesVouch(kind.StType))
                {
                    StockPosGuard.ClearMade(ctx, co, at, kind, code);
                }
                StockCall.RunAt(ctx, co, at);
                return MiscDone(ctx, kind, id, action, null);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(co);
            }
        }

        // 提交后在新连接上回读审核人；读不到或不符按 RefuseAfter 报 504（同 StockCo.Verify）。
        static ApiResult MiscDone(WorkContext ctx, VoucherKind kind, int id, string action,
            List<Dictionary<string, object>> generated)
        {
            Dictionary<string, object> after = Reread(ctx, kind, id);
            RefuseAfter(after, action, ctx.Session.OperatorName, kind);
            return StockMsg.Verified(ctx.Item, kind, id, action, after, generated);
        }

        // 只删未审核的；调拨申请单另要未关闭、没有生成调拨单。有货位记录时同 StockCo.Delete 先 ClearPosition。
        internal static ApiResult MiscDelete(WorkContext ctx, VoucherKind kind, int id)
        {
            RequireSt(kind);
            Dictionary<string, object> before = StockMisc.Head(ctx.Conn, kind, id);
            if (before == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (StockMsg.Col(before, kind.VerifierColumn).Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            StockMisc.RefuseEdit(kind, before);
            // 领料申请单、不合格品单据删除同修改、审核过审批流闸门（受审批流控制的单据不删）；其余类型不查。
            if (MaterialApp.Handles(kind) || StockScrap.Is(kind.StType))
            {
                Gate(ctx.Conn, kind, before);
            }
            string ufts = StockCall.Ufts(ctx.Conn, kind, id);
            object co = null;
            object msg = null;
            try
            {
                co = StockCall.OpenCo(ctx);
                msg = Rows.NewDom();
                int[] refs;
                object[] args = StockCall.VerifyArgs(kind, id, ctx.Conn, ufts, msg, out refs);
                StockAt at = StockCall.AtFor("Delete", args, refs, ufts);
                StockPosGuard.RunDelete(ctx, co, at, kind, id);
                if (Reread(ctx, kind, id) != null)
                {
                    throw CommitReadback.Mismatch("单据仍在");
                }
                return StockMsg.Gone(kind, id);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(co);
            }
        }

        static Dictionary<string, object> Reread(WorkContext ctx, VoucherKind kind, int id)
        {
            return Reread(ctx, kind, id, "已提交但未能回读确认，标识 " + id.ToString(CultureInfo.InvariantCulture));
        }

        // 提交后回读表头；任何读取错误都是结果未知（504），unknown 是给调用方的说明，要带单据标识。
        static Dictionary<string, object> Reread(WorkContext ctx, VoucherKind kind, int id, string unknown)
        {
            try
            {
                return ReadBack(ctx, kind, id);
            }
            catch (Exception ex)
            {
                throw EditMsg.Lost(ctx, ex, unknown);
            }
        }

        static Dictionary<string, object> ReadBack(WorkContext ctx, VoucherKind kind, int id)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                return Rows.One(conn, HeadSql(kind, false, false), new object[] { id });
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }
    }
}
