using System.Collections.Generic;

namespace U8Co
{
    // 限额领料单的审核（结束本轮）和删除。新增、修改走 StockMisc 的共用路径，关闭、打开走 VoucherClose。
    // 都在请求连接的一个外层事务里：没有外层事务时，U8 失败的调用会留下部分写入。
    internal static partial class StockCo
    {
        // 限额领料单自己的审核、删除；其他路由返回 null，走 StockMisc 的共用路径。
        internal static ApiResult LimitRoute(WorkContext ctx, VoucherKind kind, string path)
        {
            if (path == "/u8co/v1/vouchers/verify")
            {
                return LimitVerify(ctx, kind, ctx.Item.Id, ctx.Item.Action);
            }
            return path == "/u8co/v1/vouchers/delete" ? LimitDelete(ctx, kind, ctx.Item.Id) : null;
        }

        // VouchCheck：清空本次出库、签收数量和行上的出库单号、分单号，之后可以领下一轮。U8 没有弃审。
        internal static ApiResult LimitVerify(WorkContext ctx, VoucherKind kind, int id, string action)
        {
            if (action != "verify")
            {
                throw new BridgeException(400, "bad_request", "限额领料单没有弃审");
            }
            LimitHead(ctx, kind, id);
            LimitRun(ctx, kind, id, "VouchCheck", delegate(object co, StockAt at)
            {
                at.Before = delegate(object conn)
                {
                    List<Dictionary<string, object>> open = StockLimit.Outs(conn, id, StockLimit.LockSource(conn, id), true);
                    PermCheck.Reload(ctx);
                    StockLimit.RequireRoundDone(open, delegate(Dictionary<string, object> row) { return StockLimit.SeenCode(ctx, row); });
                };
                at.After = delegate(object conn)
                {
                    if (StockLimit.RoundOpen(StockMisc.Head(conn, kind, id)))
                    {
                        throw new BridgeException(409, "u8_rejected", "U8 审核后没有清空本轮的出库单号");
                    }
                };
                StockCall.RunAt(ctx, co, at);
            });
            Dictionary<string, object> after = Reread(ctx, kind, id);
            if (after == null || StockLimit.RoundOpen(after))
            {
                throw CommitReadback.Mismatch("本轮没有结束");
            }
            return StockMsg.RoundEnded(ctx.Item, kind, id, after);
        }

        // U8 连同本单生成的未审核材料出库单一起删除，占用的可用量随之退回；有一张已审核就拒绝。响应列出被删除的材料出库单。
        internal static ApiResult LimitDelete(WorkContext ctx, VoucherKind kind, int id)
        {
            LimitHead(ctx, kind, id);
            List<Dictionary<string, object>> outs = null;
            List<Dictionary<string, object>> docs = null;
            string code = null;
            LimitRun(ctx, kind, id, "Delete", delegate(object co, StockAt at)
            {
                bool wrote = false;
                at.Before = delegate(object conn)
                {
                    code = StockLimit.LockSource(conn, id);
                    outs = StockLimit.Outs(conn, id, code, false);
                    PermCheck.Reload(ctx);
                    StockLimit.RefuseVerified(outs);
                    DocMonthGate.Locked(ctx, "material_out", "delete", outs.ConvertAll<int>(StockLimit.IdOf));
                    docs = StockLimit.Docs(outs, delegate(Dictionary<string, object> row) { return StockLimit.SeenCode(ctx, row); });
                    StockLimit.ClearOuts(ctx, co, outs, delegate { wrote = true; });
                };
                at.After = delegate(object conn) { StockLimit.RequireGone(conn, id, code, outs); };
                StockSnSave.Guard(ctx, delegate { return wrote; }, delegate { StockCall.RunAt(ctx, co, at); });
            });
            if (Reread(ctx, kind, id) != null)
            {
                throw CommitReadback.Mismatch("单据仍在");
            }
            ApiResult gone = StockMsg.Gone(kind, id);
            gone.Body["deleted_docs"] = docs;
            return gone;
        }

        static Dictionary<string, object> LimitHead(WorkContext ctx, VoucherKind kind, int id)
        {
            Dictionary<string, object> before = StockMisc.Head(ctx.Conn, kind, id);
            if (before == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            StockLimit.Permit(ctx, kind, id);
            StockLimit.RefuseClosed(before);
            return before;
        }

        delegate void LimitStep(object co, StockAt at);

        // 打开组件、按 9 个参数备好调用，交给 step 加核对并执行。
        static void LimitRun(WorkContext ctx, VoucherKind kind, int id, string method, LimitStep step)
        {
            object co = null;
            object msg = null;
            try
            {
                string ufts = StockCall.Ufts(ctx.Conn, kind, id);
                co = StockCall.OpenCo(ctx);
                msg = Rows.NewDom();
                int[] refs;
                object[] args = StockCall.VerifyArgs(kind, id, ctx.Conn, ufts, msg, out refs);
                step(co, StockCall.AtFor(method, args, refs, ufts));
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(co);
            }
        }
    }
}
