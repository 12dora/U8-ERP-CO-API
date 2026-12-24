using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 凭证重做（arap/voucher/redo）：按单据重拼一张应收销售发票生成的凭证，原号保存（凭证号、外部业务号 coutno_id 不变），
    // 同 U8 应收「凭证查询」里修改凭证。只改调用方给的：整张的摘要（digest）、按发票表体行的收入科目（income_accounts，同制单）
    // 和按发票表体行的摘要（line_digests，同制单）；没给的沿用凭证现在的（每张发票的摘要、每行认得出的收入科目，ArapVoucherRedoKeep；
    // 认不出的行按 U8 科目设置、列进 reset_lines；没给摘要的行沿用认得出的按行摘要（不论给没给 line_digests），ArapVoucherRedoKeep.LineDigests，
    // 往来、税金行按制单的规则 ArapVoucherLineDigest.Of）。
    // 数量取发票，不能手填。U8 客户端里手工改过的会被覆盖，hand_edited 只看 U8 客户端的修改痕迹。
    // rebuild: true 按当前制单规则整张重拼（跳过沿用层，附单据数 = 发票张数，往来分录按来源发票合计核对），保留原凭证号、
    // 日期、类别、制单人和外部业务号；正式提交须带预览的 expect.rows_hash 与 expect.after_hash。步骤：
    // (0) 上次重做在导入之后中断（凭证的来源列被导入器改掉）：先在单独的事务里补回（ArapVoucherRedoFix），预演时在本事务里补、
    //     随回滚撤销（needs_repair）；repair: true 只做这一步并返回凭证现状；
    // (1) 事务：带锁找凭证、只收销售发票生成的、凭证闸门（同取消制单的 ArapVoucherDrop.State，「修改」；登录年度；允许修改他人凭证；
    //     拒绝的 409 在 detail 带只读视图）、读前像、比对 expect.rows_hash、按发票重拼（ArapVoucherPlan.Make，类别、日期沿用原凭证，
    //     非 rebuild 另沿用附单据数）、核对不变量（ArapVoucherRedoCheck）、导入后能否补回（ArapVoucherRedoNorm.Reproduces）和
    //     expect.after_hash（给定或 rebuild 正式提交时）；预演在这里带前后对比停下（DryRun.StopWith），不调用导入；
    // (2) 导入前复核（(1) 提交后锁已放开）：凭证键、凭证状态、行摘要都没变，否则 409；再 U8PzInsert.Transact 原号修改
    //     （proc=edit，自己提交），制单人沿用原凭证。复核到导入器自己读凭证之间仍有毫秒级的窗口（同取消制单的说明）；
    // (3) 事务：按 U8 制单的样子补回来源列（与制单同一段 ArapVoucherBack.PatchGl / Mark），核对，提交；
    // (4) 新连接回读：分录 = 计划、来源列、往来明细指向、没有 GL_mvcontrol 残留。(2) 之后的失败一律 504 outcome_unknown，
    //     下一次重做（新的幂等键）或 repair 会先补回。每次修改导入器另占一个总账外部业务号（Ap_CancelNo 的 GL 号 +1，留下空号，无害）。
    internal static class ArapVoucherRedo
    {
        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "缺少 U8 登录");
            }
            VoucherRedoAsk ask = ArapVoucherRedoReq.Parse(ctx.Item.Body);
            ArapVoucherRedoReq.CheckDry(ask, ctx.Item.DryRun);
            PermRule rule = PermRegistry.ForKey(PermRegistry.ArapVoucherRedoKeyOf(ask.Flag));
            PermCheck.RequireRule(PermCheck.Of(ctx), rule);
            bool repaired = ArapVoucherRedoFix.Repair(ctx, ask);
            if (ask.Repair)
            {
                return ArapVoucherRedoFix.Only(ctx, ask, rule, repaired);
            }
            RedoWork work = Prepare(ctx, ask, rule);
            work.Repaired = work.Repaired || repaired;
            Save(ctx, work);
            Normalize(ctx, work);
            return Readback(ctx, work);
        }

        // (1)
        static RedoWork Prepare(WorkContext ctx, VoucherRedoAsk ask, PermRule rule)
        {
            object conn = ctx.Conn;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                RedoWork work = Target(ctx, ask, rule);
                Build(conn, work);
                DryRun.StopWith(ctx, ArapVoucherRedoView.Body(ctx, work, true));
                ctx.Item.TranAfter = CoTrans.Count(conn);
                CoTrans.CommitSeen(conn);
                open = false;
                return work;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
        }

        // 带锁找凭证（中断的先补回）、只收销售发票、凭证闸门（拒绝带只读视图）、读发票。
        static RedoWork Target(WorkContext ctx, VoucherRedoAsk ask, PermRule rule)
        {
            object conn = ctx.Conn;
            RedoWork work = new RedoWork();
            work.Ask = ask;
            RedoTarget target = ArapVoucherRedoFind.Locate(conn, ask.PzId);
            work.Key = target.Key;
            if (target.Stripped)
            {
                ArapVoucherRedoFix.Fix(ctx, work);
            }
            VoucherDropAsk drop = Drop(ask);
            List<InvoiceSource> sources = ArapVoucherRedoCheck.SourcesOnly(conn, ask.Kind, ask.PzId, true);
            try
            {
                Gate(ctx, work, drop);
            }
            catch (BridgeException ex)
            {
                throw ArapVoucherRedoView.Refused(ctx, work, rule, ex);
            }
            work.Date = work.Head.Date;
            work.Docs = Docs(ctx, work, rule, ArapVoucherRedoCheck.IdsFromSources(sources));
            return work;
        }

        static VoucherDropAsk Drop(VoucherRedoAsk ask)
        {
            VoucherDropAsk drop = new VoucherDropAsk();
            drop.Flag = ask.Flag;
            drop.PzId = ask.PzId;
            return drop;
        }

        // 凭证闸门：同取消制单（「不能修改」）、单据登记期间未结账、登录年度、允许修改他人凭证。
        static void Gate(WorkContext ctx, RedoWork work, VoucherDropAsk drop)
        {
            object conn = ctx.Conn;
            work.Head = ArapVoucherDrop.State(conn, drop, work.Key, "修改");
            ArapVoucherDrop.Registered(conn, drop);
            if (work.Key.Year != GlState.LoginYear(ctx))
            {
                throw ArapVoucherDoc.Refuse("凭证在 " + work.Key.Year.ToString(CultureInfo.InvariantCulture)
                    + " 年度，请求的 date（登录日期）须在同一年度");
            }
            GlState.OwnOrAllowed(conn, work.Head, GlState.Operator(ctx));
        }

        // 凭证引用的单据，逐张带锁读、过非引擎单据闸门（已审核、非现结 XJ、登记期间未结账；cPZid 是本凭证的照常读；
        // 重做仅支持原单原始行 cProcStyle=cVouchType，不支持现结 XJ），查数据权限。合并凭证的拒绝原因前加「单据（id …）：」。
        static List<VoucherDoc> Docs(WorkContext ctx, RedoWork work, PermRule rule, List<int> ids)
        {
            object conn = ctx.Conn;
            VoucherAsk ask = ArapVoucherRedoReq.ToAsk(work.Ask, ids, work.Key.Sign, work.Date);
            List<VoucherDoc> docs = new List<VoucherDoc>();
            foreach (int id in ids)
            {
                try
                {
                    VoucherDoc doc = ArapVoucherDoc.Load(conn, ask, work.Ask.Kind, id);
                    if (!PermCheck.RowAllowed(PermCheck.Of(ctx), rule, doc.Head))
                    {
                        throw new BridgeException(403, "no_permission", PermCheck.DeniedData);
                    }
                    docs.Add(doc);
                }
                catch (BridgeException ex)
                {
                    if (ids.Count == 1)
                    {
                        throw;
                    }
                    throw new BridgeException(ex.Status, ex.Code, "发票（id " + id.ToString(CultureInfo.InvariantCulture) + "）：" + ex.Message);
                }
            }
            return docs;
        }

        // 前像、认现在的科目、expect、重拼、不变量、能否补回、改过的痕迹。
        static void Build(object conn, RedoWork work)
        {
            ArapVoucherRedoView.Current(conn, work);
            if (work.Ask.ExpectHash != null && work.Ask.ExpectHash != work.Hash)
            {
                throw ArapVoucherRedoView.Stale(work.Hash);
            }
            work.Plan = Plan(conn, work);
            work.After = ArapVoucherRedoRows.FromPlan(work.Plan);
            string broken = ArapVoucherRedoCheck.Invariant(conn, work);
            if (broken != null)
            {
                throw ArapVoucherDoc.Refuse("按发票重拼的凭证" + broken + "，不能重做，请在 U8 客户端修改");
            }
            string lost = ArapVoucherRedoNorm.Reproduces(work.Plan, work.After);
            if (lost != null)
            {
                throw ArapVoucherDoc.Refuse("按发票重拼的凭证导入后无法按发票补回来源列（" + lost + "），不能重做，请在 U8 客户端修改");
            }
            work.HandEdited = ArapVoucherRedoRows.Marked(work.Before, work.Ask.PzId, work.Ask.Flag);
            work.AfterHash = ArapVoucherRedoRows.Hash(work.After, work.Digits);
            CheckAfterHash(work);
        }

        // rebuild 模式下确认按当前设置重拼出的分录与预览结果一致，防止预览与提交之间 U8 科目或存货设置变化。
        internal static void CheckAfterHash(RedoWork work)
        {
            if (work.Ask != null && work.Ask.ExpectAfterHash != null && work.Ask.ExpectAfterHash != work.AfterHash)
            {
                throw ArapVoucherRedoView.StaleAfter(work.Hash, work.AfterHash);
            }
        }

        // 按发票拼分录：收入科目 = 调用方给的 + 没给的沿用现在的（认不出的进 reset_lines）；摘要没给时每张发票沿用自己现在的；
        // 按行摘要 = 调用方给的 + 没给的行沿用认得出的（不论给没给 line_digests，ArapVoucherRedoKeep.LineDigests；沿用不了、退回整张摘要的
        // 行进 reset_digest_lines）；没给 opposite_accounts 时对方分录的列示方向沿用现在的（ArapVoucherOpposite.Keep）。每张发票现在的整张摘要按 ArapVoucherRedoKeep.Wholes 认。没给 digest 时往来、销项税分录保留现在的摘要
        // （ArapVoucherRedoKeep.KeepRowDigests），给了时按规则取。
        // 类别、日期沿用原凭证（ask 里已带），凭证键、外部业务号、附单据数沿用原凭证。
        static VoucherPlan Plan(object conn, RedoWork work)
        {
            List<int> ids = new List<int>();
            foreach (VoucherDoc doc in work.Docs)
            {
                ids.Add(doc.Id);
            }
            VoucherAsk ask = ArapVoucherRedoReq.ToAsk(work.Ask, ids, work.Key.Sign, work.Date);
            if (work.Ask.Rebuild)
            {
                return RebuildPlan(conn, work, ask);
            }
            if (ArapVoucherIncome.Supports(work.Ask.Kind))
            {
                ask.Income = ArapVoucherRedoKeep.Overrides(work.Ask.Income, work.Current, work.Pooled, work.Lines, work.Reset);
            }
            Dictionary<int, string> recognized = ArapVoucherRedoKeep.CurrentDigests(work);
            List<string> wholes = ArapVoucherRedoKeep.Wholes(work, recognized);
            List<string> digests = work.Ask.Digest.Length > 0 ? null : wholes;
            ask.Opposite = work.Ask.Opposite ?? ArapVoucherOpposite.Keep(work.Before, work.Ask.Kind);
            ask.LineDigests = ArapVoucherRedoKeep.LineDigests(work.Ask.LineDigests, work, recognized, wholes);
            for (int i = 0; i < work.Docs.Count; i++)
            {
                work.Docs[i].Ask = digests == null ? ask : ask.WithDigest(digests[i]);
            }
            VoucherPlan plan = ArapVoucherPlan.Make(conn, work.Docs, work.Date, work.Key.Year);
            plan.Key = work.Key;
            plan.PzId = work.Ask.PzId;
            int docs = work.Before.Count > 0 ? work.Before[0].Docs : 0;
            plan.Draft.Attachments = docs > 0 ? docs : work.Docs.Count;
            if (work.Ask.Digest.Length == 0)
            {
                ArapVoucherRedoKeep.KeepRowDigests(work, plan);
            }
            return plan;
        }

        // rebuild 模式：跳过沿用层，直接按当前制单规则重拼（仅用调用方给的 digest、income_accounts、line_digests、opposite_accounts，附单据数 = 发票张数），
        // 保留原凭证的类别、日期、凭证号和外部业务号。
        static VoucherPlan RebuildPlan(object conn, RedoWork work, VoucherAsk ask)
        {
            for (int i = 0; i < work.Docs.Count; i++)
            {
                work.Docs[i].Ask = ask;
            }
            VoucherPlan plan = ArapVoucherPlan.Make(conn, work.Docs, work.Date, work.Key.Year);
            plan.Key = work.Key;
            plan.PzId = work.Ask.PzId;
            return plan;
        }

        // (2) 原号修改，制单人沿用原凭证（导入器按报文的 enter 写 cbill）。被拒时确认凭证没变（行摘要、外部业务号）才 409。
        static void Save(WorkContext ctx, RedoWork work)
        {
            string maker = work.Head.Maker.Length > 0 ? work.Head.Maker : GlState.Operator(ctx);
            work.Plan.MakingSystem = work.Ask.Flag;
            Recheck(ctx, work);
            GlReply reply;
            try
            {
                reply = ArapVoucherSave.Transact(ctx, work.Plan, work.Ask.Flag, maker, false);
            }
            catch (BridgeException ex)
            {
                if (ex.Code == "outcome_unknown")
                {
                    throw ArapVoucherRedoView.Unknown(work, "U8 凭证导入调用异常或返回内容无法解析");
                }
                throw;
            }
            IdemMark.Touched();
            if (reply.Succeed != "0")
            {
                throw Rejected(ctx, work, reply);
            }
            if (!SameKey(reply, work.Key))
            {
                CoRows.Note(ctx.Item, "重做 reply year=" + Int(reply.Year) + " period=" + Int(reply.Period) + " no=" + Int(reply.No));
                throw ArapVoucherRedoView.Unknown(work, "U8 返回的凭证号或期间与原凭证不同");
            }
            CoRows.Note(ctx.Item, "凭证重做已导入 " + work.Key.Text() + " " + work.Ask.PzId);
        }

        // 导入前复核（(1) 的事务已提交、锁已放开）：外部业务号仍指向同一凭证键（不在中断状态）、凭证状态闸门、行摘要不变，否则 409，
        // 什么都没写。之后到导入器读凭证之间的毫秒级窗口无法再缩小（导入器自己提交，不能包进桥的事务）。
        static void Recheck(WorkContext ctx, RedoWork work)
        {
            object conn = ctx.Conn;
            RedoTarget now = ArapVoucherRedoFind.Locate(conn, work.Ask.PzId);
            if (now.Stripped || now.Key.Text() != work.Key.Text())
            {
                throw ArapVoucherDoc.Refuse("凭证在检查之后被改动（凭证号或期间变了），未重做，请重新预览");
            }
            ArapVoucherDrop.Voucher(conn, work.Key, "修改", false);
            string hash = ArapVoucherRedoRows.Hash(ArapVoucherRedoRows.Read(conn, work.Key), work.Digits);
            if (hash != work.Hash)
            {
                throw ArapVoucherRedoView.Stale(hash);
            }
        }

        // U8 回报的凭证号是原号，期间、年度（回报了的话）也相同。
        static bool SameKey(GlReply reply, GlKey key)
        {
            if (reply.No != key.No)
            {
                return false;
            }
            return (reply.Period <= 0 || reply.Period == key.Period) && (reply.Year <= 0 || reply.Year == key.Year);
        }

        static BridgeException Rejected(WorkContext ctx, RedoWork work, GlReply reply)
        {
            string said = reply.Dsc.Length > 0 ? reply.Dsc : "U8 拒绝保存凭证";
            try
            {
                List<RedoRow> now = ArapVoucherRedoRows.Read(ctx.Conn, work.Key);
                if (ArapVoucherRedoRows.Hash(now, work.Digits) == work.Hash && ArapVoucherRedoRows.Owned(now, work.Ask.PzId, work.Ask.Flag))
                {
                    return new BridgeException(409, "u8_rejected", said);
                }
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "重做被拒后核对 " + ex.Message);
            }
            return ArapVoucherRedoView.Unknown(work, "U8 回报失败（" + said + "），但凭证可能已被改动");
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        // (3) 补回来源列。之后任何失败都是 504（导入已提交，不能回到原样；下一次重做会补回）。
        static void Normalize(WorkContext ctx, RedoWork work)
        {
            object conn = ctx.Conn;
            bool open = false;
            try
            {
                if (CoTrans.Count(conn) != "0")
                {
                    throw ArapVoucherRedoView.Unknown(work, "导入后连接上仍有未结束的事务，未补回来源列");
                }
                CoTrans.Begin(conn);
                open = true;
                if (!ArapVoucherSave.Same(conn, work.Key, work.Plan.Draft))
                {
                    throw ArapVoucherRedoView.Unknown(work, "凭证号上的凭证与本次分录对不上，未补回来源列");
                }
                VoucherPlan shell = ArapVoucherRedoNorm.Apply(conn, ctx.Item.Acc, work);
                string problem = ArapVoucherRedoNorm.SameBills(shell, work.Plan) ?? ArapVoucherRedoNorm.Problem(conn, shell, ctx.Item.Acc);
                if (problem != null)
                {
                    throw ArapVoucherRedoView.Unknown(work, "补回来源列后核对不符（" + problem + "）");
                }
                CoTrans.CommitSeen(conn);
                open = false;
                work.Shell = shell;
            }
            catch (Exception ex)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                BridgeException known = ex as BridgeException;
                if (known != null && known.Code == "outcome_unknown")
                {
                    throw;
                }
                CoRows.Note(ctx.Item, "重做补回 " + ex.Message);
                throw ArapVoucherRedoView.Unknown(work, "补回来源列失败");
            }
        }

        // (4) 新连接回读：分录与计划一致、来源列和往来明细核对、没有 GL_mvcontrol 残留。不符 504。
        static ApiResult Readback(WorkContext ctx, RedoWork work)
        {
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                List<RedoRow> rows = ArapVoucherRedoRows.Read(fresh, work.Key);
                string problem = ArapVoucherRedoRows.Diff(rows, work.After, work.Digits)
                    ?? ArapVoucherRedoNorm.Problem(fresh, work.Shell, ctx.Item.Acc)
                    ?? (ArapVoucherRedoNorm.Locked(fresh, work.Key) ? "凭证在 GL_mvcontrol 里还留着锁" : null);
                if (problem != null)
                {
                    throw ArapVoucherRedoView.Unknown(work, "回读不符（" + problem + "）");
                }
                work.AfterHash = ArapVoucherRedoRows.Hash(rows, work.Digits);
                return ApiResult.Ok(ArapVoucherRedoView.Body(ctx, work, false));
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "重做回读 " + ex.Message);
                throw ArapVoucherRedoView.Unknown(work, "回读失败");
            }
            finally
            {
                AdoXml.Close(fresh);
            }
        }
    }
}
