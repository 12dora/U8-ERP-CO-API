using System;
using System.Runtime.InteropServices;

namespace U8Co
{
    // 调用方已开事务时的 VoucherCO 调用（销售出库单复合修改 StockEditSrcJoint、销售出库生单 StockGenSalePart 等）。
    // 不开事务、不提交、不回滚：Before、调用、失败判断、After 同 RunAt，任何异常照抛，由开事务的调用方回滚。
    // 调用后 @@TRANCOUNT 为 0（U8 自行结束了事务，提交还是回滚不知道）时 504，回滚不了；Before 或组件抛出异常时同样查事务还在不在。ADO 的 BeginTrans 之后、第一次写之前 @@TRANCOUNT 读出来是 0
    // （测试账套实测：只改出库单日期时 Update 前 0、后 1），所以调用前为 0、U8 又返回 false 的，按 U8 没写处理（409）。
    internal static partial class StockCall
    {
        // 事务内调用 MakeOutVouch（不开事务、不提交，由调用方核对后统一 CommitSeen 或回滚）。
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

        // 事务里的一次写库调用（RunAt、整单 / 按行关闭和打开、清货位）。调用前事务已开始，组件抛出异常或返回 false 之后事务已不在：
        // U8 提交还是回滚不知道，按 Lost 记结果未知并抛 504。事务还在时原样抛出或返回，由调用方判断并回滚
        // （测试账套实测：U8 拒绝时事务都还在）。读不出事务已开始的按 U8 没写处理，同 RunIn。
        // errAt 大于等于 0：这个位置的错误说明非空也算失败（清货位、写货位的组件）。
        internal static object CallWrite(WorkContext ctx, object co, string method, object[] args, int[] refs, int errAt = -1)
        {
            string before = CoTrans.Started(ctx.Conn);
            try
            {
                object ret = ComUtil.CallRef(co, method, args, refs);
                if (!Values.Flag(ret) || (errAt >= 0 && Values.Text(args[errAt]).Trim().Length > 0))
                {
                    ThrowLost(ctx, before, new BridgeException(409, "u8_rejected", method + " 返回失败"));
                }
                return ret;
            }
            catch (Exception ex)
            {
                ThrowLost(ctx, before, ex);
                throw;
            }
        }

        static void ThrowLost(WorkContext ctx, string before, Exception ex)
        {
            BridgeException lost = before == "0" ? null : Lost(ctx.Conn, ctx.Item, ex);
            if (lost != null)
            {
                throw lost;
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
                    // Before 里读写过表，事务可能到这时才真正开始。
                    before = before == "0" ? CoTrans.Count(conn) : before;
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
            catch (Exception ex)
            {
                // 调用前读到 0 时事务可能还没真正开始，不能据此认为丢失。
                BridgeException lost = before == "0" ? null : Lost(ctx.Conn, ctx.Item, ex);
                if (lost == null)
                {
                    throw;
                }
                throw lost;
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
            IdemMark.ClaimLost(conn);
            throw new BridgeException(504, "outcome_unknown", "U8 在 " + method + " 里自行结束了事务，需要人工核对");
        }

        // 调用方开的事务失败时的收尾（在 catch 里调用），返回要抛出的异常。
        // wrote 为 false：组件还没有写成一步（@@TRANCOUNT 仍可能因 ADO 延迟开事务而为 0），静默回滚并放行幂等键；
        // 调用中丢失的事务已由 RunIn 记为结果未知并抛 504。
        internal static Exception FailIn(WorkContext ctx, Exception ex, bool open, bool wrote)
        {
            object conn = ctx.Conn;
            if (!wrote)
            {
                CoRows.CatchTran(conn, ctx.Item, false);
                Rollback(conn, open);
                return ex;
            }
            BridgeException lost = Lost(ctx.Conn, ctx.Item, ex);
            CoRows.CatchTran(conn, ctx.Item, open && lost == null);
            return lost == null ? ex : (Exception)lost;
        }

        // 失败时事务已不在（LostOf）：U8 提交还是回滚了不知道，幂等台账记结果未知（claimed），返回 504；事务还在返回 null。
        internal static BridgeException Lost(object conn, WorkItem item, Exception ex)
        {
            BridgeException lost = LostOf(ex, TranGone(conn));
            if (lost != null)
            {
                CoRows.Note(item, "失败时事务已不在：" + ex.Message);
                IdemMark.ClaimLost(conn);
            }
            return lost;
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
