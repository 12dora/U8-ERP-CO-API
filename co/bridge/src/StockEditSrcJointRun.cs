using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 复合修改的事务（StockEditSrcJoint）：一次 BeginTrans，依次弃审、发货单加数量的行和发货日期、出库单 Update、
    // 发货单减数量的行、审核，提交前核对出库日期、发货日期与审核状态。发货日期与出库日期 U8 不互相限制（测试账套实测：
    // 出库日期早于、晚于发货日期都收），出库日期只须不早于发货单的审核日期（U8 拒绝），所以发货日期固定在出库单之前那一步改。每一步做完都要求事务还在（@@TRANCOUNT 不为 0）：U8 在某一步里自行提交或回滚了事务，
    // 之前各步的写入已经无法撤回，答 504 outcome_unknown（不答 409，免得调用方以为什么都没写）。第一步写之前 @@TRANCOUNT
    // 读出来是 0（ADO 的 BeginTrans 延迟到第一次写），所以只有已经有一步写过、之后的失败才按丢失事务处理。
    internal static partial class StockEditSrc
    {
        const string AuditSql = "select isnull(cHandler,'') as who, isnull(convert(varchar(10), dVeriDate, 120),'') as at,"
            + " convert(varchar(10), dDate, 120) as d from rdrecord32 where ID=?";

        static void RunJoint(WorkContext ctx, object co, EditReq req, StockAt at, object headDom)
        {
            object conn = ctx.Conn;
            bool open = false;
            int wrote = 0;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                StockProject.Recheck(ctx, conn);
                DocMark.Upstream(conn, req.Kind, req.Id);
                if (req.Audited)
                {
                    Audit(ctx, co, req, "UnVerify");
                    wrote = Held(ctx, wrote, "弃审");
                    Reopen(conn, req, headDom);
                }
                wrote = ChangeDispatch(ctx, req, true) ? Held(ctx, wrote, "发货单变更") : wrote;
                StockCall.RunIn(ctx, co, at);
                wrote = Held(ctx, wrote, "出库单修改");
                wrote = ChangeDispatch(ctx, req, false) ? Held(ctx, wrote, "发货单变更") : wrote;
                if (req.Audited && req.Joint.Reverify)
                {
                    Audit(ctx, co, req, "Verify");
                    wrote = Held(ctx, wrote, "审核");
                }
                RequireDispDate(ctx, req);
                RequireOpenAudit(ctx, req);
                CoTrans.CommitSeen(conn);
                open = false;
            }
            catch (Exception ex)
            {
                BridgeException lost = wrote > 0 ? Lost(ctx, ex) : null;
                CoRows.CatchTran(conn, ctx.Item, open && lost == null);
                if (lost != null)
                {
                    throw lost;
                }
                throw;
            }
        }

        // 写过的一步之后：事务必须还在，否则 504。返回已写过的步数。
        static int Held(WorkContext ctx, int wrote, string step)
        {
            if (StockCall.TranGone(ctx.Conn))
            {
                CoRows.Note(ctx.Item, step + "之后事务已不在");
                IdemMark.SelfCommitted(ctx.Conn);
                throw new BridgeException(504, "outcome_unknown", "U8 在" + step + "里自行结束了事务，前面的步骤可能已提交，需要人工核对");
            }
            return wrote + 1;
        }

        // 已有一步写过而后面一步失败：事务已不在时改报 504（已是 504 或台账提交中止的照抛）；事务还在返回 null，照常回滚。
        static BridgeException Lost(WorkContext ctx, Exception ex)
        {
            BridgeException lost = StockCall.LostOf(ex, StockCall.TranGone(ctx.Conn));
            if (lost != null)
            {
                CoRows.Note(ctx.Item, "失败时事务已不在：" + ex.Message);
                IdemMark.SelfCommitted(ctx.Conn);
            }
            return lost;
        }

        // raise：只做加数量的行；否则只做减数量的行。等于现数量的行不做。在事务里按当时的发货数量分。
        // 发货单新日期跟在加数量那一步（出库单之前）的表头里；只改日期时那一步只有表头。做了返回 true。
        // 400 的 field 用请求里 dispatch.lines 的原下标（这一批是按次序挑出的子集）。
        static bool ChangeDispatch(WorkContext ctx, EditReq req, bool raise)
        {
            if (req.Joint.DispatchId <= 0)
            {
                return false;
            }
            List<int> at = new List<int>();
            List<object> part = Batch(ctx.Conn, req.Joint.DispatchLines, raise, at);
            Dictionary<string, object> head = new Dictionary<string, object>();
            if (req.DispDate != null && raise)
            {
                head[SaleOutJointReq.DateKey] = req.DispDate;
            }
            if (part.Count == 0 && head.Count == 0)
            {
                return false;
            }
            ChangeAsk ask = new ChangeAsk();
            ask.Reason = req.Joint.Reason;
            try
            {
                SaleEditMore.ChangeIn(ctx, Kinds.Find("dispatch"), req.Joint.DispatchId, head, part.ToArray(), ask);
            }
            catch (BridgeException ex)
            {
                throw FieldPath.Under(Reindex(ex, at), SaleOutJointReq.DispatchKey);
            }
            return true;
        }

        // 这一步要改的行（raise：加数量的；否则减数量的），at 收它们在请求里的原下标。
        static List<object> Batch(object conn, object[] lines, bool raise, List<int> at)
        {
            List<object> part = new List<object>();
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> line = (Dictionary<string, object>)lines[i];
                Dictionary<string, object> now = Rows.One(conn, DispLineSql, new object[] { line["line_id"] });
                decimal want = (decimal)line["iquantity"];
                decimal cur = now == null ? -1m : Dec(CoRows.Col(now, "q"));
                // 不是本发货单的行放进减数量那一批，由 SaleEditMore 报 400「明细行不存在」。
                if (raise ? (now != null && want > cur) : (now == null || want < cur))
                {
                    part.Add(line);
                    at.Add(i);
                }
            }
            return part;
        }

        // field「lines.<k>…」的 k 换成请求里的原下标。
        internal static BridgeException Reindex(BridgeException ex, List<int> at)
        {
            string f = ex.Field ?? "";
            if (ex.Status != 400 || !f.StartsWith("lines.", StringComparison.Ordinal))
            {
                return ex;
            }
            int end = f.IndexOf('.', 6);
            string num = end < 0 ? f.Substring(6) : f.Substring(6, end - 6);
            int k;
            if (int.TryParse(num, NumberStyles.None, CultureInfo.InvariantCulture, out k) && k >= 0 && k < at.Count)
            {
                ex.WithField("lines." + at[k].ToString(CultureInfo.InvariantCulture) + (end < 0 ? "" : f.Substring(end)));
            }
            return ex;
        }

        // 弃审 / 审核（9 参，同 vouchers/verify），ufts 取本事务里的当前值；之后在事务里核对审核状态（同 StockCo.RefuseAfter：
        // 审核后审核人是登录操作员姓名、审核日期有值；弃审后两者都空），不符 409 回滚。
        static void Audit(WorkContext ctx, object co, EditReq req, string method)
        {
            object msg = Rows.NewDom();
            try
            {
                string ufts = StockCall.Ufts(ctx.Conn, req.Kind, req.Id);
                int[] refs;
                object[] args = StockCall.VerifyArgs(req.Kind, req.Id, ctx.Conn, ufts, msg, out refs);
                StockCall.RunIn(ctx, co, StockCall.AtFor(method, args, refs, ufts));
            }
            finally
            {
                ComUtil.Final(msg);
            }
            Dictionary<string, object> row = Rows.One(ctx.Conn, AuditSql, new object[] { req.Id });
            string who = CoRows.Col(row, "who").Trim();
            string day = CoRows.Col(row, "at");
            string name = ctx.Session.OperatorName == null ? "" : ctx.Session.OperatorName.Trim();
            bool ok = method == "Verify" ? (who == name && name.Length > 0 && day.Length > 0) : (who.Length == 0 && day.Length == 0);
            if (row == null || !ok)
            {
                CoRows.Note(ctx.Item, method + " 后审核人 [" + who + "] 审核日期 [" + day + "]");
                throw new BridgeException(409, "u8_rejected", method == "Verify" ? "U8 审核后出库单的审核人或审核日期不对" : "U8 弃审后出库单仍有审核人");
            }
        }

        // unverify 且原已审核：提交前在事务里读回出库单仍未审核（审核人、审核日期为空），否则 409 回滚。
        static void RequireOpenAudit(WorkContext ctx, EditReq req)
        {
            if (!req.Audited || !req.Joint.Unverify)
            {
                return;
            }
            Dictionary<string, object> row = Rows.One(ctx.Conn, AuditSql, new object[] { req.Id });
            string who = CoRows.Col(row, "who").Trim();
            string day = CoRows.Col(row, "at");
            if (row == null || who.Length > 0 || day.Length > 0)
            {
                CoRows.Note(ctx.Item, "unverify 提交前审核人 [" + who + "] 审核日期 [" + day + "]");
                throw new BridgeException(409, "u8_rejected", "U8 保存后出库单仍是已审核");
            }
        }

        // 改发货单日期的请求：提交前在事务里读回发货单表头日期，须等于请求，否则 409 回滚。
        static void RequireDispDate(WorkContext ctx, EditReq req)
        {
            if (req.DispDate == null)
            {
                return;
            }
            string got = CoRows.Col(Rows.One(ctx.Conn, DispDateSql, new object[] { req.Joint.DispatchId }), "d");
            if (got != req.DispDate)
            {
                CoRows.Note(ctx.Item, "发货日期 " + got + " 应为 " + req.DispDate);
                throw new BridgeException(409, "u8_rejected", "U8 保存后的发货日期与请求不符");
            }
        }

        // 改日期的请求：提交前在事务里读回表头日期，须等于请求（StockEditSrc.AfterOf 接在回写核对之后）。
        static void RequireDate(object conn, WorkItem item, EditReq req)
        {
            if (req.Date == null)
            {
                return;
            }
            string got = CoRows.Col(Rows.One(conn, AuditSql, new object[] { req.Id }), "d");
            if (got != req.Date)
            {
                CoRows.Note(item, "出库日期 " + got + " 应为 " + req.Date);
                throw new BridgeException(409, "u8_rejected", "U8 保存后的出库日期与请求不符");
            }
        }
    }
}
