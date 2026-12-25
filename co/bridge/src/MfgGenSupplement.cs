using System.Collections.Generic;

namespace U8Co
{
    // 补料：参照生产订单的材料出库单，表头 bIsComplement=1（枚举 MO.BisComplement：0 领料、1 补料），业务类型仍是「领料」。
    // U8 的已领数量 IssQty 含补料，另记补料数量 ReplenishQty；生单、修改、删除都核对这两个累计数。
    // 库存选项「生产补料必有补料申请单」（ST.bComplementMustApply）打开时不能直接参照生产订单补料。
    internal static partial class MfgGen
    {
        const string SupplementSql = "select convert(varchar(5), isnull(bIsComplement,0)) from rdrecord11 where ID=?";

        static bool TakeSupplement(object conn, Dictionary<string, object> head)
        {
            bool on = MfgReq.Supplement(head);
            string why = SupplementWhy(on, on && AccOption.Bool(conn, "ST", "bComplementMustApply", false));
            if (why != null)
            {
                throw new BridgeException(409, "state_mismatch", why);
            }
            return on;
        }

        internal static string SupplementWhy(bool supplement, bool mustApply)
        {
            return supplement && mustApply
                ? "账套设置了生产补料必有补料申请单（ST.bComplementMustApply），不能直接参照生产订单补料" : null;
        }

        internal static bool IsSupplement(object conn, VoucherKind kind, int id)
        {
            string flag = kind.Name == "material_out" ? Rows.Scalar(conn, SupplementSql, new object[] { id }) : null;
            return flag != null && flag.Trim() == "1";
        }
    }
}
