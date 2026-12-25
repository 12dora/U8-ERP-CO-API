using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 红字采购入库（退库，库存是出的方向）的预检，调用 U8 之前、只查不写，与销售出库的批号 / 货位预检
    // 共用同一套可用量 SQL（StockGenSaleBatchCheck）：
    // 批次存货必须填批号，保质期管理的存货暂不支持红字（409）；每行在表头仓库里的可用量（按批号、自由项；批号为空即非批次）
    // 不够 409 stock_shortage；填了货位的行，货位上该存货（批号、自由项）的结存不够 409 stock_shortage。多行按同一键合计。
    // 货位仓库必须填货位、货位存在且末级，由 StockPurInPos.CheckCreate 先查。
    internal static partial class StockGen
    {
        const string RedInvSql = "select convert(varchar(5), isnull(bInvBatch,0)) as batch,"
            + " convert(varchar(5), isnull(bInvQuality,0)) as quality from Inventory where cInvCode=?";

        // 一行多货位的行表体 cPosition 为空，货位结存由 U8 指定货位时检查（不够整单回滚）。
        // 红字采购入库修改：按修改后的整张表体（所有非 D 行，含原有、改量、换料及新增行）对照生效仓库跑完整 CheckRedIn。
        internal static void CheckRedInDom(object conn, object headDom, object bodyDom)
        {
            string wh = DomHeadWh(headDom);
            if (wh.Length == 0)
            {
                return;
            }
            List<object> rows = DomRows.RowsOf(bodyDom);
            List<object> lines = new List<object>();
            try
            {
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    if (DomRows.Get(rows[i], "editprop").Trim() == "D")
                    {
                        continue;
                    }
                    Dictionary<string, object> line = RedDomLine(rows[i]);
                    if (line != null)
                    {
                        lines.Add(line);
                    }
                }
            }
            finally
            {
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
            Dictionary<string, object> h = new Dictionary<string, object>();
            h["cwhcode"] = wh;
            CheckRedIn(conn, h, lines.ToArray(), null);
        }

        static string DomHeadWh(object headDom)
        {
            List<object> heads = DomRows.RowsOf(headDom);
            try
            {
                return heads == null || heads.Count == 0 ? "" : DomRows.Get(heads[0], "cWhCode").Trim();
            }
            finally
            {
                for (int i = 0; heads != null && i < heads.Count; i++)
                {
                    ComUtil.ReleaseOne(heads[i]);
                }
            }
        }

        static Dictionary<string, object> RedDomLine(object row)
        {
            decimal qty;
            if (!StockUnits.Dec(DomRows.Get(row, "iQuantity"), out qty) || qty == 0m)
            {
                return null;
            }
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["cinvcode"] = DomRows.Get(row, "cInvCode").Trim();
            map["iquantity"] = Math.Abs(qty).ToString("0.######", CultureInfo.InvariantCulture);
            map["cbatch"] = DomRows.Get(row, "cBatch").Trim();
            map["cposition"] = DomRows.Get(row, "cPosition").Trim();
            for (int n = 1; n <= FreeCount; n++)
            {
                string key = "cfree" + n.ToString(CultureInfo.InvariantCulture);
                map[key] = DomRows.Get(row, "cFree" + n.ToString(CultureInfo.InvariantCulture)).Trim();
            }
            return map;
        }

        internal static void CheckRedIn(object conn, Dictionary<string, object> head, object[] lines, StockPosPlan plan)
        {
            string wh = CoRows.Col(head, "cwhcode");
            if (wh.Length == 0 || lines == null)
            {
                return;
            }
            Dictionary<string, decimal> stockNeed = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, decimal> posNeed = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, object[]> args = new Dictionary<string, object[]>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                decimal qty;
                if (line == null || !StockUnits.Dec(CoRows.Col(line, "iquantity"), out qty) || qty <= 0m)
                {
                    continue;
                }
                RefuseRedInv(conn, line);
                RedNeed(line, wh, qty, stockNeed, args);
                foreach (StockPosRec rec in RedBins(line, qty, plan == null ? null : plan.At(i)))
                {
                    RedPosNeed(line, wh, rec, posNeed, args);
                }
            }
            EnoughStock(conn, stockNeed, args, CurStockSql, "存货");
            EnoughStock(conn, posNeed, args, PosStockSql, "货位");
        }

        static void RefuseRedInv(object conn, Dictionary<string, object> line)
        {
            string inv = CoRows.Col(line, "cinvcode");
            Dictionary<string, object> row = Rows.One(conn, RedInvSql, new object[] { inv });
            if (row == null)
            {
                return;
            }
            if (CoRows.FlagOf(row, "quality"))
            {
                throw new BridgeException(409, "state_mismatch", "存货 " + inv + " 启用保质期管理，桥暂不支持红字采购入库");
            }
            if (CoRows.FlagOf(row, "batch") && CoRows.Col(line, "cbatch").Length == 0)
            {
                throw new BridgeException(400, "bad_request", "存货 " + inv + " 启用批次或保质期管理，必须填批号 cbatch");
            }
        }

        // 表头仓库的可用量：（仓库、存货、批号、自由项）。
        static void RedNeed(Dictionary<string, object> line, string wh, decimal qty,
            Dictionary<string, decimal> need, Dictionary<string, object[]> args)
        {
            List<object> key = new List<object>();
            key.Add(wh);
            key.Add(CoRows.Col(line, "cinvcode"));
            key.Add(CoRows.Col(line, "cbatch"));
            AddLineFree(key, line);
            Accumulate(need, args, "S", key.ToArray(), qty);
        }

        // 货位结存：（仓库、货位、存货、批号、批号、自由项），同 PosStockSql 的参数顺序。
        static void RedPosNeed(Dictionary<string, object> line, string wh, StockPosRec rec,
            Dictionary<string, decimal> need, Dictionary<string, object[]> args)
        {
            string batch = CoRows.Col(line, "cbatch");
            List<object> key = new List<object>();
            key.Add(wh);
            key.Add(rec.Pos);
            key.Add(CoRows.Col(line, "cinvcode"));
            key.Add(batch);
            key.Add(batch);
            AddLineFree(key, line);
            Accumulate(need, args, "P", key.ToArray(), Math.Abs(rec.Qty));
        }

        // 该行要出的货位和数量：positions 的各项；没带的是整行出自 cposition，没填货位则没有。
        static StockPosRec[] RedBins(Dictionary<string, object> line, decimal qty, StockPosRec[] recs)
        {
            string pos = CoRows.Col(line, "cposition");
            if (recs != null || pos.Length == 0)
            {
                return recs ?? new StockPosRec[0];
            }
            StockPosRec whole = new StockPosRec();
            whole.Pos = pos;
            whole.Qty = qty;
            return new StockPosRec[] { whole };
        }

        static void AddLineFree(List<object> key, Dictionary<string, object> line)
        {
            for (int i = 1; i <= FreeCount; i++)
            {
                key.Add(CoRows.Col(line, "cfree" + i.ToString(CultureInfo.InvariantCulture)));
            }
        }
    }
}
