using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 销售出库按行生单的预检，在取号和调用 U8 之前、锁住来源单据之后，只查不写：
    // 出库仓库与发货行不同时先过 SaleOutWhRule，以下各项都按出库仓库查；
    // 批号只给批次管理的存货（Inventory.bInvBatch），要在出库仓库里有足够的可用量（u8-notes §13 的公式，按自由项、代管供应商和需求跟踪匹配）；
    // 货位只给货位管理的仓库（Warehouse.bWhPos），要是该仓库的末级货位，货位存量 InvPositionSum 够出。
    // 同一发货行在同一仓库拆行时，批次存货每次都要有批号、货位仓库每次都要有货位。
    // 没给批号的行按来源行的批号合计；只有请求给了批号或换了仓库的那些批号才判断够不够，其余交 U8。
    // 可用量只作预检：多行合计按（仓库、存货、批号、自由项）/（仓库、货位、存货、批号、自由项）累加；最终以 U8 保存时的检查为准。
    internal static partial class StockGen
    {
        const int FreeCount = 10;

        static readonly string OutLineSql = BuildOutLineSql();
        static readonly string CurStockSql = "select convert(varchar(40), isnull(sum(case when isnull(bStopFlag,0)=1"
            + " or isnull(bGSPStop,0)=1 then 0 else isnull(iQuantity,0)-isnull(fStopQuantity,0) end),0))"
            + " from CurrentStock where cWhCode=? and cInvCode=? and isnull(cBatch,'')=?" + FreeWhere();
        static readonly string PosStockSql = "select convert(varchar(40), isnull(sum(isnull(iQuantity,0)),0))"
            + " from InvPositionSum where cWhCode=? and cPosCode=? and cInvCode=? and (?='' or isnull(cBatch,'')=?)" + FreeWhere();
        // 结存记录另按代管供应商、需求跟踪区分（同 StockLotKey）。
        static readonly string OutCurSql = CurStockSql + " and isnull(cVMIVenCode,'')=? and convert(varchar(20), isnull(iSoType,0))=? and isnull(iSodid,'')=?";
        static readonly string OutBinSql = PosStockSql + " and isnull(cVMIVenCode,'')=?";
        const string OutPosSql = "select convert(varchar(5), isnull(bPosEnd,0)) as posend from Position"
            + " where cPosCode=? and cWhCode=?";

        static string BuildOutLineSql()
        {
            StringBuilder sql = new StringBuilder();
            sql.Append("select convert(varchar(20), d.iDLsID) as line, d.cInvCode as inv, isnull(d.cWhCode,'') as wh,");
            sql.Append(" isnull(d.cBatch,'') as batch,");
            for (int i = 1; i <= FreeCount; i++)
            {
                string n = i.ToString(CultureInfo.InvariantCulture);
                sql.Append(" isnull(d.cFree" + n + ",'') as f" + n + ",");
            }
            sql.Append(" convert(varchar(5), isnull(i.bInvBatch,0)) as invbatch,");
            sql.Append(" convert(varchar(5), isnull(i.bInvQuality,0)) as quality,");
            sql.Append(" convert(varchar(5), isnull(i.bTrack,0)) as outtrack, " + StockLotKey.TrackedExpr("i") + " as tracked,");
            sql.Append(" isnull(d.cvmivencode,'') as cVMIVenCode, convert(varchar(20), isnull(d.iDemandType,0)) as iDemandType,");
            sql.Append(" isnull(d.cDemandId,'') as cDemandId, convert(varchar(5), isnull(w.bProxyWh,0)) as proxy,");
            sql.Append(" convert(varchar(5), isnull(w.bWhPos,0)) as whpos");
            sql.Append(" from DispatchLists d left join Inventory i on i.cInvCode=d.cInvCode");
            sql.Append(" left join Warehouse w on w.cWhCode=d.cWhCode where d.DLID=?");
            return sql.ToString();
        }

        static string FreeWhere()
        {
            StringBuilder sql = new StringBuilder();
            for (int i = 1; i <= FreeCount; i++)
            {
                sql.Append(" and isnull(cFree" + i.ToString(CultureInfo.InvariantCulture) + ",'')=?");
            }
            return sql.ToString();
        }

        // 预检入口。红字入库不查可用量、货位结存。
        static void CheckOutStock(OutPart job)
        {
            WorkContext ctx = job.Ctx;
            object conn = ctx.Conn;
            HashSet<string> decided = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, decimal> batchNeed = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, decimal> posNeed = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, object[]> args = new Dictionary<string, object[]>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<int, List<OutSpec>> kv in job.Ask.ByLine)
            {
                Dictionary<string, object> source = NeedOutLine(job.Info, kv.Key, kv.Value[0].At);
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    OutSpec spec = kv.Value[i];
                    Dictionary<string, object> row = AtWarehouse(ctx, source, spec);
                    bool split = kv.Value.FindAll(delegate(OutSpec s) { return SameText(s.Wh, spec.Wh); }).Count > 1;
                    RefuseOwner(row);
                    string lot = NeedBatch(row, spec, batchNeed, args);
                    if (lot != null && (spec.Batch.Length > 0 || spec.Moved))
                    {
                        decided.Add(lot);
                    }
                    List<OutSpec> bins = PerBin(spec);
                    // 请求给的货位（positions 或 cposition）先查数据权限，再查结存。
                    if (spec.Bins != null || spec.Pos.Length > 0)
                    {
                        StockPosCheck.Permit(ctx, CoRows.Col(row, "wh"), bins.ConvertAll(delegate(OutSpec s) { return s.Pos; }));
                    }
                    for (int k = 0; k < bins.Count; k++)
                    {
                        RefuseBin(ctx, row, bins[k], split, k);
                        NeedPos(row, bins[k], posNeed, args);
                    }
                }
            }
            if (job.Sign > 0)
            {
                foreach (string key in new List<string>(batchNeed.Keys))
                {
                    if (!decided.Contains(key))
                    {
                        batchNeed.Remove(key);
                    }
                }
                EnoughStock(conn, batchNeed, args, OutCurSql, "批号");
                EnoughStock(conn, posNeed, args, OutBinSql, "货位");
            }
        }

        // U8 按代管供应商、出库跟踪的入库行区分结存。来源行给不出所需的那一项时拒绝（U8 整单生成也拒绝）。没有需求跟踪号的按普通库存出库，同 U8。
        internal static void RefuseOwner(Dictionary<string, object> row)
        {
            string why = "";
            if (CoRows.FlagOf(row, "outtrack"))
            {
                why = "启用出库跟踪入库，要在 U8 客户端指定对应的入库单";
            }
            else if (CoRows.FlagOf(row, "proxy") != (CoRows.Col(row, "cVMIVenCode").Length > 0))
            {
                why = CoRows.FlagOf(row, "proxy") ? "从代管仓库出库，来源行没有代管供应商" : "来源行有代管供应商，出库仓库不是代管仓库";
            }
            if (why.Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "存货 " + CoRows.Col(row, "inv") + " " + why + "，不能按行生成销售出库单");
            }
        }

        // 来源行换到出库仓库：wh、whpos、proxy 取该仓库的。
        static Dictionary<string, object> AtWarehouse(WorkContext ctx, Dictionary<string, object> source, OutSpec spec)
        {
            if (!spec.Moved)
            {
                return source;
            }
            Dictionary<string, object> wh = SaleOutWhRule.LineTarget(ctx, spec.Wh, FieldPath.Item("lines", spec.At) + ".cwhcode");
            spec.Wh = CoRows.Col(wh, "cWhCode");
            Dictionary<string, object> row = new Dictionary<string, object>(source);
            row["wh"] = spec.Wh;
            row["whpos"] = CoRows.Col(wh, "pos");
            row["proxy"] = CoRows.Col(wh, "proxy");
            return row;
        }

        // 请求第 at 行指到的来源行；来源单据上已没有这一行时 400。
        internal static Dictionary<string, object> NeedOutLine(Dictionary<int, Dictionary<string, object>> info, int line, int at)
        {
            Dictionary<string, object> row;
            if (!info.TryGetValue(line, out row))
            {
                throw BridgeException.BadField(FieldPath.Item("lines", at) + ".source_line_id", "明细行不存在");
            }
            return row;
        }

        static Dictionary<int, Dictionary<string, object>> OutLineInfo(object conn, int dlid)
        {
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, OutLineSql, new object[] { dlid });
            Dictionary<int, Dictionary<string, object>> map = new Dictionary<int, Dictionary<string, object>>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                map[CoRows.AsId(CoRows.Col(rows[i], "line"))] = rows[i];
            }
            return map;
        }

        // 带 positions 的行，400 的 field 指到第 k 个货位。
        static void RefuseBin(WorkContext ctx, Dictionary<string, object> row, OutSpec spec, bool split, int k)
        {
            try
            {
                RefuseSpec(ctx.Conn, row, spec, split);
            }
            catch (BridgeException ex)
            {
                string at = ctx.Item.Positions == null ? null : ctx.Item.Positions.Paths[spec.At];
                throw at == null ? ex : StockPosCheck.AtBin(ex, at, k);
            }
        }

        static void RefuseSpec(object conn, Dictionary<string, object> row, OutSpec spec, bool split)
        {
            string inv = CoRows.Col(row, "inv");
            string wh = CoRows.Col(row, "wh");
            bool batch = CoRows.FlagOf(row, "invbatch");
            bool binned = CoRows.FlagOf(row, "whpos");
            RefuseLotSpec(row, spec, inv, batch);
            if ((spec.Pos.Length > 0 || spec.Batch.Length > 0) && wh.Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "发货单行没有仓库，不能填批号 cbatch 或货位 cposition");
            }
            if (spec.Pos.Length > 0 && !binned)
            {
                throw new BridgeException(400, "bad_request", "仓库 " + wh + " 未启用货位管理，不能填货位 cposition");
            }
            if (split)
            {
                RefuseSplit(inv, wh, batch, binned, spec);
            }
            if (spec.Pos.Length > 0)
            {
                RefusePosition(conn, wh, spec.Pos);
            }
        }

        static void RefuseLotSpec(Dictionary<string, object> row, OutSpec spec, string inv, bool batch)
        {
            if (spec.Batch.Length > 0 && !batch)
            {
                throw new BridgeException(400, "bad_request", "存货 " + inv + " 未启用批次管理，不能填批号 cbatch");
            }
            if (spec.Dated && (spec.Batch.Length == 0 || !CoRows.FlagOf(row, "quality")))
            {
                throw BridgeException.BadField("lines.dmadedate",
                    "生产日期、失效日期只用于保质期管理的存货，且须与批号 cbatch 一起给：" + inv);
            }
        }

        static void RefuseSplit(string inv, string wh, bool batch, bool binned, OutSpec spec)
        {
            if (!batch && !binned)
            {
                throw BridgeException.BadField(FieldPath.Item("lines", spec.At) + ".source_line_id",
                    "存货 " + inv + " 不管批次、仓库 " + wh + " 不管货位，同一发货行不能拆成多行");
            }
            if (batch && spec.Batch.Length == 0)
            {
                throw BridgeException.BadField(FieldPath.Item("lines", spec.At) + ".cbatch",
                    "存货 " + inv + " 启用批次管理，拆行时每行都要填批号 cbatch");
            }
            if (binned && spec.Pos.Length == 0)
            {
                throw BridgeException.BadField(FieldPath.Item("lines", spec.At) + ".cposition",
                    "仓库 " + wh + " 有货位管理，拆行时每行都要填货位 cposition");
            }
        }

        static void RefusePosition(object conn, string wh, string pos)
        {
            Dictionary<string, object> found = Rows.One(conn, OutPosSql, new object[] { pos, wh });
            if (found == null)
            {
                throw new BridgeException(400, "bad_request", "货位不存在或不属于仓库 " + wh + "：" + pos);
            }
            if (!CoRows.FlagOf(found, "posend"))
            {
                throw new BridgeException(400, "bad_request", "货位不是末级：" + pos);
            }
        }

        // 本行实际出的批号：请求的，没给取来源行的（U8 照来源行带出）。
        static string LotOf(Dictionary<string, object> row, OutSpec spec)
        {
            return spec.Batch.Length > 0 ? spec.Batch : CoRows.Col(row, "batch");
        }

        // 按（仓库、存货、批号、自由项、代管供应商、需求跟踪）累加要出的数量，返回累加的键；没有批号的行不查，返回 null。
        static string NeedBatch(Dictionary<string, object> row, OutSpec spec,
            Dictionary<string, decimal> need, Dictionary<string, object[]> args)
        {
            string batch = LotOf(row, spec);
            if (batch.Length == 0)
            {
                return null;
            }
            List<object> list = new List<object>();
            list.Add(CoRows.Col(row, "wh"));
            list.Add(CoRows.Col(row, "inv"));
            list.Add(batch);
            AddFree(list, row);
            list.Add(CoRows.Col(row, "cVMIVenCode"));
            bool tracked = CoRows.FlagOf(row, "tracked");
            list.Add(tracked ? CoRows.Col(row, "iDemandType") : "0");
            list.Add(tracked ? CoRows.Col(row, "cDemandId") : "");
            return Accumulate(need, args, "B", list.ToArray(), spec.Qty);
        }

        // 给了货位的：按（仓库、货位、存货、批号、自由项）累加。批次存货的请求、来源行都没有批号时不按批号过滤。
        static void NeedPos(Dictionary<string, object> row, OutSpec spec,
            Dictionary<string, decimal> need, Dictionary<string, object[]> args)
        {
            if (spec.Pos.Length == 0)
            {
                return;
            }
            string batch = LotOf(row, spec);
            List<object> list = new List<object>();
            list.Add(CoRows.Col(row, "wh"));
            list.Add(spec.Pos);
            list.Add(CoRows.Col(row, "inv"));
            list.Add(batch);
            list.Add(batch);
            AddFree(list, row);
            list.Add(CoRows.Col(row, "cVMIVenCode"));
            Accumulate(need, args, "P", list.ToArray(), spec.Qty);
        }

        static void AddFree(List<object> list, Dictionary<string, object> row)
        {
            for (int i = 1; i <= FreeCount; i++)
            {
                list.Add(CoRows.Col(row, "f" + i.ToString(CultureInfo.InvariantCulture)));
            }
        }

        static string Accumulate(Dictionary<string, decimal> need, Dictionary<string, object[]> args,
            string tag, object[] key, decimal qty)
        {
            string[] parts = new string[key.Length];
            for (int i = 0; i < key.Length; i++)
            {
                parts[i] = Values.Text(key[i]);
            }
            string id = tag + "\u0001" + string.Join("\u0001", parts);
            decimal sum;
            need.TryGetValue(id, out sum);
            need[id] = sum + qty;
            args[id] = key;
            return id;
        }

        static void EnoughStock(object conn, Dictionary<string, decimal> need, Dictionary<string, object[]> args,
            string sql, string what)
        {
            foreach (KeyValuePair<string, decimal> kv in need)
            {
                object[] key = args[kv.Key];
                decimal have;
                if (!StockUnits.Dec(Rows.Scalar(conn, sql, key), out have))
                {
                    have = 0m;
                }
                if (StockUnits.QtyOver(kv.Value, have))
                {
                    throw new BridgeException(409, "stock_shortage", Shortage(what, key, have, kv.Value));
                }
            }
        }

        // 消息：批号 <批号> 在仓库 <仓库> 可用量 x，不够出 y；货位 <货位> 上存货 <存货> 结存 x，不够出 y。
        static string Shortage(string what, object[] key, decimal have, decimal want)
        {
            string wh = Values.Text(key[0]);
            if (what == "货位")
            {
                return "仓库 " + wh + " 货位 " + Values.Text(key[1]) + " 上存货 " + Values.Text(key[2]) + " 的结存 "
                    + StockUnits.Price(have) + "，不够出 " + StockUnits.Price(want);
            }
            // 批号 / 存货（红字采购入库，批号可空）：存货 X [批号 B] 在仓库 W 的可用量。
            string lot = Values.Text(key[2]);
            string text = "存货 " + Values.Text(key[1]) + (lot.Length > 0 ? " 批号 " + lot : "") + " 在仓库 " + wh + " 的可用量 ";
            return text + StockUnits.Price(have) + "，不够出 " + StockUnits.Price(want);
        }
    }
}
