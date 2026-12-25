using System.Collections.Generic;

namespace U8Co
{
    // 参照生产订单（子件或订单行）、产品检验单的材料出库单、产成品入库单修改时新增行：来源的读取、校验和行上写的列都用生单那一份
    // （MfgGenAdd → MfgGenSrc、MfgGenMo、MfgGenMerge、MfgGenDom）。来源可以是本单还没有引用的单据；剩余数量由 StockEditSrcCheck 按整张单据的净变化核对。
    internal static partial class StockEditSrc
    {
        // 可新增来源行的材料出库、产成品入库的来源上下文；其他单据 null。
        static MfgGen.MfgAddCtx MfgContext(WorkContext ctx, VoucherKind kind, int id, string source)
        {
            return SrcLessReq.IsSt(kind.Name) && CanAdd(kind.Name, source) ? MfgGen.AddContext(ctx, kind, id, source) : null;
        }

        static void AddFromMfg(LineRun run, List<object> rows, Dictionary<string, object> line, decimal qty)
        {
            MfgGen.MfgAdded added = MfgGen.LoadAdded(run.Req.Mfg, line, SourceLineOf(line), qty);
            object row = CloneAddRow(run, rows[0]);
            try
            {
                MfgGen.StampAdded(run.Req.Mfg, added, run.Dom, row, run.Schema);
                StampExtras(run, row, line, "");
                StockLotDates.Added(run.Conn, run.Req.Kind, run.Dom, row, DomRows.Get(run.HeadRow, "cWhCode").Trim());
                FinishAdd(run, row, added.Line.Src);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
            run.Adds.Add(added.Plan);
        }

        // 新增或删除行之后，表头的来源信息按修改后的行重算（与生单同一规则 MfgGen.HeadSrc）：因行的来源变了而不同的列都写，包括从空补上和清空。
        static void SyncMfgHead(LineRun run)
        {
            if (run.Req.Mfg == null || (run.Adds.Count == 0 && !run.Plan.ContainsValue(0m)))
            {
                return;
            }
            foreach (KeyValuePair<string, string> kv in MfgGen.HeadChange(run.Req.Mfg, run.Req.Id, run.Plan))
            {
                StockDom.SetCell(run.Head, run.HeadRow, kv.Key, kv.Value);
            }
        }
    }
}
