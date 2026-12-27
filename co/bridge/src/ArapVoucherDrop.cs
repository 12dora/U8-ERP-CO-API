using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 取消制单（arap/voucher/delete）：按外部业务号删除应收（应付）生成的凭证并清掉单据上的凭证号。
    // U8 界面是「凭证查询」里删除（删凭证后清掉单据上的凭证号）；桥在请求连接的一个事务里：
    // 带锁找凭证 → 闸门（未记账、未审核、未出纳签字、没有两清对账、期间未结账、没被别人打开、没被红字冲销、是本系统生成的、
    // 应收应付两张往来明细里引用它的都是本方发票 / 收付款单 / 应收应付单的原始行、应收应付未结账）→ 删 GL_CashTable / GL_CodeRemark / GL_accvouch →
    // 清除语句 → 核对再也没有引用 → 提交；提交后在新连接上回读。
    internal static class ArapVoucherDrop
    {
        internal const string WithUnverifyField = "with_arap_unverify";
        static readonly string[] BillTypes = new string[] { "26", "27", "01", "02", "03", "48", "49", "R0", "P0" };
        // 凭证来源单据类型除 BillTypes 外另认 50（票据处理 PJ）、9F / 9G / 9H（坏账 JT，含 28/29 发票与 R1-R9/P1-P9）与 9P（核销 HX）；
        // 现结 XJ 仅测试账套放行（非测试账套在查找阶段保持 HEAD 原拒绝文案）；OnlyOriginal 认 BillTypes 原始行与测试账套 XJ，
        // 其余处理凭证由 ArapProcVoucherDrop.Owns 判定。
        static readonly string[] FindTypes = new string[]
        {
            "26", "27", "28", "29", "01", "02", "03", "48", "49",
            "R0", "R1", "R2", "R3", "R4", "R5", "R6", "R7", "R8", "R9",
            "P0", "P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8", "P9",
            "50", "9F", "9G", "9H", "9P"
        };

        internal const string FindSql = "select convert(varchar(6), iyear) as y, convert(varchar(4), iperiod) as p, csign as s, "
            + "convert(varchar(12), ino_id) as n, max(isnull(coutbillsign,N'')) as bt from GL_accvouch with (UPDLOCK, HOLDLOCK) "
            + "where coutno_id=? group by iyear, iperiod, csign, ino_id";

        sealed class DropJob
        {
            public VoucherDropAsk Ask;
            public PermRule Rule;
            public ArapAuditSpec AuditSpec;
            public PermRule UnverifyRule;
            public object[] Com;
        }

        sealed class DropDone
        {
            public GlKey Key;
            public List<InvoiceSource> Sources;
        }

        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "缺少 U8 登录");
            }
            DropJob job = PrepareJob(ctx);
            DropDone done;
            try
            {
                done = Tran(ctx, job);
            }
            finally
            {
                ArapAudit.Release(job.Com);
            }
            return Reread(ctx, job, done);
        }

        static DropJob PrepareJob(WorkContext ctx)
        {
            DropJob job = new DropJob();
            job.Ask = ArapVoucherReq.ParseDrop(ctx.Item.Body);
            job.Rule = PermRegistry.ForKey(PermRegistry.ArapVoucherKey(job.Ask.Flag, true));
            PermCheck.RequireRule(PermCheck.Of(ctx), job.Rule);
            if (job.Ask.WithUnverify)
            {
                job.AuditSpec = ArapAuditSpec.Of(Kinds.Find(job.Ask.Kind));
                job.UnverifyRule = PermRegistry.ForKey(job.AuditSpec.UnverifyRule);
                PermCheck.RequireRule(PermCheck.Of(ctx), job.UnverifyRule);
                job.Com = ArapAudit.Components(ctx, job.AuditSpec);
            }
            return job;
        }

        static DropDone Tran(WorkContext ctx, DropJob job)
        {
            object conn = ctx.Conn;
            VoucherDropAsk ask = job.Ask;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                GlKey key = Find(conn, ask, TestAccountGate.Allowed(ctx.Item));
                List<InvoiceSource> sources = Gate(ctx, conn, ask, key);
                if (ask.Kind.Length == 0)
                {
                    ArapProcVoucherDrop.Gate(ctx, conn, ask.Flag, ask.PzId);
                }
                Allowed(ctx, conn, ask, job.Rule);
                List<Dictionary<string, object>> heads = ask.WithUnverify ? PreCheckSources(ctx, job, sources) : null;
                ClearAndUnverify(ctx, job, key, sources, heads);
                Preview(ask, key, sources);
                ctx.Item.TranAfter = CoTrans.Count(conn);
                CoTrans.CommitSeen(conn);
                open = false;
                CoRows.Note(ctx.Item, "已取消制单 " + ask.PzId + " 凭证 " + key.Text()
                    + (ask.WithUnverify ? "（连带弃审 " + sources.Count.ToString(CultureInfo.InvariantCulture) + " 张）" : ""));
                DropDone done = new DropDone();
                done.Key = key;
                done.Sources = sources;
                return done;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
        }

        // 写前预检：带锁读每张来源发票表头、核对数据权限与弃审闸门（已审核、无核销 / 处理、期间未结账），全部通过后才删凭证。
        static List<Dictionary<string, object>> PreCheckSources(WorkContext ctx, DropJob job, List<InvoiceSource> sources)
        {
            List<Dictionary<string, object>> heads = new List<Dictionary<string, object>>(sources.Count);
            for (int i = 0; i < sources.Count; i++)
            {
                InvoiceSource src = sources[i];
                try
                {
                    heads.Add(ArapAudit.PreCheckUnverify(ctx, job.AuditSpec, src.Id, job.UnverifyRule));
                }
                catch (BridgeException ex)
                {
                    throw WrapSourceError(sources.Count, src, ex);
                }
            }
            return heads;
        }

        static void ClearAndUnverify(
            WorkContext ctx, DropJob job, GlKey key, List<InvoiceSource> sources, List<Dictionary<string, object>> heads)
        {
            object conn = ctx.Conn;
            VoucherDropAsk ask = job.Ask;
            ArapVoucherBack.DeleteGl(conn, key, GlState.SignSeq(conn, key.Sign));
            ArapProcVoucherBack.Clear(conn, ask.PzId);
            ArapVoucherBack.Clear(conn, ask.Flag, ask.PzId);
            if (ask.WithUnverify)
            {
                UnverifySources(ctx, job, sources, heads);
            }
            if (ArapVoucherBack.Left(conn, ask.PzId) + ArapProcVoucherNotes.Left(conn, ask.PzId) != 0)
            {
                throw new BridgeException(409, "u8_rejected", "取消制单后仍有引用该凭证的行，已回滚");
            }
        }

        // 在取消制单的同一个事务里逐张弃审全部来源发票；任何拒绝或异常回滚整个事务（凭证与审核都原样保留）。
        static void UnverifySources(
            WorkContext ctx, DropJob job, List<InvoiceSource> sources, List<Dictionary<string, object>> heads)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                InvoiceSource src = sources[i];
                try
                {
                    ArapAudit.UnverifyAfterClear(ctx, job.AuditSpec, job.Com[1], heads[i], job.Ask.PzId);
                }
                catch (BridgeException ex)
                {
                    throw WrapSourceError(sources.Count, src, ex);
                }
            }
        }

        static BridgeException WrapSourceError(int count, InvoiceSource src, BridgeException ex)
        {
            if (count == 1 || ex.Status >= 500)
            {
                return ex;
            }
            return new BridgeException(ex.Status, ex.Code, "发票 " + src.Code + "（id "
                + src.Id.ToString(CultureInfo.InvariantCulture) + "）：" + ex.Message, ex.Field);
        }

        // 预演：提交钩子会回滚，这里交出要删的凭证键、外部业务号及来源发票（rollback）。
        static void Preview(VoucherDropAsk ask, GlKey key, List<InvoiceSource> sources)
        {
            if (!DryRun.Active)
            {
                return;
            }
            Dictionary<string, object> gl = new Dictionary<string, object>();
            gl["flag"] = ask.Flag;
            gl["pz_id"] = ask.PzId;
            gl["iyear"] = key.Year;
            gl["iperiod"] = key.Period;
            gl["csign"] = key.Sign;
            gl["ino_id"] = key.No;
            gl["deleted"] = true;
            if (sources != null)
            {
                List<object> list = SourceMaps(sources, ask.WithUnverify);
                gl["sources"] = list;
                DryRun.Set("sources", list);
                for (int i = 0; i < sources.Count; i++)
                {
                    DryRun.Touched(Kinds.Find(sources[i].Kind), sources[i].Id);
                }
            }
            DryRun.Set("gl", gl);
        }

        internal static List<object> SourceMaps(List<InvoiceSource> sources, bool withUnverify)
        {
            List<object> list = new List<object>(sources.Count);
            for (int i = 0; i < sources.Count; i++)
            {
                InvoiceSource src = sources[i];
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["type"] = src.Kind;
                item["id"] = src.Id;
                item["code"] = src.Code;
                if (withUnverify)
                {
                    item["arap_verified"] = false;
                }
                list.Add(item);
            }
            return list;
        }

        static GlKey Find(object conn, VoucherDropAsk ask, bool testAcc)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, FindSql, new object[] { ask.PzId }, 3);
            if (rows.Count == 0)
            {
                // 凭证重做在 U8 导入之后、补回来源列之前中断：凭证还在，只是外部业务号暂时被导入器改掉（ArapVoucherRedoFind）。
                if (ArapVoucherRedoFind.Stripped(conn, ask.PzId) != null)
                {
                    throw ArapVoucherDoc.Refuse(ArapVoucherRedoFind.PendingText);
                }
                throw new BridgeException(404, "not_found", "凭证不存在：" + ask.PzId);
            }
            if (rows.Count > 1)
            {
                throw ArapVoucherDoc.Refuse("外部业务号 " + ask.PzId + " 对应多张凭证，请在 U8 客户端处理");
            }
            Dictionary<string, object> row = rows[0];
            string refusal = FindRefusal(CoRows.Col(row, "bt"), testAcc);
            if (refusal != null)
            {
                throw ArapVoucherDoc.Refuse(refusal);
            }
            GlKey key = new GlKey();
            key.Year = CoRows.AsId(CoRows.Col(row, "y"));
            key.Period = CoRows.AsId(CoRows.Col(row, "p"));
            key.Sign = CoRows.Col(row, "s");
            key.No = CoRows.AsId(CoRows.Col(row, "n"));
            return key;
        }

        internal static string FindRefusal(string bt, bool testAcc)
        {
            if (Array.IndexOf(FindTypes, bt) >= 0 || (testAcc && bt == "XJ"))
            {
                return null;
            }
            string prefix = testAcc
                ? "只能取消销售发票、采购发票、收付款单、应收应付单、现结、票据处理、核销和坏账处理的制单（该凭证来源 "
                : "只能取消销售发票、采购发票、收付款单、应收应付单、票据处理和坏账处理的制单（该凭证来源 ";
            return prefix + bt + "）";
        }

        static List<InvoiceSource> Gate(WorkContext ctx, object conn, VoucherDropAsk ask, GlKey key)
        {
            State(conn, ask, key, "删除");
            List<InvoiceSource> sources = null;
            if (ask.Refs.Count > 0)
            {
                sources = ArapVoucherDropSet.Sources(conn, ask);
            }
            else if (ask.Kind.Length > 0)
            {
                // 指定了 type：不走处理凭证分支，要求引用该凭证的全部往来明细都是本方该类发票原始行并带出 sources。
                sources = ArapVoucherRedoCheck.InvoiceOnly(conn, ask.Kind, ask.PzId, false);
            }
            else
            {
                Must(OnlyOriginal(conn, ask, TestAccountGate.Allowed(ctx.Item)) || ArapProcVoucherDrop.Owns(conn, ask.PzId),
                    "该凭证不是发票 / 收付款单 / 应收应付单制单或处理制单（应收冲应付、应付冲应收、并账、汇兑损益、红票对冲、票据处理、坏账处理整批）生成的，请在 U8 客户端删除");
            }
            Registered(conn, ask);
            return sources;
        }

        // 凭证本身的闸门，取消制单与凭证重做（ArapVoucherRedo，verb「修改」）共用。U8 删除 / 修改凭证的拒绝原因（资源文本）：
        // 已记账、已审核、已出纳签字、所在期间已结账；另有两清对账、被人打开、红字冲销（Voucher），制单系统、应收应付该月已结账。
        // 返回带锁读的表头。
        internal static GlHead State(object conn, VoucherDropAsk ask, GlKey key, string verb)
        {
            GlHead head = Voucher(conn, key, verb, true);
            Must(head.OutSys == ask.Flag, "凭证不是" + Side(ask.Flag) + "系统生成的（制单系统 " + head.OutSys + "）");
            Reasons.Require(!WriteoffSql.Closed(conn, ask.Flag, key.Year, key.Period),
                Side(ask.Flag) + "已结账（凭证所在月份）", Reasons.PeriodClosed);
            return head;
        }

        // 只看凭证自身状态的闸门：各行一致、未记账、未审核、未出纳签字、没有两清对账、总账期间未结账、没被打开、没被红字冲销。
        // 不看制单系统和应收应付月结：凭证重做补回中断的重做（来源列暂时是总账的）和导入前的复核（ArapVoucherRedo）只用这一段。
        internal static GlHead Voucher(object conn, GlKey key, string verb, bool lockRows)
        {
            GlHead head = GlState.Need(conn, key, lockRows);
            Must(!head.Mixed, "凭证各行状态不一致，请在 U8 客户端处理");
            Must(!head.Posted, "此凭证已记账，不能" + verb);
            Must(head.Checker.Length == 0, "此凭证已审核，不能" + verb);
            Must(head.Cashier.Length == 0, "此凭证已经出纳签字，不能" + verb);
            Must(head.Marks == 0, "凭证已做银行对账或往来两清");
            string closed = Rows.Scalar(conn, "select convert(varchar(1), isnull(bflag,0)) from GL_mend where iyear=? and iperiod=?",
                new object[] { key.Year, key.Period });
            Reasons.Require(closed == null || closed.Trim() == "0", "此凭证所在期间已结账，不能" + verb, Reasons.PeriodClosed);
            GlState.NotLocked(conn, key);
            GlState.NotReversed(conn, head);
            return head;
        }

        // 引用该凭证的往来明细所在的登记期间，应收（应付）未结账。取消制单与凭证重做共用。
        internal static void Registered(object conn, VoucherDropAsk ask)
        {
            string detail = WriteoffSql.Detail(ask.Flag);
            string sql = "select top 1 convert(varchar(10), d.iPeriod) from " + detail + " d inner join GL_mend m on m.iyear=year(d.dRegDate) "
                + "and m.iperiod=d.iPeriod where d.cPZid=? and isnull(m." + (ask.Flag == "AP" ? "bflag_AP" : "bflag_AR") + ",0)<>0";
            Reasons.Require(Rows.Scalar(conn, sql, new object[] { ask.PzId }) == null,
                Side(ask.Flag) + "已结账（单据登记期间）", Reasons.PeriodClosed);
        }

        // 来源核对：应收、应付两张往来明细里引用该外部业务号的每一行都必须是本方（cFlag=flag）上述 8 类单据的原始行
        // （cProcStyle = cVouchType）；仅测试账套（allowXj=true）另放行现结行（cProcStyle = 'XJ'），正式账套保持原 409 拒绝。
        // 应收冲应付、应付冲应收、并账、汇兑损益、红票对冲、票据、坏账、核销（9P）的处理凭证由 ArapProcVoucherDrop.Owns 放行。
        internal static bool OnlyOriginal(object conn, VoucherDropAsk ask)
        {
            return OnlyOriginal(conn, ask, false);
        }

        internal static bool OnlyOriginal(object conn, VoucherDropAsk ask, bool allowXj)
        {
            string types = "N'" + string.Join("',N'", BillTypes) + "'";
            string okCond = allowXj
                ? "((isnull(cProcStyle,N'')=isnull(cVouchType,N'') and cVouchType in (" + types + ")) or isnull(cProcStyle,N'')=N'XJ')"
                : "isnull(cProcStyle,N'')=isnull(cVouchType,N'') and cVouchType in (" + types + ")";
            string cond = " where cPZid=? and not (isnull(cFlag,N'')=? and " + okCond + ")";
            string sql = "select top 1 'x' from Ar_Detail" + cond + " union all select top 1 'x' from Ap_Detail" + cond;
            return Rows.Scalar(conn, sql, new object[] { ask.PzId, ask.Flag, ask.PzId, ask.Flag }) == null;
        }

        // 数据权限按往来明细（往来单位 cDwCode、部门 cDeptCode、业务员 cPerson），同核销。
        static void Allowed(WorkContext ctx, object conn, VoucherDropAsk ask, PermRule rule)
        {
            string sql = "select distinct d.cDwCode, d.cDeptCode, d.cPerson from " + WriteoffSql.Detail(ask.Flag) + " d where d.cPZid=?";
            PermContext p = PermCheck.Of(ctx);
            foreach (Dictionary<string, object> row in LineCap.QueryAll(conn, sql, new object[] { ask.PzId }))
            {
                if (!PermCheck.RowAllowed(p, rule, row))
                {
                    throw new BridgeException(403, "no_permission", PermCheck.DeniedData);
                }
            }
        }

        // 已提交。新连接确认再也没有引用（带 with_arap_unverify 时另确认每张来源发票已弃审）；
        // 读不出来或还有引用 / 未弃审都是 504 outcome_unknown（已提交，先核对，不要重投）。
        static ApiResult Reread(WorkContext ctx, DropJob job, DropDone done)
        {
            VoucherDropAsk ask = job.Ask;
            GlKey key = done.Key;
            object conn = null;
            int left;
            string auditProblem;
            try
            {
                conn = ctx.OpenFresh();
                left = ArapVoucherBack.Left(conn, ask.PzId);
                auditProblem = AuditProblem(conn, job, done.Sources);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "取消制单回读 " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", "已提交但未能回读，外部业务号 " + ask.PzId);
            }
            finally
            {
                AdoXml.Close(conn);
            }
            RequireClean(ask, key, left, auditProblem);
            return DropResponse(ctx, ask, key, done.Sources);
        }

        static string AuditProblem(object conn, DropJob job, List<InvoiceSource> sources)
        {
            if (!job.Ask.WithUnverify || sources == null)
            {
                return null;
            }
            for (int i = 0; i < sources.Count; i++)
            {
                string problem = ArapAudit.Mismatch(ArapAuditSql.State(conn, job.AuditSpec, sources[i].Id), job.AuditSpec, false, "");
                if (problem != null)
                {
                    return "发票 " + sources[i].Code + "：" + problem;
                }
            }
            return null;
        }

        static void RequireClean(VoucherDropAsk ask, GlKey key, int left, string auditProblem)
        {
            if (left != 0)
            {
                throw new BridgeException(504, "outcome_unknown", "取消制单已提交（凭证 " + key.Text() + "），但回读时仍有引用外部业务号 "
                    + ask.PzId + " 的行；请先查询核对，不要直接重试");
            }
            if (auditProblem != null)
            {
                throw new BridgeException(504, "outcome_unknown", "取消制单连带弃审已提交（凭证 " + key.Text() + "），但回读状态不符（"
                    + auditProblem + "）；请先查询核对，不要直接重试");
            }
        }

        static ApiResult DropResponse(WorkContext ctx, VoucherDropAsk ask, GlKey key, List<InvoiceSource> sources)
        {
            Dictionary<string, object> voucher = new Dictionary<string, object>();
            voucher["year"] = key.Year;
            voucher["period"] = key.Period;
            voucher["sign"] = key.Sign;
            voucher["no"] = key.No;
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["acc"] = ctx.Item.Acc;
            body["flag"] = ask.Flag;
            body["pz_id"] = ask.PzId;
            body["deleted"] = true;
            body["voucher"] = voucher;
            if (sources != null)
            {
                body["sources"] = SourceMaps(sources, ask.WithUnverify);
            }
            return ApiResult.Ok(body);
        }

        static string Side(string flag)
        {
            return flag == "AP" ? "应付" : "应收";
        }

        static void Must(bool ok, string message)
        {
            if (!ok)
            {
                throw ArapVoucherDoc.Refuse(message);
            }
        }
    }
}
