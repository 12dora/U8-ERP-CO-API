using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库单仓库规则的唯一属主（供来源库存的 StockEditSrcSale / StockEdit、来源发货单的 StockEditSrc 和按行生单 StockGenSale* 共用）。
    // 生单时出库仓库与发货行不同（LineTarget）：同样跟随该选项、校验目标仓库，另查操作员的仓库数据权限；批次、序列号、货位不限。
    // 以下是修改已有单据的规则：
    // 跟随库存选项 ST.bCanModifySaleoutWh（「普通销售类型销售出库单允许修改仓库」）：
    // 选项关闭时 409 拒绝；开启时拒绝已有货位记录、含序列号 / 批次 / 出库跟踪入库（iOriTrackID）行的单据，
    // 校验目标仓库存在、未冻结、未停用、未启用货位管理，并在同一事务内锁定并核对 rdrecord32.cWhCode 与旧 / 新仓 CurrentStock.fOutQuantity 迁移。
    internal static class SaleOutWhRule
    {
        const string WhCheckSql = "select cWhCode, convert(varchar(5), isnull(bWhPos,0)) as pos, convert(varchar(5), isnull(bProxyWh,0)) as proxy, "
            + "convert(varchar(5), isnull(bFreeze,0)) as freeze, "
            + "isnull(convert(varchar(10), dWhEndDate, 23), '') as ended from Warehouse where cWhCode=?";
        const string WhLinesSql = "select r.cInvCode as inv, "
            + "convert(varchar(40), isnull(r.iQuantity,0)) as qty, isnull(r.cBatch,'') as batch, "
            + "convert(varchar(20), isnull(r.iOriTrackID,0)) as trackid, convert(varchar(5), isnull(i.bSerial,0)) as ser, "
            + "convert(varchar(5), isnull(i.bInvBatch,0)) as invbatch, convert(varchar(5), isnull(i.bTrack,0)) as invtrack "
            + "from rdrecords32 r inner join Inventory i on i.cInvCode=r.cInvCode where r.ID=?";
        const string InvFlagsSql = "select convert(varchar(5), isnull(bSerial,0)) as ser, "
            + "convert(varchar(5), isnull(bInvBatch,0)) as invbatch, convert(varchar(5), isnull(bTrack,0)) as invtrack "
            + "from Inventory where cInvCode=?";
        const string WhNowSql = "select cWhCode from rdrecord32 where ID=?";
        const string WhStockLockSql = "select convert(varchar(40), isnull(sum(isnull(fOutQuantity,0)),0)) "
            + "from CurrentStock with (updlock, holdlock) where cWhCode=? and cInvCode=?";
        const string WhStockNowSql = "select convert(varchar(40), isnull(sum(isnull(fOutQuantity,0)),0)) "
            + "from CurrentStock where cWhCode=? and cInvCode=?";

        internal static bool Allowed(object conn)
        {
            return AccOption.Bool(conn, "ST", "bCanModifySaleoutWh", false);
        }

        static void RequireAllowed(object conn)
        {
            if (!Allowed(conn))
            {
                throw new BridgeException(409, "state_mismatch",
                    "账套的库存选项「普通销售类型销售出库单允许修改仓库」（bCanModifySaleoutWh）未开启，不能修改销售出库单的仓库");
            }
        }

        // 参照发货单生单时与发货行不同的出库仓库：返回档案里的编码 cWhCode、是否货位管理 pos、是否代管仓库 proxy。
        internal static Dictionary<string, object> LineTarget(WorkContext ctx, string want, string field)
        {
            RequireAllowed(ctx.Conn);
            Dictionary<string, object> wh = OpenWh(ctx, want, field);
            StockPosCheck.Permit(ctx, CoRows.Col(wh, "cWhCode"), new string[0]);
            return wh;
        }

        internal static string RequireCanChange(WorkContext ctx, int id, HashSet<int> bins, string targetWh, object[] lines)
        {
            RequireAllowed(ctx.Conn);
            HashSet<int> effBins = bins ?? StockPosGuard.BinnedLines(ctx.Conn, Kinds.Find("sale_out"), id);
            if (effBins != null && effBins.Count > 0)
            {
                throw new BridgeException(409, "state_mismatch", "销售出库单已有货位记录，不能直接修改仓库");
            }
            RefuseExistingLines(ctx.Conn, id);
            RefuseAddedLines(ctx.Conn, lines);
            return CheckTargetWh(ctx, targetWh);
        }

        // 事务内保存前锁定旧 / 新仓 CurrentStock.fOutQuantity 基准，保存后核对 rdrecord32.cWhCode 与待发数迁移。
        internal static void WrapMove(StockAt at, WorkItem item, int id, string oldWh, string newWh, object domBody)
        {
            if (at == null || string.IsNullOrEmpty(oldWh) || string.IsNullOrEmpty(newWh)
                || string.Equals(oldWh, newWh, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            MoveGuard guard = new MoveGuard();
            guard.Item = item;
            guard.Id = id;
            guard.OldWh = oldWh;
            guard.NewWh = newWh;
            guard.NewByInv = SumDomBody(domBody);
            guard.InnerBefore = at.Before;
            guard.InnerAfter = at.After;
            at.Before = guard.Before;
            at.After = guard.After;
        }

        static void RefuseExistingLines(object conn, int id)
        {
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, WhLinesSql, new object[] { id });
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                RefuseInvFlags(CoRows.Col(rows[i], "ser"), CoRows.Col(rows[i], "invbatch"),
                    CoRows.Col(rows[i], "batch"), CoRows.Col(rows[i], "invtrack"), CoRows.Col(rows[i], "trackid"));
            }
        }

        static void RefuseAddedLines(object conn, object[] lines)
        {
            if (lines == null)
            {
                return;
            }
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line == null || CoRows.Col(line, "op") != "add")
                {
                    continue;
                }
                string batch = CoRows.Col(line, "cbatch");
                string inv = CoRows.Col(line, "cinvcode");
                Dictionary<string, object> flags = inv.Length > 0 ? Rows.One(conn, InvFlagsSql, new object[] { inv }) : null;
                RefuseInvFlags(flags == null ? "" : CoRows.Col(flags, "ser"),
                    flags == null ? "" : CoRows.Col(flags, "invbatch"),
                    batch, flags == null ? "" : CoRows.Col(flags, "invtrack"), "0");
            }
        }

        static void RefuseInvFlags(string ser, string invBatch, string batch, string invTrack, string trackId)
        {
            if (ser == "1")
            {
                throw new BridgeException(409, "state_mismatch", "销售出库单包含序列号管理存货，暂不支持修改仓库");
            }
            if (invBatch == "1" || batch.Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "销售出库单包含批次管理存货，暂不支持修改仓库");
            }
            if (invTrack == "1" || (trackId.Length > 0 && trackId != "0"))
            {
                throw new BridgeException(409, "state_mismatch", "销售出库单包含出库跟踪入库存货，暂不支持修改仓库");
            }
        }

        static string CheckTargetWh(WorkContext ctx, string want)
        {
            Dictionary<string, object> wh = OpenWh(ctx, want, "head.cwhcode");
            if (CoRows.Col(wh, "pos") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "目标仓库启用了货位管理，不能直接修改仓库");
            }
            return CoRows.Col(wh, "cWhCode");
        }

        // 仓库存在、未冻结、未停用。
        static Dictionary<string, object> OpenWh(WorkContext ctx, string want, string field)
        {
            Dictionary<string, object> wh = Rows.One(ctx.Conn, WhCheckSql, new object[] { want });
            if (wh == null)
            {
                throw BridgeException.BadField(field, "仓库不存在：" + want);
            }
            if (CoRows.Col(wh, "freeze") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "目标仓库已冻结，不能修改到该仓库");
            }
            string ended = CoRows.Col(wh, "ended");
            string today = ctx.Item != null && ctx.Item.Date != null ? ctx.Item.Date.Trim() : "";
            if (ended.Length > 0 && today.Length > 0 && string.CompareOrdinal(ended, today) <= 0)
            {
                throw new BridgeException(409, "state_mismatch", "目标仓库已停用，不能修改到该仓库");
            }
            return wh;
        }

        static Dictionary<string, decimal> SumDomBody(object domBody)
        {
            Dictionary<string, decimal> map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            List<object> rows = DomRows.RowsOf(domBody);
            try
            {
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    if (DomRows.Get(rows[i], "editprop").Trim() == "D")
                    {
                        continue;
                    }
                    string inv = DomRows.Get(rows[i], "cInvCode").Trim();
                    if (inv.Length == 0)
                    {
                        continue;
                    }
                    AddQty(map, inv, Dec(DomRows.Get(rows[i], "iQuantity")));
                }
            }
            finally
            {
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
            return map;
        }

        static void AddQty(Dictionary<string, decimal> map, string inv, decimal qty)
        {
            decimal cur;
            map[inv] = (map.TryGetValue(inv, out cur) ? cur : 0m) + qty;
        }

        static decimal Dec(string text)
        {
            decimal num;
            return StockUnits.Dec(text, out num) ? num : 0m;
        }

        static string Show(decimal n)
        {
            return n.ToString("0.######", CultureInfo.InvariantCulture);
        }

        sealed class MoveGuard
        {
            public WorkItem Item;
            public int Id;
            public string OldWh;
            public string NewWh;
            public Dictionary<string, decimal> NewByInv;
            public StockCheck InnerBefore;
            public StockCheck InnerAfter;
            readonly Dictionary<string, decimal[]> _snap = new Dictionary<string, decimal[]>(StringComparer.OrdinalIgnoreCase);

            public void Before(object conn)
            {
                if (InnerBefore != null)
                {
                    InnerBefore(conn);
                }
                Dictionary<string, decimal> oldByInv = ReadDbLines(conn);
                List<string> invs = SortedKeys(oldByInv, NewByInv);
                for (int i = 0; i < invs.Count; i++)
                {
                    string inv = invs[i];
                    decimal oldQty;
                    decimal newQty;
                    oldByInv.TryGetValue(inv, out oldQty);
                    NewByInv.TryGetValue(inv, out newQty);
                    _snap[inv] = new decimal[] {
                        Dec(Rows.Scalar(conn, WhStockLockSql, new object[] { OldWh, inv })),
                        Dec(Rows.Scalar(conn, WhStockLockSql, new object[] { NewWh, inv })),
                        oldQty, newQty
                    };
                }
            }

            public void After(object conn)
            {
                if (InnerAfter != null)
                {
                    InnerAfter(conn);
                }
                string got = Values.Text(Rows.Scalar(conn, WhNowSql, new object[] { Id })).Trim();
                if (!string.Equals(got, NewWh, StringComparison.OrdinalIgnoreCase))
                {
                    CoRows.Note(Item, "回写核对 销售出库单仓库 " + NewWh + " 实际 " + got);
                    throw new BridgeException(409, "u8_rejected", "U8 保存的销售出库单仓库与请求不一致");
                }
                foreach (KeyValuePair<string, decimal[]> kv in _snap)
                {
                    decimal[] s = kv.Value;
                    decimal oldNow = Dec(Rows.Scalar(conn, WhStockNowSql, new object[] { OldWh, kv.Key }));
                    decimal newNow = Dec(Rows.Scalar(conn, WhStockNowSql, new object[] { NewWh, kv.Key }));
                    CoRows.Note(Item, "换仓现存量 " + kv.Key + " " + OldWh + ":" + Show(s[0]) + "→" + Show(oldNow)
                        + " " + NewWh + ":" + Show(s[1]) + "→" + Show(newNow));
                    if (Math.Abs(oldNow - (s[0] - s[2])) > 0.000001m || Math.Abs(newNow - (s[1] + s[3])) > 0.000001m)
                    {
                        throw new BridgeException(409, "u8_rejected", "U8 换仓后现存量待发数（CurrentStock.fOutQuantity）迁移不符");
                    }
                }
            }

            Dictionary<string, decimal> ReadDbLines(object conn)
            {
                Dictionary<string, decimal> map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, WhLinesSql, new object[] { Id });
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    string inv = CoRows.Col(rows[i], "inv");
                    if (inv.Length > 0)
                    {
                        AddQty(map, inv, Dec(CoRows.Col(rows[i], "qty")));
                    }
                }
                return map;
            }

            static List<string> SortedKeys(Dictionary<string, decimal> a, Dictionary<string, decimal> b)
            {
                HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string k in a.Keys)
                {
                    set.Add(k);
                }
                foreach (string k in b.Keys)
                {
                    set.Add(k);
                }
                List<string> list = new List<string>(set);
                list.Sort(StringComparer.OrdinalIgnoreCase);
                return list;
            }
        }
    }
}
