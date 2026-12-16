using System;
using System.Collections.Generic;

namespace U8Co
{
    // 期间损益结转的一次请求：请求与跳过的定义（Base，同自定义转账的计划）、要生成的凭证（按收入 / 支出、类别、本年利润科目分组，
    // 收入在前，同 12f4f11 的分组）、本期已有的期间损益凭证（补生成用）和 U8 结转前的提示。
    internal sealed class GlPnlPlan
    {
        public GlTransferPlan Base;
        // 合格的定义对 {转账序号, 类别, 损益科目, 本年利润科目}，按转账序号（GlTransferPnl.Pairs）。
        public List<string[]> Pairs = new List<string[]>();
        // 分组后的凭证；U8 生成为空的组在生成后去掉（GlPnlNet），剩下的才保存。
        public List<GlPnlVoucher> Vouchers = new List<GlPnlVoucher>();
        // 本期已有的未作废期间损益凭证 {类别-凭证号, 类别, 凭证号, 收入 / 支出 / 空串}（GlTransferPnlDone.Existing）。
        public List<string[]> Done = new List<string[]>();
        // 科目编码与项目大类（分组按科目性质；分录核对的数据权限用）。
        public GlTransferCodes Codes;
        // U8 CheckSyJZ 的提示（之前月份有未记账凭证等），照样结转，成功响应的 message 带出；没有时为空串。
        public string Notice = "";
        // 手工编号（bProofSndSprt）时各类别的下一个凭证号（保存前按顺序分配）。
        public Dictionary<string, int> NextNo = new Dictionary<string, int>(StringComparer.Ordinal);
        public bool Manual;

        public GlTransferAsk Ask
        {
            get { return Base.Ask; }
        }
    }

    // 一张期间损益凭证：收入（贷方性质的损益科目）或支出（借方性质），一个类别、一个本年利润科目；U8 只按这组定义对生成
    //（同 U8 界面按「收入 / 支出」筛选后生成）。生成后带 U8 的分录、外部业务号和 JSON；保存后带回读的行。
    internal sealed class GlPnlVoucher
    {
        public string Pack = "";
        public string Sign = "";
        public string Profit = "";
        public List<string[]> Pairs = new List<string[]>();
        public int No;
        public string OutNo = "";
        public List<GlFxLine> Lines = new List<GlFxLine>();
        public string Json = "";
        public List<Dictionary<string, object>> Rows;
    }

    // 期间损益结转登录后的闸门（只读 SQL，在请求连接上），顺序同 12f4f11：总账未结账 → 本期没有未作废的未记账凭证
    // （GlTransfer.Gates）→ 结转定义（不合格的跳过）→ 定义科目的数据权限 → 分组。本期已有期间损益凭证的判断在 U8 生成之后
    //（GlTransferPnlDone.Filter：只补生成缺的那一类）。核对模式（exclude_existing，只能预演）不查闸门，列出已有的结转凭证（excluded）。
    internal static class GlPnlCheck
    {
        public static GlPnlPlan Prepare(WorkContext ctx, GlTransferAsk ask, PermContext perm)
        {
            object conn = ctx.Conn;
            GlPnlPlan plan = new GlPnlPlan();
            plan.Base = new GlTransferPlan();
            plan.Base.Ask = ask;
            plan.Base.Perm = perm;
            plan.Base.Date = VoucherDate(ask, GlState.LoginDate(ctx));
            plan.Base.Maker = GlState.Operator(ctx);
            plan.Codes = GlTransferCodes.Load(conn, ask.Year);
            if (ask.Exclude)
            {
                GlTransferBal.Excluded(conn, plan.Base, "");
            }
            else
            {
                GlTransfer.Gates(conn, ask);
                plan.Done = GlTransferPnlDone.Existing(conn, ask, plan.Codes);
            }
            plan.Pairs = GlTransferPnl.Load(conn, plan.Base, plan.Codes);
            // 数据权限：定义里的科目在 U8 取数之前查（GlTransferPerm）。
            GlTransferPerm.Pairs(perm, plan.Pairs);
            plan.Vouchers = Groups(plan.Pairs, plan.Codes);
            // 类别不存在 400（同 12f4f11 的 GlState.SignSeq），在调用 U8 之前查。
            foreach (GlPnlVoucher v in plan.Vouchers)
            {
                GlState.SignSeq(conn, v.Sign);
            }
            Numbers(conn, plan);
            return plan;
        }

