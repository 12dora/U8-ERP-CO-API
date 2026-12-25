using System;
using System.Runtime.InteropServices;

namespace U8Co
{
    // 调用方已开事务时的 VoucherCO 调用（销售出库单复合修改 StockEditSrcJoint、销售出库生单 StockGenSalePart 等）。
    // 不开事务、不提交、不回滚：Before、调用、失败判断、After 同 RunAt，任何异常照抛，由开事务的调用方回滚。
    // 调用后 @@TRANCOUNT 为 0（U8 自行结束了事务）时 504，回滚不了。ADO 的 BeginTrans 之后、第一次写之前 @@TRANCOUNT 读出来是 0
    // （测试账套实测：只改出库单日期时 Update 前 0、后 1），所以调用前为 0、U8 又返回 false 的，按 U8 没写处理（409）。
    internal static partial class StockCall
    {
        // 事务内调用 MakeOutVouch（不开事务、不提交，由调用方在改数量、批号货位后统一 CommitSeen 或回滚）。
        public static void RunMakeIn(WorkContext ctx, object co, int dlid, object conn, object msg)
        {
            object[] args = new object[] { dlid, new DispatchWrapper(null), "", conn, msg, true };
            int[] refs = new int[] { 1, 2, 3, 4, 5 };
            try
            {
                StockAt at = AtOf("MakeOutVouch", args, refs, null, 2, 4);
                at.ConnAt = 3;
                RunIn(ctx, co, at);
            }
            finally
            {
                ReleaseSlot(args[1], conn);
            }
        }

        public static void RunIn(WorkContext ctx, object co, StockAt at)
        {
            object conn = ctx.Conn;
            object[] args = at.Args;
            object msg0 = args[at.MsgAt];
            string before = CoTrans.Count(conn);
            try
            {
                if (at.Before != null)
                {
                    at.Before(conn);
                }
                object ret = ComUtil.CallRef(co, at.Method, args, at.Refs);
                bool ok = Values.Flag(ret);
                string err = Values.Text(args[at.ErrAt]).Trim();
                object use = args[at.MsgAt] == null ? msg0 : args[at.MsgAt];
                RequireOpen(ctx, conn, before, ok, at.Method);
                if (!ok)
                {
                    // U8 返回 false 之前可能已经写了一部分（实测审核库存不足时已写审核人和现存量），靠调用方回滚。
                    Fail(ctx, err, StockMsg.Shortage(use), use);
                }
                if (err.Length > 0)
                {
                    AddDetail(ctx, err);
                }
                if (at.After != null)
                {
                    AfterCheck(ctx, at.After, at.Method + " 单据 " + ctx.Item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            finally
            {
                ReleaseMsg(args, at.MsgAt, msg0);
                SeenConn(ctx, conn, args, at.ConnAt);
            }
        }

        // 新增、生单的 Insert 之后、提交之前按请求行写入的内容：序列号 serials（StockSnSave）、多货位 positions（StockPosLines）。
        // 表体 DOM 的行与请求行同序；请求都没带时原样返回 at。
        internal static StockAt NewLines(WorkContext ctx, object co, VoucherKind kind, StockAt at)
        {
            return StockPosLines.WrapNew(ctx, co, kind, StockSnSave.WrapNew(ctx, kind, at));
        }

        internal static void RequireOpen(WorkContext ctx, object conn, string before, bool ok, string method)
        {
            string after;
            try
            {
                after = CoTrans.Count(conn);
            }
            catch (Exception)
            {
                after = "?";
            }
            // 读不出 @@TRANCOUNT 按事务已丢失处理（连接坏了，回滚不了）。
            if (after != "?" && (after != "0" || (before == "0" && !ok)))
            {
                return;
            }
            AddDetail(ctx, method + " @@TRANCOUNT " + before + "→" + after);
            IdemMark.SelfCommitted(conn);
            throw new BridgeException(504, "outcome_unknown", "U8 在 " + method + " 里自行结束了事务，需要人工核对");
        }

        // 已有一步写过、失败时事务已不在（@@TRANCOUNT=0 或读不出）→ 504；
        // 已是 504 outcome_unknown、或提交钩子因台账中止（ledger_unavailable / key_fenced / IdemMark.Current.Aborted）→ 原样透传（null）。
        internal static BridgeException LostOf(Exception ex, bool gone)
        {
            if (Passed(ex) || !gone)
            {
                return null;
            }
            return new BridgeException(504, "outcome_unknown", "U8 拒绝时已自行结束了事务，前面的步骤可能已提交，需要人工核对");
        }

        // @@TRANCOUNT 为 0 或读不出来。
        internal static bool TranGone(object conn)
        {
            try
            {
                return CoTrans.Count(conn) == "0";
            }
            catch (Exception)
            {
                return true;
            }
        }

        static bool Passed(Exception ex)
        {
            if (IdemMark.Current != null && IdemMark.Current.Aborted)
            {
                return true;
            }
            BridgeException bridge = ex as BridgeException;
            if (bridge == null)
            {
                return false;
            }
            return bridge.Code == "outcome_unknown"
                || bridge.Code == "ledger_unavailable"
                || bridge.Code == "key_fenced";
        }
    }
}
