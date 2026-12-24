using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 汇兑损益结转的一张凭证：请求、闸门查出的科目和类别、组件算出的分录、序列化好的凭证（Json）。
    internal sealed class GlFxPlan
    {
        public GlFxAsk Ask;
        public PermContext Perm;
        // 凭证日期 = 登录日期（U8 的汇兑损益凭证取登录日期，不是月末）。
        public string Date = "";
        public string Maker = "";
        public string FxAccount = "";
        public List<string> Accounts = new List<string>();
        public string Sign = "";
        // 手工编号（bProofSndSprt）时桥给的凭证号；自动编号时为 0，由 U8 保存时取号。
        public bool Manual;
        public int No;
        // GetHdSyJZCreateData 生成的外部业务号 coutno_id（回读按它找凭证）。
        public string OutNo = "";
        public List<GlFxLine> Lines = new List<GlFxLine>();
        public string Json = "";
    }

    // 一行分录（组件算出的或回读的）。Aux 下标同 GlTransferBal.AuxCols：部门、人员、客户、供应商、项目大类、项目。
    internal sealed class GlFxLine
    {
        public int Entry;
        public string Account = "";
        public string Currency = "";
        public decimal Debit;
        public decimal Credit;
        public decimal Fc;
        public decimal Rate;
        public string[] Aux = new string[6];

        public Dictionary<string, object> ToMap()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["entry"] = Entry;
            map["account"] = Account;
            map["debit"] = Debit;
            map["credit"] = Credit;
            map["currency"] = Currency;
            map["fc_amount"] = Fc;
            map["rate"] = Rate;
            return map;
        }
    }

    // 汇兑损益结转登录后的闸门（只读 SQL，在请求连接上）。顺序：登录日期在期间内（400）→ 总账未结账（409 period_closed）
    // → 本期没有未作废的汇兑损益凭证 → 汇兑损益科目 → 结转科目 → 数据权限 → 调整汇率 → 凭证类别 → 凭证号。
    internal static class GlFxCheck
    {
        const string RangeSql = "SELECT CONVERT(varchar(10), dBegin, 23) b, CONVERT(varchar(10), dEnd, 23) e FROM UFSYSTEM..UA_Period"
            + " WHERE cAcc_Id=? AND iYear=? AND iId=?";
        const string ClosedSql = "SELECT CONVERT(varchar(1), ISNULL(bflag,0)) f FROM GL_mend WHERE iyear=? AND iperiod=?";
        const string DoneSql = "SELECT TOP 1 csign + N'-' + CONVERT(varchar(12), ino_id) k FROM GL_accvouch"
            + " WHERE iyear=? AND iperiod=? AND coutsign=? AND ISNULL(iflag,0)<>1 ORDER BY csign, ino_id";
        const string FxCodeSql = "SELECT ccode, CONVERT(varchar(1), ISNULL(bend,0)) bend, ISNULL(cexch_name,'') cexch_name,"
            + " ISNULL(cmeasure,'') cmeasure FROM code WHERE iyear=? AND itrans=5";
        // 有外币核算的末级、未封存科目；cother 是受控系统（AR / AP / …）。
        const string CurrencySql = "SELECT ccode, cexch_name, ISNULL(cother,'') cother FROM code WHERE iyear=? AND bend=1"
            + " AND ISNULL(cexch_name,'')<>'' AND ISNULL(bclose,0)=0 ORDER BY ccode";
        const string RateSql = "SELECT DISTINCT cexch_name FROM exch WHERE iyear=? AND iperiod=? AND itype=3 AND ISNULL(nflat,0)<>0";
        const string SignSql = "SELECT TOP 1 csign FROM GL_bautotran WHERE itype=50 AND ISNULL(csign,'')<>'' ORDER BY ctran_id, inid";
        const string MaxNoSql = "SELECT CONVERT(varchar(12), MAX(n)) n FROM (SELECT MAX(ino_id) n FROM GL_accvouch"
            + " WHERE iyear=? AND iperiod=? AND csign=? UNION ALL SELECT MAX(ino_id) FROM GL_mvcontrol"
            + " WHERE iyear=? AND iperiod=? AND csign=?) t";
        const string NoUsedSql = "SELECT TOP 1 'x' x FROM GL_accvouch WHERE iyear=? AND iperiod=? AND csign=? AND ino_id=?";
        const int MaxCodes = 20000;

        public static GlFxPlan Prepare(WorkContext ctx, GlFxAsk ask, PermContext perm)
        {
            object conn = ctx.Conn;
            GlFxPlan plan = new GlFxPlan();
            plan.Ask = ask;
            plan.Perm = perm;
            plan.Date = GlState.LoginDate(ctx);
            plan.Maker = GlState.Operator(ctx);
            InPeriod(conn, ctx.Item.Acc ?? "", ask, plan.Date);
            Open(conn, ask);
            if (!ask.AllowRepeat)
            {
                string done = Rows.Scalar(conn, DoneSql, new object[] { ask.Year, ask.Period, GlFxReq.OutSign });
                if (done != null)
                {
                    throw GlState.Refuse("本期已经做过汇兑损益结转（" + done.Trim() + "），如需重做请先作废并删除该凭证");
                }
            }
            plan.FxAccount = FxAccount(Rows.Query(conn, FxCodeSql, new object[] { ask.Year }, 10));
            List<string[]> codes = Currencies(Rows.Query(conn, CurrencySql, new object[] { ask.Year }, MaxCodes));
            plan.Accounts = Pick(codes, ask.Accounts);
            List<string> touched = new List<string>(plan.Accounts);
            touched.Add(plan.FxAccount);
            GlTransferPerm.Accounts(perm, touched);
            Rates(conn, ask, Needed(codes, plan.Accounts));
            plan.Sign = ask.Sign.Length > 0 ? ask.Sign : DefaultSign(conn);
            GlState.SignSeq(conn, plan.Sign);
            plan.No = Number(conn, ask.Year, ask.Period, plan.Sign, ask.No, out plan.Manual);
            return plan;
        }

        // U8 以登录日期作凭证日期：登录日期必须在所结转的期间内。
        static void InPeriod(object conn, string acc, GlFxAsk ask, string date)
        {
            Dictionary<string, object> row = Rows.One(conn, RangeSql, new object[] { acc, ask.Year, ask.Period });
            if (row == null)
            {
                throw GlState.Refuse("账套没有 " + GlTransferReq.Int(ask.Year) + " 年第 " + GlTransferReq.Int(ask.Period) + " 期");
            }
            string begin = GlSql.Col(row, "b");
            string end = GlSql.Col(row, "e");
            if (!Within(date, begin, end))
            {
                throw GlReq.Bad("登录日期 date 必须在 " + GlTransferReq.Int(ask.Year) + " 年第 " + GlTransferReq.Int(ask.Period) + " 期内（"
                    + begin + " 至 " + end + "）：U8 以登录日期作为汇兑损益凭证的日期", "date");
            }
        }

        internal static bool Within(string date, string begin, string end)
        {
            return begin.Length == 10 && end.Length == 10 && string.CompareOrdinal(date, begin) >= 0 && string.CompareOrdinal(date, end) <= 0;
        }

        static void Open(object conn, GlFxAsk ask)
        {
            string flag = Rows.Scalar(conn, ClosedSql, new object[] { ask.Year, ask.Period });
            if (flag == null)
            {
                throw GlState.Refuse("总账没有 " + GlTransferReq.Int(ask.Year) + " 年第 " + GlTransferReq.Int(ask.Period) + " 期");
            }
            if (flag.Trim() != "0")
            {
                throw new BridgeException(409, "period_closed", "该期间总账已结账，不能结转汇兑损益");
            }
        }

        // 汇兑损益科目（code.itrans=5）：U8 要求只有一个，末级、无外币核算、无数量核算。
        internal static string FxAccount(List<Dictionary<string, object>> rows)
        {
            if (rows.Count != 1)
            {
                throw GlState.Refuse(rows.Count == 0 ? "没有设置汇兑损益科目（科目档案「汇兑损益」类科目）"
                    : "汇兑损益科目设置了 " + GlTransferReq.Int(rows.Count) + " 个，U8 只允许一个");
            }
            Dictionary<string, object> row = rows[0];
            string code = GlSql.Col(row, "ccode");
            if (GlSql.Col(row, "bend") != "1" || GlSql.Col(row, "cexch_name").Length > 0 || GlSql.Col(row, "cmeasure").Length > 0)
            {
                throw GlState.Refuse("汇兑损益科目 " + code + " 必须是末级科目，且不能有外币核算、数量核算");
            }
            return code;
        }

        // {科目, 币种, 受控系统}。
        static List<string[]> Currencies(List<Dictionary<string, object>> rows)
        {
            List<string[]> list = new List<string[]>();
            foreach (Dictionary<string, object> row in rows)
            {
                list.Add(new string[] { GlSql.Col(row, "ccode"), GlSql.Col(row, "cexch_name"), GlSql.Col(row, "cother") });
            }
            return list;
        }

        // 应收、应付受控科目 U8 保存时拒绝（「不能使用【应收系统】的受控科目」），在应收应付的汇兑损益里处理。
        internal static bool Controlled(string other)
        {
            string text = (other ?? "").ToUpperInvariant();
            return text.IndexOf("AR", StringComparison.Ordinal) >= 0 || text.IndexOf("AP", StringComparison.Ordinal) >= 0;
        }

        // asked 为空：全部可结转的外币科目；否则逐个核对。
        internal static List<string> Pick(List<string[]> codes, List<string> asked)
        {
            List<string> list = new List<string>();
            if (asked.Count == 0)
            {
                foreach (string[] c in codes)
                {
                    if (!Controlled(c[2]))
                    {
                        list.Add(c[0]);
                    }
                }
                if (list.Count == 0)
                {
                    throw GlState.Refuse("没有可结转汇兑损益的外币末级科目（应收、应付受控科目请用 arap/exchange_gain）");
                }
                return list;
            }
            for (int i = 0; i < asked.Count; i++)
            {
                string[] c = Find(codes, asked[i]);
                string at = "accounts[" + GlTransferReq.Int(i) + "]";
                if (c == null)
                {
                    throw GlReq.Bad("科目 " + asked[i] + " 不存在、不是末级、已封存或没有外币核算", at);
                }
                if (Controlled(c[2]))
                {
                    throw GlReq.Bad("科目 " + c[0] + " 是应收或应付系统的受控科目，U8 不允许在总账结转，请用 arap/exchange_gain", at);
                }
                list.Add(c[0]);
            }
            return list;
        }

        static string[] Find(List<string[]> codes, string code)
        {
            foreach (string[] c in codes)
            {
                if (c[0].Equals(code, StringComparison.OrdinalIgnoreCase))
                {
                    return c;
                }
            }
            return null;
        }

        // 所选科目用到的币种（去重，按出现顺序）。
        internal static List<string> Needed(List<string[]> codes, List<string> picked)
        {
            List<string> list = new List<string>();
            foreach (string code in picked)
            {
                string[] c = Find(codes, code);
                if (c != null && !list.Contains(c[1]))
                {
                    list.Add(c[1]);
                }
            }
            return list;
        }

        // U8 按期间的调整汇率（exch.itype=3）折算期末外币余额。
        static void Rates(object conn, GlFxAsk ask, List<string> currencies)
        {
            HashSet<string> have = new HashSet<string>(StringComparer.Ordinal);
            foreach (Dictionary<string, object> row in Rows.Query(conn, RateSql, new object[] { ask.Year, ask.Period }, 1000))
            {
                have.Add(GlSql.Col(row, "cexch_name"));
            }
            List<string> missing = new List<string>();
            foreach (string c in currencies)
            {
                if (!have.Contains(c))
                {
                    missing.Add(c);
                }
            }
            if (missing.Count > 0)
            {
                throw GlState.Refuse("本期没有调整汇率（" + string.Join("、", missing.ToArray()) + "），请先在 U8 汇率档案里录入");
            }
        }

        static string DefaultSign(object conn)
        {
            string sign = Rows.Scalar(conn, SignSql, new object[0]);
            if (sign == null || sign.Trim().Length == 0)
            {
                sign = GlSign.Only(conn);
            }
            if (sign == null)
            {
                throw GlState.Refuse("U8 的汇兑损益结转定义没有设置凭证类别，请传 sign");
            }
            return sign.Trim();
        }

        // 手工编号（总账选项 bProofSndSprt）时凭证号由桥给：asked 为 0 取本期该类别已用和正在填制的最大号 + 1，否则核对 asked
        // 未被占用；自动编号时 U8 保存时取号（返回 0），不许指定 no。汇兑损益、期间损益结转（GlPnlCheck）、总账新增（GlSaveSvc）共用。
        internal static int Number(object conn, int year, int period, string sign, int asked, out bool manual)
        {
            return CheckNumber(conn, KeyOf(year, period, sign, asked), out manual, false);
        }

        // 应收 / 应付制单指定凭证号：手工编号、不大于当前最大号 + 1、未被占用且未被编辑，任一不符一律 409 state_mismatch。
        internal static int SpecificNumber(object conn, int year, int period, string sign, int asked)
        {
            bool manual;
            return CheckNumber(conn, KeyOf(year, period, sign, asked), out manual, true);
        }

        static GlKey KeyOf(int year, int period, string sign, int no)
        {
            GlKey key = new GlKey();
            key.Year = year;
            key.Period = period;
            key.Sign = sign;
            key.No = no;
            return key;
        }

        static int CheckNumber(object conn, GlKey key, out bool manual, bool strict)
        {
            manual = GlState.Option(conn, "bProofSndSprt", false);
            if (!manual)
            {
                if (key.No > 0)
                {
                    string msg = "账套是自动编号，凭证号由 U8 保存时取，不能指定 no";
                    throw strict ? GlState.Refuse(msg) : GlReq.Bad(msg, "no");
                }
                return 0;
            }
            if (key.No == 0)
            {
                return MaxNo(conn, key) + 1;
            }
            bool used = Rows.Scalar(conn, NoUsedSql, GlSql.KeyArgs(key)) != null;
            int max = strict ? MaxNo(conn, key) : 0;
            string err = NumberRefusal(manual, key, max, used, strict);
            if (err != null)
            {
                throw GlState.Refuse(err);
            }
            GlState.NotLocked(conn, key);
            return key.No;
        }

        static int MaxNo(object conn, GlKey key)
        {
            object[] args = new object[] { key.Year, key.Period, key.Sign, key.Year, key.Period, key.Sign };
            string max = Rows.Scalar(conn, MaxNoSql, args);
            int n;
            int.TryParse((max ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
            return n;
        }

        // 纯校验（自检可离线测）：自动编号、超过最大号 + 1（strict 时）或已被占用返回拒绝说明，否则 null。
        internal static string NumberRefusal(bool manual, GlKey key, int max, bool used, bool strict)
        {
            if (!manual)
            {
                return "账套是自动编号，凭证号由 U8 保存时取，不能指定 no";
            }
            if (used)
            {
                return "凭证号 " + key.Sign + "-" + GlTransferReq.Int(key.No) + " 已存在";
            }
            if (strict && key.No > max + 1)
            {
                return "指定的凭证号 " + key.Sign + "-" + GlTransferReq.Int(key.No) + " 超过当前最大号 + 1（"
                    + GlTransferReq.Int(max + 1) + "）";
            }
            return null;
        }
    }
}
