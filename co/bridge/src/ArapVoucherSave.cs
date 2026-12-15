using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 制单的凭证保存走 U8 的凭证导入 U8PzInsert.clsPZInsert.Transact（同总账新增 GlSave，它自己提交，不包 CoTrans）。
    // 报文带外部来源：voucher_making_system = AR|AP、reserve1 = coutsign、reserve2 = 外部业务号、每条分录 bill_type / bill_id / bill_date。
    // EAI 模板注释写「导入时必须填 GL」，实测 AR / AP 也能过、来源列都写上；仍保留：U8 拒绝（succeed≠0）且确认没写进去时改用 GL 再导一次；
    // 不论哪种，保存后都在回写事务里按 U8 制单的样子补齐 coutsysname 等来源列（ArapVoucherBack.PatchGl）。
    internal static class ArapVoucherSave
    {
        public static void Save(WorkContext ctx, VoucherPlan plan)
        {
            string maker = GlState.Operator(ctx);
            plan.MaxBefore = MaxNo(ctx.Conn, plan.Key);
            plan.MakingSystem = plan.Doc.Flag;
            GlReply reply = Transact(ctx, plan, plan.MakingSystem, maker);
            if (reply.Succeed != "0")
            {
                reply = Retry(ctx, plan, maker, reply);
            }
            GlKey key = plan.Key;
            if (reply.No <= 0 || (reply.Period > 0 && reply.Period != key.Period) || (reply.Year > 0 && reply.Year != key.Year))
            {
                CoRows.Note(ctx.Item, "制单 reply year=" + Int(reply.Year) + " period=" + Int(reply.Period) + " no=" + Int(reply.No));
                throw Unknown(plan, "U8 没有返回凭证号或返回的期间不符");
            }
            if (plan.FixedNo && reply.No != key.No)
            {
                throw WrongNo(ctx, plan, reply, maker);
            }
            key.No = reply.No;
            CoRows.Note(ctx.Item, "凭证 " + key.Text() + " " + plan.PzId + " 制单系统 " + plan.MakingSystem);
        }

        // 指定了凭证号但 U8 编到了别的号：确认目标号未写入且新号上正是本次导入的凭证（含外部业务号、日期、制单人）时删掉并 409，否则 504。
        static BridgeException WrongNo(WorkContext ctx, VoucherPlan plan, GlReply reply, string maker)
        {
            CoRows.Note(ctx.Item, "制单指定号 " + Int(plan.Key.No) + " U8 返回 " + Int(reply.No));
            GlKey actual = new GlKey();
            actual.Year = plan.Key.Year;
            actual.Period = plan.Key.Period;
            actual.Sign = plan.Key.Sign;
            actual.No = reply.No;
            if (!DropMisplaced(ctx, plan, actual, maker))
            {
                return Unknown(plan, "指定凭证号 " + plan.Key.Text() + "，U8 实际返回 " + actual.Text());
            }
            return new BridgeException(409, "state_mismatch", "凭证号 " + plan.Key.Text() + " 已被占用或未被 U8 采纳（U8 编为 "
                + actual.Text() + "），已删除刚生成的凭证，单据仍未制单");
        }

        static bool DropMisplaced(WorkContext ctx, VoucherPlan plan, GlKey actual, string maker)
        {
            object conn = ctx.Conn;
            if (Same(conn, plan.Key, plan.Draft) || !Same(conn, actual, plan.Draft))
            {
                return false;
            }
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                GlHead head = GlState.Read(conn, actual, true);
                if (!CanDropMisplaced(head, plan.MakingSystem, plan.PzId, plan.Date, maker))
                {
                    throw new InvalidOperationException("凭证状态或外部业务号不符，不删除");
                }
                ArapVoucherBack.DeleteGl(conn, actual, plan.Seq);
                if (GlState.Read(conn, actual, true) != null)
                {
                    throw new InvalidOperationException("删除后仍有残留");
                }
                CoTrans.CommitSeen(conn);
                open = false;
                return true;
            }
            catch (Exception ex)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                CoRows.Note(ctx.Item, "制单错号补偿 " + ex.Message);
                return false;
            }
        }

        static bool UnpostedClean(GlHead head)
        {
            return head != null && !head.Posted && head.Checker.Length == 0 && head.Cashier.Length == 0;
        }

        // 错号补偿只删明确属于本次导入的凭证：未记账/未审/未签、未降级为 GL、外部业务号等于本次 PzId、日期与制单人一致。
        internal static bool CanDropMisplaced(GlHead head, string makingSystem, string pzId, string date, string maker)
        {
            if (!UnpostedClean(head) || string.IsNullOrEmpty(pzId) || string.Equals(makingSystem, "GL", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return string.Equals(head.OutNo, pzId, StringComparison.Ordinal)
                && string.Equals(head.Date, date, StringComparison.Ordinal)
                && string.Equals(head.Maker, maker, StringComparison.Ordinal);
        }

        // 按 AR / AP 导入被拒：确认没写进去之后改 GL 再导一次；还被拒就 409，两次的原文都带回。
        static GlReply Retry(WorkContext ctx, VoucherPlan plan, string maker, GlReply first)
        {
            string said = first.Dsc.Length > 0 ? first.Dsc : "U8 拒绝保存凭证";
            CoRows.Note(ctx.Item, "制单 " + plan.MakingSystem + " 被拒：" + Clip(said));
            CheckAfterReject(ctx.Conn, plan, said);
            plan.MakingSystem = "GL";
            GlReply reply = Transact(ctx, plan, plan.MakingSystem, maker);
            if (reply.Succeed != "0")
            {
                string again = reply.Dsc.Length > 0 ? reply.Dsc : "U8 拒绝保存凭证";
                throw new BridgeException(409, "u8_rejected", said + (again == said ? "" : "；按 GL 重试：" + again));
            }
            return reply;
        }

        static GlReply Transact(WorkContext ctx, VoucherPlan plan, string system, string maker)
        {
            return Transact(ctx, plan, system, maker, true);
        }

        // add=false：修改凭证（proc=edit、renewproofno=false、同一凭证号 plan.Key.No），凭证重做（ArapVoucherRedo）用。
        // 导入器修改时把来源列改成总账自己的（新的 GL 外部业务号、清掉 coutsysname 等），之后由 ArapVoucherRedoNorm 补回。
        internal static GlReply Transact(WorkContext ctx, VoucherPlan plan, string system, string maker, bool add)
        {
            GlSource source = new GlSource();
            source.MakingSystem = system;
            source.OutSign = plan.OutSign;
            source.OutNo = plan.PzId;
            source.BillType = plan.Doc.VType;
            source.BillId = plan.Doc.Code;
            source.BillDate = plan.Date;
            source.KeepNo = add && plan.FixedNo;
            source.Operators = plan.Operators;
            string xml = GlXml.Envelope(add, plan.Key, plan.Draft, new string[] { plan.Date, maker }, null, source);
            // 预演在 Prepare 的提交处已经结束；这里再挡一道，保证不调用自提交的导入。
            DryRun.Stop(ctx, "U8PzInsert.Transact");
            // 导入器自己提交，不能套在桥的事务里（套进去它的提交成了嵌套、新连接读不到）：调用前连接上必须没有事务，否则不调用。
            string open = CoTrans.Count(ctx.Conn);
            if (open != "0")
            {
                throw new BridgeException(500, "internal", "调用凭证导入前连接上仍有未结束的事务（@@TRANCOUNT " + open + "），未导入");
            }
            object pz = ComUtil.Create("U8PzInsert.clsPZInsert");
            if (pz == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 凭证导入组件 U8PzInsert 未注册");
            }
            string text;
            try
            {
                ComUtil.Set(pz, "ToEAICon", ctx.Conn);
                // 登录 by-ref 交给自己提交的导入组件，本次登录不放回缓存（LoginCache）。
                ctx.DropLogin();
                object[] args = new object[] { xml, ctx.Session.Login };
                text = Values.Text(ComUtil.CallRef(pz, "Transact", args, new int[] { 1 }));
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "制单 Transact " + ex.Message);
                throw Unknown(plan, "U8 凭证导入调用异常");
            }
            finally
            {
                ComUtil.Final(pz);
            }
            GlReply reply = GlXml.Parse(text);
            if (reply == null)
            {
                CoRows.Note(ctx.Item, "制单 reply " + Clip(text));
                throw Unknown(plan, "U8 返回内容无法解析");
            }
            return reply;
        }

        // U8 回报失败时确认没写进去：外部业务号不在总账里；指定号时区分本单已写（504）与他人已占号（409）；否则最大号没变。
        static void CheckAfterReject(object conn, VoucherPlan plan, string said)
        {
            if (Rows.Scalar(conn, "select top 1 'x' from GL_accvouch where coutno_id=?", new object[] { plan.PzId }) != null)
            {
                throw Unknown(plan, "U8 回报失败，但总账里已有该外部业务号或新凭证");
            }
            if (plan.FixedNo)
            {
                int state = FixedNoState(GlState.Read(conn, plan.Key, false), plan.PzId);
                if (state == 1)
                {
                    throw Unknown(plan, "U8 回报失败，但总账里已有该外部业务号或新凭证");
                }
                if (state == 2)
                {
                    throw new BridgeException(409, "state_mismatch", "凭证号 " + plan.Key.Text() + " 已被占用（" + said + "）");
                }
            }
            if (MaxNo(conn, plan.Key) != plan.MaxBefore)
            {
                throw Unknown(plan, "U8 回报失败，但总账里已有该外部业务号或新凭证");
            }
        }

        // 指定号首次导入被拒后判定目标号现状：0=无凭证，1=外部业务号一致（本单可能已写→504），2=他人凭证占用（→409）。
        internal static int FixedNoState(GlHead head, string pzId)
        {
            if (head == null)
            {
                return 0;
            }
            return string.Equals(head.OutNo, pzId, StringComparison.Ordinal) ? 1 : 2;
        }

        public static int MaxNo(object conn, GlKey key)
        {
            string raw = Rows.Scalar(conn, "select convert(varchar(12), isnull(max(ino_id),0)) from GL_accvouch where iyear=? and iperiod=? and csign=?",
                new object[] { key.Year, key.Period, key.Sign });
            int value;
            int.TryParse((raw ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            return value;
        }

        // 保存后、回写前：凭证号指向的凭证必须正是这一张（行数、借贷合计、未记账），否则不碰它，504。
        public static void Identify(WorkContext ctx, VoucherPlan plan)
        {
            bool same;
            try
            {
                same = Same(ctx.Conn, plan.Key, plan.Draft);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "制单核对 " + ex.Message);
                throw Saved(plan, "核对新凭证失败");
            }
            if (!same)
            {
                throw Saved(plan, "U8 返回的凭证号上的凭证与本次制单对不上，未回写单据");
            }
        }

        // 凭证键上的凭证正是这份分录：行数、借贷合计相同、未记账（存货核算制单 IaVoucherSave 同用）。
        internal static bool Same(object conn, GlKey key, GlDraft draft)
        {
            decimal debit = 0;
            decimal credit = 0;
            foreach (GlLine line in draft.Lines)
            {
                debit += line.Debit;
                credit += line.Credit;
            }
            Dictionary<string, object> row = Rows.One(conn, "select convert(varchar(12), count(*)) n, " + WriteoffSql.Dec("sum(md)", 2) + " d, "
                + WriteoffSql.Dec("sum(mc)", 2) + " c, convert(varchar(12), max(isnull(ibook,0))) b from GL_accvouch"
                + GlState.KeyWhere, GlSql.KeyArgs(key));
            return CoRows.AsId(CoRows.Col(row, "n")) == draft.Lines.Count && CoRows.Col(row, "b") == "0"
                && WriteoffSql.Num(CoRows.Col(row, "d")) == debit && WriteoffSql.Num(CoRows.Col(row, "c")) == credit;
        }

        public static BridgeException Unknown(VoucherPlan plan, string why)
        {
            GlKey key = plan.Key;
            string at = Int(key.Year) + "年" + Int(key.Period) + "期 " + key.Sign + (key.No > 0 ? "-" + Int(key.No) : " 字");
            return new BridgeException(504, "outcome_unknown", "凭证可能已保存（" + at + "，外部业务号 " + plan.PzId + "），" + why
                + "；单据的往来明细可能还没有凭证号，请先在总账凭证里按单据号（coutid）/ 外部业务号核对，不要直接重试"
                + "（重试时若总账已有本单没有回写的凭证会 409）");
        }

        public static BridgeException Saved(VoucherPlan plan, string why)
        {
            return new BridgeException(504, "outcome_unknown", "凭证已保存（" + plan.Key.Text() + "，外部业务号 " + plan.PzId + "），" + why
                + "；请先在总账凭证里按单据号（coutid）/ 外部业务号核对，不要重复制单（重试时若总账已有本单没有回写的凭证会 409）");
        }

        static string Clip(string text)
        {
            string value = text ?? "";
            return value.Length > 200 ? value.Substring(0, 200) : value;
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
