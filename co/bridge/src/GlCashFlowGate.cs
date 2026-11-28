using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 现金流量录入的闸门与回读（GlCashFlow 在事务里调用）。
    // 闸门：凭证存在（404）、各行状态一致、未作废、所在月份总账未结账（409 period_closed）、没人在编辑、
    // 请求的分录都在凭证上、现金流量项目存在且未关闭；数据权限同凭证查询（全部分录科目放行）。已审核、已记账的凭证照常允许。
    internal static class GlCashFlowGate
    {
        public const string PeriodCode = "period_closed";
        public const string ClosedText = "该月份总账已结账，不能修改现金流量";
        public const string Mismatch = "U8 保存的现金流量与请求不一致";
        const int MaxRows = 10000;

        const string LineSql = "SELECT v.inid, ISNULL(v.ccode,'') ccode, ISNULL(c.ccode_name,'') ccode_name,"
            + " ISNULL(v.cdept_id,'') dept, ISNULL(v.cperson_id,'') person, ISNULL(v.ccus_id,'') cus, ISNULL(v.csup_id,'') sup,"
            + " ISNULL(v.citem_class,'') icls, ISNULL(v.citem_id,'') item, CONVERT(varchar(12), v.isignseq) seq"
            + " FROM GL_accvouch v LEFT JOIN code c ON c.iyear=v.iyear AND c.ccode=v.ccode"
            + " WHERE v.iyear=? AND v.iperiod=? AND v.csign=? AND v.ino_id=? ORDER BY v.inid";
        const string MendSql = "SELECT CONVERT(varchar(1), ISNULL(bflag,0)) f FROM GL_mend WHERE iyear=? AND iperiod=?";
        const string ItemSql = "SELECT ISNULL(citemname,'') n FROM fitemss98 WHERE citemcode=? AND ISNULL(bclose,0)=0";
        const string CashSql = "SELECT inid, ISNULL(cCashItem,'') item, CONVERT(varchar(40), ISNULL(md,0)) md,"
            + " CONVERT(varchar(40), ISNULL(mc,0)) mc FROM GL_CashTable"
            + " WHERE iyear=? AND iPeriod=? AND iSignSeq=? AND iNo_id=?";

        public static GlCfVoucher Load(object conn, GlCfAsk ask, PermContext perm, PermRule rule)
        {
            GlCfVoucher v = new GlCfVoucher();
            v.Key = ask.Key;
            v.Head = GlState.Need(conn, ask.Key, false);
            v.Rows = Rows.Query(conn, LineSql, GlSql.KeyArgs(ask.Key), MaxRows);
            if (v.Rows.Count == 0)
            {
                throw new BridgeException(404, "not_found", "凭证不存在：" + ask.Key.Text());
            }
            // 数据权限先于状态闸门：没有权限时 403，不泄露作废、结账、编辑人。
            PermCheck.CheckVoucher(perm, rule, null, v.Rows);
            State(conn, v);
            v.Seq = GlSql.Int(v.Rows[0], "seq");
            v.Date = v.Head.Date;
            foreach (Dictionary<string, object> row in v.Rows)
            {
                v.Lines[GlSql.Int(row, "inid")] = row;
            }
            Entries(v, ask);
            Items(conn, v, ask);
            return v;
        }

        static void State(object conn, GlCfVoucher v)
        {
            if (v.Head.Mixed)
            {
                throw GlState.Refuse("凭证各行状态不一致，请在 U8 客户端处理");
            }
            if (v.Head.Flag == 1)
            {
                throw GlState.Refuse("作废凭证不能录入现金流量");
            }
            Period(conn, v.Key);
            GlState.NotLocked(conn, v.Key);
        }

        // 总账月末结账后报表已定稿，不再改现金流量（U8 组件自己不查期间）。
        internal static void Period(object conn, GlKey key)
        {
            string flag = Rows.Scalar(conn, MendSql, new object[] { key.Year, key.Period });
            if (flag == null)
            {
                throw GlState.Refuse("总账没有 " + Int(key.Year) + " 年第 " + Int(key.Period) + " 期");
            }
            if (flag.Trim() != "0")
            {
                throw new BridgeException(409, PeriodCode, ClosedText);
            }
        }

        static void Entries(GlCfVoucher v, GlCfAsk ask)
        {
            foreach (GlCfLine line in ask.Lines)
            {
                if (!v.Lines.ContainsKey(line.Entry))
                {
                    throw GlState.Refuse("凭证上没有第 " + Int(line.Entry) + " 条分录");
                }
            }
        }

        // 现金流量项目档案（fitemss98，类别在 fitemss98class）：存在且未关闭，同新增凭证的检查。名称写进 U8 的行。
        static void Items(object conn, GlCfVoucher v, GlCfAsk ask)
        {
            foreach (GlCfLine line in ask.Lines)
            {
                foreach (GlFlow flow in line.Flows)
                {
                    if (v.ItemNames.ContainsKey(flow.Item))
                    {
                        continue;
                    }
                    Dictionary<string, object> row = Rows.One(conn, ItemSql, new object[] { flow.Item });
                    if (row == null)
                    {
                        throw GlState.Refuse("现金流量项目 " + flow.Item + " 不存在或已关闭");
                    }
                    v.ItemNames[flow.Item] = GlSql.Col(row, "n");
                }
            }
        }

        // 事务里回读：GL_CashTable 的行与请求逐条相同（分录、项目、流入、流出），凭证的审核、出纳签字、记账、作废状态不变。
        public static void Confirm(object conn, GlCfAsk ask, GlCfVoucher v)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, CashSql,
                new object[] { v.Key.Year, v.Key.Period, v.Seq, v.Key.No }, MaxRows);
            List<string> saved = new List<string>();
            foreach (Dictionary<string, object> row in rows)
            {
                saved.Add(Sig(GlSql.Int(row, "inid"), GlSql.Col(row, "item"), GlSql.Money(row, "md"), GlSql.Money(row, "mc")));
            }
            GlHead after = GlState.Need(conn, v.Key, false);
            if (!Same(saved, Wanted(ask)) || !SameState(v.Head, after))
            {
                throw new BridgeException(409, "u8_rejected", Mismatch);
            }
        }

        internal static List<string> Wanted(GlCfAsk ask)
        {
            List<string> list = new List<string>();
            foreach (GlCfLine line in ask.Lines)
            {
                foreach (GlFlow flow in line.Flows)
                {
                    list.Add(Sig(line.Entry, flow.Item, flow.Debit, flow.Credit));
                }
            }
            return list;
        }

        internal static string Sig(int entry, string item, decimal debit, decimal credit)
        {
            return Int(entry) + "|" + (item ?? "").Trim().ToUpperInvariant() + "|" + GlCashFlowXml.Money(debit) + "|"
                + GlCashFlowXml.Money(credit);
        }

        internal static bool Same(List<string> a, List<string> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }
            List<string> x = new List<string>(a);
            List<string> y = new List<string>(b);
            x.Sort(StringComparer.Ordinal);
            y.Sort(StringComparer.Ordinal);
            for (int i = 0; i < x.Count; i++)
            {
                if (x[i] != y[i])
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool SameState(GlHead a, GlHead b)
        {
            return a.Lines == b.Lines && a.Checker == b.Checker && a.Cashier == b.Cashier && a.Posted == b.Posted
                && a.Flag == b.Flag;
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
