namespace U8Co
{
    // 材料出库、产成品入库修改（StockEditSrc）沿用删除的闸门：来源、生产订单行状态。SQL 与删除共用（MfgGenDel）。
    internal static partial class MfgGen
    {
        internal static bool IsRejectSource(string source)
        {
            return source == RejSrc.Product.Title;
        }

        // 限额领料单生成的材料出库单在这里补货位、序列号，数量不能改（StockEditSrc.QtyLockOf）。
        static bool Editable(VoucherKind kind, string source)
        {
            if (source == SourceName(kind))
            {
                return true;
            }
            return kind.Name == "product_in" ? IsRejectSource(source) || source == MoSourceTitle
                : kind.Name == "material_out" && source == StockLimit.Source;
        }

        internal static void RefuseEdit(object conn, VoucherKind kind, int id, string source)
        {
            if (!Editable(kind, source))
            {
                throw new BridgeException(409, "state_mismatch", "只能修改来源为" + SourceName(kind) + "的单据");
            }
            string sql = kind.StType == "11" ? OutMoSql : InMoSql;
            string status = Rows.Scalar(conn, sql, new object[] { id });
            if (status == null)
            {
                return;
            }
            status = status.Trim();
            if (status == "4" && kind.Name == "product_in")
            {
                throw new BridgeException(409, "state_mismatch",
                    "生产订单行已关闭（入库完成时 U8 自动关闭），请先在 U8 打开生产订单行再修改");
            }
            RequireReleased(status);
        }
    }
}
