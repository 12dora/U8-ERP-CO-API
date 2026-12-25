using System.Collections.Generic;

namespace U8Co
{
    // 明细行 positions 的权限和货位档案核对，都在查货位结存、调用 U8 之前。仓库数据权限、货位数据权限按 U8 库存管理的
    // 选项（bWarehouseCheck、bPostionCheck）生效，判断在 PermHook.AllowsCode。
    internal static class StockPosCheck
    {
        const string UpdatePath = "/u8co/v1/vouchers/update";

        // 新增、修改、生单的入口：表头给了仓库按表头，修改没给按原单据。仓库由来源行决定的（参照发货单的销售出库）不在这里查，
        // 见 StockGen.CheckOutStock。
        public static void Request(WorkContext ctx, VoucherKind kind)
        {
            if (ctx.Item.Positions == null)
            {
                return;
            }
            string wh = MfgReq.Text(ctx.Item.Head ?? new Dictionary<string, object>(), "cwhcode");
            if (wh.Length == 0 && ctx.Item.Path == UpdatePath)
            {
                string sql = "select cWhCode from " + kind.HeadTable + " where " + kind.IdColumn + "=?";
                wh = Values.Text(Rows.Scalar(ctx.Conn, sql, new object[] { ctx.Item.Id })).Trim();
            }
            if (wh.Length > 0)
            {
                Plan(ctx, wh);
            }
        }

        // 按仓库 wh 核对请求里的全部货位，400 的 field 指到具体一项。取单号之前（StockCall.NewCode）也调用，被拒的请求不占单号。
        public static void Plan(WorkContext ctx, string wh)
        {
            StockPosPlan plan = ctx.Item == null ? null : ctx.Item.Positions;
            for (int i = 0; plan != null && i < plan.Lines.Length; i++)
            {
                StockPosRec[] recs = plan.Lines[i];
                if (recs == null)
                {
                    continue;
                }
                Permit(ctx, wh, new List<StockPosRec>(recs).ConvertAll(delegate(StockPosRec r) { return r.Pos; }));
                bool pos = StockPurInPos.WhPos(ctx.Conn, wh);
                for (int k = 0; k < recs.Length; k++)
                {
                    Bin(ctx.Conn, wh, pos, recs[k].Pos, plan.Paths[i], k);
                }
            }
        }

        static void Bin(object conn, string wh, bool pos, string code, string at, int index)
        {
            try
            {
                StockPurInPos.CheckCode(conn, wh, pos, code, "positions");
            }
            catch (BridgeException ex)
            {
                throw AtBin(ex, at, index);
            }
        }

        // 第 index 个货位的 400：没有 field 的补上该项的 cposcode。
        internal static BridgeException AtBin(BridgeException ex, string at, int index)
        {
            return ex.Status == 400 && string.IsNullOrEmpty(ex.Field)
                ? ex.WithField(FieldPath.Join(FieldPath.Item(at, index), "cposcode")) : ex;
        }

        // 操作员对仓库和每个货位的数据权限；不够 403。
        public static void Permit(WorkContext ctx, string wh, IEnumerable<string> codes)
        {
            PermContext perm = PermCheck.Of(ctx);
            bool ok = PermHook.AllowsCode(ctx, perm, PermObj.Warehouse, wh, PermModuleOptions.ST);
            foreach (string code in codes)
            {
                ok = ok && (code.Length == 0 || PermHook.AllowsCode(ctx, perm, PermObj.Position, code, PermModuleOptions.ST));
            }
            if (!ok)
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
        }
    }
}
