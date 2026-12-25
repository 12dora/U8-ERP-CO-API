using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    internal sealed class CloseJob
    {
        public VoucherKind Kind;
        public VoucherCloseSpec Spec;
        public int Id;
        public string Action;
        public int[] LineIds;
        public Dictionary<int, string> Before;
    }

    // 单据关闭 / 打开的 COM 执行器：销售（OrderClose）、采购（Close*Items / CloseApp）、库存（VouchClose / VouchLineClose）。
    // 三条路径提交前均经 StockCall.AfterCheck 核对关闭人（表头与所选行；销售报价单与请购单整单只核表头），
    // 事务仍在时 409 回滚，U8 已自行提交时 504 outcome_unknown。
    internal static class VoucherCloseRun
    {
        public static void Execute(WorkContext ctx, CloseJob job)
        {
            if (job.Spec.Engine == CloseEngine.SaOrder)
            {
                RunSa(ctx, job);
                return;
            }
            if (job.Spec.Engine == CloseEngine.PuItems)
            {
                RunPu(ctx, job);
                return;
            }
            RunSt(ctx, job);
        }

        static void RunSa(WorkContext ctx, CloseJob job)
        {
            object sys = null;
            object co = null;
            bool open = false;
            bool closing = job.Action == "close";
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, job.Spec.Vt, out sys, out co);
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                if (job.LineIds == null)
                {
                    CallSaOne(ctx, co, job.Id, closing, 0, true);
                }
                else
                {
                    for (int i = 0; i < job.LineIds.Length; i++)
                    {
                        CallSaOne(ctx, co, job.Id, closing, job.LineIds[i], false);
                    }
                }
                ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
                VerifyAfter(ctx, job);
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(ctx.Conn, ctx.Item, open);
                throw;
            }
            finally
            {
                ComUtil.Final(co);
                SaSession.CloseSa(sys);
                ComUtil.Final(sys);
            }
        }

        static void CallSaOne(WorkContext ctx, object co, int id, bool closing, int lineId, bool whole)
        {
            object[] doms = new object[2];
            try
            {
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                string readErr = SaSession.ReadSa(co, doms, id, ctx.Item);
                if (readErr.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", readErr);
                }
                object[] args = whole
                    ? new object[] { doms[0], closing }
                    : new object[] { doms[0], closing, lineId };
                int[] refs = whole ? new int[] { 0, 1 } : new int[] { 0, 1, 2 };
                object ret = ComUtil.CallRef(co, "OrderClose", args, refs);
                CoRows.Swap(doms, 0, args[0]);
                string msg = Values.Text(ret).Trim();
                CoRows.Note(ctx.Item, "OrderClose " + (msg.Length == 0 ? "ok" : msg));
                if (msg.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", msg);
                }
            }
            finally
            {
                ComUtil.Final(doms[1]);
                ComUtil.Final(doms[0]);
            }
        }

        static void RunPu(WorkContext ctx, CloseJob job)
        {
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                if (job.Spec.UseStoredPt)
                {
                    PuSession.UseStored(ctx, job.Kind, job.Id);
                }
                OpenPu(ctx, job, out info, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                PurchaseCo.ReadPu(co, doms, job.Id, ctx.Item);
                CoRows.RequireHead(doms[0], job.Kind.IdColumn, job.Id);
                if (job.LineIds != null)
                {
                    KeepLines(doms[1], job.Spec.DomLineAttr, job.LineIds);
                }
                PuTran(ctx, co, doms, job);
            }
            finally
            {
                ComUtil.Final(doms[1]);
                ComUtil.Final(doms[0]);
                ComUtil.Final(co);
                ComUtil.Final(info);
            }
        }

        static void OpenPu(WorkContext ctx, CloseJob job, out object info, out object co)
        {
            if (job.Spec.RedInit)
            {
                PuRet.Open(ctx, job.Kind.Name, false, false, out info, out co);
                return;
            }
            PuSession.Open(ctx, job.Spec.Vt, false, out info, out co);
        }

        static void PuTran(WorkContext ctx, object co, object[] doms, CloseJob job)
        {
            bool open = false;
            try
            {
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                if (job.LineIds == null && job.Spec.WholeCloseMethod.Length > 0)
                {
                    string method = job.Action == "close" ? job.Spec.WholeCloseMethod : job.Spec.WholeOpenMethod;
                    CallPuWhole(ctx, co, doms[0], method);
                }
                else
                {
                    CallPuItems(ctx, co, doms, job);
                }
                ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
                VerifyAfter(ctx, job);
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(ctx.Conn, ctx.Item, open);
                throw;
            }
        }

        static void CallPuWhole(WorkContext ctx, object co, object headDom, string method)
        {
            object ret = ComUtil.Call(co, method, new object[] { headDom });
            string msg = Values.Text(ret).Trim();
            CoRows.Note(ctx.Item, method + " " + (msg.Length == 0 ? "ok" : msg));
            if (msg.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", msg);
            }
        }

        static void CallPuItems(WorkContext ctx, object co, object[] doms, CloseJob job)
        {
            string method = job.Action == "close" ? job.Spec.ItemsCloseMethod : job.Spec.ItemsOpenMethod;
            object[] args = new object[] { doms[0], doms[1], "", job.LineIds == null };
            object ret = ComUtil.CallRef(co, method, args, job.Spec.ItemsRefs);
            string err = Values.Text(args[2]).Trim();
            CoRows.Note(ctx.Item, method + " " + Values.Text(ret) + " " + err);
            if (err.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", err);
            }
        }

        static void RunSt(WorkContext ctx, CloseJob job)
        {
            object co = null;
            bool open = false;
            bool wrote = false;
            bool swapped = false;
            try
            {
                co = StockCall.OpenCo(ctx);
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                if (job.LineIds == null)
                {
                    CallStWhole(ctx, co, job, ref swapped);
                    wrote = true;
                }
                else
                {
                    for (int i = 0; i < job.LineIds.Length; i++)
                    {
                        CallStLine(ctx, co, job, job.LineIds[i], ref swapped);
                        wrote = true;
                    }
                }
                ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
                VerifyAfter(ctx, job);
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
            }
            catch (Exception ex)
            {
                BridgeException lost = wrote ? StockCall.LostOf(ex, StockCall.TranGone(ctx.Conn)) : null;
                CoRows.CatchTran(ctx.Conn, ctx.Item, open);
                if (swapped)
                {
                    IdemMark.SelfCommitted(ctx.Conn);
                    throw;
                }
                if (lost != null)
                {
                    IdemMark.SelfCommitted(ctx.Conn);
                    throw lost;
                }
                throw;
            }
            finally
            {
                ComUtil.Final(co);
            }
        }

        static void CallStWhole(WorkContext ctx, object co, CloseJob job, ref bool wasSwapped)
        {
            string method = job.Action == "close" ? "VouchClose" : "VouchOpen";
            string idText = job.Id.ToString(CultureInfo.InvariantCulture);
            object[] args = new object[] { job.Spec.StType, idText, "", ctx.Conn };
            CallSt(ctx, co, method, args, new int[] { 2, 3 }, ref wasSwapped);
        }

        static void CallStLine(WorkContext ctx, object co, CloseJob job, int lineId, ref bool wasSwapped)
        {
            string method = job.Action == "close" ? "VouchLineClose" : "VouchLineOpen";
            string idText = job.Id.ToString(CultureInfo.InvariantCulture);
            string lineText = lineId.ToString(CultureInfo.InvariantCulture);
            object[] args = new object[] { job.Spec.StType, idText, lineText, "", ctx.Conn };
            CallSt(ctx, co, method, args, new int[] { 3, 4 }, ref wasSwapped);
        }

        static void CallSt(WorkContext ctx, object co, string method, object[] args, int[] refs, ref bool wasSwapped)
        {
            int errAt = refs[0];
            int connAt = refs[1];
            string before = CoTrans.Count(ctx.Conn);
            bool swapped = false;
            bool ok = false;
            string err = "";
            try
            {
                object ret = ComUtil.CallRef(co, method, args, refs);
                ok = Values.Flag(ret);
                err = Values.Text(args[errAt]).Trim();
                CoRows.Note(ctx.Item, method + " " + (ok ? "ok" : "fail") + " " + err);
                swapped = args[connAt] != null && !object.ReferenceEquals(ctx.Conn, args[connAt]);
            }
            finally
            {
                StockCall.SeenConn(ctx, ctx.Conn, args, connAt);
            }
            if (swapped)
            {
                wasSwapped = true;
                throw new BridgeException(504, "outcome_unknown",
                    "U8 在 " + method + " 里替换了数据库连接，可能已自行提交，需要人工核对");
            }
            StockCall.RequireOpen(ctx, ctx.Conn, before, ok, method);
            if (!ok)
            {
                throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "U8 拒绝了操作");
            }
        }

        static void VerifyAfter(WorkContext ctx, CloseJob job)
        {
            string label = job.Kind.Title + (job.Action == "close" ? "关闭 " : "打开 ")
                + job.Id.ToString(CultureInfo.InvariantCulture);
            StockCall.AfterCheck(ctx, delegate(object conn) { VerifyState(conn, job); }, label);
        }

        static void VerifyState(object conn, CloseJob job)
        {
            string headCloser = VoucherClose.LoadHeadCloser(conn, job.Kind, job.Spec, job.Id);
            Dictionary<int, string> after = job.Spec.BodyCloserCol.Length > 0
                ? VoucherClose.LoadClosers(conn, job.Kind, job.Spec, job.Id)
                : null;
            VerifyClosers(job.Spec, job.Action, job.LineIds, headCloser, job.Before, after);
        }

        // 提交前核对关闭人（纯函数，--selftest 覆盖）：
        // 整单：表头须达目标状态；表体有写关闭列时全部行也须达目标状态（销售报价单无表体关闭列、请购单 CloseApp/OpenApp 只写表头）。
        // 按行：所选行达目标状态，未选行保持原状；表头随行的类型，表头须与各行一致。
        internal static void VerifyClosers(VoucherCloseSpec spec, string action, int[] lineIds,
            string headCloser, Dictionary<int, string> before, Dictionary<int, string> after)
        {
            if (lineIds == null)
            {
                bool want = action == "close";
                if (VoucherClose.Shut(headCloser) != want)
                {
                    throw new BridgeException(409, "state_mismatch", "U8 返回成功但表头关闭状态不符");
                }
                if (spec.BodyCloserCol.Length > 0 && spec.WholeWritesLines && !Reached(action, null, after))
                {
                    throw new BridgeException(409, "state_mismatch", "U8 没有处理任何行");
                }
                return;
            }
            if (!Reached(action, lineIds, after))
            {
                throw new BridgeException(409, "state_mismatch", "U8 没有处理任何行");
            }
            if (!Untouched(lineIds, before, after))
            {
                throw new BridgeException(409, "state_mismatch", "U8 同时改动了未选的明细行，已撤销");
            }
            if (spec.HeadFollowsRows && VoucherClose.Shut(headCloser) != Reached("close", null, after))
            {
                throw new BridgeException(409, "state_mismatch", "U8 返回成功但表头关闭状态与各行不符");
            }
        }

        internal static bool Reached(string action, int[] lineIds, Dictionary<int, string> closers)
        {
            if (closers == null || closers.Count == 0)
            {
                return false;
            }
            bool want = action == "close";
            foreach (KeyValuePair<int, string> pair in closers)
            {
                if (lineIds != null && Array.IndexOf(lineIds, pair.Key) < 0)
                {
                    continue;
                }
                if (VoucherClose.Shut(pair.Value) != want)
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool Untouched(int[] lineIds, Dictionary<int, string> before, Dictionary<int, string> after)
        {
            if (lineIds == null)
            {
                return true;
            }
            if (before == null || after == null || before.Count != after.Count)
            {
                return false;
            }
            foreach (KeyValuePair<int, string> pair in before)
            {
                string now;
                if (!after.TryGetValue(pair.Key, out now))
                {
                    return false;
                }
                if (Array.IndexOf(lineIds, pair.Key) < 0 && VoucherClose.Shut(pair.Value) != VoucherClose.Shut(now))
                {
                    return false;
                }
            }
            return true;
        }

        static void KeepLines(object body, string attr, int[] ids)
        {
            for (int guard = 0; guard < 10000; guard++)
            {
                List<object> rows = DomRows.RowsOf(body);
                int count = rows == null ? 0 : rows.Count;
                object drop = null;
                int kept = 0;
                for (int i = 0; i < count; i++)
                {
                    if (Array.IndexOf(ids, CoRows.AsId(DomRows.Get(rows[i], attr))) >= 0)
                    {
                        kept++;
                    }
                    else if (drop == null)
                    {
                        drop = rows[i];
                    }
                }
                if (drop == null)
                {
                    if (kept != ids.Length)
                    {
                        throw new BridgeException(409, "state_mismatch", "U8 返回的表体与单据不一致");
                    }
                    return;
                }
                DomRows.RemoveRow(drop);
            }
            throw new BridgeException(500, "internal", "未能筛出关闭行");
        }
    }
}
