using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 暂估成本录入的一行：Ask 是请求，其余是事务里带锁读到的当前状态和算出的目标值。
    internal sealed class IaEstimateRow
    {
        public IaEstimateLine Ask;
        public int Line;
        public int Head;
        public string Code = "";
        public string Date = "";
        public string Ts = "";
        public decimal Qty;
        public decimal Cost;
        public decimal Amount;
        // 读到的当前值（IaEstimateWrite.Snapshot 的列），写后的值。
        public Dictionary<string, string> Before;
        public Dictionary<string, string> After;
        public Dictionary<string, object> Raw;
    }

    // 暂估成本录入的读和闸门：按 U8 窗体的列表条件（未记账、未结算、核算仓库、普通采购入库）带锁读入库单行和表头，
    // 核对数据权限（仓库、存货）、存货核算月份未结账、expect，算出单价和金额。窗体里没有、桥又无法从 U8 字符串确定的分支
    // （委外加工、副产品、受托代销虚拟入库 VMI、外币没有币种行、有采购结算行）一律拒绝，不支持接口录入。
    internal static class IaEstimateLoad
    {
        public const string Unsupported = "该入库单不支持接口录入暂估成本";
        internal const string NormalBusType = "普通采购";
        // 先锁行（行和表头都加 UPDLOCK）再读状态；列都转成文本，空值以空串缺席。
        const string LineSql = "SELECT a.AutoID AS autoid, a.ID AS id, LTRIM(RTRIM(ISNULL(a.cInvCode, N''))) AS cInvCode,"
            + " LTRIM(RTRIM(ISNULL(h.cWhCode, N''))) AS cWhCode, LTRIM(RTRIM(ISNULL(h.cCode, N''))) AS code,"
            + " LTRIM(RTRIM(ISNULL(h.cVouchType, N''))) AS vt, LTRIM(RTRIM(ISNULL(h.cBusType, N''))) AS bt,"
            + " CONVERT(varchar(10), h.dDate, 23) AS ddate, CONVERT(varchar(1), ISNULL(a.bGift, 0)) AS gift,"
            + " CONVERT(varchar(10), ISNULL(a.iProductType, 0)) AS pt, CONVERT(varchar(1), ISNULL(a.bCosting, 0)) AS costing,"
            + " LTRIM(RTRIM(ISNULL(a.cbAccounter, N''))) AS acct, CONVERT(varchar(60), ISNULL(a.iSQuantity, 0)) AS sqty,"
            + " CONVERT(varchar(60), ISNULL(a.iQuantity, 0)) AS qty, CONVERT(varchar(1), ISNULL(w.bInCost, 0)) AS wcost,"
            + " CASE WHEN EXISTS (SELECT 1 FROM PurSettleVouchs s WHERE s.iRdsID = a.AutoID) THEN '1' ELSE '0' END AS settled,"
            + " CASE WHEN EXISTS (SELECT 1 FROM ST_RdRecords_bak b WHERE b.AutoID = a.AutoID) THEN '1' ELSE '0' END AS bak,"
            + " CASE WHEN EXISTS (SELECT 1 FROM ForeignCurrency f WHERE f.cExch_Name = h.cExch_Name) THEN '1' ELSE '0' END AS fc,"
            + " CONVERT(varchar(40), ISNULL(h.iExchRate, 0)) AS rate, CONVERT(varchar(10), ISNULL(h.iDiscountTaxType, 0)) AS dtt,"
            + " CONVERT(varchar(40), ISNULL(a.iTaxRate, 0)) AS taxr, CONVERT(varchar(20), CONVERT(bigint, h.ufts)) AS ts"
            + " FROM rdrecords01 a WITH (UPDLOCK, ROWLOCK) INNER JOIN rdrecord01 h ON h.ID = a.ID"
            + " LEFT JOIN Warehouse w ON w.cWhCode = h.cWhCode WHERE a.AutoID = ?";
        // 加锁顺序同 U8 和其他路由：先表头（ID 升序）再表体行（AutoID 升序）；先不加锁取行所属的表头。
        const string HeadOfSql = "SELECT CONVERT(varchar(12), ID) AS id FROM rdrecords01 WHERE AutoID = ?";
        const string HeadLockSql = "SELECT CONVERT(varchar(12), ID) AS id FROM rdrecord01 WITH (UPDLOCK, ROWLOCK) WHERE ID = ?";
        const string OptionSql = "SELECT TOP 1 CONVERT(varchar(4), ISNULL(cValue, cDefault)) FROM AccInformation WHERE cName = ?";
        const decimal MoneyMax = 900000000000000m;

        // 读、核对数据权限、闸门、期间、expect；返回按 AutoID 升序的行（加锁顺序固定）。
        public static List<IaEstimateRow> Load(WorkContext ctx, object conn, IaEstimateAsk ask)
        {
            List<IaEstimateLine> sorted = new List<IaEstimateLine>(ask.Lines);
            sorted.Sort(delegate(IaEstimateLine x, IaEstimateLine y) { return x.Line.CompareTo(y.Line); });
            Dictionary<int, int> heads = LockHeads(conn, sorted);
            List<IaEstimateRow> rows = new List<IaEstimateRow>();
            PermContext perm = PermCheck.Of(ctx);
            PermRule rule = PermRegistry.ForKey(IaEstimateReq.RuleKey);
            for (int i = 0; i < sorted.Count; i++)
            {
                IaEstimateRow row = Read(conn, sorted[i], heads);
                if (!PermCheck.RowAllowed(perm, rule, row.Raw))
                {
                    throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
                }
                rows.Add(row);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                Gate(rows[i]);
            }
            Periods(conn, ctx.Item.Acc, rows);
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].Before = IaEstimateWrite.Snapshot(conn, rows[i].Line);
                Target(rows[i]);
            }
            Expect(ask, rows);
            return rows;
        }

        // 每行所属的表头（先不加锁读），再按 ID 升序锁表头；行不存在 404。
        static Dictionary<int, int> LockHeads(object conn, List<IaEstimateLine> sorted)
        {
            Dictionary<int, int> heads = new Dictionary<int, int>();
            List<int> ids = new List<int>();
            for (int i = 0; i < sorted.Count; i++)
            {
                int head = CoRows.AsId(Rows.Scalar(conn, HeadOfSql, new object[] { sorted[i].Line }));
                if (head == 0)
                {
                    throw new BridgeException(404, "not_found", "采购入库单行不存在：" + IaEstimateReq.Int(sorted[i].Line));
                }
                heads[sorted[i].Line] = head;
                if (!ids.Contains(head))
                {
                    ids.Add(head);
                }
            }
            ids.Sort();
            for (int i = 0; i < ids.Count; i++)
            {
                Rows.Scalar(conn, HeadLockSql, new object[] { ids[i] });
            }
            return heads;
        }

        static IaEstimateRow Read(object conn, IaEstimateLine line, Dictionary<int, int> heads)
        {
            Dictionary<string, object> raw = Rows.One(conn, LineSql, new object[] { line.Line });
            if (raw == null)
            {
                throw new BridgeException(404, "not_found", "采购入库单行不存在：" + IaEstimateReq.Int(line.Line));
            }
            IaEstimateRow row = new IaEstimateRow();
            row.Ask = line;
            row.Raw = raw;
            row.Line = line.Line;
            row.Head = CoRows.AsId(CoRows.Col(raw, "id"));
            if (row.Head != heads[line.Line])
            {
                throw Mismatch("入库单行 " + IaEstimateReq.Int(line.Line) + " 的表头在读取期间变了，请重试");
            }
            row.Code = CoRows.Col(raw, "code");
            row.Date = CoRows.Col(raw, "ddate");
            row.Ts = CoRows.Col(raw, "ts");
            row.Qty = Dec(CoRows.Col(raw, "qty"));
            return row;
        }

        // 窗体列表条件之外桥自己收紧的：采购入库、普通采购、非赠品、主产品、核算仓库、币种有行、没有结算痕迹。纯判断，自检覆盖。
        internal static void Gate(IaEstimateRow row)
        {
            Dictionary<string, object> r = row.Raw;
            string label = "入库单行 " + IaEstimateReq.Int(row.Line);
            if (CoRows.Col(r, "acct").Length > 0)
            {
                throw Mismatch(label + " 已记账，不能录入暂估成本");
            }
            if (CoRows.Col(r, "settled") != "0" || Dec(CoRows.Col(r, "sqty")) != 0m)
            {
                throw Mismatch(label + " 已有采购结算，不能录入暂估成本");
            }
            if (!(Kind(r) && Costed(r) && Divisors(r) && row.Qty > 0m))
            {
                throw Mismatch(label + "：" + Unsupported);
            }
        }

        static bool Kind(Dictionary<string, object> r)
        {
            return CoRows.Col(r, "vt") == "01" && CoRows.Col(r, "bt") == NormalBusType && CoRows.Col(r, "gift") == "0"
                && CoRows.Col(r, "pt") == "0";
        }

        // 存储过程要除以汇率，扣税类别不为 0 时还要除以（1 - 税率）：汇率必须为正，税率不能是 100。
        static bool Divisors(Dictionary<string, object> r)
        {
            bool rate = Dec(CoRows.Col(r, "rate")) > 0m;
            bool tax = CoRows.Col(r, "dtt") == "0" || Dec(CoRows.Col(r, "taxr")) != 100m;
            return rate && tax;
        }

        static bool Costed(Dictionary<string, object> r)
        {
            return CoRows.Col(r, "costing") == "1" && CoRows.Col(r, "wcost") == "1" && CoRows.Col(r, "fc") == "1"
                && CoRows.Col(r, "bak") == "0";
        }

        // 单据日期所在的存货核算月份必须未结账（U8 会计期间；查不到按自然年月）。
        static void Periods(object conn, string acc, List<IaEstimateRow> rows)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Count; i++)
            {
                if (!seen.Add(rows[i].Date))
                {
                    continue;
                }
                int[] period = Period(conn, acc, rows[i].Date);
                if (IaVoucherLoad.Closed(conn, period[0], period[1]))
                {
                    throw new BridgeException(409, "period_closed", "存货核算 " + IaEstimateReq.Int(period[0]) + " 年 "
                        + IaEstimateReq.Int(period[1]) + " 月已结账，不能录入暂估成本");
                }
            }
        }

        static int[] Period(object conn, string acc, string date)
        {
            int[] found = WriteoffSql.PeriodOf(conn, acc, date);
            if (found != null)
            {
                return found;
            }
            DateTime day;
            if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw Mismatch("入库单日期无效");
            }
            return new int[] { day.Year, day.Month };
        }

        // 目标单价、金额：单价原样写入（列 decimal(30,10)，调用方按账套的存货单价小数位给）；金额缺省按单价 × 数量四舍五入（远离零）到分，
        // 给了就原样写入（U8 窗体里金额可编辑，没有可查的容差）。写前的「证明可恢复」保证 previous 能原样写回。
        internal static void Target(IaEstimateRow row)
        {
            decimal exact;
            try
            {
                exact = row.Ask.Cost * row.Qty;
            }
            catch (OverflowException)
            {
                throw IaEstimateReq.Bad("入库单行 " + IaEstimateReq.Int(row.Line) + " 的单价 × 数量超出范围", "lines");
            }
            decimal amount = row.Ask.Amount.HasValue ? row.Ask.Amount.Value : decimal.Round(exact, 2, MidpointRounding.AwayFromZero);
            if (amount >= MoneyMax)
            {
                throw IaEstimateReq.Bad("入库单行 " + IaEstimateReq.Int(row.Line) + " 的金额超出范围", "lines");
            }
            row.Cost = row.Ask.Cost;
            row.Amount = amount;
        }

        // expect：请求给的改前值必须与当前一致（空 = 当前没有值），不符 409，错误体 detail.current 给当前值。
        static void Expect(IaEstimateAsk ask, List<IaEstimateRow> rows)
        {
            for (int e = 0; e < ask.Expect.Count; e++)
            {
                IaEstimateRow row = Find(rows, ask.Expect[e].Line);
                decimal? cost = IaEstimateWrite.Num(row.Before, "uc");
                decimal? amount = IaEstimateWrite.Num(row.Before, "pr");
                if (!Same(ask.Expect[e], cost, amount))
                {
                    Dictionary<string, object> now = new Dictionary<string, object>();
                    now["inbound_line"] = row.Line;
                    now["unit_cost"] = IaEstimateWrite.Shown(cost);
                    now["amount"] = IaEstimateWrite.Shown(amount);
                    throw ArcCustomerRow.Mismatch("入库单行 " + IaEstimateReq.Int(row.Line) + " 的暂估单价、金额与 expect 不符", now);
                }
            }
        }

        static bool Same(IaEstimateLine want, decimal? cost, decimal? amount)
        {
            return Same(want.HasCost ? (decimal?)want.Cost : null, cost) && Same(want.Amount, amount);
        }

        static bool Same(decimal? a, decimal? b)
        {
            return a.HasValue == b.HasValue && (!a.HasValue || a.Value == b.Value);
        }

        static IaEstimateRow Find(List<IaEstimateRow> rows, int line)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Line == line)
                {
                    return rows[i];
                }
            }
            throw new BridgeException(500, "internal", "expect 的入库单行不在 lines 中");
        }

        // 账套的小数位选项（存货单价 iStrsPriDecDgt、数量 iStrsQuanDecDgt），读不到取 U8 缺省 2，限 0 到 10。
        public static int Digits(object conn, string name)
        {
            string text = Rows.Scalar(conn, OptionSql, new object[] { name });
            int n;
            if (text == null || !int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
            {
                return 2;
            }
            return Math.Max(0, Math.Min(10, n));
        }

        internal static decimal Dec(string text)
        {
            decimal n;
            decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out n);
            return n;
        }

        static BridgeException Mismatch(string message)
        {
            return new BridgeException(409, "state_mismatch", message);
        }
    }
}
