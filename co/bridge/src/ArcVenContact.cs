namespace U8Co
{
    // 供应商联系人（vendor_contact，表 Ven_Contact）：一次一行。
    // 新增、修改、删除均走受控 SQL（ArcVenContactSql）：新增时 code 写成 "<供应商编码>:"（冒号后留空），
    // 按供应商编码 + 8 位流水号在事务内编号，生成 GUID 作为 OID；不改供应商档案的主要联系人。
    // 主要联系人（bMajor）：每个供应商至多一个，已有其他主要联系人时设为主要 409（先取消原来的）。
    internal static class ArcVenContact
    {
        internal const string OtherMainSql = "SELECT TOP 1 cContactCode AS c FROM Ven_Contact WITH (UPDLOCK, HOLDLOCK)"
            + " WHERE cVenCode=? AND bMajor=1 AND cContactCode<>?";

        public static ApiResult Write(WorkContext ctx, ArcReq req)
        {
            ArcPartnerContactMap.Check(req);
            string[] parts = ArcPartnerRun.Parts(req);
            if (req.Op == "create")
            {
                if (parts[1].Length > 0)
                {
                    throw ArcReq.Bad("供应商联系人编码由系统自动编号：新增时 code 写成 <供应商编码>:（冒号后留空）");
                }
            }
            else if (parts[1].Length == 0)
            {
                throw ArcReq.Bad("code 必须写成 <供应商编码>:<联系人编码>");
            }
            return ArcVenContactSql.Write(ctx, req, parts);
        }

        // 已有其他主要联系人时 409（self 是本联系人编码，新增时为空串）。
        internal static void OtherMain(object conn, string vendor, string self)
        {
            string other = Rows.Scalar(conn, OtherMainSql, new object[] { vendor, self });
            if (other != null)
            {
                throw ArcGuard.State("供应商 " + vendor + " 已有主要联系人 " + other.Trim() + "，请先将其 be_main_linker 设为 0");
            }
        }
    }
}
