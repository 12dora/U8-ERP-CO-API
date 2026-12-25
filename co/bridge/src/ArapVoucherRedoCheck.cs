using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一次凭证重做的工作状态（ArapVoucherRedo）：凭证键、带锁读的表头、制单日期、引用它的发票、前像、重拼的计划和后像。
    // Plan 为 null 表示只读视图（闸门拒绝时的 detail、repair）：后像就是前像。
    internal sealed class RedoWork
    {
        public VoucherRedoAsk Ask;
        public GlKey Key;
        public GlHead Head;
        public string Date = "";
        public List<VoucherDoc> Docs;
        public List<RedoRow> Before = new List<RedoRow>();
        public VoucherPlan Plan;
        public List<RedoRow> After = new List<RedoRow>();
        public string Hash = "";
        public bool HandEdited;
        // 本次先补回了上次中断的重做（ArapVoucherRedoFind.Stripped，已提交）。
        public bool Repaired;
        // 预演时遇到上次中断的重做：只在回滚的事务里补过，正式提交时会先补回（响应 needs_repair）。
        public bool NeedsRepair;
        // 各发票的收入行、凭证里可能出现的销项税科目、认得出的现在的收入科目、没给也认不出（按 U8 科目设置取）的行（ArapVoucherRedoKeep）。
        public List<RedoLine> Lines = new List<RedoLine>();
        public HashSet<string> Taxes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, string> Current = new Dictionary<int, string>();
        // 落在几个科目上的可互换行（RedoCurrent.Pooled）：给了其中一行时其余各行进 reset（ArapVoucherRedoKeep.Overrides）。
        public List<int[]> Pooled = new List<int[]>();
        public List<int> Reset = new List<int>();
        // 没给按行摘要、现在的按行摘要又认不出、退回整张摘要的发票行（响应 reset_digest_lines，ArapVoucherRedoKeep.LineDigests）。
        public List<int> ResetDigests = new List<int>();
        // 各发票的整张摘要是不是最后才按第一条往来分录猜的（ArapVoucherRedoKeep.Wholes）：猜的时认出的按行摘要全部保留。
        public List<bool> WholeGuessed = new List<bool>();
        // 现在认得出的按行摘要、拼分录沿用的整张摘要，以及响应里各单据现在的整张摘要（判断不出为 null）。读前像时算一次（ArapVoucherRedoView.Current）。
        public Dictionary<int, string> Recognized = new Dictionary<int, string>();
        public List<string> Wholes = new List<string>();
        public List<string> BillDigests = new List<string>();
        // 后像的行摘要：预演是拼出的分录，正式重做是回读的分录，repair 同前像。
        public string AfterHash = "";
        // 账套数量小数位（iStrsQuanDecDgt），比较数量的容差用。
        public int Digits;
        // 导入后补回用的计划（ArapVoucherRedoNorm.Apply），回读核对同用。
        public VoucherPlan Shell;

        // 来源单据类型。
        public string Kind { get { return Ask != null ? Ask.Kind : "sale_invoice"; } }

        // 前像，列在借贷另一方的对方分录换回规则方向（ArapVoucherOpposite.Ruled）：认收入科目和摘要用。
        public List<RedoRow> Ruled { get { return ArapVoucherOpposite.Ruled(Before, Kind); } }
    }

    // 凭证引用的一张来源发票（ArapVoucherRedoCheck.InvoiceOnly 返回，供取消制单 sources / with_arap_unverify 与重做共用）。
    internal sealed class InvoiceSource
    {
        public string Kind;
        public int Id;
        public string Code;
        public string VType;
    }

    // 重做的单据读取和不变量：凭证引用的全部发票（应收原始往来明细 cPZid = pz_id 的单据，按往来分录的顺序）；
    // 重拼后的往来分录与原凭证逐行相同（分录号、科目、金额、客户），每张发票的收入、税额合计等于发票，借贷平且合计不变。
    internal static class ArapVoucherRedoCheck
    {
        internal const int SourceLimit = 500;
        internal const string InvoiceSumSql = "select convert(varchar(40), convert(decimal(28,2), sum(isnull(iNatMoney,0)))) as m, "
            + "convert(varchar(40), convert(decimal(28,2), sum(isnull(iNatTax,0)))) as t from SaleBillVouchs where SBVID=?";
        internal const string PurInvoiceSumSql = "select convert(varchar(40), convert(decimal(28,2), sum(isnull(iMoney,0)))) as m, "
            + "convert(varchar(40), convert(decimal(28,2), sum(isnull(iTaxPrice,0)))) as t from PurBillVouchs where PBVID=?";
        internal const string BillSumSql = "select convert(varchar(40), convert(decimal(28,2), sum(case when isnull(iNatTax,0)=0 "
            + "then isnull(iAmount,0) else isnull(iNoTaxAmount, isnull(iAmount,0)-isnull(iNatTax,0)) end))) as m, "
            + "convert(varchar(40), convert(decimal(28,2), sum(isnull(iNatTax,0)))) as t from Ap_Vouchs "
            + "where cLink=(select h.cLink from Ap_Vouch h where h.Auto_ID=?)";

        // 单据在凭证上的第一条分录号：来源单据的先后只按它排（跨月检查 DocMonthDates 同用）；零额、抵消为 0 的行没有分录
        // （ino_id 为 0），不参与。
        internal const string FirstEntry = "min(case when d.ino_id>0 then d.ino_id else 32767 end)";

        // 一次查询核对凭证只由指定发票类型（sale_invoice / purchase_invoice）的本方原始行生成并带出每张发票主键与单号
        // （同时核对另一张往来明细表无行）。取消制单（ArapVoucherDrop）与凭证重做（SaleOnly / InvoiceIds）共用。
        internal static string InvoiceRowsSql(string kind)
        {
            bool sale = kind == "sale_invoice";
            string own = sale ? "Ar_Detail" : "Ap_Detail";
            string other = sale ? "Ap_Detail" : "Ar_Detail";
            string head = sale ? "SaleBillVouch" : "PurBillVouch";
            string idCol = sale ? "SBVID" : "PBVID";
            string codeCol = sale ? "cSBVCode" : "cPBVCode";
            string typeCol = sale ? "cVouchType" : "cPBVBillType";
            return "select N'own' as src, isnull(d.cFlag,N'') as f, isnull(d.cProcStyle,N'') as ps, "
                + "isnull(d.cVouchType,N'') as t, isnull(d.cVouchID,N'') as c, "
                + "convert(varchar(20), isnull(h." + idCol + ",0)) as id, "
                + "convert(varchar(12), " + FirstEntry + ") as e "
                + "from " + own + " d left join " + head + " h on h." + codeCol + "=d.cVouchID and h." + typeCol + "=d.cVouchType "
                + "where d.cPZid=? group by isnull(d.cFlag,N''), isnull(d.cProcStyle,N''), isnull(d.cVouchType,N''), "
                + "isnull(d.cVouchID,N''), isnull(h." + idCol + ",0) "
                + "union all select top 1 N'other' as src, isnull(cFlag,N'') as f, isnull(cProcStyle,N'') as ps, "
                + "isnull(cVouchType,N'') as t, N'' as c, N'0' as id, N'0' as e from " + other + " where cPZid=? "
                + "order by t, src, c, f, ps";
        }

        // 凭证引用的单据主键（支持全部 8 类 ARAP 制单单据）。
        public static List<int> SourceIds(object conn, string kind, string pzId)
        {
            return IdsFromSources(SourcesOnly(conn, kind, pzId, true));
        }

        public static List<InvoiceSource> SourcesOnly(object conn, string kind, string pzId, bool redo)
        {
            if (kind == "sale_invoice" || kind == "purchase_invoice")
            {
                return InvoiceOnly(conn, kind, pzId, redo);
            }
            List<Dictionary<string, object>> rows = Rows.Query(conn, SourceRowsSql(kind), new object[] { pzId, pzId }, SourceLimit + 1);
            return CheckInvoiceRows(kind, rows, redo);
        }

        internal static string SourceRowsSql(string kind)
        {
            if (kind == "sale_invoice" || kind == "purchase_invoice")
            {
                return InvoiceRowsSql(kind);
            }
            KindSpec s = SpecOf(kind, true);
            string own = s.Side == "AR" ? "Ar_Detail" : "Ap_Detail";
            string other = s.Side == "AR" ? "Ap_Detail" : "Ar_Detail";
            bool bill = kind == "ar_bill" || kind == "ap_bill";
            string head = bill ? "Ap_Vouch" : "Ap_CloseBill";
            string idCol = bill ? "Auto_ID" : "iID";
            return "select N'own' as src, isnull(d.cFlag,N'') as f, isnull(d.cProcStyle,N'') as ps, "
                + "isnull(d.cVouchType,N'') as t, isnull(d.cVouchID,N'') as c, "
                + "convert(varchar(20), isnull(h." + idCol + ",0)) as id, "
                + "convert(varchar(12), " + FirstEntry + ") as e "
                + "from " + own + " d left join " + head + " h on h.cVouchID=d.cVouchID and h.cVouchType=d.cVouchType and h.cFlag=d.cFlag "
                + "where d.cPZid=? group by isnull(d.cFlag,N''), isnull(d.cProcStyle,N''), isnull(d.cVouchType,N''), "
                + "isnull(d.cVouchID,N''), isnull(h." + idCol + ",0) "
                + "union all select top 1 N'other' as src, isnull(cFlag,N'') as f, isnull(cProcStyle,N'') as ps, "
                + "isnull(cVouchType,N'') as t, N'' as c, N'0' as id, N'0' as e from " + other + " where cPZid=? "
                + "order by t, src, c, f, ps";
        }

        // 凭证引用的发票主键（按往来分录的顺序），复用共享的 InvoiceOnly（不重复查 BillsSql / 逐张查表头）。
        public static List<int> InvoiceIds(object conn, string pzId)
        {
            return IdsFromSources(InvoiceOnly(conn, "sale_invoice", pzId, true));
        }

        // 从已排序的来源发票取出主键（1 到 MergeMax 张以外 409，表头缺失 404）；重做在凭证闸门之后调用以保留拒绝视图。
        public static List<int> IdsFromSources(List<InvoiceSource> sources)
        {
            List<int> ids = new List<int>();
            if (sources != null)
            {
                for (int i = 0; i < sources.Count; i++)
                {
                    InvoiceSource src = sources[i];
                    if (src.Id <= 0)
                    {
                        throw new BridgeException(404, "not_found", "凭证引用的单据 " + src.Code + " 不存在");
                    }
                    ids.Add(src.Id);
                }
            }
            if (ids.Count == 0 || ids.Count > ArapVoucherReq.MergeMax)
            {
                throw ArapVoucherDoc.Refuse(ids.Count == 0 ? "没有单据引用该凭证，不能重做"
                    : "凭证引用的单据超过 " + ArapVoucherReq.MergeMax.ToString(CultureInfo.InvariantCulture) + " 张，请在 U8 客户端修改");
            }
            return ids;
        }

        // 只收销售发票生成的凭证（重做）：复用共享的 InvoiceOnly，返回已排序的来源发票供凭证闸门后直接取主键。
        public static List<InvoiceSource> SaleOnly(object conn, VoucherDropAsk drop)
        {
            return InvoiceOnly(conn, "sale_invoice", drop.PzId, true);
        }

        // 共享来源核对：引用该凭证的全部往来明细都必须是 kind 对应一侧发票（销售 26/27 AR、采购 01/02/03 AP）的原始行，
        // 另一张往来明细表无行；取消制单（redo=false）另要求至少 1 张且表头存在。返回按往来分录号排序的来源发票列表。
        public static List<InvoiceSource> InvoiceOnly(object conn, string kind, string pzId, bool redo)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, InvoiceRowsSql(kind), new object[] { pzId, pzId }, SourceLimit + 1);
            return CheckInvoiceRows(kind, rows, redo);
        }

        sealed class KindSpec
        {
            public string Kind;
            public string Side;
            public string[] Types;
            public string Label;
            public bool Redo;
        }

        static KindSpec SpecOf(string kind, bool redo)
        {
            KindSpec s = new KindSpec();
            s.Kind = kind;
            s.Redo = redo;
            switch (kind)
            {
                case "sale_invoice":
                    return FillSpec(s, "AR", new string[] { "26", "27" }, "销售发票");
                case "purchase_invoice":
                    return FillSpec(s, "AP", PuBillType.List(), "采购发票");
                case "ar_bill":
                    return FillSpec(s, "AR", new string[] { "R0" }, "应收单");
                case "ap_bill":
                    return FillSpec(s, "AP", new string[] { "P0" }, "应付单");
                case "ar_receipt":
                    return FillSpec(s, "AR", new string[] { "48" }, "收款单");
                case "ar_refund":
                    return FillSpec(s, "AR", new string[] { "49" }, "客户退款单");
                case "ap_payment":
                    return FillSpec(s, "AP", new string[] { "49" }, "付款单");
                default:
                    return FillSpec(s, "AP", new string[] { "48" }, "供应商退款单");
            }
        }

        static KindSpec FillSpec(KindSpec s, string side, string[] types, string label)
        {
            s.Side = side;
            s.Types = types;
            s.Label = label;
            return s;
        }

        // 纯校验（自检可离线测）：核对每一行都属于 kind 对应侧的发票原始行，否则 409；全部合格时按分录号、单号排序返回来源发票。
        // redo=true 时零行返回空表、表头缺失保留 Id=0，留待凭证闸门后由 IdsFromSources 报 409 / 404（保留原行为）。
        internal static List<InvoiceSource> CheckInvoiceRows(string kind, List<Dictionary<string, object>> rows, bool redo)
        {
            KindSpec s = SpecOf(kind, redo);
            if (rows == null || rows.Count == 0)
            {
                if (s.Redo)
                {
                    return new List<InvoiceSource>();
                }
                throw RefuseSource(s, "", true);
            }
            if (!s.Redo && rows.Count > SourceLimit)
            {
                throw ArapVoucherDoc.Refuse("凭证引用的" + s.Label + "超过 " + Int(SourceLimit) + " 张，请在 U8 客户端处理");
            }
            // 先整表查单据类型、再查标志：混合凭证的拒绝原因不依赖行序（类型原因在先，与改前一致）。
            for (int i = 0; i < rows.Count; i++)
            {
                ValidateInvoiceType(s, rows[i]);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                ValidateInvoiceFlag(s, rows[i]);
            }
            return BuildSources(s, rows);
        }

        static void ValidateInvoiceType(KindSpec s, Dictionary<string, object> row)
        {
            string t = CoRows.Col(row, "t");
            if (CoRows.Col(row, "src") != "own" || Array.IndexOf(s.Types, t) < 0)
            {
                throw RefuseSource(s, t, false);
            }
        }

        static void ValidateInvoiceFlag(KindSpec s, Dictionary<string, object> row)
        {
            string t = CoRows.Col(row, "t");
            if (CoRows.Col(row, "f") != s.Side || CoRows.Col(row, "ps") != t)
            {
                throw RefuseSource(s, "", false);
            }
        }

        static List<InvoiceSource> BuildSources(KindSpec s, List<Dictionary<string, object>> rows)
        {
            List<KeyValuePair<int, InvoiceSource>> ordered = new List<KeyValuePair<int, InvoiceSource>>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                ordered.Add(ToOrderedSource(s, rows[i]));
            }
            ordered.Sort(CompareOrdered);
            List<InvoiceSource> sources = new List<InvoiceSource>(ordered.Count);
            for (int i = 0; i < ordered.Count; i++)
            {
                sources.Add(ordered[i].Value);
            }
            return sources;
        }

        static KeyValuePair<int, InvoiceSource> ToOrderedSource(KindSpec s, Dictionary<string, object> row)
        {
            string code = CoRows.Col(row, "c");
            int id = CoRows.AsId(CoRows.Col(row, "id"));
            if (id <= 0 && !s.Redo)
            {
                throw new BridgeException(404, "not_found", "凭证引用的" + s.Label + " " + code + " 不存在");
            }
            InvoiceSource one = new InvoiceSource();
            one.Kind = s.Kind;
            one.Id = id;
            one.Code = code;
            one.VType = CoRows.Col(row, "t");
            return new KeyValuePair<int, InvoiceSource>(CoRows.AsId(CoRows.Col(row, "e")), one);
        }

        static int CompareOrdered(KeyValuePair<int, InvoiceSource> a, KeyValuePair<int, InvoiceSource> b)
        {
            int cmp = a.Key.CompareTo(b.Key);
            return cmp != 0 ? cmp : string.Compare(a.Value.Code, b.Value.Code, StringComparison.Ordinal);
        }

        static BridgeException RefuseSource(KindSpec s, string type, bool empty)
        {
            return ArapVoucherDoc.Refuse(s.Redo ? OnlyRedo(s.Label, type) : OnlyKind(s.Label, type, empty));
        }

        static string OnlyKind(string label, string type, bool empty)
        {
            if (empty)
            {
                return "凭证不是只由" + label + "生成，不能按" + label + "取消制单（没有" + label + "的往来明细引用该凭证）";
            }
            return "凭证不是只由" + label + "生成，不能按" + label + "取消制单"
                + (type.Length > 0 ? "（引用了单据类型 " + type + "）" : "（引用了核销等处理的往来明细）");
        }

        static string OnlyRedo(string label, string type)
        {
            return "只能重做" + label + "生成的凭证" + (type.Length > 0 ? "（该凭证引用的单据类型 " + type + "）" : "（凭证还引用了核销等处理的往来明细）")
                + "，请在 U8 客户端修改";
        }

        // 收付款单、退款单的凭证有现金 / 银行科目分录时不重做：结算行没有分录号，现金流量项目也不在分录里，重拼后无法核对是否与原凭证一致。
        internal static void NotCash(RedoWork work)
        {
            if (ArapVoucherDoc.IsReceipt(work.Kind) && work.Before.Exists(delegate(RedoRow row) { return row.Cash; }))
            {
                throw ArapVoucherDoc.Refuse("现金或银行结算的收付款单、退款单不支持原号重做，请取消制单后重新制单");
            }
        }

        // 不变量，不符返回原因（发票合计从库里读，其余见 Check）。
        public static string Invariant(object conn, RedoWork work)
        {
            string kind = work.Kind;
            if (ArapVoucherDoc.IsReceipt(kind))
            {
                return Check(work, null);
            }
            string sql = kind == "purchase_invoice" ? PurInvoiceSumSql : (kind == "sale_invoice" ? InvoiceSumSql : BillSumSql);
            List<decimal[]> sums = new List<decimal[]>();
            foreach (VoucherDoc doc in work.Plan.Docs)
            {
                Dictionary<string, object> sum = Rows.One(conn, sql, new object[] { doc.Id });
                sums.Add(new decimal[] { WriteoffSql.Num(CoRows.Col(sum, "m")), WriteoffSql.Num(CoRows.Col(sum, "t")) });
            }
            return Check(work, sums);
        }

        // sums：每张发票（plan.Docs 的顺序）的 [本币无税金额合计, 本币税额合计]；收付款单为 null。
        internal static string Check(RedoWork work, List<decimal[]> sums)
        {
            string control = work.Ask != null && work.Ask.Rebuild
                ? RebuildControlled(work.Before, work.After, work.Plan)
                : Controlled(work.Before, work.After, work.Plan);
            string totals = sums == null ? null : Totals(work.Plan, work.After, sums);
            // 换列示方向（rebuild 或给了 opposite_accounts）时借贷合计同增同减，按规则方向比较。
            bool turned = work.Ask != null && (work.Ask.Rebuild || work.Ask.Opposite != null);
            return control ?? totals ?? (turned
                ? Balanced(work.Ruled, ArapVoucherOpposite.Ruled(ArapVoucherRedoNorm.WithControlMap(work.After, work.Plan.Controls), work.Kind))
                : Balanced(work.Before, work.After));
        }

        // rebuild 模式：按来源发票核对往来分录合计（复用 ArapVoucherRedoNorm.Partition / Receivables）。
        static string RebuildControlled(List<RedoRow> before, List<RedoRow> after, VoucherPlan plan)
        {
            List<decimal> totals = ArapVoucherRedoNorm.Totals(plan.Docs);
            List<int> beforeBills = ArapVoucherRedoNorm.Partition(before, totals);
            if (beforeBills == null)
            {
                return "原凭证分录与单据往来金额对不上";
            }
            string beforeBad = ArapVoucherRedoNorm.Receivables(before, beforeBills, plan.Docs);
            if (beforeBad != null)
            {
                return "原凭证往来分录不符（" + beforeBad + "）";
            }
            List<int> afterBills = ArapVoucherRedoNorm.Partition(after, totals);
            if (afterBills == null)
            {
                return "分录按单据往来金额切分不开";
            }
            string afterBad = ArapVoucherRedoNorm.Receivables(ArapVoucherRedoNorm.WithControlMap(after, plan.Controls), afterBills, plan.Docs);
            return afterBad == null ? null : "往来分录不符（" + afterBad + "）";
        }

        static string Controlled(List<RedoRow> before, List<RedoRow> after, VoucherPlan plan)
        {
            List<RedoRow> had = new List<RedoRow>();
            foreach (RedoRow row in before)
            {
                if (row.Other.Length > 0)
                {
                    had.Add(row);
                }
            }
            List<RedoRow> got = new List<RedoRow>();
            foreach (RedoRow row in after)
            {
                if (plan.Controls.ContainsKey(row.Entry))
                {
                    got.Add(row);
                }
            }
            if (had.Count != got.Count)
            {
                return "往来分录 " + Int(got.Count) + " 行，原凭证 " + Int(had.Count) + " 行";
            }
            for (int i = 0; i < had.Count; i++)
            {
                if (!SameControl(had[i], got[i]))
                {
                    return "第 " + Int(had[i].Entry) + " 行往来分录（科目、金额或客户）与原凭证不同";
                }
            }
            return null;
        }

        static bool SameControl(RedoRow a, RedoRow b)
        {
            if (a.Entry != b.Entry || !Eq(a.Account, b.Account))
            {
                return false;
            }
            return a.Debit == b.Debit && a.Credit == b.Credit && Eq(a.Customer, b.Customer) && Eq(a.Supplier, b.Supplier);
        }

        // 每张单据：收入/采购分录合计 = 表体本币无税金额合计，其余非往来分录 = 本币税额合计。
        static string Totals(VoucherPlan plan, List<RedoRow> after, List<decimal[]> sums)
        {
            HashSet<int> income = new HashSet<int>();
            foreach (IncomeLine line in plan.Income)
            {
                income.Add(line.Entry);
            }
            bool ap = plan.Doc != null && plan.Doc.Flag == "AP";
            for (int bill = 0; bill < plan.Docs.Count; bill++)
            {
                decimal money = 0;
                decimal tax = 0;
                foreach (RedoRow row in after)
                {
                    if (plan.Bills[row.Entry - 1] != bill || plan.Controls.ContainsKey(row.Entry))
                    {
                        continue;
                    }
                    decimal delta = ap ? row.Debit - row.Credit : row.Credit - row.Debit;
                    if (income.Contains(row.Entry))
                    {
                        money += delta;
                    }
                    else
                    {
                        tax += delta;
                    }
                }
                string problem = BillTotals(plan.Docs[bill], new decimal[] { money, tax }, sums[bill]);
                if (problem != null)
                {
                    return problem;
                }
            }
            return null;
        }

        // got、want：[收入合计, 税额合计]。
        static string BillTotals(VoucherDoc doc, decimal[] got, decimal[] want)
        {
            if (got[0] != want[0])
            {
                return "单据 " + doc.Code + (doc.Flag == "AP" ? " 的采购合计 " : " 的收入合计 ") + ArapVoucherRedoRows.Money(got[0]) + " 与表体本币无税金额 "
                    + ArapVoucherRedoRows.Money(want[0]) + " 不符";
            }
            if (got[1] != want[1])
            {
                return "单据 " + doc.Code + " 的税额合计 " + ArapVoucherRedoRows.Money(got[1]) + " 与表体本币税额 "
                    + ArapVoucherRedoRows.Money(want[1]) + " 不符";
            }
            return null;
        }

        static string Balanced(List<RedoRow> before, List<RedoRow> after)
        {
            decimal[] had = Sums(before);
            decimal[] got = Sums(after);
            if (got[0] != got[1])
            {
                return "借贷不平";
            }
            return had[0] == got[0] && had[1] == got[1] ? null : "借贷合计与原凭证不同";
        }

        static decimal[] Sums(List<RedoRow> rows)
        {
            decimal[] sums = new decimal[2];
            foreach (RedoRow row in rows)
            {
                sums[0] += row.Debit;
                sums[1] += row.Credit;
            }
            return sums;
        }

        static bool Eq(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
