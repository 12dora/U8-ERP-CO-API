using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 修改的回写核对，都在 RunAt 的同一事务里：Before 在调 U8 之前带 UPDLOCK, HOLDLOCK 读本单各行和来源累计数；
    // After 在提交前重读：本单各行数量要等于请求（没改的行不变、删掉的行不在），每个来源累计数的变化
    // 要等于引用它的本单各行（数量或件数）变化之和。不符 409 u8_rejected，前后值记进审计。
    // U8 在保存里自行提交时由 StockCall.AfterCheck 改报 504。
    internal static partial class StockEditSrc
    {
        // ===== 回写核对表 =====
        // 每项：类型、来源（表头 cSource）、本单表体上指向来源行的列、说明、读取 SQL（参数是该列的值）、
        // 是否按件数（iNum）核对。按件数的项在来源值为 NULL 时只记审计不核对。
        // 未覆盖：修改时的回写全部按生单 / 删除的实测结果推断（销售出库 fOutQuantity 实测按差额回写）。
        static readonly SrcCheck[] Checks = new SrcCheck[]
        {
            Check("sale_out", "发货单", "iDLsID", "发货单行累计出库数量 fOutQuantity", Read("DispatchLists", "fOutQuantity", "iDLsID"), false),
            Check("sale_out", "发货单", "iDLsID", "发货单行累计出库件数 fOutNum", Read("DispatchLists", "fOutNum", "iDLsID"), true),
            Check("purchase_in", "采购订单", "iPOsID", "采购订单行累计入库数量 iReceivedQTY", Read("PO_Podetails", "iReceivedQTY", "ID"), false),
            Check("purchase_in", "来料检验单", "iCheckIdBaks", "来料检验单累计入库数量 FsumQuantity", Read("QMCHECKVOUCHER", "FsumQuantity", "ID"), false),
            Check("purchase_in", "来料检验单", "iArrsId", "到货单行合格入库数量 fValidInQuan", Read("PU_ArrivalVouchs", "fValidInQuan", "Autoid"), false),
            Check("purchase_in", "来料检验单", "iPOsID", "采购订单行累计入库数量 freceivedqty", Read("PO_Podetails", "freceivedqty", "ID"), false),
            Check("purchase_in", "采购到货单", "iArrsId", "到货单行合格入库数量 fValidInQuan", Read("PU_ArrivalVouchs", "fValidInQuan", "Autoid"), false),
            Check("purchase_in", "采购到货单", "iPOsID", "采购订单行累计入库数量 freceivedqty", Read("PO_Podetails", "freceivedqty", "ID"), false),
            Check("product_in", "产品检验单", "iMPoIds", "生产订单行合格入库数量 QualifiedInQty", Read("mom_orderdetail", "QualifiedInQty", "MoDId"), false),
            Check("product_in", "产品检验单", "iCheckIdBaks", "产品检验单累计入库数量 FsumQuantity", Read("QMCHECKVOUCHER", "FsumQuantity", "ID"), false),
            Check("product_in", "产品检验单", "imergecheckautoid", "合并检验来源累计入库数量 FSUMQUANTITY", Read("QMMergeCheckDetail", "FSUMQUANTITY", "AUTOID"), false),
            Check("product_in", "生产订单", "iMPoIds", "生产订单行合格入库数量 QualifiedInQty", Read("mom_orderdetail", "QualifiedInQty", "MoDId"), false),
            Check("material_out", "生产订单", "iMPoIds", "生产订单子件已领数量 IssQty", Read("mom_moallocate", "IssQty", "AllocateId"), false)
        };
        // ===== 核对表结束 =====

        const string CapArrLeftSql = "select convert(varchar(40), isnull(iQuantity,0)-isnull(fRefuseQuantity,0)-isnull(fValidInQuan,0)-isnull(fInValidInQuan,0))"
            + " from PU_ArrivalVouchs with (updlock, holdlock) where Autoid=?";
        const string CapQmLeftSql = "select convert(varchar(40), isnull(FREGQUANTITY,0)+isnull(FCONQUANTIY,0)-isnull(FsumQuantity,0))"
            + " from QMCHECKVOUCHER with (updlock, holdlock) where ID=?";
        const string CapMergeLeftSql = "select convert(varchar(40), isnull(FREGQUANTITY,0)+isnull(FCONQUANTIY,0)-isnull(FSUMQUANTITY,0))"
            + " from QMMergeCheckDetail with (updlock, holdlock) where AUTOID=?";
        const string CapMoLeftSql = "select convert(varchar(40), isnull(Qty,0)-isnull(QualifiedInQty,0))"
            + " from mom_orderdetail with (updlock, holdlock) where MoDId=?";

        static SrcCheck Check(string kind, string source, string link, string label, string sql, bool num)
        {
            SrcCheck check = new SrcCheck();
            check.Kind = kind;
            check.Source = source;
            check.Link = link;
            check.Label = label;
            check.Sql = sql;
            check.Num = num;
            return check;
        }

        // 来源累计列的读取：保存前后都带 UPDLOCK, HOLDLOCK。表名、列名只来自核对表常量。
        static string Read(string table, string column, string key)
        {
            return "select convert(varchar(40), " + column + ") from " + table
                + " with (updlock, holdlock) where " + key + "=?";
        }

        static SrcGuard GuardOf(WorkContext ctx, EditReq req, Dictionary<string, decimal> plan)
        {
            SrcGuard guard = new SrcGuard();
            guard.Item = ctx.Item;
            guard.Kind = req.Kind.Name;
            guard.Source = req.Source;
            guard.Id = req.Id;
            guard.Plan = plan;
            guard.Adds = req.Adds ?? new List<SrcAddPlan>();
            guard.Checks = ChecksOf(req.Kind.Name, req.Source);
            guard.RowSql = RowSql(req.Kind, guard.Checks);
            return guard;
        }

        // 表名来自 VoucherKind，列名来自核对表常量。
        static string RowSql(VoucherKind kind, List<SrcCheck> checks)
        {
            string sql = "select convert(varchar(20), AutoID) as AutoID, convert(varchar(40), iQuantity) as Qty,"
                + " convert(varchar(40), iNum) as Num";
            List<string> seen = new List<string>();
            for (int i = 0; i < checks.Count; i++)
            {
                if (seen.Contains(checks[i].Link))
                {
                    continue;
                }
                seen.Add(checks[i].Link);
                sql = sql + ", convert(varchar(20), " + checks[i].Link + ") as " + checks[i].Link;
            }
            return sql + " from " + kind.BodyTable + " with (updlock, holdlock) where " + kind.BodyFk + "=?";
        }

        static Dictionary<string, SrcRow> ReadRows(object conn, string sql, int id)
        {
            Dictionary<string, SrcRow> map = new Dictionary<string, SrcRow>(StringComparer.Ordinal);
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, sql, new object[] { id });
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                SrcRow row = new SrcRow();
                row.Qty = Dec(CoRows.Col(rows[i], "Qty"));
                row.Num = Dec(CoRows.Col(rows[i], "Num"));
                row.Cells = rows[i];
                map[IdText(CoRows.Col(rows[i], "AutoID"))] = row;
            }
            return map;
        }

        const string OverEdit = "超过来源单据可修改剩余数量";

        // 来源行的一项累计在保存前的值。
        static SrcSnap Snap(object conn, SrcCheck check, string key)
        {
            SrcSnap snap = new SrcSnap();
            snap.Check = check;
            snap.Key = key;
            string raw = Rows.Scalar(conn, check.Sql, new object[] { int.Parse(key, CultureInfo.InvariantCulture) });
            snap.Null = raw == null;
            snap.Before = Dec(raw);
            return snap;
        }

        // 重读该项累计，变化是否等于 delta；前后值记进审计。
        static bool Moved(object conn, WorkItem item, SrcSnap snap, decimal delta)
        {
            decimal after = Dec(Rows.Scalar(conn, snap.Check.Sql, new object[] { int.Parse(snap.Key, CultureInfo.InvariantCulture) }));
            CoRows.Note(item, "回写 " + snap.Check.Label + " " + snap.Key + " " + Show(snap.Before) + "→" + Show(after)
                + " 期望变化 " + Show(delta));
            return (snap.Check.Num && snap.Null) || StockUnits.QtySame(after - snap.Before, delta);
        }

        static decimal Dec(string text)
        {
            decimal value;
            return StockUnits.Dec(text, out value) ? value : 0m;
        }

        static string IdText(string text)
        {
            decimal num;
            if (!StockUnits.Dec(text, out num))
            {
                return "";
            }
            return decimal.Truncate(num).ToString(CultureInfo.InvariantCulture);
        }

        static string Show(decimal value)
        {
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        sealed class SrcCheck
        {
            public string Kind;
            public string Source;
            public string Link;
            public string Label;
            public string Sql;
            public bool Num;
        }

        sealed class SrcRow
        {
            public decimal Qty;
            public decimal Num;
            public Dictionary<string, object> Cells;
        }

        // 一个来源行的一项累计：保存前的值（NULL 记 Null）。
        sealed class SrcSnap
        {
            public SrcCheck Check;
            public string Key;
            public decimal Before;
            public bool Null;
        }

        sealed class SrcGuard
        {
            public WorkItem Item;
            public string Kind;
            public string Source;
            public int Id;
            public Dictionary<string, decimal> Plan;
            public List<SrcAddPlan> Adds;
            public List<SrcCheck> Checks;
            public string RowSql;
            Dictionary<string, SrcRow> _rows;
            readonly List<SrcSnap> _snaps = new List<SrcSnap>();

            public void Before(object conn)
            {
                _rows = ReadRows(conn, RowSql, Id);
                foreach (KeyValuePair<string, decimal> kv in Plan)
                {
                    if (!_rows.ContainsKey(kv.Key))
                    {
                        throw new BridgeException(409, "state_mismatch", "明细行已被修改，请重新读取");
                    }
                }
                LockSources(conn);
                CheckCaps(conn);
                for (int c = 0; c < Checks.Count; c++)
                {
                    List<string> keys = KeysOf(Checks[c]);
                    for (int i = 0; i < keys.Count; i++)
                    {
                        _snaps.Add(Snap(conn, Checks[c], keys[i]));
                    }
                }
            }

            // 采购入库（PuSrcLock）、产成品入库和材料出库（MfgSrcLock）的来源行按固定顺序先锁，再核对上限、读基准。
            void LockSources(object conn)
            {
                bool pur = Kind == "purchase_in";
                if (!pur && Kind != "product_in" && Kind != "material_out")
                {
                    return;
                }
                SrcLock locks = pur ? (SrcLock)new PuSrcLock() : new MfgSrcLock();
                for (int c = 0; c < Checks.Count; c++)
                {
                    foreach (string key in KeysOf(Checks[c]))
                    {
                        int table = pur ? LockTable(Checks[c].Link) : MfgSrcLock.TableOf(Kind, Checks[c].Link);
                        locks.Add(table, int.Parse(key, CultureInfo.InvariantCulture));
                    }
                }
                locks.Take(conn);
            }

            void CheckCaps(object conn)
            {
                if (Kind == "purchase_in")
                {
                    CheckPurCaps(conn);
                }
                else if (Kind == "product_in")
                {
                    CheckProdCaps(conn);
                }
            }

            void CheckPurCaps(object conn)
            {
                string link;
                string sql;
                if (PurCap(Source, out link, out sql))
                {
                    CheckCapByLink(conn, link, sql);
                }
            }

            void CheckProdCaps(object conn)
            {
                if (MfgGen.OverAllowed(conn))
                {
                    return;
                }
                if (Source == "生产订单")
                {
                    CheckCapByLink(conn, "iMPoIds", CapMoLeftSql);
                }
                else if (Source == "产品检验单")
                {
                    CheckCapByLink(conn, "imergecheckautoid", CapMergeLeftSql);
                    CheckCapNonMerged(conn);
                }
            }

            void CheckCapNonMerged(object conn)
            {
                Dictionary<string, decimal> inc = new Dictionary<string, decimal>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, decimal> kv in Plan)
                {
                    SrcRow row = _rows[kv.Key];
                    if (PosKey(CoRows.Col(row.Cells, "imergecheckautoid")).Length > 0)
                    {
                        continue;
                    }
                    string key = PosKey(CoRows.Col(row.Cells, "iCheckIdBaks"));
                    if (key.Length > 0)
                    {
                        AddDelta(inc, key, kv.Value - row.Qty);
                    }
                }
                RequireLeft(conn, inc, CapQmLeftSql, OverEdit);
            }

            void CheckCapByLink(object conn, string link, string sql)
            {
                RequireLeft(conn, CollectLinkDelta(link), sql, OverEdit);
            }

            Dictionary<string, decimal> CollectLinkDelta(string link)
            {
                Dictionary<string, decimal> inc = new Dictionary<string, decimal>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, decimal> kv in Plan)
                {
                    SrcRow row = _rows[kv.Key];
                    string key = PosKey(CoRows.Col(row.Cells, link));
                    if (key.Length > 0)
                    {
                        AddDelta(inc, key, kv.Value - row.Qty);
                    }
                }
                for (int i = 0; i < Adds.Count; i++)
                {
                    if (Adds[i].LinkCol == link && Adds[i].SourceLineId > 0)
                    {
                        AddDelta(inc, Adds[i].SourceLineId.ToString(CultureInfo.InvariantCulture), Adds[i].Qty);
                    }
                }
                return inc;
            }

            static void AddDelta(Dictionary<string, decimal> map, string key, decimal delta)
            {
                decimal cur;
                map.TryGetValue(key, out cur);
                map[key] = cur + delta;
            }

            static string PosKey(string raw)
            {
                string key = IdText(raw);
                int n;
                if (key.Length == 0 || !int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n <= 0)
                {
                    return "";
                }
                return key;
            }

            // 本单各行和新增行指向的来源行，每个一次。
            List<string> KeysOf(SrcCheck check)
            {
                List<string> keys = new List<string>();
                foreach (SrcRow row in _rows.Values)
                {
                    AddKey(keys, PosKey(CoRows.Col(row.Cells, check.Link)));
                }
                for (int i = 0; i < Adds.Count; i++)
                {
                    if (Adds[i].LinkCol == check.Link)
                    {
                        AddKey(keys, Adds[i].SourceLineId.ToString(CultureInfo.InvariantCulture));
                    }
                    else if (check.Link == "iPOsID" && Adds[i].PoLineId > 0)
                    {
                        AddKey(keys, Adds[i].PoLineId.ToString(CultureInfo.InvariantCulture));
                    }
                }
                return keys;
            }

            static void AddKey(List<string> keys, string key)
            {
                if (key.Length > 0 && !keys.Contains(key))
                {
                    keys.Add(key);
                }
            }

            public void After(object conn)
            {
                Dictionary<string, SrcRow> now = ReadRows(conn, RowSql, Id);
                RequireRows(now);
                string miss = null;
                for (int i = 0; i < _snaps.Count; i++)
                {
                    if (!Written(conn, _snaps[i], now) && miss == null)
                    {
                        miss = _snaps[i].Check.Label;
                    }
                }
                if (miss != null)
                {
                    throw new BridgeException(409, "u8_rejected", "U8 没有按预期回写" + miss);
                }
            }

            // 本单各行：改了数量的等于请求，删掉的不在，其余不变；新增行数量和行数等于 Adds。
            void RequireRows(Dictionary<string, SrcRow> now)
            {
                RequireOldRows(now);
                RequireAddedRows(now);
            }

            void RequireOldRows(Dictionary<string, SrcRow> now)
            {
                foreach (KeyValuePair<string, SrcRow> kv in _rows)
                {
                    decimal want;
                    if (!Plan.TryGetValue(kv.Key, out want))
                    {
                        want = kv.Value.Qty;
                    }
                    SrcRow got;
                    decimal have = now.TryGetValue(kv.Key, out got) ? got.Qty : 0m;
                    bool gone = want == 0m && got == null;
                    if (!gone && (got == null || !StockUnits.QtySame(have, want)))
                    {
                        CoRows.Note(Item, "行 " + kv.Key + " 数量 " + Show(kv.Value.Qty) + "→" + Show(have) + " 应为 " + Show(want));
                        throw new BridgeException(409, "u8_rejected", "U8 保存后的明细数量与请求不符");
                    }
                }
            }

            void RequireAddedRows(Dictionary<string, SrcRow> now)
            {
                int extraCount = 0;
                decimal extraQty = 0m;
                foreach (KeyValuePair<string, SrcRow> kv in now)
                {
                    if (!_rows.ContainsKey(kv.Key))
                    {
                        extraCount++;
                        extraQty = extraQty + kv.Value.Qty;
                    }
                }
                decimal wantAdd = 0m;
                for (int i = 0; i < Adds.Count; i++)
                {
                    wantAdd = wantAdd + Adds[i].Qty;
                }
                if (extraCount != Adds.Count || !StockUnits.QtySame(extraQty, wantAdd))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 保存后的明细行数与请求不符");
                }
            }

            bool Written(object conn, SrcSnap snap, Dictionary<string, SrcRow> now)
            {
                return Moved(conn, Item, snap, Delta(snap, now));
            }

            // 引用该来源行的本单各行（含新增行），保存后减保存前（删掉的行保存后按 0，新增行保存前按 0）。
            decimal Delta(SrcSnap snap, Dictionary<string, SrcRow> now)
            {
                decimal delta = 0m;
                foreach (KeyValuePair<string, SrcRow> kv in _rows)
                {
                    if (PosKey(CoRows.Col(kv.Value.Cells, snap.Check.Link)) != snap.Key)
                    {
                        continue;
                    }
                    SrcRow got;
                    now.TryGetValue(kv.Key, out got);
                    decimal before = snap.Check.Num ? kv.Value.Num : kv.Value.Qty;
                    decimal after = got == null ? 0m : (snap.Check.Num ? got.Num : got.Qty);
                    delta = delta + after - before;
                }
                foreach (KeyValuePair<string, SrcRow> kv in now)
                {
                    if (_rows.ContainsKey(kv.Key) || PosKey(CoRows.Col(kv.Value.Cells, snap.Check.Link)) != snap.Key)
                    {
                        continue;
                    }
                    delta = delta + (snap.Check.Num ? kv.Value.Num : kv.Value.Qty);
                }
                return delta;
            }
        }
    }
}
