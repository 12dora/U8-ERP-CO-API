namespace U8Co
{
    // 存货货位对照新增前的核对：EAI 要求给出优先顺序（缺了回「autoid节点不存在！」），存货、货位先确认存在。
    internal static class ArcContraGuard
    {
        const string InvSql = "SELECT cInvCode FROM Inventory WHERE cInvCode=?";
        const string PosSql = "SELECT cPosCode FROM Position WHERE cPosCode=?";

        public static void Check(object conn, ArcReq req)
        {
            if (req.Op != "create" || req.Kind.Name != ArcKindRwMore.InvPos)
            {
                return;
            }
            if (!req.Fields.Has("iprior"))
            {
                throw ArcReq.Bad("缺少字段 iprior（优先顺序，同一存货内不重复）", "fields.iprior");
            }
            object[] parts = ArcPair.KeyArgs(req.Kind, req.Code);
            Need(conn, InvSql, "存货", parts[0]);
            Need(conn, PosSql, "货位", parts[1]);
        }

        static void Need(object conn, string sql, string title, object code)
        {
            if (Rows.Scalar(conn, sql, new object[] { code }) == null)
            {
                throw ArcReq.Bad(title + " " + code + " 不存在", "code");
            }
        }
    }
}
