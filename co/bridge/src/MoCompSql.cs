using System.Collections.Generic;

namespace U8Co
{
    // 子件增删改调用 U8 之前在请求连接上的只读检查（表名、列名是固定的 U8 表，调用方的值只进 ADO 参数）：
    // 新增：存货同物料清单子件规则（存在、允许做 BOM 子件、未停用、有不带自由项的物料 PartId，BomSql.PartOf），仓库存在、未停用；
    // 修改：改了仓库的查仓库；删除：材料出库单行（rdrecords11.iMPoIds）和 MoUpdateRefs 名单里的单据、计划引用该子件就 409。
    internal static class MoCompSql
    {
        const string WhSql = "select convert(varchar(10), dWhEndDate, 23) as ended from Warehouse where cWhCode=?";
        const string OutSql = "select count(*) as n from rdrecords11 where iMPoIds=?";
        public const string OutText = "子件已有材料出库，不能删除";
        public const string AppText = "子件已有领料申请，不能删除";

        // today：登录日期（停用日期按它判断）。新增项的 PartId 写进 op.PartId。
        public static void Check(object conn, MoCompRun run, MoSnap snap, string today)
        {
            for (int i = 0; i < run.Ops.Count; i++)
            {
                One(conn, run.Ops[i], today);
                if (!run.Ops[i].IsDelete)
                {
                    MoCompExtra.Check(conn, run.Ops[i], snap);
                }
            }
        }

        static void One(object conn, MoCompOp op, string today)
        {
            if (op.IsDelete)
            {
                Refs(conn, op.Before.AllocateId);
                return;
            }
            if (op.IsAdd)
            {
                op.PartId = BomSql.PartOf(conn, op.InvCode, false, today);
            }
            if (op.Edit.Wh != null)
            {
                Wh(conn, op.Edit.Wh, today);
            }
        }

        static void Wh(object conn, string wh, string today)
        {
            Dictionary<string, object> row = Rows.One(conn, WhSql, new object[] { wh });
            if (row == null)
            {
                throw BridgeException.BadField("wh_code", "仓库不存在：" + wh);
            }
            string ended = CoRows.Col(row, "ended");
            if (ended.Length > 0 && string.CompareOrdinal(ended, today) <= 0)
            {
                throw BridgeException.BadField("wh_code", "仓库 " + wh + " 已停用");
            }
        }

        internal static void Refs(object conn, int allocateId)
        {
            string n = Rows.Scalar(conn, OutSql, new object[] { allocateId });
            if (MoUpdateSql.Int(n) > 0)
            {
                throw new BridgeException(409, "state_mismatch", OutText);
            }
            MoUpdateRefs.GateAllocate(conn, allocateId);
        }
    }
}