        // 按（收入 / 支出、类别、本年利润科目）分组，收入在前，组内按转账序号（12f4f11 的 GlTransferPnl.Assemble）。
        internal static List<GlPnlVoucher> Groups(List<string[]> pairs, GlTransferCodes codes)
        {
            List<string> order = new List<string>();
            Dictionary<string, GlPnlVoucher> map = new Dictionary<string, GlPnlVoucher>(StringComparer.Ordinal);
            foreach (string[] pair in pairs)
            {
                string pack = codes.DebitNature(pair[2]) ? GlTransferPnl.Expense : GlTransferPnl.Income;
                string key = (pack == GlTransferPnl.Income ? "0" : "1") + "\n" + pair[1] + "\n" + pair[3];
                GlPnlVoucher v;
                if (!map.TryGetValue(key, out v))
                {
                    v = new GlPnlVoucher();
                    v.Pack = pack;
                    v.Sign = pair[1];
                    v.Profit = pair[3];
                    map[key] = v;
                    order.Add(key);
                }
                v.Pairs.Add(pair);
            }
            order.Sort(StringComparer.Ordinal);
            List<GlPnlVoucher> list = new List<GlPnlVoucher>();
            foreach (string key in order)
            {
                list.Add(map[key]);
            }
            return list;
        }

        // 手工编号时每个类别的起始凭证号（同一类别的第二张顺延，Assign）；自动编号由 U8 保存时取号。
        static void Numbers(object conn, GlPnlPlan plan)
        {
            foreach (GlPnlVoucher v in plan.Vouchers)
            {
                if (plan.NextNo.ContainsKey(v.Sign))
                {
                    continue;
                }
                bool manual;
                plan.NextNo[v.Sign] = GlFxCheck.Number(conn, plan.Ask.Year, plan.Ask.Period, v.Sign, 0, out manual);
                plan.Manual = manual;
            }
        }

        // 生成成功的凭证按顺序取号（手工编号）；自动编号为 0。
        internal static void Assign(GlPnlPlan plan, GlPnlVoucher v)
        {
            int next;
            if (!plan.Manual || !plan.NextNo.TryGetValue(v.Sign, out next))
            {
                v.No = 0;
                return;
            }
            v.No = next;
            plan.NextNo[v.Sign] = next + 1;
        }

        // U8 生成之后：去掉没有非零分录的组（GlFx.Totals，同 12f4f11 只按有金额的余额生成）；已有期间损益凭证时只留缺的那一类（冲突 409）；一张都没有时 409（同 12f4f11 的文字）。
        internal static void Settle(GlPnlPlan plan)
        {
            List<GlPnlVoucher> made = new List<GlPnlVoucher>();
            List<string> packs = new List<string>();
            foreach (GlPnlVoucher v in plan.Vouchers)
            {
                decimal debit;
                decimal credit;
                if (GlFx.Totals(v.Lines, out debit, out credit))
                {
                    made.Add(v);
                    packs.Add(v.Pack);
                }
            }
            plan.Vouchers = made;
            // 没有合格的定义对时不查已有凭证（同 12f4f11：直接报没有生成凭证）。
            if (plan.Pairs.Count > 0)
            {
                GlTransferPnlDone.Filter(packs, plan.Done, plan.Base.Existing, plan.Ask.AllowRepeat);
            }
            if (made.Count == 0)
            {
                GlTransferPlan b = plan.Base;
                throw GlState.Refuse(b.Skipped.Count > 0 ? "没有生成凭证：" + b.SkipText() : "没有需要结转的金额");
            }
        }

        // 凭证日期：请求给了就用；否则取期间最后一天，但它晚于登录日期、且登录日期在该期间内时取登录日期
        //（U8 保存时拒绝晚于系统日期的凭证「日期不能滞后系统日期」，当月结转不能用月末）。
        internal static string VoucherDate(GlTransferAsk ask, string login)
        {
            if (ask.Date.Length > 0)
            {
                return ask.Date;
            }
            string last = GlTransferReq.LastDay(ask.Year, ask.Period);
            string month = last.Substring(0, 8);
            string day = login ?? "";
            if (string.CompareOrdinal(last, day) > 0 && day.Length == 10 && day.StartsWith(month, StringComparison.Ordinal))
            {
                return day;
            }
            return last;
        }

