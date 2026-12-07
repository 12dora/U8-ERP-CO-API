using System.Collections.Generic;

namespace U8Co
{
    // 形态转换单（15）、组装单（13）、拆卸单（14）、调拨申请单（62）的修改（StockMisc 分派；盘点单不开修改），
    // 货位调整单（19）同路径（PositionAdjust 分派）。
    // 同调拨：Load 之后改 editprop，再调 12 参 Update。行操作解析、克隆新行、换算辅数量沿用 StockEdit 的函数；
    // 新行的单号列（cAVCode / cTVCode / cVouchCode）取自表头，数量改了且行上有单价时重算金额，形态转换改完按整单复核成组，
    // 组装、拆卸改完按整单复核套件 / 散件并把表头配套件对齐套件行；
    // 货位调整单在 Update 前后另有核对（PositionAdjustEdit）。
    internal static partial class StockEdit
    {
        internal static ApiResult MiscUpdate(WorkContext ctx, VoucherKind kind, int id,
            Dictionary<string, object> head, object[] lines)
        {
            if (!(StockMisc.Handles(kind) || PositionAdjust.Handles(kind)) || !kind.Updatable)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持修改");
            }
            Dictionary<string, object> before = StockMisc.Head(ctx.Conn, kind, id);
            if (before == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (StockMsg.Col(before, kind.VerifierColumn).Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            StockMisc.RefuseEdit(kind, before);
            MaterialApp.RefuseMoUpdate(kind, before);
            StockCo.Gate(ctx.Conn, kind, before);
            return MiscSave(ctx, kind, id, head ?? new Dictionary<string, object>(), lines ?? new object[0]);
        }

        static ApiResult MiscSave(WorkContext ctx, VoucherKind kind, int id,
            Dictionary<string, object> head, object[] lines)
        {
            object co = null;
            object msg = null;
            StockLoaded loaded = new StockLoaded();
            try
            {
                co = StockCall.OpenCo(ctx);
                loaded.Head = Rows.NewDom();
                loaded.Body = Rows.NewDom();
                loaded.Pos = Rows.NewDom();
                StockCall.CallLoad(ctx, co, kind, id, loaded);
                if (loaded.Pos == null)
                {
                    loaded.Pos = Rows.NewDom();
                }
                msg = Rows.NewDom();
                MiscApply(JobOf(ctx.Conn, kind, loaded.Head, loaded.Body, head, lines));
                int[] refs;
                object[] args = StockCall.UpdateArgs(kind,
                    StockCall.Forms(loaded.Head, loaded.Body, loaded.Pos, ctx.Conn, msg), out refs);
                StockAt at = StockCall.AtFor("Update", args, refs, null);
                PositionAdjustEdit.Guard(ctx, kind, id, loaded, at);
                StockCall.RunAt(ctx, co, at);
                return AfterSaved(ctx, kind, id, loaded.Head);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(loaded.Pos);
                ComUtil.Final(loaded.Body);
                ComUtil.Final(loaded.Head);
                ComUtil.Final(co);
            }
        }

        static void MiscApply(EditJob job)
        {
            List<object> heads = DomRows.RowsOf(job.DomH);
            List<object> rows = null;
            try
            {
                if (heads.Count == 0)
                {
                    throw new BridgeException(404, "not_found", "单据不存在");
                }
                List<string> headNames = DomRows.Schema(job.DomH);
                StockDom.SetCell(job.DomH, heads[0], "editprop", "M", headNames);
                StockDom.WriteAll(job.DomH, heads[0], job.Kind, true, job.Head, headNames);
                rows = DomRows.RowsOf(job.DomB);
                List<string> bodyNames = DomRows.Schema(job.DomB);
                List<EditOp> ops = Parse(rows, job.Lines, LineCol(job.Kind));
                for (int i = 0; i < rows.Count; i++)
                {
                    StockDom.SetCell(job.DomB, rows[i], "editprop", "", bodyNames);
                }
                OpRun run = OpOf(job.Conn, job.Kind, job.DomB, false, rows.Count == 0 ? null : rows[0], NextRow(rows));
                run.Schema = bodyNames;
                run.TvCode = DomRows.Get(heads[0], job.Kind.CodeColumn).Trim();
                for (int i = 0; i < ops.Count; i++)
                {
                    MiscOp(run, ops[i]);
                }
            }
            finally
            {
                Release(heads);
                Release(rows);
            }
            string kit = MiscRecheck(job.Kind, job.DomB);
            if (StockMisc.Kit(job.Kind.StType))
            {
                KitSync(job, kit);
            }
        }

        // 组装、拆卸：表头配套件跟着套件行走；请求里另给了 caccpcode 时要与套件行一致。
        static void KitSync(EditJob job, string kit)
        {
            StockDom.KitMatch(Text(job.Head, "caccpcode"), kit);
            List<object> heads = DomRows.RowsOf(job.DomH);
            try
            {
                StockDom.SetCell(job.DomH, heads[0], "cAccPCode", kit, DomRows.Schema(job.DomH));
            }
            finally
            {
                Release(heads);
            }
        }

        static void MiscOp(OpRun run, EditOp op)
        {
            if (op.Op == "delete")
            {
                StockDom.SetCell(run.Dom, op.Target, "editprop", "D", run.Schema);
                return;
            }
            if (op.Op == "update")
            {
                MiscUpdateLine(run, op);
                return;
            }
            MiscAddLine(run, op);
        }

        static void MiscUpdateLine(OpRun run, EditOp op)
        {
            RefuseCode(op.Target, op.Fields);
            string qtyLow = StockDom.MiscQty(run.Kind).ToLowerInvariant();
            if (Sent(op.Fields, qtyLow))
            {
                StockDom.MiscQtyOk(Text(op.Fields, qtyLow), false);
            }
            StockDom.SetCell(run.Dom, op.Target, "editprop", "M", run.Schema);
            bool changed = AuxChanged(op.Target, op.Fields);
            bool qtyChanged = QtyChanged(op.Target, op.Fields, qtyLow);
            MiscClearAux(run, op.Target, changed);
            StockDom.WriteAll(run.Dom, op.Target, run.Kind, false, op.Fields, run.Schema);
            MiscTouch(run, op.Target, op.Fields, changed, qtyChanged);
            MiscChk(run, op.Target, op.Fields, false);
        }

        static void MiscAddLine(OpRun run, EditOp op)
        {
            if (Text(op.Fields, "cinvcode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", "表体行缺少存货");
            }
            StockDom.MiscQtyOk(Text(op.Fields, StockDom.MiscQty(run.Kind).ToLowerInvariant()), false);
            if (StockMisc.Assem(run.Kind.StType) && Text(op.Fields, "cwhcode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", run.Kind.Title + "每行都要有仓库 cwhcode");
            }
            if (run.Seed == null)
            {
                throw new BridgeException(400, "bad_request", "没有可复制的明细行");
            }
            object row = AppendClone(run.Dom, run.Seed);
            try
            {
                MiscBlankNew(run, row);
                run.Next = run.Next + 1;
                bool changed = AuxChanged(row, op.Fields);
                MiscClearAux(run, row, changed);
                StockDom.WriteAll(run.Dom, row, run.Kind, false, op.Fields, run.Schema);
                MiscTouch(run, row, op.Fields, changed, false);
                MiscChk(run, row, op.Fields, true);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        // 克隆行只留外键、行号、editprop（AssemVouch 的三种另留 bcosting），再补表头单号；形态转换缺省第 1 组。
        static void MiscBlankNew(OpRun run, object row)
        {
            KeepOnly(row, !StockMisc.Assem(run.Kind.StType));
            // 领料申请单表体没有单号列。
            if (run.TvCode != null && run.TvCode.Length > 0 && !MaterialApp.Handles(run.Kind))
            {
                StockDom.SetCell(run.Dom, row, run.Kind.CodeColumn, run.TvCode, run.Schema);
            }
            if (StockMisc.Assem(run.Kind.StType))
            {
                StockDom.SetCell(run.Dom, row, "bcosting", "1", run.Schema);
            }
            // 只有形态转换的视图带组号列；组装、拆卸（groupvouchd / sepvouchd）不带，不能写。
            if (run.Kind.StType == "15")
            {
                StockDom.SetCell(run.Dom, row, "iGroupNO", "1", run.Schema);
            }
            StockDom.SetCell(run.Dom, row, "irowno", run.Next.ToString(System.Globalization.CultureInfo.InvariantCulture), run.Schema);
            StockDom.SetCell(run.Dom, row, "editprop", "A", run.Schema);
        }

        static void MiscClearAux(OpRun run, object row, bool changed)
        {
            if (!changed)
            {
                return;
            }
            StockDom.SetCell(run.Dom, row, "iInvExchRate", null, run.Schema);
            StockDom.SetCell(run.Dom, row, StockDom.MiscNum(run.Kind), null, run.Schema);
        }

        static void MiscTouch(OpRun run, object row, Dictionary<string, object> fields, bool changed, bool qtyChanged)
        {
            string qty = StockDom.MiscQty(run.Kind);
            string num = StockDom.MiscNum(run.Kind);
            ApplyQty(run, row, qty, num, NeedNum(fields, qty.ToLowerInvariant(), num.ToLowerInvariant(), changed));
            decimal value;
            if (!qtyChanged || !StockUnits.Dec(DomRows.Get(row, qty), out value))
            {
                return;
            }
            if (StockMisc.Assem(run.Kind.StType))
            {
                Amount(run, row, value, "iAVACost", "iAVAPrice");
                Amount(run, row, value, "iAVPCost", "iAVPPrice");
                return;
            }
            Amount(run, row, value, "iTVPCost", "iTVPPrice");
            Amount(run, row, value, "iUnitCost", "iPrice");
        }

        // 调拨申请的核准数量：新增行没给时取申请数量；改行只在送了 itvchkquantity 时改（0 或以上），并按换算率补核准件数。
        static void MiscChk(OpRun run, object row, Dictionary<string, object> fields, bool added)
        {
            if (run.Kind.StType != "62")
            {
                return;
            }
            bool sent = Sent(fields, "itvchkquantity");
            if (!sent && !added)
            {
                return;
            }
            if (sent)
            {
                StockDom.MiscQtyOk(Text(fields, "itvchkquantity"), true);
            }
            else
            {
                StockDom.SetCell(run.Dom, row, "iTvChkQuantity", DomRows.Get(row, "iTVQuantity").Trim(), run.Schema);
            }
            ApplyQty(run, row, "iTvChkQuantity", "iTVChkNum", true);
        }

        // 形态转换、组装、拆卸改完之后，按没有标 D 的行复核成组 / 套件散件（StockDom.CheckAssem），返回套件行的存货（其他类型空串）。
        // 调拨申请改完之后，每个没标 D 的行核准数量不能大于申请数量（只改了申请数量时也查）。
        static string MiscRecheck(VoucherKind kind, object domB)
        {
            if (!StockMisc.Assem(kind.StType) && kind.StType != "62")
            {
                return "";
            }
            List<object> rows = DomRows.RowsOf(domB);
            try
            {
                List<string[]> pairs = new List<string[]>();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (DomRows.Get(rows[i], "editprop").Trim() == "D")
                    {
                        continue;
                    }
                    if (kind.StType == "62")
                    {
                        StockDom.ChkWithin(DomRows.Get(rows[i], "iTvChkQuantity"), DomRows.Get(rows[i], "iTVQuantity"));
                        continue;
                    }
                    pairs.Add(new string[] { DomRows.Get(rows[i], "bAVType").Trim(), DomRows.Get(rows[i], "iGroupNO").Trim(),
                        DomRows.Get(rows[i], "cInvCode").Trim() });
                }
                if (StockMisc.Assem(kind.StType))
                {
                    StockDom.CheckAssem(kind.StType, pairs);
                }
                return KitOf(pairs);
            }
            finally
            {
                Release(rows);
            }
        }

        static string KitOf(List<string[]> pairs)
        {
            for (int i = 0; i < pairs.Count; i++)
            {
                if (pairs[i][0] == StockDom.AvKit)
                {
                    return pairs[i][2];
                }
            }
            return "";
        }
    }
}
