using System;

namespace U8Co
{
    // 删除有序列号明细的库存单据。实测：单据在 ST_SNDetail_* 有行时，USERPCO.VoucherCO.Delete（bList=false）在服务进程里
    // 弹模态界面卡死；bList=true 返回 false（缺货提示 DOM）。正确做法：同一事务里先 UFSTSNCO.clsUFSTSNCO.Save_Batch
    // (cn, 短码, "del", 单据主键, ufts, err, bSelfTran=false)（by-ref {0..6}），U8 删掉该单的序列号明细并把序列号状态退回，
    // 再照常 Delete。Before 里查明细有行才调；After 里确认明细已没有。删除库存单据（StockPosGuard.RunDelete、ClearOnDelete）都走这里。
    internal sealed class StockSnDel
    {
        WorkContext ctx;
        StockAt at;
        StockSnSpec spec;
        int id;
        StockCheck innerBefore;
        StockCheck innerAfter;
        // 序列号已在事务里清掉。
        bool dropped;

        // run 在自己的事务里执行 at，失败时已回滚。清掉序列号之后失败而事务已不在时 504（StockSnSave.Guard）。
        public static void Run(WorkContext ctx, StockAt at, VoucherKind kind, int id, Action run)
        {
            StockSnDel del = Wrap(ctx, at, kind, id);
            StockSnSave.Guard(ctx, delegate { return del != null && del.dropped; }, run);
        }

        // 只包 Before / After；在调用方的事务里删除时用，由调用方判断事务还在不在。没有序列号明细表的类型返回 null。
        public static StockSnDel Wrap(WorkContext ctx, StockAt at, VoucherKind kind, int id)
        {
            StockSnSpec spec = StockSn.Find(kind);
            if (spec == null)
            {
                return null;
            }
            StockSnDel del = new StockSnDel();
            del.ctx = ctx;
            del.at = at;
            del.spec = spec;
            del.id = id;
            del.innerBefore = at.Before;
            del.innerAfter = at.After;
            at.Before = del.Before;
            at.After = del.After;
            return del;
        }

        void Before(object conn)
        {
            if (innerBefore != null)
            {
                innerBefore(conn);
            }
            if (StockSnRead.Count(conn, spec, id) > 0)
            {
                StockSnSave.DropAll(ctx, conn, spec, id, at.Ufts ?? "");
                dropped = true;
            }
        }

        void After(object conn)
        {
            if (innerAfter != null)
            {
                innerAfter(conn);
            }
            if (StockSnRead.Count(conn, spec, id) > 0)
            {
                throw new BridgeException(409, "state_mismatch", "删除后序列号明细仍在");
            }
        }
    }
}