        // 保存前：先查全部凭证全部分录的数据权限（同 12f4f11 的 GlTransferPerm.Lines，403 不带金额），再逐张做 409 核对。
        internal static void CheckAll(object conn, GlPnlPlan plan)
        {
            foreach (GlPnlVoucher v in plan.Vouchers)
            {
                foreach (GlFxLine line in v.Lines)
                {
                    GlTransferPerm.Check(plan.Base.Perm, line.Account, line.Aux, plan.Codes);
                }
            }
            foreach (GlPnlVoucher v in plan.Vouchers)
            {
                Check(conn, plan, v);
            }
        }

        // 每张凭证：分录的数据权限、借贷平衡、行数（GlFx.CheckLines）、必填辅助核算（CheckAux）、制单序时（同 12f4f11 的 GlCheck.Order）。
        internal static void Check(object conn, GlPnlPlan plan, GlPnlVoucher v)
        {
            string name = Name(v);
            GlFx.CheckLines(plan.Base.Perm, v.Lines, name, plan.Codes, true);
            CheckAux(plan.Codes, v.Lines);
            GlKey key = new GlKey();
            key.Year = plan.Ask.Year;
            key.Period = plan.Ask.Period;
            key.Sign = v.Sign;
            GlCheck.Order(conn, key, plan.Base.Date, false);
        }

        static readonly int[] AuxReqIndex = new int[] { 0, 1, 2, 3, 5 };
        static readonly string[] AuxReqLabel = new string[] { "部门", "人员", "客户", "供应商", "项目" };

        // 生成分录缺少科目必填辅助核算时在保存前（含预演）统一拦下，避免多张凭证保存到一半才被 U8 拒绝。
        internal static void CheckAux(GlTransferCodes codes, List<GlFxLine> lines)
        {
            if (codes == null)
            {
                return;
            }
            foreach (GlFxLine line in lines)
            {
                List<int> missing = MissingSlots(codes, line);
                if (missing.Count > 0)
                {
                    throw GlState.Refuse(MissingAuxText(codes, lines, line.Account, missing));
                }
            }
        }

        static List<int> MissingSlots(GlTransferCodes codes, GlFxLine line)
        {
            bool[] req = codes.Required(line.Account);
            List<int> missing = new List<int>();
            for (int k = 0; k < AuxReqIndex.Length; k++)
            {
                int slot = AuxReqIndex[k];
                if (req[slot] && string.IsNullOrEmpty(line.Aux[slot]))
                {
                    missing.Add(slot);
                }
            }
            return missing;
        }

        static string MissingAuxText(GlTransferCodes codes, List<GlFxLine> lines, string account, List<int> missing)
        {
            List<string> labels = new List<string>();
            for (int k = 0; k < AuxReqIndex.Length; k++)
            {
                if (missing.Contains(AuxReqIndex[k]))
                {
                    labels.Add(AuxReqLabel[k]);
                }
            }
            List<string> lacking = LackingSources(codes, lines, account, missing);
            string extra = lacking.Count == 0 ? "" : "；缺少该维度的损益科目：" + BriefList(lacking);
            return "U8 生成的分录缺少必填辅助核算（科目 " + account + "：" + string.Join("/", labels.ToArray())
                + extra + "），请在 U8 客户端结转";
        }

        static List<string> LackingSources(GlTransferCodes codes, List<GlFxLine> lines, string account, List<int> missing)
        {
            List<string> list = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GlFxLine line in lines)
            {
                if (line.Account.Equals(account, StringComparison.OrdinalIgnoreCase) || !seen.Add(line.Account))
                {
                    continue;
                }
                if (LacksAny(codes.Required(line.Account), missing))
                {
                    list.Add(line.Account);
                }
            }
            return list;
        }

        static bool LacksAny(bool[] req, List<int> missing)
        {
            foreach (int slot in missing)
            {
                if (!req[slot])
                {
                    return true;
                }
            }
            return false;
        }

        static string BriefList(List<string> items)
        {
            if (items.Count <= 5)
            {
                return string.Join("、", items.ToArray());
            }
            string[] head = new string[5];
            items.CopyTo(0, head, 0, 5);
            return string.Join("、", head) + " 等 " + items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 个";
        }

        internal static string Name(GlPnlVoucher v)
        {
            return "期间损益结转（" + (v.Pack == GlTransferPnl.Income ? "收入" : "支出") + "）";
        }
    }
}
