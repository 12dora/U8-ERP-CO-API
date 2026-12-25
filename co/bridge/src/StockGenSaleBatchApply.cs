using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库生单的第 3 步（同一事务内）：数量已按请求改好（OutPart.SettleIn）之后，按请求写批号 / 货位、拆行。
    // 同第 2 步的事务内改单路径：经 StockDomLoad.Load 在请求连接上构造可更新 DOM，再 RunIn 调 Update("32")：
    // 发货行对应的第 1 行改成请求的第 1 次（数量、cBatch、cPosition，editprop=M），多出的次数克隆这一行（editprop=A，
    // 同一 iDLsID），多出的行 editprop=D。货位 DOM 传空的，由 U8 写 InvPosition（同无来源采购入库）。
    // U8 已按发货行带出了同样的批号 / 货位、数量也一样时不改。蓝字单据已有货位记录（InvPosition）又要改时拒绝（ClearPosition 后改未实测）；红字单据由 U8 带出货位并写 InvPosition，
    // 只放行实测过的情形：单行、数量不变、不换批号，只把货位改到另一个末级货位（Update 后记录移到新货位），其他一律 409（RefuseRedBinned）。
    // 提交前核对：发货行 fOutQuantity = 基线 + 应出；每个发货行的出库行与请求一一对上；有货位的行 InvPosition 有对应记录（红字另核对带符号数量、批号、旧货位无残留，RedBinsOk）；
    // 指定了批号的行批次属性与 AA_BatchProperty 一致。只有数量的行（没有批号、货位）不动 U8 生成的行。
    // 任何失败直接抛出，由外层 CoTrans 整笔回滚。
    internal static partial class StockGen
    {
        static readonly string OutRowsSql = "select convert(varchar(20), b.ID) as id, convert(varchar(20), b.AutoID) as autoid,"
            + " convert(varchar(20), b.iDLsID) as line, convert(varchar(40), isnull(b.iQuantity,0)) as qty,"
            + " isnull(b.cBatch,'') as batch, isnull(b.cPosition,'') as pos,"
            + " isnull(convert(varchar(10), b.dMadeDate, 23),'') as made, isnull(convert(varchar(10), b.dVDate, 23),'') as valid,"
            + " (select count(*) from InvPosition p where p.RdID=b.ID and p.RdsID=b.AutoID and p.cvouchtype='32'"
            + " and p.cPosCode=b.cPosition) as binned, " + PropOkExpr() + " as propok from rdrecords32 b where b.ID=?";

        const string BinRowsSql = "select isnull(cPosCode,'') as pos, convert(varchar(40), isnull(iQuantity,0)) as qty,"
            + " isnull(cBatch,'') as batch from InvPosition where RdID=? and RdsID=? and cvouchtype='32'";

        sealed class OutRow
        {
            public int Id;
            public string Line;
            public decimal Qty;
            public string Batch;
            public string Pos;
            public string Made;
            public string Valid;
            public bool Binned;
            public bool PropOk;
            public string Auto;
        }

        sealed class OutBatch
        {
            public OutAsk Ask;
            OutPart job;
            object co;
            List<int> ids;
            List<StockLoaded> loads;
            HashSet<int> lines;
            // 红字、单据已带出货位记录的发货行：数量不变改货位，提交前逐行核对 InvPosition（RedBinsOk）。
            HashSet<int> redBins;

            public void ApplyIn(OutPart owner, List<int> kept, object sharedCo)
            {
                job = owner;
                lines = new HashSet<int>();
                redBins = new HashSet<int>();
                ids = Changing(job.Ctx.Conn, kept);
                if (ids.Count == 0)
                {
                    return;
                }
                loads = new List<StockLoaded>();
                co = sharedCo;
                try
                {
                    for (int i = 0; i < ids.Count; i++)
                    {
                        LoadFor(ids[i]);
                    }
                    ApplyAll();
                }
                finally
                {
                    ReleaseLoads(loads);
                    co = null;
                }
            }

            // 要改的出库单 id（升序），同时记下要改的发货行。一个发货行的行分在多张出库单上时拒绝。
            List<int> Changing(object conn, List<int> kept)
            {
                Dictionary<int, List<OutRow>> byLine = new Dictionary<int, List<OutRow>>();
                for (int i = 0; i < kept.Count; i++)
                {
                    List<OutRow> rows = ReadOutRows(conn, kept[i], job.Sign);
                    for (int j = 0; j < rows.Count; j++)
                    {
                        int line = CoRows.AsId(rows[j].Line);
                        if (!byLine.ContainsKey(line))
                        {
                            byLine[line] = new List<OutRow>();
                        }
                        byLine[line].Add(rows[j]);
                    }
                }
                List<int> change = new List<int>();
                foreach (KeyValuePair<int, List<OutSpec>> kv in Ask.ByLine)
                {
                    List<OutRow> rows;
                    // 只有数量、没有批号货位的行保留 U8 生成的行（数量合计已由第 2 步核对），不并行。
                    if (PlainSpec(kv.Value) || !byLine.TryGetValue(kv.Key, out rows) || Matches(rows, kv.Value))
                    {
                        continue;
                    }
                    int id = OneVoucher(rows);
                    if (RefuseRedBinned(conn, id, rows, kv.Value))
                    {
                        redBins.Add(kv.Key);
                    }
                    lines.Add(kv.Key);
                    if (!change.Contains(id))
                    {
                        change.Add(id);
                    }
                }
                change.Sort();
                return change;
            }

            static int OneVoucher(List<OutRow> rows)
            {
                for (int i = 1; i < rows.Count; i++)
                {
                    if (rows[i].Id != rows[0].Id)
                    {
                        throw new BridgeException(409, "u8_rejected", "同一发货行生成在多张销售出库单上，桥不支持指定批号或货位");
                    }
                }
                return rows[0].Id;
            }

            // 红字单据已带出货位记录（MakeOutVouch 自己写的）时只放行实测过的改法：单行、数量不变、不换批号，改到另一个货位。
            // 返回 true 表示这一行属于该情形（提交前要核对 InvPosition）。其他改法 409。
            bool RefuseRedBinned(object conn, int id, List<OutRow> rows, List<OutSpec> specs)
            {
                if (job.Sign > 0 || StockPosGuard.BinnedLines(conn, job.Kind, id).Count == 0)
                {
                    return false;
                }
                OutSpec one = specs[0];
                if (specs.Count != 1 || rows.Count != 1 || !StockUnits.QtySame(rows[0].Qty, one.Qty)
                    || (one.Batch.Length > 0 && !string.Equals(rows[0].Batch, one.Batch, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new BridgeException(409, "u8_rejected",
                        "生成的红字销售出库单已由 U8 带出货位记录，桥只支持单行、数量不变地改货位，拆行或改批号请在 U8 客户端处理");
                }
                return true;
            }

            // 事务内 SQL 装载。蓝字单据有货位记录时不改（未实测）；红字的情形已在 Changing 里核对过。
            // 载入对象先登记再装载，失败时由 ApplyIn 的 finally 统一释放。
            StockLoaded LoadFor(int id)
            {
                if (job.Sign > 0 && StockPosGuard.BinnedLines(job.Ctx.Conn, job.Kind, id).Count > 0)
                {
                    throw new BridgeException(409, "u8_rejected", "生成的销售出库单已有货位记录，桥暂不支持改批号或货位");
                }
                StockLoaded loaded = new StockLoaded();
                loads.Add(loaded);
                StockDomLoad.Load(job.Ctx.Conn, job.Kind, id, loaded);
                ComUtil.Final(loaded.Pos);
                loaded.Pos = Rows.NewDom();
                OutDom mark = new OutDom();
                mark.Ctx = job.Ctx;
                mark.Sign = job.Sign;
                mark.Ask = Ask;
                mark.Lines = lines;
                mark.Lots = new StockLotEdit(job.Ctx.Conn, job.Kind, job.Sign < 0, loaded.Head, "AutoID");
                mark.Mark(loaded);
                mark.Lots.Fill(loaded.Head, loaded.Body);
                return loaded;
            }

            void ApplyAll()
            {
                for (int i = 0; i < loads.Count; i++)
                {
                    UpdateLoaded(loads[i]);
                }
                StockCall.AfterCheck(job.Ctx, CheckIn,
                    job.Title() + " " + job.DlId.ToString(CultureInfo.InvariantCulture) + " 出库单 " + IdList(ids));
            }

            void UpdateLoaded(StockLoaded loaded)
            {
                object msg = Rows.NewDom();
                try
                {
                    int[] refs;
                    object[] args = StockCall.UpdateArgs(job.Kind, StockCall.Forms(loaded.Head, loaded.Body,
                        loaded.Pos, job.Ctx.Conn, msg), out refs);
                    StockCall.RunIn(job.Ctx, co, StockCall.AtFor("Update", args, refs, null));
                }
                finally
                {
                    ComUtil.Final(msg);
                }
            }

            void CheckIn(object conn)
            {
                Dictionary<int, decimal[]> now = OpenLines(conn, job.DlId, job.Sign);
                foreach (KeyValuePair<int, decimal[]> kv in job.Before)
                {
                    decimal plus;
                    Ask.Want.TryGetValue(kv.Key, out plus);
                    decimal[] cur;
                    if (!now.TryGetValue(kv.Key, out cur) || !OutMoved(cur, kv.Value, plus, job.Sign))
                    {
                        throw new BridgeException(409, "u8_rejected",
                            job.Title() + "行 " + kv.Key.ToString(CultureInfo.InvariantCulture) + " 的累计出库数量与请求不符");
                    }
                }
                CheckRows(conn);
            }

            void CheckRows(object conn)
            {
                Dictionary<int, List<OutRow>> byLine = new Dictionary<int, List<OutRow>>();
                for (int i = 0; i < ids.Count; i++)
                {
                    List<OutRow> rows = ReadOutRows(conn, ids[i], job.Sign);
                    for (int j = 0; j < rows.Count; j++)
                    {
                        int line = CoRows.AsId(rows[j].Line);
                        if (!byLine.ContainsKey(line))
                        {
                            byLine[line] = new List<OutRow>();
                        }
                        byLine[line].Add(rows[j]);
                    }
                }
                foreach (int line in lines)
                {
                    List<OutRow> rows;
                    if (!byLine.TryGetValue(line, out rows) || !LineOk(conn, line, rows))
                    {
                        throw new BridgeException(409, "u8_rejected",
                            job.Title() + "行 " + line.ToString(CultureInfo.InvariantCulture) + " 保存后的批号、货位或数量与请求不符");
                    }
                }
            }

            bool LineOk(object conn, int line, List<OutRow> rows)
            {
                List<OutSpec> specs = Ask.ByLine[line];
                return Matches(rows, specs) && BinsWritten(rows) && PropsOk(rows, specs)
                    && (!redBins.Contains(line) || RedBinsOk(conn, rows, specs));
            }

            // 红字、数量不变改货位的行：InvPosition 里这一行只剩一条记录，货位是请求的新货位，带符号数量等于行数量，
            // 批号与出库行一致；旧货位没有残留。
            bool RedBinsOk(object conn, List<OutRow> rows, List<OutSpec> specs)
            {
                if (rows.Count != 1 || specs.Count != 1)
                {
                    return false;
                }
                List<Dictionary<string, object>> bins = Rows.Query(conn, BinRowsSql,
                    new object[] { rows[0].Id, CoRows.AsId(rows[0].Auto) }, 10);
                if (bins == null || bins.Count != 1)
                {
                    return false;
                }
                decimal have = DecOf(CoRows.Col(bins[0], "qty"));
                return string.Equals(CoRows.Col(bins[0], "pos"), specs[0].Pos, StringComparison.OrdinalIgnoreCase)
                    && StockUnits.QtySame(have, OutQty(rows[0].Qty, job.Sign))
                    && string.Equals(CoRows.Col(bins[0], "batch"), rows[0].Batch, StringComparison.OrdinalIgnoreCase);
            }

            // 请求里给了批号的发货行：出库行的批次属性要与档案一致。
            static bool PropsOk(List<OutRow> rows, List<OutSpec> specs)
            {
                bool lot = false;
                for (int i = 0; i < specs.Count; i++)
                {
                    lot = lot || specs[i].Batch.Length > 0;
                }
                for (int i = 0; lot && i < rows.Count; i++)
                {
                    if (!rows[i].PropOk)
                    {
                        return false;
                    }
                }
                return true;
            }

            static bool BinsWritten(List<OutRow> rows)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i].Pos.Length > 0 && !rows[i].Binned)
                    {
                        return false;
                    }
                }
                return true;
            }

            static void ReleaseLoads(List<StockLoaded> all)
            {
                for (int i = 0; all != null && i < all.Count; i++)
                {
                    ComUtil.Final(all[i].Pos);
                    ComUtil.Final(all[i].Body);
                    ComUtil.Final(all[i].Head);
                }
            }
        }

        // 数量按出库方向（OutQty，红字取反），与请求的正数比较。
        static List<OutRow> ReadOutRows(object conn, int id, int sign)
        {
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, OutRowsSql, new object[] { id });
            List<OutRow> list = new List<OutRow>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                OutRow row = new OutRow();
                row.Id = CoRows.AsId(CoRows.Col(rows[i], "id"));
                row.Auto = CoRows.Col(rows[i], "autoid");
                row.Line = CoRows.Col(rows[i], "line");
                row.Qty = OutQty(DecOf(CoRows.Col(rows[i], "qty")), sign);
                row.Batch = CoRows.Col(rows[i], "batch");
                row.Pos = CoRows.Col(rows[i], "pos");
                row.Made = CoRows.Col(rows[i], "made");
                row.Valid = CoRows.Col(rows[i], "valid");
                row.Binned = DecOf(CoRows.Col(rows[i], "binned")) > 0m;
                row.PropOk = DecOf(CoRows.Col(rows[i], "propok")) > 0m;
                list.Add(row);
            }
            return list;
        }

        static bool PlainSpec(List<OutSpec> specs)
        {
            return specs.Count == 1 && specs[0].Bins == null && specs[0].Batch.Length == 0 && specs[0].Pos.Length == 0;
        }

        // 出库行与请求的各次一一对上：行数相同，每一次都有一行数量相等、批号相同（请求给了才比）、货位相同（同上）。
        static bool Matches(List<OutRow> rows, List<OutSpec> specs)
        {
            if (rows.Count != specs.Count)
            {
                return false;
            }
            bool[] used = new bool[rows.Count];
            for (int i = 0; i < specs.Count; i++)
            {
                int hit = -1;
                for (int j = 0; j < rows.Count && hit < 0; j++)
                {
                    if (!used[j] && RowFits(rows[j], specs[i]))
                    {
                        hit = j;
                    }
                }
                if (hit < 0)
                {
                    return false;
                }
                used[hit] = true;
            }
            return true;
        }

        static bool RowFits(OutRow row, OutSpec spec)
        {
            if (!StockUnits.QtySame(row.Qty, spec.Qty))
            {
                return false;
            }
            if (spec.Batch.Length > 0 && !string.Equals(row.Batch, spec.Batch, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if ((spec.Made.Length > 0 && row.Made != spec.Made) || (spec.Valid.Length > 0 && row.Valid != spec.Valid))
            {
                return false;
            }
            return spec.Pos.Length == 0 || string.Equals(row.Pos, spec.Pos, StringComparison.OrdinalIgnoreCase);
        }
    }
}
