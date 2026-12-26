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
            Check("purchase_in", "来料检验单", "imergecheckautoid", "合并检验来源累计入库数量 FSUMQUANTITY", Read("QMMergeCheckDetail", "FSUMQUANTITY", "AUTOID"), false),
            Check("purchase_in", "来料检验单", "iArrsId", "到货单行合格入库数量 fValidInQuan", Read("PU_ArrivalVouchs", "fValidInQuan", "Autoid"), false),
            Check("purchase_in", "来料检验单", "iPOsID", "采购订单行累计入库数量 freceivedqty", Read("PO_Podetails", "freceivedqty", "ID"), false),
            Check("purchase_in", "采购到货单", "iArrsId", "到货单行合格入库数量 fValidInQuan", Read("PU_ArrivalVouchs", "fValidInQuan", "Autoid"), false),
            Check("purchase_in", "采购到货单", "iPOsID", "采购订单行累计入库数量 freceivedqty", Read("PO_Podetails", "freceivedqty", "ID"), false),
            Check("purchase_in", RedArrival, "iArrsId", "退货单行合格入库数量 fValidInQuan", Read("PU_ArrivalVouchs", "fValidInQuan", "Autoid"), false),
            Check("purchase_in", RedArrival, "iPOsID", "采购订单行累计入库数量 freceivedqty", Read("PO_Podetails", "freceivedqty", "ID"), false),
            Check("purchase_in", "采购订单" + RedMark, "iPOsID", "采购订单行累计入库数量 iReceivedQTY", Read("PO_Podetails", "iReceivedQTY", "ID"), false),
            // 不良品处理单来源的数量不能改，三项都应保持原值。
            Check("purchase_in", "来料不良品处理单", "iRejectIds", "来料不良品处理单行已入库标记 BFLAG", Read("QMREJECTVOUCHERS", "BFLAG", "AUTOID"), false),
            Check("purchase_in", "来料不良品处理单", "iArrsId", "到货单行合格入库数量 fValidInQuan", Read("PU_ArrivalVouchs", "fValidInQuan", "Autoid"), false),
            Check("purchase_in", "来料不良品处理单", "iPOsID", "采购订单行累计入库数量 freceivedqty", Read("PO_Podetails", "freceivedqty", "ID"), false),
            Check("product_in", "产品检验单", "iMPoIds", "生产订单行合格入库数量 QualifiedInQty", Read("mom_orderdetail", "QualifiedInQty", "MoDId"), false),
            Check("product_in", "产品检验单", "iCheckIdBaks", "产品检验单累计入库数量 FsumQuantity", Read("QMCHECKVOUCHER", "FsumQuantity", "ID"), false),
            Check("product_in", "产品检验单", "imergecheckautoid", "合并检验来源累计入库数量 FSUMQUANTITY", Read("QMMergeCheckDetail", "FSUMQUANTITY", "AUTOID"), false),
            Check("product_in", "生产订单", "iMPoIds", "生产订单行合格入库数量 QualifiedInQty", Read("mom_orderdetail", "QualifiedInQty", "MoDId"), false),
            Check("material_out", "生产订单", "iMPoIds", "生产订单子件已领数量 IssQty", Read("mom_moallocate", "IssQty", "AllocateId"), false),
            Check("material_out", StockLimit.Source, "iTrIds", "限额领料单行累计已出库数量 iSumActiQuantity", Read("MatchVouchs", "iSumActiQuantity", "AutoID"), false),
            Check("material_out", SupplementChecks, "iMPoIds", "生产订单子件补料数量 ReplenishQty", Read("mom_moallocate", "ReplenishQty", "AllocateId"), false)
        };
        // ===== 核对表结束 =====

        // 红字采购入库单在核对表里的来源：表头 cSource 加这个后缀。
        const string RedMark = "/红字";
        // 参照采购退货单的红字采购入库（U8 写的 cSource 是「采购到货单」）。
        internal const string RedArrival = "采购到货单" + RedMark;

        internal static bool IsRed(string checkSource)
        {
            return checkSource.EndsWith(RedMark, StringComparison.Ordinal);
        }

        // 采购入库单在核对表里的来源：表头 cSource，红字加后缀。
        internal static string CheckSource(string source, bool red)
        {
            return red ? source + RedMark : source;
        }

        // 补料的材料出库单在来源「生产订单」的核对之外另加的一组。
        const string SupplementChecks = "生产订单/补料";
        const string CapArrLeftSql = "select convert(varchar(40), isnull(iQuantity,0)-isnull(fRefuseQuantity,0)-isnull(fValidInQuan,0)-isnull(fInValidInQuan,0))"
            + " from PU_ArrivalVouchs with (updlock, holdlock) where Autoid=?";
        // 退货单行的数量和累计入库都是负数，取绝对值。
        const string CapRetLeftSql = "select convert(varchar(40), -(isnull(iQuantity,0)-isnull(fValidInQuan,0)-isnull(fInValidInQuan,0)))"
            + " from PU_ArrivalVouchs with (updlock, holdlock) where Autoid=?";
        const string CapQmLeftSql = "select convert(varchar(40), " + MfgGen.CheckCap + "-isnull(FsumQuantity,0))"
            + " from QMCHECKVOUCHER with (updlock, holdlock) where ID=?";
        const string CapMergeLeftSql = "select convert(varchar(40), " + MfgGen.CheckCap + "-isnull(FSUMQUANTITY,0))"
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
            guard.Adds = req.Adds ?? new List<SrcNewLine>();
            guard.Checks = ChecksOf(req.Kind.Name, req.Source);
            if (req.Source == "生产订单" && MfgGen.IsSupplement(ctx.Conn, req.Kind, req.Id))
            {
                guard.Checks.AddRange(ChecksOf(req.Kind.Name, SupplementChecks));
            }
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
            public List<SrcNewLine> Adds;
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
                        int table = pur ? PuSrcLock.TableOf(Checks[c].Link) : MfgSrcLock.TableOf(Kind, Checks[c].Link);
                        locks.Add(table, int.Parse(key, CultureInfo.InvariantCulture));
                    }
                }
                locks.Take(conn);
            }

            // 产成品入库只在不允许超生产订单入库时拦（MfgGen.OverAllowed），否则由 U8 判断。
            void CheckCaps(object conn)
            {
                if (Kind == "product_in" && MfgGen.OverAllowed(conn))
                {
                    return;
                }
                foreach (KeyValuePair<string, string> cap in CapsOf(Kind, Source))
                {
                    RequireLeft(conn, Magnitude(CollectLinkDelta(cap.Key), Source), cap.Value, OverEdit);
                }
            }

            // 各来源行上请求的数量净变化：改、删的行按 Plan，新增行按 Adds。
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
                foreach (KeyValuePair<string, decimal> kv in SumNew(Adds, link))
                {
                    AddDelta(inc, kv.Key, kv.Value);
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
                foreach (string key in SumNew(Adds, check.Link).Keys)
                {
                    AddKey(keys, key);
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

            // 新增行逐行对应 Adds：指向的来源行和数量都相同，不多不少。
            void RequireAddedRows(Dictionary<string, SrcRow> now)
            {
                List<SrcNewLine> saved = new List<SrcNewLine>();
                foreach (KeyValuePair<string, SrcRow> kv in now)
                {
                    if (!_rows.ContainsKey(kv.Key))
                    {
                        SrcNewLine line = new SrcNewLine(kv.Value.Qty);
                        for (int c = 0; c < Checks.Count; c++)
                        {
                            line.To(Checks[c].Link, CoRows.AsId(PosKey(CoRows.Col(kv.Value.Cells, Checks[c].Link))));
                        }
                        saved.Add(line);
                    }
                }
                if (!SameLines(saved, Adds))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 保存后的新增明细与请求不符");
                }
            }

            bool Written(object conn, SrcSnap snap, Dictionary<string, SrcRow> now)
            {
                return Moved(conn, Item, snap, Delta(snap, now));
            }

            // 数量的应变数取自请求；请求里没有件数的计划，件数按 U8 保存的行减保存前（只有销售出库核对件数，它不能新增来源行）。
            decimal Delta(SrcSnap snap, Dictionary<string, SrcRow> now)
            {
                decimal delta;
                if (!snap.Check.Num)
                {
                    CollectLinkDelta(snap.Check.Link).TryGetValue(snap.Key, out delta);
                    return delta;
                }
                delta = 0m;
                foreach (KeyValuePair<string, SrcRow> kv in _rows)
                {
                    if (PosKey(CoRows.Col(kv.Value.Cells, snap.Check.Link)) == snap.Key)
                    {
                        SrcRow got;
                        delta += (now.TryGetValue(kv.Key, out got) ? got.Num : 0m) - kv.Value.Num;
                    }
                }
                return delta;
            }
        }
    }
}
