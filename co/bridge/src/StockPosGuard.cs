using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 货位闸。实测：单据有货位台账 InvPosition 时，Delete 的 bList（第 9 个参数）为 false 会在服务里弹模态界面卡死；
    // 为 true 而不先清货位则回「存货[..]已经指定了货位」。所以库存删除在事务里先 ClearPosition，再以 bList=true 删除
    // （ClearOnDelete，u8-notes §8；库存删除与材料出库、产成品入库的删除 MfgGen.Delete 都走它）。修改时有货位的行只能改货位、
    // 备注和自定义项（单货位行或已取消货位行改货位由 U8 Update 同步 InvPosition / InvPositionSum，并在提交前经 StockPosVerify 回读核对）。
    // InvPosition.cvouchtype 与库存单据类型短码一致，按 RdID + 短码查。
    internal static class StockPosGuard
    {
        const string CountSql = "select count(*) as n from InvPosition where RdID=? and cvouchtype=?";

        // 取消货位（StockPosClearSql）也用。
        internal static int Count(object conn, VoucherKind kind, int id)
        {
            if (kind == null || kind.StType == null || kind.StType.Length == 0)
            {
                return 0;
            }
            Dictionary<string, object> row = Rows.One(conn, CountSql, new object[] { id, kind.StType });
            return row == null ? 0 : CoRows.AsId(CoRows.Col(row, "n"));
        }

        // 库存删除（StockCo.Delete）：Before 里有货位记录就 ClearPosition 并把 Delete 的 bList 改成 true，
        // 没有货位记录照旧 bList=false；After 里确认货位记录和表头都已没有。采购入库另查发票、结算。原有 Before / After 照常执行。
        public static void ClearOnDelete(WorkContext ctx, object co, StockAt at, VoucherKind kind, int id)
        {
            DelClear clear = new DelClear();
            clear.Ctx = ctx;
            clear.Co = co;
            clear.At = at;
            clear.Kind = kind;
            clear.Id = id;
            clear.Inner = at.Before;
            clear.InnerAfter = at.After;
            at.Before = clear.Before;
            at.After = clear.After;
            // 有序列号明细的先经 U8 序列号组件删掉（StockSnDel），否则 Delete 会卡在模态界面。
            StockSnDel.Wrap(ctx, at, kind, id);
        }

        // USERPCO ClearPosition("<RdID>", err, "<类型短码>", conn)，by-ref {1,2,3}。返回 false 或 err 非空即 409。
        // 删除前清货位与整单取消货位（StockPosClear）共用。
        internal static void Clear(WorkContext ctx, object co, VoucherKind kind, int id)
        {
            object[] args = new object[] { id.ToString(CultureInfo.InvariantCulture), "", kind.StType, ctx.Conn };
            try
            {
                object ret = ComUtil.CallRef(co, "ClearPosition", args, new int[] { 1, 2, 3 });
                string err = Values.Text(args[1]).Trim();
                if (!Values.Flag(ret) || err.Length > 0)
                {
                    CoRows.Note(ctx.Item, "ClearPosition " + err);
                    throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "U8 清除货位失败");
                }
            }
            finally
            {
                StockCall.SeenConn(ctx, ctx.Conn, args, 3);
            }
        }

        const string LinesSql = "select distinct convert(varchar(20), RdsID) as rds from InvPosition where RdID=? and cvouchtype=?";

        // 单据在 InvPosition 里有记录的行（RdsID）。没有记录返回空集。
        public static HashSet<int> BinnedLines(object conn, VoucherKind kind, int id)
        {
            HashSet<int> set = new HashSet<int>();
            if (kind == null || kind.StType == null || kind.StType.Length == 0)
            {
                return set;
            }
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, LinesSql, new object[] { id, kind.StType });
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                set.Add(CoRows.AsId(CoRows.Col(rows[i], "rds")));
            }
            return set;
        }

        // 有货位记录的单据：不能换仓库。
        public static void RefuseWhChange(HashSet<int> bins, object head, Dictionary<string, object> fields)
        {
            if (bins == null || bins.Count == 0 || !StockPurIn.Sent(fields, "cwhcode"))
            {
                return;
            }
            string next = CoRows.Col(fields, "cwhcode");
            if (!string.Equals(next, DomRows.Get(head, "cWhCode").Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new BridgeException(409, "state_mismatch", "单据有货位记录，桥暂不支持换仓库，请在 U8 客户端修改");
            }
        }

        // 有货位的行（InvPosition 有该行，或行上 cPosition 非空）：不能删行，只能改货位、备注和自定义项。
        // 实测：U8 Update 改已有行货位（01/08/09/32/34，含取消货位后重新指定、或改为空串清空）会同步更新 InvPosition 与 InvPositionSum；
        // 有货位时缩减数量会被 U8 拒绝（"存货(...)数量小于已指定货位的数量(...),请先修改该存货的货位数量."）；
        // 期初结存单不支持 position_clear，提示改为空串清空货位。
        public static void RefuseBinnedEdit(HashSet<int> bins, object row, string lineCol, string op,
            Dictionary<string, object> fields)
        {
            RefuseBinnedEdit(null, bins, row, lineCol, op, fields);
        }

        public static void RefuseBinnedEdit(VoucherKind kind, HashSet<int> bins, object row, string lineCol, string op,
            Dictionary<string, object> fields)
        {
            if (row == null || !Binned(bins, row, lineCol))
            {
                return;
            }
            if (op == "delete")
            {
                throw new BridgeException(409, "state_mismatch", "该行有货位记录，桥暂不支持删除，请在 U8 客户端修改");
            }
            foreach (KeyValuePair<string, object> kv in fields)
            {
                string low = kv.Key == null ? "" : kv.Key.ToLowerInvariant();
                if (low == "cbmemo" || low == "cposition" || low.StartsWith("cdefine", StringComparison.Ordinal))
                {
                    continue;
                }
                string msg = StockOpening.Handles(kind)
                    ? "该行有货位记录，桥暂只能改货位、备注和自定义项，请先将货位 cposition 改为空串清空后再修改，或在 U8 客户端处理"
                    : "该行有货位记录，桥暂只能改货位、备注和自定义项，请先取消货位（vouchers/position_clear）再修改";
                throw new BridgeException(409, "state_mismatch", msg);
            }
        }

        static bool Binned(HashSet<int> bins, object row, string lineCol)
        {
            if (bins == null || bins.Count == 0)
            {
                return false;
            }
            if (DomRows.Get(row, "cPosition").Trim().Length > 0)
            {
                return true;
            }
            return bins.Contains(CoRows.AsId(DomRows.Get(row, lineCol)));
        }

        const string LinePosCountSql = "select count(*) as n from InvPosition where RdID=? and cvouchtype=? and RdsID=?";

        // 修改已有行货位：单货位行和已取消货位（0 条 InvPosition）允许改写（测试账套实测 01/08/09/32/34 的 U8 Update 同步更新
        // InvPosition / InvPositionSum）；同一行拆成多条货位记录（> 1 条）时 U8 实测拒绝「存货[...]已经指定了多条货位,不能修改！」，
        // 这里先 409 拒绝。连接 / 类型 / 行标识缺失时不能放行，抛 500 internal。返回货位变更项供 StockPosVerify 写后回读。
        public static StockPosChange CheckLinePosChange(object conn, VoucherKind kind, int id, object row, string lineCol,
            Dictionary<string, object> fields)
        {
            if (!StockPurIn.Sent(fields, "cposition"))
            {
                return null;
            }
            int rds = RequireLinePosId(conn, kind, row, lineCol);
            string next = CoRows.Col(fields, "cposition");
            string prev = DomRows.Get(row, "cPosition").Trim();
            int count = LinePosCount(conn, id, kind.StType, rds);
            if (count > 1)
            {
                string msg = StockOpening.Handles(kind)
                    ? "该行已指定多个货位，U8 拒绝修改多货位行，请在 U8 客户端处理"
                    : "该行已指定多个货位，请先取消货位（vouchers/position_clear）后再重新指定";
                throw new BridgeException(409, "state_mismatch", msg);
            }
            if (PosUnchanged(next, prev, count))
            {
                return null;
            }
            return BuildPosChange(row, rds, next);
        }

        static int RequireLinePosId(object conn, VoucherKind kind, object row, string lineCol)
        {
            if (conn == null || kind == null || string.IsNullOrEmpty(kind.StType) || row == null)
            {
                throw new BridgeException(500, "internal", "货位校验缺少连接、单据类型或明细行");
            }
            int rds = CoRows.AsId(DomRows.Get(row, lineCol));
            if (rds <= 0)
            {
                throw new BridgeException(500, "internal", "货位校验缺少有效的明细行标识");
            }
            return rds;
        }

        static int LinePosCount(object conn, int id, string stType, int rds)
        {
            Dictionary<string, object> row = Rows.One(conn, LinePosCountSql, new object[] { id, stType, rds });
            return row == null ? 0 : CoRows.AsId(CoRows.Col(row, "n"));
        }

        static bool PosUnchanged(string next, string prev, int count)
        {
            if (!string.Equals(next, prev, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return next.Length == 0 ? count == 0 : count == 1;
        }

        static StockPosChange BuildPosChange(object row, int rds, string next)
        {
            StockPosChange change = new StockPosChange();
            change.RdsId = rds;
            change.Inv = DomRows.Get(row, "cInvCode").Trim();
            change.NewPos = next;
            decimal qty;
            if (StockUnits.Dec(DomRows.Get(row, "iQuantity"), out qty))
            {
                change.Qty = qty;
            }
            return change;
        }

        sealed class DelClear
        {
            const string HeadLeft = "select count(*) as n from {0} where {1}=?";

            public WorkContext Ctx;
            public object Co;
            public StockAt At;
            public VoucherKind Kind;
            public int Id;
            public StockCheck Inner;
            public StockCheck InnerAfter;
            bool binned;

            public void Before(object conn)
            {
                if (Kind.StType == "01" && StockCo.Billed(conn, Kind, Id))
                {
                    throw new BridgeException(409, "state_mismatch", "单据已有下游单据");
                }
                if (Inner != null)
                {
                    Inner(conn);
                }
                if (Count(conn, Kind, Id) == 0)
                {
                    return;
                }
                Clear(Ctx, Co, Kind, Id);
                At.Args[8] = true;
                binned = true;
            }

            public void After(object conn)
            {
                if (InnerAfter != null)
                {
                    InnerAfter(conn);
                }
                if (!binned)
                {
                    return;
                }
                string sql = string.Format(CultureInfo.InvariantCulture, HeadLeft, Kind.HeadTable, Kind.IdColumn);
                Dictionary<string, object> row = Rows.One(conn, sql, new object[] { Id });
                int head = row == null ? 0 : CoRows.AsId(CoRows.Col(row, "n"));
                if (Count(conn, Kind, Id) > 0 || head > 0)
                {
                    throw new BridgeException(409, "u8_rejected", "U8 删除后货位记录或单据仍在");
                }
            }
        }
    }
}
