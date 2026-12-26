using System.Collections.Generic;

namespace U8Co
{
    // 单据追溯的库存、结算、领料部分。调拨、形态转换、组装、拆卸、盘点、不合格品记录审核时生成其他出入库单，
    // 按生成单据表头的来源和 cBusCode（来源单号）认，来源条件同 StockMisc 的下游判断。
    internal static class ReportsTraceMapStock
    {
        // 节点的表和列直接取 ListKinds。货位调整单没有来源和去向，只作节点。
        internal static readonly string[] ListNodes = new string[]
        {
            "arrival_reject", PuSettleRead.KindName, "transfer", "transfer_request", MaterialApp.KindName,
            "other_in", "other_out", "shape_change", "assembly", "disassembly", "position_adjust", "stock_check",
            StockScrap.RecordName, StockScrap.DisposalName, StockLimit.KindName
        };

        // { 来源类型, 表头, 单号列, 库存单据短码 }：生成单据的来源条件按短码取 StockMisc.MadeFilter。
        static readonly string[][] Generators = new string[][]
        {
            new string[] { "transfer", "TransVouch", "cTVCode", StockMisc.TransferSt },
            new string[] { "shape_change", "AssemVouch", "cAVCode", "15" },
            new string[] { "assembly", "AssemVouch", "cAVCode", "13" },
            new string[] { "disassembly", "AssemVouch", "cAVCode", "14" },
            new string[] { "stock_check", "CheckVouch", "cCVCode", "18" },
            new string[] { StockScrap.RecordName, "ScrapVouch", "cSpCode", StockScrap.RecordSt }
        };

        // { 生成的类型, 表头, 表体 }
        static readonly string[][] Generated = new string[][]
        {
            new string[] { "other_in", "RdRecord08", "rdrecords08" },
            new string[] { "other_out", "RdRecord09", "rdrecords09" }
        };

        internal static void AddEdges(List<TraceEdge> all)
        {
            for (int i = 0; i < Generators.Length; i++)
            {
                string[] types = StockMisc.MadeTypes(Generators[i][3]);
                for (int j = 0; j < Generated.Length; j++)
                {
                    if (System.Array.IndexOf(types, Generated[j][0]) >= 0)
                    {
                        all.Add(Generate(Generators[i], Generated[j]));
                    }
                }
            }
            all.Add(ReportsTraceMap.E("transfer_request", "transfer", "u.ID", "d.ID",
                "ST_AppTransVouchs u JOIN TransVouchs d ON d.iTRIds=u.autoID", ""));
            all.Add(ReportsTraceMap.E("production_order", MaterialApp.KindName, "u.MoId", "d.ID",
                "mom_orderdetail u JOIN mom_moallocate a ON a.MoDId=u.MoDId"
                + " JOIN MaterialAppVouchs d ON d.iMPoIds=a.AllocateId", ""));
            all.Add(ReportsTraceMap.E(MaterialApp.KindName, "material_out", "u.ID", "d.ID",
                "MaterialAppVouchs u JOIN rdrecords11 d ON d.iMaIDs=u.AutoID", ""));
            all.Add(ReportsTraceMap.E("production_order", StockLimit.KindName, "u.MoId", "d.ID",
                "mom_orderdetail u JOIN mom_moallocate a ON a.MoDId=u.MoDId"
                + " JOIN MatchVouchs d ON d.iMPoIds=a.AllocateId", ""));
            all.Add(ReportsTraceMap.E(StockLimit.KindName, "material_out", "u.ID", "d.ID",
                "MatchVouch u JOIN rdrecord11 d ON d.cBusCode=u.cVouchCode AND d.cSource=N'" + StockLimit.Source + "'", ""));
            all.Add(ReportsTraceMap.E("purchase_in", PuSettleRead.KindName, "u.ID", "d.PSVID",
                "rdrecords01 u JOIN PurSettleVouchs d ON d.iRdsID=u.AutoID", " AND " + PuSettleRead.ReceiptRef));
            all.Add(ReportsTraceMap.E("purchase_invoice", PuSettleRead.KindName, "u.PBVID", "d.PSVID",
                "PurBillVouchs u JOIN PurSettleVouchs d ON d.iBsID=u.ID", ""));
        }

        static TraceEdge Generate(string[] from, string[] to)
        {
            string st = from[3];
            string source = from[1] + " u JOIN " + to[1] + " r ON r.cBusCode=u." + from[2] + " AND " + StockMisc.MadeFilter(st)
                + " JOIN " + to[2] + " d ON d.ID=r.ID";
            // 同表的来源单据按 cVouchType 分开。
            string cond = StockMisc.SharesTable(st) ? " AND u.cVouchType=N'" + st + "'" : "";
            return ReportsTraceMap.E(from[0], to[0], "u.ID", "d.ID", source, cond);
        }
    }
}
