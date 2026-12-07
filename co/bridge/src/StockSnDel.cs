namespace U8Co
{
    // 删除有序列号明细的库存单据。实测：单据在 ST_SNDetail_* 有行时，USERPCO.VoucherCO.Delete（bList=false）在服务进程里
    // 弹模态界面卡死；bList=true 返回 false（缺货提示 DOM）。正确做法：同一事务里先 UFSTSNCO.clsUFSTSNCO.Save_Batch
    // (cn, 短码, "del", 单据主键, ufts, err, bSelfTran=false)（by-ref {0..6}），U8 删掉该单的序列号明细并把序列号状态退回，
    // 再照常 Delete。Before 里查明细有行才调；After 里确认明细已没有。删除库存单据（StockPosGuard.ClearOnDelete）都走这里。
    internal sealed class StockSnDel
    {
        WorkContext ctx;
        StockAt at;
        StockSnSpec spec;
        int id;
        StockCheck innerBefore;
        StockCheck innerAfter;

        public static void Wrap(WorkContext ctx, StockAt at, VoucherKind kind, int id)
        {
            StockSnSpec spec = StockSn.Find(kind);
            if (spec == null)
            {
                return;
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
        }

        // 修改（StockEdit、StockEditSrc）：有序列号明细的单据不经接口修改（U8 的修改是否同步序列号未实测）。
        public static void RefuseEdit(object conn, VoucherKind kind, int id)
        {
            StockSnSpec spec = StockSn.Find(kind);
            if (spec != null && StockSnRead.Count(conn, spec, id) > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已录入序列号，接口暂不支持修改，请在 U8 客户端修改或删除后重建");
            }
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
