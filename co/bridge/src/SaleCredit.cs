using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 立账字段写入接口（--selftest 用假实现，不连 COM）。
    internal interface ICreditDom
    {
        void Set(string name, string value);
        void Clear(string name);
    }

    internal enum CreditAction
    {
        // 表头 bcredit 写 0/1，立账日、账期、到期日清空。
        Clear = 0,
        // 表头 bcredit 写 0/1，立账日、账期、到期日按协议和基准日期写入。
        Set = 1,
        // 表头 bcredit 写 0，保留从来源单抄来的立账日、账期、到期日。
        Keep = 2
    }

    // AA_Agreement 的立账条款。Plain = 只有「立账日偏离天数 iPLNum + 账期天数 dblZQNum」，
    // 即立账方式 iLZFS、月结 iMon、结算日 iDay1–3、立账基准 iLZJZ、账期方式 iZQ、节假日 iGDSZR1–3 全是 0。
    internal sealed class CreditTerms
    {
        internal string Code;
        internal bool Found;
        // iLZYJ：0 发货单立账，1 发票立账，其它（含 NULL）= -1。
        internal int Basis;
        internal bool Plain;
        internal int Offset;
        internal int Days;
    }

    // 一张来源发货单与立账有关的列（发票生单读 DispatchList，发货单生单从参照视图抄到 DOM 的协议号）。
    internal sealed class CreditSource
    {
        // 来源发货单 DLID；多张时用它排「最新」的一张。
        internal int DlId;
        // 来源单是否为退货单（bReturnFlag=1）；蓝红混开发票选表头与立账时排除退货来源。
        internal bool IsReturn;
        internal string Plan;
        // 来源发货单自己已经立账（DispatchList.bCredit=1）。
        internal bool DispCredit;
        // 来源发货单日期与已有到期日（yyyy-MM-dd，没有为空）。
        internal string DispDate;
        internal string DispDue;
    }

    internal sealed class CreditDecision
    {
        internal CreditAction Action;
        internal string Flag;
        internal string Start;
        internal string Days;
        internal string Due;
    }

    // 销售发货单与销售发票的立账字段（bcredit、dcreditstart、icreditdays、dgatheringdate）：全账套唯一的决策点。
    // 依据来源（订单 / 发货单）的收付款协议 AA_Agreement.iLZYJ，与 U8 界面一致（2026 年手工单据逐条核对过）：
    // 协议 iLZYJ=0（发货后N天 / 款到发货）：发货单立账，bcredit=1，立账日 = 发货日期 + iPLNum，账期 = dblZQNum，到期日 = 立账日 + 账期；
    //   发票 bcredit=0，保留抄来的三列（来源发货单没有到期日时按发货日期补算）；
    // 协议 iLZYJ=1（开票后N天）：发货单 bcredit=0、三列为空；发票 bcredit=1，立账日 = 发票日期 + iPLNum，账期、到期日同上；
    // 没有收付款协议：两者 bcredit=0、三列为空。
    // 多来源发票照 U8 界面：各来源协议相同（含都没有协议）时表头照第一张来源（请求顺序）；协议不同时（界面实有：没协议的发货单
    // 与开票后协议的发货单一起开）表头协议、立账字段取 DLID 最大（最新）的那一张来源，立账与否按它的协议定（最新的一张没协议，发票也没协议、不立账，界面如此）。
    // 两张都有协议、协议不同且结果冲突的，界面没有这种单据，400 拒绝。发票要立账（bcredit=1）而某张来源发货单已经立账（bCredit=1）会重复立账，409 拒绝。
    // VoucherCO_Sa.Save 不会自己算这三列（测试账套实测：bcredit=1、三列为空照样存成空），所以桥来算，且只算上面这种纯天数协议；
    // 协议条款不是纯天数（月结、结算日、立账基准等）或协议不存在时 409 拒绝，不猜。
    internal static class SaleCredit
    {
        const string TermsSql = "select iLZYJ, iLZFS, iMon, iDay1, iDay2, iDay3, iLZJZ, iZQ, iGDSZR1, iGDSZR2, iGDSZR3, "
            + "isnull(iPLNum, 0) as iPLNum, isnull(dblZQNum, 0) as dblZQNum from AA_Agreement where cCode=?";
        static readonly string[] PlainZero = new string[] {
            "iLZFS", "iMon", "iDay1", "iDay2", "iDay3", "iLZJZ", "iZQ", "iGDSZR1", "iGDSZR2", "iGDSZR3"
        };
        const int MaxDays = 3650;

        // ---- 纯决策（--selftest 用）----

        // 发货单：协议 iLZYJ=0 立账，其余 bcredit=0 并清空。
        internal static CreditDecision ForDispatch(string plan, CreditTerms terms, string dispDate)
        {
            if (Blank(plan))
            {
                return Decision(CreditAction.Clear, "0", null, null, null);
            }
            Require(plan, terms);
            if (terms.Basis != 0)
            {
                return Decision(CreditAction.Clear, "0", null, null, null);
            }
            return Dated(terms, dispDate, "1");
        }

        // 发票：协议 iLZYJ=1 立账；iLZYJ=0 保留（或补算）发货单的三列。dueCopied = 发票行上的三列是从这张来源抄来的
        // （表头来源就是它）；不是它（表头取了另一张来源）时按它的发货日期补算，不保留别张的日期。
        internal static CreditDecision ForInvoice(CreditSource src, CreditTerms terms, string invDate, bool dueCopied)
        {
            if (src == null || Blank(src.Plan))
            {
                return Decision(CreditAction.Clear, "0", null, null, null);
            }
            Require(src.Plan, terms);
            if (terms.Basis == 1)
            {
                return Dated(terms, invDate, "1");
            }
            if (dueCopied && !Blank(src.DispDue))
            {
                return Decision(CreditAction.Keep, "0", null, null, null);
            }
            return Dated(terms, src.DispDate, "0");
        }

        // 改发票日期：协议 iLZYJ=1 的发票立账日按新发票日期重算（同生单）；iLZYJ=0 的三列是发货单的，不随发票日期变（Keep）。
        internal static CreditDecision ForInvoiceEdit(string plan, CreditTerms terms, string newDate)
        {
            Require(plan, terms);
            if (terms.Basis == 1)
            {
                return Dated(terms, newDate, "1");
            }
            return Decision(CreditAction.Keep, "0", null, null, null);
        }

        // 发票立账纯决策（唯一属主）：ApplyInvoice 写库与写后一致性校验（--selftest 共用）都调它，HeadIndex 与 dueCopied（at == 0）口径只在这里。
        // 有来源时按 HeadIndex 选表头来源；若单据表头协议为空则清空；若手工在发票上改写了协议则以表头协议为准（非抄自来源到期日）。
        // 无来源（先开票）以发票自身协议和发票日期作为基准。
        internal static CreditDecision DecideInvoice(
            string docPlan, string invDate, List<CreditSource> sources, CreditTerms terms, out CreditSource chosen)
        {
            if (Blank(docPlan))
            {
                chosen = null;
                return ForInvoice(null, null, invDate, false);
            }
            if (sources != null && sources.Count > 0)
            {
                int first = FirstHeadIndex(sources);
                int at = HeadIndex(sources);
                chosen = sources[at];
                if (PlanKey(docPlan) == PlanKey(chosen.Plan))
                {
                    return ForInvoice(chosen, terms, invDate, at == first);
                }
                CreditSource custom = new CreditSource();
                custom.DlId = chosen.DlId;
                custom.Plan = docPlan.Trim();
                custom.DispCredit = chosen.DispCredit;
                custom.DispDate = Blank(chosen.DispDate) ? invDate : chosen.DispDate;
                custom.DispDue = "";
                chosen = custom;
                return ForInvoice(chosen, terms, invDate, false);
            }
            chosen = new CreditSource();
            chosen.Plan = docPlan.Trim();
            chosen.DispDate = invDate;
            return ForInvoice(chosen, terms, invDate, false);
        }

        // 表头取哪一张来源：存在蓝字来源时排除退货来源（蓝红混开顺序不影响表头立账）；
        // 候选来源协议全相同取第一张（请求顺序），否则取 DLID 最大的一张（2026 年手工多来源发票，协议不同的 8/8 如此）。
        internal static int HeadIndex(List<CreditSource> sources)
        {
            bool blueOnly = HasBlue(sources);
            int first = FirstHeadIndex(sources);
            int best = first;
            bool same = true;
            for (int i = 0; i < sources.Count; i++)
            {
                if (blueOnly && sources[i].IsReturn)
                {
                    continue;
                }
                same = same && PlanKey(sources[i].Plan) == PlanKey(sources[first].Plan);
                if (sources[i].DlId > sources[best].DlId)
                {
                    best = i;
                }
            }
            return same ? first : best;
        }

        // 复制表头参照视图（Sales_FHD_T）的那一张来源下标：存在蓝字来源时取第一张蓝字，全为退货时取 0。
        internal static int FirstHeadIndex(List<CreditSource> sources)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                if (!sources[i].IsReturn)
                {
                    return i;
                }
            }
            return 0;
        }

        static bool HasBlue(List<CreditSource> sources)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                if (!sources[i].IsReturn)
                {
                    return true;
                }
            }
            return false;
        }

        static string PlanKey(string plan)
        {
            return (plan ?? "").Trim().ToUpperInvariant();
        }

        // 发票要立账（bcredit=1）而来源发货单已经立账：同一笔会立两次账。存在蓝字来源时排除退货来源。
        internal static string DoubleCredit(CreditDecision d, List<CreditSource> sources)
        {
            if (d.Flag != "1")
            {
                return "";
            }
            bool blueOnly = HasBlue(sources);
            for (int i = 0; i < sources.Count; i++)
            {
                if (blueOnly && sources[i].IsReturn)
                {
                    continue;
                }
                if (sources[i].DispCredit)
                {
                    return "来源发货单（DLID " + sources[i].DlId + "）已经立账（bCredit=1），按收付款协议 "
                        + (Blank(sources[i].Plan) ? "（空）" : sources[i].Plan.Trim()) + " 发票也要立账，会重复立账，桥不生成；请先在 U8 处理发货单的立账标志";
                }
            }
            return "";
        }

        // 两张协议不同的来源：发票立账标志不同、或都立账而日期不同才冲突；都不立账时不比较。
        internal static string Conflict(CreditDecision first, CreditDecision other)
        {
            if (first.Flag != other.Flag)
            {
                return "立账标志不同（取表头的来源 " + first.Flag + "，这一张 " + other.Flag + "）";
            }
            if (first.Flag == "1" && (first.Start != other.Start || first.Days != other.Days || first.Due != other.Due))
            {
                return "立账日 / 账期 / 到期日不同（取表头的来源 " + first.Due + "，这一张 " + other.Due + "）";
            }
            return "";
        }

        // 纯 DOM 改写（--selftest 用）。
        internal static void Write(ICreditDom target, CreditDecision decision)
        {
            target.Set("bcredit", decision.Flag);
            if (decision.Action == CreditAction.Set)
            {
                target.Set("dcreditstart", decision.Start);
                target.Set("icreditdays", decision.Days);
                target.Set("dgatheringdate", decision.Due);
            }
            else if (decision.Action == CreditAction.Clear)
            {
                target.Clear("dcreditstart");
                target.Clear("icreditdays");
                target.Clear("dgatheringdate");
            }
        }

        // 纯解析（--selftest 用）：AA_Agreement 查询行转条款。
        internal static CreditTerms ParseTerms(string code, Dictionary<string, object> row)
        {
            CreditTerms t = new CreditTerms();
            t.Code = code;
            t.Found = row != null;
            t.Basis = -1;
            if (row == null)
            {
                return t;
            }
            int basis;
            t.Basis = IntOf(CoRows.Col(row, "iLZYJ"), out basis) && (basis == 0 || basis == 1) ? basis : -1;
            t.Plain = true;
            for (int i = 0; i < PlainZero.Length; i++)
            {
                int v;
                if (!IntOf(CoRows.Col(row, PlainZero[i]), out v) || v != 0)
                {
                    t.Plain = false;
                }
            }
            t.Offset = SmallInt(CoRows.Col(row, "iPLNum"), -1);
            t.Days = SmallInt(CoRows.Col(row, "dblZQNum"), -1);
            if (t.Offset < 0 || t.Days < 0)
            {
                t.Plain = false;
            }
            return t;
        }

        internal static DateTime ParseDate(string text)
        {
            DateTime day;
            if (!DateTime.TryParseExact((text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw BridgeException.BadField("head.ddate", "单据日期必须是 yyyy-MM-dd");
            }
            return day;
        }

        // 请求的表头日期入口校验一次（空 = 取登录日期）。
        internal static void CheckHeadDate(string text)
        {
            if (!Blank(text))
            {
                ParseDate(text);
            }
        }

        // ---- 运行时（读库、写 DOM）----

        // 发货单参照订单生单：协议号取 DOM 里已从参照视图抄好的 cgatheringplan。在 ddate 填好之后、Stamp 之前调用。
        internal static void ApplyDispatch(WorkContext ctx, object dom, object row, string dispDate)
        {
            ParseDate(dispDate);
            string plan = DomRows.Get(row, "cgatheringplan").Trim();
            CreditTerms terms = Blank(plan) ? null : ReadTerms(ctx.Conn, plan);
            CreditDecision d = ForDispatch(plan, terms, dispDate);
            Write(new DomTarget(dom, row, DomRows.Schema(dom)), d);
            Note(ctx, "发货单立账", plan, d);
        }

        // 发票参照发货单生单：sources 是各来源发货单（按请求顺序）。表头取哪张见 HeadIndex，立账字段按那张的协议定。
        // 协议冲突 400，重复立账 409。在 ddate 填好之后、Stamp 之前调用。
        internal static void ApplyInvoice(WorkContext ctx, object dom, object row, string invDate, List<CreditSource> sources)
        {
            ParseDate(invDate);
            Dictionary<string, CreditTerms> cache = new Dictionary<string, CreditTerms>(StringComparer.OrdinalIgnoreCase);
            int first = FirstHeadIndex(sources);
            int at = HeadIndex(sources);
            bool blueOnly = HasBlue(sources);
            CreditSource head = sources[at];
            CreditSource chosen;
            CreditDecision d = DecideInvoice(head.Plan, invDate, sources, TermsOf(ctx.Conn, cache, head.Plan), out chosen);
            // 重复立账先于结果冲突判断：已立账的来源配开票后的来源，原因是重复立账，不是「标志不同」。
            string twice = DoubleCredit(d, sources);
            if (twice.Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "重复立账：" + twice);
            }
            for (int i = 0; i < sources.Count; i++)
            {
                // 表头来源没协议（界面实有：没协议的发货单最新，开票后协议的发货单较早，8 张里 1 张）或这张没协议、协议相同、混开退货来源：不比较。
                if (SkipConflict(i, at, blueOnly, head, sources[i]))
                {
                    continue;
                }
                CreditDecision other = ForInvoice(sources[i], TermsOf(ctx.Conn, cache, sources[i].Plan), invDate, false);
                string why = Conflict(d, other);
                if (why.Length > 0)
                {
                    throw BridgeException.BadField(FieldPath.Join(FieldPath.Item(SaleInvSources.Field, i), "id"),
                        "参照的发货单开出的发票立账结果冲突：" + why);
                }
            }
            DomTarget target = new DomTarget(dom, row, DomRows.Schema(dom));
            if (at != first)
            {
                WritePlan(target, head.Plan);
            }
            Write(target, d);
            Note(ctx, "发票立账", head.Plan, d);
        }

        static bool SkipConflict(int i, int at, bool blueOnly, CreditSource head, CreditSource cur)
        {
            return i == at || (blueOnly && cur.IsReturn) || Blank(head.Plan) || Blank(cur.Plan)
                || PlanKey(cur.Plan) == PlanKey(head.Plan);
        }

        // 表头协议号改成取用来源的（表头不是照第一张来源抄时）。
        internal static void WritePlan(ICreditDom target, string plan)
        {
            if (Blank(plan))
            {
                target.Clear("cgatheringplan");
                return;
            }
            target.Set("cgatheringplan", plan.Trim());
        }

        // 改发货单 / 销售发票的单据日期：协议号取单据现有的 cgatheringplan，按新日期重算立账字段（同生单，一个决策点）。
        // 没有协议、日期没变、iLZYJ=0 的发票（三列是发货单的）都不动。
        internal static void ApplyEdit(WorkContext ctx, object dom, object row, bool invoice, string oldDate, string newDate)
        {
            ParseDate(newDate);
            string plan = DomRows.Get(row, "cgatheringplan").Trim();
            if (plan.Length == 0 || (oldDate ?? "").Trim().StartsWith(newDate.Trim(), StringComparison.Ordinal))
            {
                return;
            }
            CreditTerms terms = ReadTerms(ctx.Conn, plan);
            CreditDecision d = invoice ? ForInvoiceEdit(plan, terms, newDate) : ForDispatch(plan, terms, newDate);
            if (d.Action == CreditAction.Keep)
            {
                return;
            }
            Write(new DomTarget(dom, row, DomRows.Schema(dom)), d);
            Note(ctx, (invoice ? "改发票日期重算立账" : "改发货单日期重算立账"), plan, d);
        }

        static CreditTerms TermsOf(object conn, Dictionary<string, CreditTerms> cache, string plan)
        {
            string key = (plan ?? "").Trim();
            if (key.Length == 0)
            {
                return null;
            }
            CreditTerms terms;
            if (!cache.TryGetValue(key, out terms))
            {
                terms = ReadTerms(conn, key);
                cache[key] = terms;
            }
            return terms;
        }

        internal static CreditTerms ReadTerms(object conn, string plan)
        {
            return ParseTerms(plan, Rows.One(conn, TermsSql, new object[] { plan }));
        }

        // 要算日期（Set）的才要求协议存在、立账依据明确（0/1）、条款是纯天数。
        static void Require(string plan, CreditTerms terms)
        {
            if (terms == null || !terms.Found)
            {
                throw new BridgeException(409, "state_mismatch", "收付款协议 " + plan.Trim() + " 不存在，桥不猜立账字段，请先在 U8 修正");
            }
            if (terms.Basis < 0)
            {
                throw new BridgeException(409, "state_mismatch", "收付款协议 " + plan.Trim() + " 没有明确的立账依据（发货单 / 发票），桥不猜立账字段");
            }
        }

        static CreditDecision Dated(CreditTerms terms, string baseDate, string flag)
        {
            if (!terms.Plain)
            {
                throw new BridgeException(409, "state_mismatch", "收付款协议 " + terms.Code
                    + " 的条款不是按天计算（有月结、结算日、立账基准或超范围天数），桥不计算到期日，请在 U8 界面处理");
            }
            DateTime start = ParseDate(baseDate).AddDays(terms.Offset);
            DateTime due = start.AddDays(terms.Days);
            return Decision(CreditAction.Set, flag, Iso(start), terms.Days.ToString(CultureInfo.InvariantCulture), Iso(due));
        }

        static CreditDecision Decision(CreditAction action, string flag, string start, string days, string due)
        {
            CreditDecision d = new CreditDecision();
            d.Action = action;
            d.Flag = flag;
            d.Start = start;
            d.Days = days;
            d.Due = due;
            return d;
        }

        static string Iso(DateTime day)
        {
            return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        static bool Blank(string text)
        {
            return text == null || text.Trim().Length == 0;
        }

        static bool IntOf(string text, out int value)
        {
            decimal num;
            value = 0;
            if (!decimal.TryParse((text ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out num))
            {
                return false;
            }
            if (num != Math.Truncate(num) || num < int.MinValue || num > int.MaxValue)
            {
                return false;
            }
            value = (int)num;
            return true;
        }

        // 天数：必须是 0..MaxDays 的整数，否则返回 fallback。
        static int SmallInt(string text, int fallback)
        {
            int v;
            return IntOf(text, out v) && v >= 0 && v <= MaxDays ? v : fallback;
        }

        static void Note(WorkContext ctx, string what, string plan, CreditDecision d)
        {
            CoRows.Note(ctx.Item, what + " plan=" + (Blank(plan) ? "空" : plan.Trim()) + " bcredit=" + d.Flag
                + (d.Due == null ? "" : " due=" + d.Due));
        }

        sealed class DomTarget : ICreditDom
        {
            readonly object dom;
            readonly object row;
            readonly List<string> schema;

            internal DomTarget(object dom, object row, List<string> schema)
            {
                this.dom = dom;
                this.row = row;
                this.schema = schema;
            }

            public void Set(string name, string value)
            {
                DomRows.Set(dom, row, name, value, schema);
            }

            public void Clear(string name)
            {
                DomRows.Set(dom, row, name, null, schema);
            }
        }
    }
}
