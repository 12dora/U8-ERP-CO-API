using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 修改已有行货位时的单行变更记录，交给 StockPosVerify 在 Update 前后核对本单在 InvPosition 中的行。
    internal sealed class StockPosChange
    {
        public int RdsId;
        public string Inv;
        public string NewPos;
        public decimal Qty;
        public string OldPos;
        public decimal OldQty;
    }

    // 同一请求里新增并带货位的明细行（op=add），计入本单 InvPosition 的预期增量。
    internal sealed class StockPosAdd
    {
        public string Inv;
        public string Pos;
        public decimal Qty;
    }

    // 修改已有行货位后的台账回读（同一事务内、提交前）：只核对本单在 InvPosition 中拥有的行（RdID + cVouchType），
    // 不比对全局汇总表 InvPositionSum，避免并发过账产生误报 409；同时计入同一请求内 op=add 写入同货位的新行增量。
    // 核对内容：每条改过货位的行在 InvPosition 里恰好对应新货位、本仓库、方向标志 bRdFlag 与行数量（清空时为 0 行），
    // 且整张单据按（存货、货位）汇总的 InvPosition 增量与本次改行 + 新增行一致。任何不符抛出 409 u8_rejected，回滚事务。
    internal static class StockPosVerify
    {
        const string LinePosSql = "select cWhCode as wh, cInvCode as inv, cPosCode as pos,"
            + " convert(varchar(40), isnull(iQuantity, 0)) as qty, convert(varchar(5), isnull(bRdFlag, 0)) as flag"
            + " from InvPosition where RdID=? and cVouchType=? and RdsID=?";
        const string DocTotalsSql = "select cInvCode as inv, cPosCode as pos,"
            + " convert(varchar(40), isnull(sum(iQuantity), 0)) as qty,"
            + " min(cWhCode) as wh_min, max(cWhCode) as wh_max,"
            + " min(convert(int, isnull(bRdFlag, 0))) as f_min, max(convert(int, isnull(bRdFlag, 0))) as f_max"
            + " from InvPosition where RdID=? and cVouchType=? group by cInvCode, cPosCode";

        public static void Wrap(StockAt at, VoucherKind kind, int id, string wh,
            List<StockPosChange> changes, List<StockPosAdd> adds)
        {
            if (at == null || changes == null || changes.Count == 0)
            {
                return;
            }
            Guard guard = new Guard();
            guard.Kind = kind;
            guard.Id = id;
            guard.Wh = wh ?? "";
            guard.Changes = changes;
            guard.Adds = adds;
            guard.RdFlag = RdFlagOf(kind);
            guard.InnerBefore = at.Before;
            guard.InnerAfter = at.After;
            at.Before = guard.Before;
            at.After = guard.After;
        }

        // InvPosition.bRdFlag：入库（01、08、34）为 1，出库（09、11、32）为 0；iQuantity 本身两类都存正数。
        internal static int RdFlagOf(VoucherKind kind)
        {
            string st = kind == null ? "" : kind.StType;
            return (st == "09" || st == "11" || st == "32") ? 0 : 1;
        }

        internal static bool DecEq(decimal a, decimal b)
        {
            return decimal.Round(a, 6) == decimal.Round(b, 6);
        }

        sealed class Guard
        {
            public VoucherKind Kind;
            public int Id;
            public string Wh;
            public List<StockPosChange> Changes;
            public List<StockPosAdd> Adds;
            public int RdFlag;
            public StockCheck InnerBefore;
            public StockCheck InnerAfter;
            readonly Dictionary<string, decimal> _docBefore = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, decimal> _delta = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

            public void Before(object conn)
            {
                if (InnerBefore != null)
                {
                    InnerBefore(conn);
                }
                ReadDocTotals(conn, _docBefore, false);
                for (int i = 0; i < Changes.Count; i++)
                {
                    PrepareOne(conn, Changes[i]);
                }
                for (int i = 0; Adds != null && i < Adds.Count; i++)
                {
                    StockPosAdd add = Adds[i];
                    if (add != null && add.Pos.Length > 0)
                    {
                        AddDelta(add.Inv, add.Pos, add.Qty);
                    }
                }
            }

            public void After(object conn)
            {
                if (InnerAfter != null)
                {
                    InnerAfter(conn);
                }
                for (int i = 0; i < Changes.Count; i++)
                {
                    VerifyLine(conn, Changes[i]);
                }
                VerifyDocTotals(conn);
            }

            void PrepareOne(object conn, StockPosChange c)
            {
                List<Dictionary<string, object>> rows = Rows.Query(conn, LinePosSql, new object[] { Id, Kind.StType, c.RdsId }, 5);
                if (rows != null && rows.Count > 1)
                {
                    string msg = StockOpening.Handles(Kind)
                        ? "该行已指定多个货位，U8 拒绝修改多货位行，请在 U8 客户端处理"
                        : "该行已指定多个货位，请用 positions 给出全部货位，或先取消货位（vouchers/position_clear）";
                    throw new BridgeException(409, "state_mismatch", msg);
                }
                c.OldPos = "";
                c.OldQty = 0m;
                if (rows != null && rows.Count == 1)
                {
                    c.OldPos = CoRows.Col(rows[0], "pos");
                    decimal q;
                    if (StockUnits.Dec(CoRows.Col(rows[0], "qty"), out q))
                    {
                        c.OldQty = q;
                    }
                }
                if (c.OldPos.Length > 0)
                {
                    AddDelta(c.Inv, c.OldPos, -c.OldQty);
                }
                if (c.NewPos.Length > 0)
                {
                    AddDelta(c.Inv, c.NewPos, c.Qty);
                }
            }

            void AddDelta(string inv, string pos, decimal amount)
            {
                string key = inv + "\u0001" + pos;
                decimal cur;
                _delta[key] = (_delta.TryGetValue(key, out cur) ? cur : 0m) + amount;
            }

            void VerifyLine(object conn, StockPosChange c)
            {
                List<Dictionary<string, object>> rows = Rows.Query(conn, LinePosSql, new object[] { Id, Kind.StType, c.RdsId }, 5);
                int count = rows == null ? 0 : rows.Count;
                if (c.NewPos.Length == 0)
                {
                    if (count != 0)
                    {
                        throw Mismatch("清空货位后 InvPosition 仍有记录");
                    }
                    return;
                }
                if (count != 1)
                {
                    throw Mismatch("修改货位后 InvPosition 行数异常");
                }
                CheckLineRow(rows[0], c);
            }

            void CheckLineRow(Dictionary<string, object> row, StockPosChange c)
            {
                string gotWh = CoRows.Col(row, "wh");
                string gotInv = CoRows.Col(row, "inv");
                string gotPos = CoRows.Col(row, "pos");
                decimal gotQty;
                int gotFlag;
                bool ok = string.Equals(gotWh, Wh, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(gotInv, c.Inv, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(gotPos, c.NewPos, StringComparison.OrdinalIgnoreCase)
                    && StockUnits.Dec(CoRows.Col(row, "qty"), out gotQty) && DecEq(gotQty, c.Qty)
                    && int.TryParse(CoRows.Col(row, "flag"), NumberStyles.Integer, CultureInfo.InvariantCulture, out gotFlag)
                    && gotFlag == RdFlag;
                if (!ok)
                {
                    throw Mismatch("修改货位后 InvPosition 与明细行不符");
                }
            }

            void VerifyDocTotals(object conn)
            {
                Dictionary<string, decimal> after = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                ReadDocTotals(conn, after, true);
                HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string k in _docBefore.Keys)
                {
                    keys.Add(k);
                }
                foreach (string k in after.Keys)
                {
                    keys.Add(k);
                }
                foreach (string k in _delta.Keys)
                {
                    keys.Add(k);
                }
                foreach (string k in keys)
                {
                    decimal b;
                    decimal a;
                    decimal d;
                    _docBefore.TryGetValue(k, out b);
                    after.TryGetValue(k, out a);
                    _delta.TryGetValue(k, out d);
                    if (!DecEq(a - b, d))
                    {
                        throw Mismatch("修改货位后本单 InvPosition 汇总增量不符");
                    }
                }
            }

            void ReadDocTotals(object conn, Dictionary<string, decimal> dest, bool strict)
            {
                Rows.Each(conn, DocTotalsSql, new object[] { Id, Kind.StType }, 30, delegate(Dictionary<string, object> row)
                {
                    if (strict)
                    {
                        CheckGroupMeta(row);
                    }
                    string key = CoRows.Col(row, "inv") + "\u0001" + CoRows.Col(row, "pos");
                    decimal qty;
                    dest[key] = StockUnits.Dec(CoRows.Col(row, "qty"), out qty) ? qty : 0m;
                });
            }

            void CheckGroupMeta(Dictionary<string, object> row)
            {
                string wMin = CoRows.Col(row, "wh_min");
                string wMax = CoRows.Col(row, "wh_max");
                int fMin;
                int fMax;
                bool ok = string.Equals(wMin, Wh, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(wMax, Wh, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(CoRows.Col(row, "f_min"), NumberStyles.Integer, CultureInfo.InvariantCulture, out fMin)
                    && int.TryParse(CoRows.Col(row, "f_max"), NumberStyles.Integer, CultureInfo.InvariantCulture, out fMax)
                    && fMin == RdFlag && fMax == RdFlag;
                if (!ok)
                {
                    throw Mismatch("本单 InvPosition 仓库或方向标志异常");
                }
            }

            static BridgeException Mismatch(string detail)
            {
                return new BridgeException(409, "u8_rejected", "U8 保存后货位台账核对不一致（" + detail + "），已回滚");
            }
        }
    }
}
