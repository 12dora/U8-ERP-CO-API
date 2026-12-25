using System;

namespace U8Co
{
    // 预演（DryRun）登记：新单主键拿到之后、CommitSeen 之前调用，预演时提交钩子按登记回读事务内的单据映像。
    // 不是预演时什么都不做，也不查库。主键由调用方认定（SavedVoucher）。
    // 新单同时登记它的上游单据（DocMarkLinks：生单来源、回写累计数量的单据）。
    internal static class DocMark
    {
        public static void Created(object conn, string kindName, int id, string code)
        {
            Created(conn, Kinds.Find(kindName), id, code);
        }

        public static void Created(object conn, VoucherKind kind, int id, string code)
        {
            // 幂等台账的单据字段（带键的写请求，随提交写入）。
            IdemMark.Result(kind == null ? null : kind.Name, id, code);
            if (!DryRun.Active || kind == null)
            {
                return;
            }
            if (id > 0)
            {
                DryRun.Created(kind, id);
                DocMarkLinks.Touch(conn, kind, id);
            }
        }

        // 修改、删除等改动已有单据时，在调用 U8 之前登记它的上游单据（回写的累计数量会变）。
        public static void Upstream(object conn, VoucherKind kind, int id)
        {
            if (!DryRun.Active)
            {
                return;
            }
            DocMarkLinks.Touch(conn, kind, id);
        }

        // 先开票发票复核生成的发货单 / 退货单：复核后、弃复前各调用一次（弃复后单据已删除，查不到）。
        public static void MadeByInvoice(object conn, int invoiceId)
        {
            if (DryRun.Active)
            {
                DocMarkLinks.TouchMade(conn, invoiceId);
            }
        }

        public static void Touched(string kindName, int id)
        {
            Touched(Kinds.Find(kindName), id);
        }

        public static void Touched(VoucherKind kind, int id)
        {
            if (!DryRun.Active || kind == null || id <= 0)
            {
                return;
            }
            DryRun.Touched(kind, id);
        }

        // 修改时新增行参照的来源单据。
        public static void Source(string kindName, int id)
        {
            DryRun.Source(Kinds.Find(kindName), id);
        }
    }
}
