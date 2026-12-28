using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 08/09/12 修改，以及无来源的采购入库单（01，按 08/09 的行口径，另补税价）、来源库存的销售出库单（32，同 08/09）。Load 之后改 editprop，再调 12 个参数的 Update。
    internal static partial class StockEdit
    {
        public static ApiResult Update(WorkContext ctx, VoucherKind kind, int id,
            Dictionary<string, object> head, object[] lines)
        {
            Require(kind);
            if (head == null)
            {
                head = new Dictionary<string, object>();
            }
            if (lines == null)
            {
                lines = new object[0];
            }
            lines = AskLines(lines);
            bool eight = EightLike(kind);
            bool pur = StockDom.PurType(kind);
            Dictionary<string, object> before = StockCo.ReadHead(ctx.Conn, kind, id, eight || pur, eight || pur);
            if (before == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (StockMsg.Col(before, kind.VerifierColumn).Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            if (eight && !StockOpening.Handles(kind))
            {
                StockSnEdit.RefuseMade(ctx, kind, id, StockMisc.MadeBy(kind, before));
                RefuseSource(kind, before, head, lines);
            }
            bool red = PurCheck(ctx, kind, id, before, head, lines) || StockCo.IsReturnOut(ctx.Conn, kind, id);
            StockCo.Gate(ctx.Conn, kind, before);
            return Save(ctx, kind, id, head, lines, red);
        }

        // 无来源采购入库单：来源、期初、记账、下游，以及请求里的供应商、新增行；返回是否红字。
        static bool PurCheck(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> before,
            Dictionary<string, object> head, object[] lines)
        {
            if (!StockDom.PurType(kind))
            {
                return false;
            }
            StockPurIn.EditState edit = StockPurIn.RefuseEdit(ctx, kind, id, before);
            StockPurIn.CheckEdit(ctx, head, lines, edit);
            StockPurInPos.CheckEdit(ctx.Conn, id, head, lines);
            return edit.Red;
        }

        static ApiResult Save(WorkContext ctx, VoucherKind kind, int id,
            Dictionary<string, object> head, object[] lines, bool red)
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
                EditJob job = JobOf(ctx, kind, id, loaded);
                job.Head = head;
                job.Lines = lines;
                job.Red = red;
                job.Lots = new StockLotEdit(job.Conn, kind, red, job.DomH, LineCol(kind));
                StockBins.Around(job.Conn, kind, job.DomH, job.DomB, delegate { Apply(job); });
                job.Lots.Fill(job.DomH, job.DomB);
                if (red && StockDom.PurType(kind))
                {
                    StockGen.CheckRedInDom(ctx.Conn, loaded.Head, loaded.Body);
                }
                int[] refs;
                object[] args = StockCall.UpdateArgs(kind,
                    StockCall.Forms(loaded.Head, loaded.Body, loaded.Pos, ctx.Conn, msg), out refs);
                StockAt at = StockCall.AtFor("Update", args, refs, null);
                if (red)
                {
                    at.After = delegate(object conn) { StockCo.RequireRedInTran(conn, ctx.Item, kind, id); };
                }
                StockPosVerify.Wrap(at, kind, id, job.Wh, job.PosChanges, job.PosAdds);
                if (kind.Name == "sale_out")
                {
                    SaleOutWhRule.WrapMove(at, ctx.Item, id, job.OldWh, job.Wh, loaded.Body);
                }
                StockSnEdit.Run(ctx, kind, id, StockPosLines.WrapEdit(ctx, co, job.PosEdit, at),
                    delegate(StockAt all) { StockCall.RunAt(ctx, co, all); });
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

        static void Apply(EditJob job)
        {
            object conn = job.Conn;
            VoucherKind kind = job.Kind;
            object domH = job.DomH;
            object domB = job.DomB;
            Dictionary<string, object> head = job.Head;
            object[] lines = job.Lines;
            bool eight = job.Eight;
            List<object> heads = DomRows.RowsOf(domH);
            List<object> rows = null;
            try
            {
                if (heads.Count == 0)
                {
                    throw new BridgeException(404, "not_found", "单据不存在");
                }
                List<string> headNames = DomRows.Schema(domH);
                job.OldWh = eight ? DomRows.Get(heads[0], "cWhCode").Trim() : "";
                StockPosGuard.RefuseWhChange(job.Bins, heads[0], head);
                StockDom.SetCell(domH, heads[0], "editprop", "M", headNames);
                StockDom.WriteAll(domH, heads[0], kind, true, head, headNames);
                rows = DomRows.RowsOf(domB);
                List<string> bodyNames = DomRows.Schema(domB);
                List<EditOp> ops = Parse(rows, lines, LineCol(kind));
                for (int i = 0; i < rows.Count; i++)
                {
                    StockDom.SetCell(domB, rows[i], "editprop", "", bodyNames);
                }
                object seed = rows.Count == 0 ? null : rows[0];
                OpRun run = OpOf(conn, kind, domB, eight, seed, NextRow(rows));
                run.Id = job.Id;
                run.Schema = bodyNames;
                run.Bins = job.Bins;
                run.Red = job.Red;
                run.Lots = job.Lots;
                run.Project = job.Project;
                run.Generated = Generated(kind, heads[0]);
                run.Today = job.Today;
                run.Wh = eight ? DomRows.Get(heads[0], "cWhCode").Trim() : "";
                job.Wh = run.Wh;
                StampTv(run, heads);
                TakeBins(job, ops);
                run.PosEdit = job.PosEdit;
                EachOp(run, ops, ApplyOp);
                job.PosChanges = run.PosChanges;
                job.PosAdds = run.PosAdds;
            }
            finally
            {
                Release(heads);
                Release(rows);
            }
        }

        static void ApplyOp(OpRun run, EditOp op)
        {
            StockPosGuard.RefuseBinnedEdit(run.Kind, StockPosGuard.Binned(run.Bins, op.Target, LineCol(run.Kind)), op.Op,
                op.Fields, op.Bins != null);
            if (op.Op == "delete")
            {
                StockDom.SetCell(run.Dom, op.Target, "editprop", "D", run.Schema);
                return;
            }
            if (op.Op == "update")
            {
                UpdateLine(run, op);
                return;
            }
            AddLine(run, op);
        }

        static void UpdateLine(OpRun run, EditOp op)
        {
            bool swapped = Differs(op.Target, op.Fields, "cinvcode");
            CheckLineInv(run, op.Target, op.Fields, swapped);
            StockPosChange posChange = CheckLinePosition(run, op);
            CheckUpdate(run.Kind, op.Fields, run.Eight);
            run.Before = StockUnits.Before(op.Target);
            StockDom.SetCell(run.Dom, op.Target, "editprop", "M", run.Schema);
            bool changed = AuxChanged(op.Target, op.Fields);
            bool qtyChanged = QtyChanged(op.Target, op.Fields, QtyName(run));
            bool costChanged = CostChanged(op.Target, op.Fields);
            run.Lots.Rekey(run.Dom, op.Target, op.Fields, run.Schema);
            ClearOnChange(run, op.Target, op.Fields, swapped, changed);
            Dictionary<string, string> project = run.Project.Resolve(op.Fields, op.Target, run.At);
            StockDom.WriteAll(run.Dom, op.Target, run.Kind, false, op.Fields, run.Schema);
            StockProject.Put(run.Dom, op.Target, project, run.Schema);
            bool redTouch = run.Red && (Sent(op.Fields, "iquantity") || Sent(op.Fields, "inum") || StockDom.PurRepriced(op.Fields) || changed);
            if (redTouch)
            {
                AbsQty(run, op.Target);
            }
            if (!run.Generated)
            {
                Touch(run, op.Target, op.Fields, changed, qtyChanged, costChanged);
            }
            if (redTouch)
            {
                StockCo.NegateRow(run.Dom, op.Target, run.Schema);
            }
            run.PosEdit.Change(run.Dom, op.Target, run.Schema, op.Bins, op.BinsAt);
            if (posChange != null)
            {
                posChange.Inv = DomRows.Get(op.Target, "cInvCode").Trim();
                decimal q;
                if (StockUnits.Dec(DomRows.Get(op.Target, "iQuantity"), out q))
                {
                    posChange.Qty = q;
                }
            }
        }

        static void CheckLineInv(OpRun run, object row, Dictionary<string, object> fields, bool swapped)
        {
            if (swapped)
            {
                StockInvSwap.RefuseOrCheck(run.Conn, run.Kind, run.Today, fields, run.Red);
                return;
            }
            if (StockDom.PurType(run.Kind))
            {
                StockPurIn.CheckChangedLine(run.Conn, DomRows.Get(row, "cInvCode"), fields, run.Red);
            }
        }

        static void ClearOnChange(OpRun run, object row, Dictionary<string, object> fields, bool swapped, bool changed)
        {
            if (swapped)
            {
                StockInvSwap.ClearInvCells(run.Dom, row, run.Schema, run.Eight ? "iNum" : "iTVNum");
                return;
            }
            ClearAux(run, row, fields, changed);
        }

        static void AbsQty(OpRun run, object row)
        {
            decimal qty;
            if (StockUnits.Dec(DomRows.Get(row, "iQuantity"), out qty) && qty < 0m)
            {
                StockDom.SetCell(run.Dom, row, "iQuantity", Math.Abs(qty).ToString("0.######", CultureInfo.InvariantCulture), run.Schema);
            }
        }

        // 所有库存入出库单据（01/08/09/11/32/34）修改已有行货位时统一先查仓库货位管理、货位存在且末级，
        // 再查多货位拒绝并登记给 StockPosVerify 做事务内写后回读。
        static StockPosChange CheckLinePosition(OpRun run, EditOp op)
        {
            if (!run.Eight || !StockPurIn.Sent(op.Fields, "cposition"))
            {
                return null;
            }
            if (run.Wh != null && run.Wh.Length > 0)
            {
                if (!run.WhPosChecked)
                {
                    run.WhPos = StockPurInPos.WhPos(run.Conn, run.Wh);
                    run.WhPosChecked = true;
                }
                StockPurInPos.CheckLine(run.Conn, run.Wh, run.WhPos, op.Fields, false);
            }
            StockPosChange change = StockPosGuard.CheckLinePosChange(run.Conn, run.Kind, run.Id, op.Target, LineCol(run.Kind), op.Fields);
            if (change != null)
            {
                if (run.PosChanges == null)
                {
                    run.PosChanges = new List<StockPosChange>();
                }
                run.PosChanges.Add(change);
            }
            return change;
        }

        static void AddLine(OpRun run, EditOp op)
        {
            CheckAdd(run.Kind, op.Fields, run.Eight);
            if (run.Seed == null)
            {
                throw new BridgeException(400, "bad_request", "没有可复制的明细行");
            }
            run.Before = null;
            object row = AppendClone(run.Dom, run.Seed);
            try
            {
                BlankNew(run, row);
                run.Next = run.Next + 1;
                bool changed = AuxChanged(row, op.Fields);
                ClearAux(run, row, op.Fields, changed);
                Dictionary<string, string> project = run.Project.Resolve(op.Fields, row, run.At);
                StockDom.WriteAll(run.Dom, row, run.Kind, false, op.Fields, run.Schema);
                StockProject.Put(run.Dom, row, project, run.Schema);
                Touch(run, row, op.Fields, changed, false, true);
                if (run.Red)
                {
                    StockCo.NegateRow(run.Dom, row, run.Schema);
                }
                run.PosEdit.Add(run.Dom, row, run.Schema, op.Bins, op.BinsAt);
                RecordPosAdd(run, row);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        static void BlankNew(OpRun run, object row)
        {
            KeepOnly(row, run.Eight);
            CopyTv(run, row);
            StockDom.SetCell(run.Dom, row, "bcosting", StockOpening.CostingFlag(run.Kind), run.Schema);
            StockDom.SetCell(run.Dom, row, "irowno", run.Next.ToString(CultureInfo.InvariantCulture), run.Schema);
            StockDom.SetCell(run.Dom, row, "editprop", "A", run.Schema);
        }

        static void ClearAux(OpRun run, object row, Dictionary<string, object> fields, bool changed)
        {
            if (!changed)
            {
                return;
            }
            if (Differs(row, fields, "cinvcode"))
            {
                StockDom.SetCell(run.Dom, row, "cAssUnit", null, run.Schema);
            }
            StockDom.SetCell(run.Dom, row, "iInvExchRate", null, run.Schema);
            StockDom.SetCell(run.Dom, row, run.Eight ? "iNum" : "iTVNum", null, run.Schema);
        }

        static bool AuxChanged(object row, Dictionary<string, object> fields)
        {
            return Differs(row, fields, "cinvcode") || Differs(row, fields, "cassunit");
        }

        static bool Differs(object row, Dictionary<string, object> fields, string name)
        {
            string next = Text(fields, name);
            if (next.Length == 0)
            {
                return false;
            }
            string prev = DomRows.Get(row, name);
            if (prev == null)
            {
                prev = "";
            }
            return !string.Equals(next, prev.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // 调拨新行的单据号取自表头，KeepOnly 会清掉克隆行上的 cTVCode。
        static void StampTv(OpRun run, List<object> heads)
        {
            if (run.Eight || heads == null || heads.Count == 0)
            {
                return;
            }
            run.TvCode = DomRows.Get(heads[0], "cTVCode").Trim();
        }

        static void CopyTv(OpRun run, object row)
        {
            if (run.TvCode == null || run.TvCode.Length == 0)
            {
                return;
            }
            StockDom.SetCell(run.Dom, row, "cTVCode", run.TvCode, run.Schema);
        }

        static void Touch(OpRun run, object row, Dictionary<string, object> fields, bool changed, bool qtyChanged, bool costChanged)
        {
            if (run.Eight)
            {
                StockUnits.FixPriceSent(run.Dom, row, Sent(fields, "iprice"), Sent(fields, "iunitcost"),
                    Sent(fields, "iquantity"), run.Schema);
                ApplyQty(run, row, "iQuantity", "iNum", NeedNum(fields, "iquantity", "inum", changed));
                if (StockDom.PurType(run.Kind))
                {
                    StockDom.PurTouch(run.Conn, run.Dom, row, fields, run.Schema);
                }
                if (StockDom.SignedQty(run.Kind))
                {
                    StockUnits.CheckRedSigns(DomRows.Get(row, "iQuantity"), DomRows.Get(row, "iNum"), DomRows.Get(row, "iUnitCost"),
                        DomRows.Get(row, "iPrice"), "lines", costChanged);
                }
                return;
            }
            ApplyQty(run, row, "iTVQuantity", "iTVNum", NeedNum(fields, "itvquantity", "itvnum", changed));
            if (qtyChanged)
            {
                Reprice(run, row);
            }
        }

        static string QtyName(OpRun run)
        {
            return run.Eight ? "iquantity" : "itvquantity";
        }

        static void ApplyQty(OpRun run, object row, string qtyName, string numName, bool force)
        {
            StockUnits.UnitJob job = new StockUnits.UnitJob();
            job.QtyName = qtyName;
            job.NumName = numName;
            job.Force = force;
            job.Schema = run.Schema;
            job.Before = run.Before;
            StockUnits.ApplyDom(run.Conn, run.Dom, row, job);
        }

        static void Reprice(OpRun run, object row)
        {
            decimal qty;
            if (!StockUnits.Dec(DomRows.Get(row, "iTVQuantity"), out qty))
            {
                return;
            }
            Amount(run, row, qty, "iTVACost", "iTVAPrice");
            Amount(run, row, qty, "iTVPCost", "iTVPPrice");
        }

        static void Amount(OpRun run, object row, decimal qty, string costName, string priceName)
        {
            decimal cost;
            if (!StockUnits.Dec(DomRows.Get(row, costName), out cost))
            {
                return;
            }
            StockDom.SetCell(run.Dom, row, priceName, StockUnits.Money(qty * cost), run.Schema);
        }

        static bool NeedNum(Dictionary<string, object> fields, string qtyName, string numName, bool changed)
        {
            if (Sent(fields, numName))
            {
                return false;
            }
            return Sent(fields, qtyName) || changed;
        }

        // 表头、明细和红蓝由 Save 填。
        static EditJob JobOf(WorkContext ctx, VoucherKind kind, int id, StockLoaded loaded)
        {
            EditJob job = new EditJob();
            job.Conn = ctx.Conn;
            job.Kind = kind;
            job.Id = id;
            job.DomH = loaded.Head;
            job.DomB = loaded.Body;
            job.Project = new StockProject(ctx);
            job.Eight = EightLike(kind) || StockDom.PurType(kind);
            job.Bins = job.Eight ? StockPosGuard.BinnedLines(ctx.Conn, kind, id) : null;
            job.Today = ctx.Item == null ? "" : (ctx.Item.Date ?? "").Trim();
            job.Positions = ctx.Item == null ? null : ctx.Item.Positions;
            return job;
        }

        static OpRun OpOf(object conn, VoucherKind kind, object dom, bool eight, object seed, int next)
        {
            OpRun run = new OpRun();
            run.Conn = conn;
            run.Kind = kind;
            run.Dom = dom;
            run.Eight = eight;
            run.Seed = seed;
            run.Next = next;
            return run;
        }
    }
}
