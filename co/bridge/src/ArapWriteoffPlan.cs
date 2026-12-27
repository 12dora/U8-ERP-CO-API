using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一张被核销单据（见 ArapWriteoffMerge）：过了闸门之后的单号、日期、核销前余额和各行余额。
    internal sealed class WriteoffTarget
    {
        public WriteoffKind Kind;
        public int Id;
        // 第一个 vouch 的 iinvid（= 往来明细 iBVid）；整张（含应收单、应付单）为 0。
        public int Line;
        // 报文里这张单据的 vouch（iinvid → 金额）和 vouch 的 hxstyle（按行核销账套上的发票为 "3"，否则不写），由 ArapWriteoffMerge.Shape 定；
        // Vouchs 为 null 时一个 vouch（Line, Amount）。
        public List<KeyValuePair<int, decimal>> Vouchs;
        public string Style;
        // 逐行核对的目标（行 → 金额）：请求按行给时有；整张时为 null，只核对合计、不为负、不增加。
        public SortedDictionary<int, decimal> Expect;
        public string Code;
        public string VType;
        public string Date;
        public decimal Amount;
        // 退款单核销红字单据（ar_refund / ap_refund）：往来明细余额为负，核销后取相反数按正数核对。
        public bool Refund;
        // 整张单据的未核销余额（各行之和；退款核销时为红字余额的相反数）。
        public decimal Before;
        // 核销前各行余额（iBVid → 余额，含为 0 的行）；Applied 是 Save 之后在事务里算出的每行核销额。
        public SortedDictionary<int, decimal> LineBefore;
        public SortedDictionary<int, decimal> Applied;
        // 表头（数据权限按它的往来单位、部门、业务员）。
        public Dictionary<string, object> Head;
        // 账套 iHxRule != 0 时供核销报文写入的规则字段（部门、业务员、合同、订单、项目、发货单）。
        public Dictionary<string, string> RuleFields;
    }

    // 过了闸门的核销计划：收付款单一行 + 若干目标。Head 是收付款单表头（数据权限按它）。
    internal sealed class WriteoffPlan
    {
        public string Flag;
        public int ReceiptId;
        public string ReceiptKind;
        public string ReceiptType;
        public bool Refund;
        public string ReceiptCode;
        public string ReceiptDate;
        public string Dw;
        // 收付款单的币种（表头为空按本位币）和汇率；被核销单据必须同币种，汇率可以不同，核销行一律按收付款单的汇率。
        public string Currency;
        public decimal Rate;
        public int Line;
        public bool Prepay;
        public decimal RemainBefore;
        // 账套的核销方式是按行核销（应收 iGatherVertStyle / 应付 iDealVertStyle 为 3）：按行项每行一个 vouch，见 ArapWriteoffMerge。
        public bool LineMode;
        // Save 之前该收付款单最大的行主键：预收 / 预付行核销时 U8 可能另插 Ap_CloseBills 行，核对时把新行一并算上。
        public int LineMax;
        public decimal Sum;
        public string CancelNo;
        public int RuleMask;
        public Dictionary<string, string> RuleFields;
        public Dictionary<string, object> Head;
        public List<WriteoffTarget> Targets;

        public string Side
        {
            get { return Flag == "AP" ? "应付" : "应收"; }
        }
    }

    // 核销的闸门：在事务里、带锁读收付款单和各目标单据之后，调用 U8 之前。
    // 以 AR / AP 登录时 U8 的 Save 不查日期（启用日期、结账）、期间、锁（只在 PO 登录时查），这些由桥自己查。
    // 单据不存在 404；line_id 不属于本单 400；审批流 409 workflow_enabled；其余拒绝 409 state_mismatch，
    // 包括币种与收付款单不一致。单据汇率与收付款单不同照样核销（同 U8：核销行按收付款单汇率，汇兑差额留给期末汇兑损益 9M，
    // 本接口不做 9M）。U8 的 Locked_by_Other（LockVouch 表）没有研究，不查（docs/limitations.md）。
    internal static class ArapWriteoffGate
    {
        public static WriteoffPlan Plan(object conn, WriteoffAsk ask, DateTime day, string acc)
        {
            string local = WriteoffSql.LocalCurrency(conn);
            WriteoffPlan plan = Receipt(conn, ask, day, local);
            plan.LineMode = WriteoffSql.LineMode(conn, plan.Flag);
            plan.RuleMask = AutoWriteoffSql.RuleMask(conn, plan.Flag);
            if (plan.RuleMask != 0)
            {
                plan.RuleFields = WriteoffSql.ReceiptRuleFields(conn, plan.ReceiptId, plan.Line);
            }
            // 同一张单据的各项归成一个目标；vouch 怎么拆见 ArapWriteoffMerge.Shape。
            foreach (WriteoffDocAsk doc in ArapWriteoffMerge.Merge(ask.Items))
            {
                WriteoffTarget t = Target(conn, plan, doc, day, local);
                plan.Targets.Add(t);
                plan.Sum += t.Amount;
            }
            if (plan.Sum > plan.RemainBefore)
            {
                throw State("核销金额合计超过收付款单该行的未核销余额 " + Money(plan.RemainBefore));
            }
            OpenDay(conn, plan.Flag, plan.Side, day, acc);
            return plan;
        }

        // 核销日期不早于应收（应付）系统启用日期；所在会计期间按 UFSYSTEM..UA_Period 定（U8 Save 同一查询，
        // 不一定是自然月），GL_mend 上该期应收（应付）未结账。
        static void OpenDay(object conn, string flag, string side, DateTime day, string acc)
        {
            DateTime start;
            if (WriteoffSql.StartDate(conn, flag, out start) && day < start)
            {
                throw State("核销日期早于" + side + "系统启用日期 " + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
            int[] period = WriteoffSql.PeriodOf(conn, acc, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (period == null)
            {
                throw State("核销日期不在 U8 的会计期间内");
            }
            if (WriteoffSql.Closed(conn, flag, period[0], period[1]))
            {
                throw Reasons.State(side + "已结账", Reasons.PeriodClosed);
            }
        }

        // 审批流控制的单据 409 workflow_enabled，网络锁 409。
        public static void Usable(Dictionary<string, object> head, string what)
        {
            if (CoRows.FlagOf(head, "wf"))
            {
                throw new BridgeException(409, "workflow_enabled", what + "受审批流控制，不能通过接口核销");
            }
            if (CoRows.FlagOf(head, "locked"))
            {
                throw State(what + "正被其他操作锁定");
            }
        }

        static WriteoffPlan Receipt(object conn, WriteoffAsk ask, DateTime day, string local)
        {
            Dictionary<string, object> head = WriteoffSql.Receipt(conn, ask.ReceiptId);
            string vtype = ArapWriteoffReq.ReceiptVouchType(ask.ReceiptKind);
            if (head == null || CoRows.Col(head, "flag") != ask.Flag || CoRows.Col(head, "vtype") != vtype)
            {
                throw new BridgeException(404, "not_found", ArapWriteoffReq.ReceiptTitle(ask.ReceiptKind) + "不存在");
            }
            WriteoffPlan plan = new WriteoffPlan();
            plan.Flag = ask.Flag;
            plan.Head = head;
            plan.ReceiptId = ask.ReceiptId;
            plan.ReceiptKind = ask.ReceiptKind;
            plan.ReceiptType = vtype;
            plan.Refund = ArapWriteoffReq.IsRefund(ask.ReceiptKind);
            plan.ReceiptCode = CoRows.Col(head, "code");
            plan.ReceiptDate = CoRows.Col(head, "vdate");
            plan.Dw = CoRows.Col(head, "cDwCode");
            plan.Currency = Cur(head, local);
            CurrencyCalc.RequireMultiply(conn, plan.Currency);
            plan.Targets = new List<WriteoffTarget>();
            if (CoRows.Col(head, "auditor").Length == 0)
            {
                throw State("收付款单未审核");
            }
            Usable(head, "收付款单");
            if (WriteoffSql.ReceiptOtherPartner(conn, plan.Flag, plan.ReceiptType, plan.ReceiptCode, plan.Dw) != null)
            {
                throw State("收付款单 " + plan.ReceiptCode + " 的往来明细余额不在表头往来单位名下，可能已做并账，请在 U8 客户端核销");
            }
            plan.Rate = ReceiptRate(head, plan.Currency, local);
            NotBefore(plan.ReceiptDate, day, "收付款单");
            PickLine(conn, plan, ask.ReceiptLine);
            return plan;
        }

        static void PickLine(object conn, WriteoffPlan plan, int want)
        {
            Dictionary<string, object> hit = null;
            int open = 0;
            foreach (Dictionary<string, object> row in WriteoffSql.ReceiptRows(conn, plan.ReceiptId))
            {
                bool positive = WriteoffSql.Num(CoRows.Col(row, "rem_f")) > 0;
                if (want > 0 ? CoRows.AsId(CoRows.Col(row, "line")) == want : positive)
                {
                    hit = row;
                    open++;
                }
            }
            if (want > 0 && hit == null)
            {
                throw new BridgeException(400, "bad_request", "明细行不存在");
            }
            if (open > 1)
            {
                throw new BridgeException(400, "bad_request", "收付款单有多行未核销余额，请指定 receipt.line_id");
            }
            decimal remain = hit == null ? 0m : WriteoffSql.Num(CoRows.Col(hit, "rem_f"));
            if (remain <= 0)
            {
                throw State("收付款单没有未核销余额");
            }
            plan.Line = CoRows.AsId(CoRows.Col(hit, "line"));
            plan.Prepay = CoRows.FlagOf(hit, "prepay");
            plan.RemainBefore = remain;
        }

        static WriteoffTarget Target(object conn, WriteoffPlan plan, WriteoffDocAsk item, DateTime day, string local)
        {
            WriteoffKind kind = WriteoffKind.Of(item.Kind);
            Dictionary<string, object> head = WriteoffSql.Head(conn, kind, item.Id);
            string vtype = CoRows.Col(head, "vtype");
            bool flagOk = kind.LineSql != null || CoRows.Col(head, "flag") == kind.Flag;
            if (head == null || !flagOk || Array.IndexOf(kind.Types, vtype) < 0)
            {
                throw new BridgeException(404, "not_found", kind.Title + "不存在");
            }
            WriteoffTarget t = new WriteoffTarget();
            t.Kind = kind;
            t.Id = item.Id;
            t.Amount = item.Amount;
            t.Refund = plan.Refund;
            t.Code = CoRows.Col(head, "code");
            t.VType = vtype;
            t.Date = CoRows.Col(head, "vdate");
            t.Head = head;
            string partner = CoRows.Col(head, "auditor").Length == 0 ? null
                : WriteoffSql.Partner(conn, kind.Flag, vtype, t.Code);
            if (partner == null)
            {
                throw State(kind.Title + " " + t.Code + " 未" + plan.Side + "审核");
            }
            if (!string.Equals(partner.Trim(), plan.Dw, StringComparison.OrdinalIgnoreCase))
            {
                throw State(kind.Title + " " + t.Code + " 的往来单位与收付款单不一致");
            }
            Usable(head, kind.Title + " " + t.Code);
            Same(plan, head, kind.Title + " " + t.Code, local);
            NotBefore(t.Date, day, kind.Title + " " + t.Code);
            Balances(conn, plan, t, item.Lines.Keys);
            if (t.Amount > t.Before)
            {
                throw State(kind.Title + " " + t.Code + " 的核销金额超过未核销余额 " + Money(t.Before));
            }
            ArapWriteoffMerge.Shape(t, item, plan.LineMode);
            if (plan.RuleMask != 0)
            {
                t.RuleFields = CheckRuleMatch(conn, plan, t);
            }
            return t;
        }

        // iHxRule != 0 时：多行单据在启用规则位上各行值不同则拒绝；与收付款单行的掩码键不一致则 409 拒绝。
        static Dictionary<string, string> CheckRuleMatch(object conn, WriteoffPlan plan, WriteoffTarget t)
        {
            List<Dictionary<string, string>> rows = WriteoffSql.TargetRuleRows(conn, plan.Flag, t.VType, t.Code, plan.Dw);
            Dictionary<string, string> first = rows.Count > 0 ? rows[0] : new Dictionary<string, string>(StringComparer.Ordinal);
            string targetKey = ArapAutoWriteoffPlan.RuleKey(first, plan.RuleMask);
            for (int i = 1; i < rows.Count; i++)
            {
                if (ArapAutoWriteoffPlan.RuleKey(rows[i], plan.RuleMask) != targetKey)
                {
                    throw State(t.Kind.Title + " " + t.Code + " 各行的核销规则字段不一致，不能按当前核销规则核销");
                }
            }
            string receiptKey = ArapAutoWriteoffPlan.RuleKey(plan.RuleFields, plan.RuleMask);
            if (receiptKey != targetKey)
            {
                throw State(t.Kind.Title + " " + t.Code + " 的核销规则字段与收付款单不一致");
            }
            return first;
        }

        // 余额按整张单据：各行余额之和（应收单、应付单只有整单 0 一行）。发票给了 line_id 要属于本单，否则 400；
        // 发票没有一行有余额 409。
        static void Balances(object conn, WriteoffPlan plan, WriteoffTarget t, IEnumerable<int> lines)
        {
            foreach (int want in lines)
            {
                if (!WriteoffSql.LineOf(conn, t.Kind, want, t.Id))
                {
                    throw new BridgeException(400, "bad_request", "明细行不存在");
                }
            }
            t.LineBefore = Signed(WriteoffSql.LineBalances(conn, plan.Flag, t.VType, t.Code, plan.Dw), plan.Refund);
            t.Before = ArapWriteoffMerge.Total(t.LineBefore);
            if (t.Before <= 0m || (t.Kind.LineSql != null && ArapWriteoffMerge.FirstOpen(t.LineBefore) == 0))
            {
                throw State(t.Kind.Title + " " + t.Code + " 没有未核销余额");
            }
        }

        // 退款单核销红字单据时把负的往来余额取反，后续全按正数算和核对。
        internal static SortedDictionary<int, decimal> Signed(SortedDictionary<int, decimal> raw, bool refund)
        {
            if (!refund)
            {
                return raw;
            }
            SortedDictionary<int, decimal> flipped = new SortedDictionary<int, decimal>();
            foreach (KeyValuePair<int, decimal> kv in raw)
            {
                flipped[kv.Key] = -kv.Value;
            }
            return flipped;
        }

        // 币种：表头为空按本位币。
        static string Cur(Dictionary<string, object> head, string local)
        {
            string cur = CoRows.Col(head, "cur");
            return cur.Length == 0 ? local : cur;
        }

        // 收付款单的汇率：本位币必须是 1，外币必须大于 0。
        static decimal ReceiptRate(Dictionary<string, object> head, string cur, string local)
        {
            decimal rate = WriteoffSql.Num(CoRows.Col(head, "rate"));
            bool home = string.Equals(cur, local, StringComparison.Ordinal);
            if (home ? rate != 1m : rate <= 0m)
            {
                throw State("收付款单的汇率无效（" + (home ? "本位币汇率应为 1" : "外币汇率应大于 0") + "）");
            }
            return rate;
        }

        // 被核销单据与收付款单同币种（汇率不比：单据汇率常与收付款单不同，U8 按收付款单汇率核销）。
        static void Same(WriteoffPlan plan, Dictionary<string, object> head, string what, string local)
        {
            if (!string.Equals(Cur(head, local), plan.Currency, StringComparison.Ordinal))
            {
                throw State(what + " 的币种与收付款单不一致");
            }
        }

        static void NotBefore(string date, DateTime day, string what)
        {
            DateTime at;
            if (DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out at) && at > day)
            {
                throw State("核销日期早于" + what + "的日期 " + date);
            }
        }

        public static string Money(decimal value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static BridgeException State(string message)
        {
            return new BridgeException(409, "state_mismatch", message);
        }
    }
}
