using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 调用 Transact 之前查库校验：它自己提交，报错之前可能已经走了一半，能挡的都先挡。
    internal static class GlCheck
    {
        const string AccountSql = "SELECT ccode, CONVERT(int, ISNULL(bend,0)) bend, CONVERT(int, ISNULL(bclose,0)) bclose,"
            + " CONVERT(int, ISNULL(bdept,0)) bdept, CONVERT(int, ISNULL(bperson,0)) bperson, CONVERT(int, ISNULL(bcus,0)) bcus,"
            + " CONVERT(int, ISNULL(bsup,0)) bsup, CONVERT(int, ISNULL(bitem,0)) bitem, ISNULL(cass_item,'') cass_item,"
            + " CONVERT(int, ISNULL(bCashItem,0)) bcashitem, ISNULL(cother,'') cother, ISNULL(cexch_name,'') cexch_name"
            + " FROM code WHERE iyear=? AND ccode=?";

        public static void Validate(object conn, int year, GlDraft draft)
        {
            ValidateWithRoles(conn, year, draft, null);
        }

        public static List<string> ValidateWithRoles(object conn, int year, GlDraft draft, GlCarry carry)
        {
            Dictionary<string, Dictionary<string, object>> accounts = new Dictionary<string, Dictionary<string, object>>();
            HashSet<string> seen = new HashSet<string>();
            List<string> roles = new List<string>(draft.Lines.Count);
            decimal cashNet = 0;
            decimal flowNet = 0;
            for (int i = 0; i < draft.Lines.Count; i++)
            {
                GlLine line = draft.Lines[i];
                string at = "第 " + (i + 1).ToString(CultureInfo.InvariantCulture) + " 行";
                Dictionary<string, object> acct = Account(conn, year, line.Account, accounts, at);
                string cother = GlSql.Col(acct, "cother");
                CheckControlledLine(conn, cother, at + "科目 " + line.Account, carry, i + 1, line.Account);
                roles.Add(cother);
                if (GlSql.Bit(acct, "bcashitem"))
                {
                    cashNet += line.Debit - line.Credit;
                }
                else
                {
                    flowNet += FlowNet(line);
                }
                Aux(conn, line, acct, at);
                Refs(conn, line, seen, at);
                Currency(conn, line, acct, seen, at);
            }
            if (flowNet != -cashNet && GlState.Option(conn, "bXJLL", true))
            {
                throw GlReq.Bad("现金流量不平：现金流量科目净额（借-贷）" + Money(cashNet) + "，对方分录上 cash_flow 合计（借-贷）应为 "
                    + Money(-cashNet) + "，实际 " + Money(flowNet));
            }
            return roles;
        }

        // U8 把现金流量项目挂在对方分录上（对方分录流量合计 = -现金科目净额）。
        // 挂在现金科目自己行上的（如银行互转）不参与核对。
        static decimal FlowNet(GlLine line)
        {
            decimal net = 0;
            foreach (GlFlow flow in line.Flows)
            {
                net += flow.Debit - flow.Credit;
            }
            return net;
        }

        static string Money(decimal value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        static Dictionary<string, object> Account(object conn, int year, string code,
            Dictionary<string, Dictionary<string, object>> cache, string at)
        {
            Dictionary<string, object> acct;
            if (cache.TryGetValue(code, out acct))
            {
                return acct;
            }
            acct = Rows.One(conn, AccountSql, new object[] { year, code });
            string name = at + "科目 " + code;
            if (acct == null)
            {
                throw GlReq.Bad(name + " 不存在");
            }
            if (!GlSql.Bit(acct, "bend"))
            {
                throw GlReq.Bad(name + " 不是末级科目");
            }
            if (GlSql.Bit(acct, "bclose"))
            {
                throw GlReq.Bad(name + " 已封存");
            }
            cache[code] = acct;
            return acct;
        }

        // 应收、应付受控科目：总账选项不允许时不能在总账凭证里用（bUseYSKM / bUseYFKM）；
        // 应收 / 应付凭证只放行原分录号本就使用该受控科目的行，禁止新增或把别的分录改成受控科目。
        static void CheckControlledLine(object conn, string other, string name, GlCarry carry, int entry, string code)
        {
            if (other.Length == 0)
            {
                return;
            }
            bool arap = carry != null && carry.IsArap;
            bool existing = arap && carry.HasSameAccount(entry, code);
            if (arap && !existing && ArapVoucherParity.Control(other) != ArapVoucherParity.Uncontrolled)
            {
                throw GlState.Refuse(name + " 是受控科目，不能在应收 / 应付凭证中新增或改用受控科目");
            }
            Controlled(conn, other, name, existing ? carry.OutSys : "");
        }

        static void Controlled(object conn, string other, string name, string outSys)
        {
            string upper = other.ToUpperInvariant();
            string src = (outSys ?? "").ToUpperInvariant();
            if (upper.IndexOf("AR", StringComparison.Ordinal) >= 0 && src != "AR" && !GlState.Option(conn, "bUseYSKM", false))
            {
                throw GlReq.Bad(name + " 是应收系统受控科目，总账凭证不能使用");
            }
            if (upper.IndexOf("AP", StringComparison.Ordinal) >= 0 && src != "AP" && !GlState.Option(conn, "bUseYFKM", false))
            {
                throw GlReq.Bad(name + " 是应付系统受控科目，总账凭证不能使用");
            }
        }

        internal static void Aux(object conn, GlLine line, Dictionary<string, object> acct, string at)
        {
            string name = at + "科目 " + line.Account;
            bool[] req = GlTransferCodes.Required(acct);
            if (req[1] && line.Dept.Length == 0 && line.Person.Length > 0)
            {
                line.Dept = PersonDept(conn, line.Person, at);
            }
            Want(req[0], line.Dept, "部门 dept", name);
            Want(req[1], line.Person, "人员 person", name);
            Want(req[2], line.Customer, "客户 customer", name);
            Want(req[3], line.Supplier, "供应商 supplier", name);
            Want(req[5], line.Item, "项目 item", name);
            string cls = GlSql.Col(acct, "cass_item");
            if (!req[4])
            {
                Want(false, line.ItemClass, "项目大类 item_class", name);
                return;
            }
            if (line.ItemClass.Length == 0)
            {
                line.ItemClass = cls;
            }
            else if (!line.ItemClass.Equals(cls, StringComparison.OrdinalIgnoreCase))
            {
                throw GlReq.Bad(name + " 的项目大类是 " + cls + "，不是 " + line.ItemClass);
            }
        }

        static void Want(bool needed, string value, string label, string name)
        {
            if (needed && value.Length == 0)
            {
                throw GlReq.Bad(name + " 需要填写" + label);
            }
            if (!needed && value.Length > 0)
            {
                throw GlReq.Bad(name + " 不核算" + label + "，不能填写");
            }
        }

        static string PersonDept(object conn, string person, string at)
        {
            Dictionary<string, object> row = Rows.One(conn, "SELECT ISNULL(cDepCode,'') d FROM Person WHERE cPersonCode=?",
                new object[] { person });
            if (row == null)
            {
                throw GlReq.Bad(at + "人员 " + person + " 不存在");
            }
            return GlSql.Col(row, "d");
        }

        static void Refs(object conn, GlLine line, HashSet<string> seen, string at)
        {
            Exists(conn, seen, "SELECT TOP 1 'x' x FROM Department WHERE cDepCode=? AND bDepEnd=1", line.Dept,
                at + "部门 " + line.Dept + " 不存在或不是末级部门");
            Exists(conn, seen, "SELECT TOP 1 'x' x FROM Person WHERE cPersonCode=?", line.Person,
                at + "人员 " + line.Person + " 不存在");
            Exists(conn, seen, "SELECT TOP 1 'x' x FROM Customer WHERE cCusCode=?", line.Customer,
                at + "客户 " + line.Customer + " 不存在");
            Exists(conn, seen, "SELECT TOP 1 'x' x FROM Vendor WHERE cVenCode=?", line.Supplier,
                at + "供应商 " + line.Supplier + " 不存在");
            Exists(conn, seen, "SELECT TOP 1 'x' x FROM SettleStyle WHERE cSSCode=?", line.Settle,
                at + "结算方式 " + line.Settle + " 不存在");
            foreach (GlFlow flow in line.Flows)
            {
                Exists(conn, seen, "SELECT TOP 1 'x' x FROM fitemss98 WHERE citemcode=? AND ISNULL(bclose,0)=0", flow.Item,
                    at + "现金流量项目 " + flow.Item + " 不存在或已关闭");
            }
        }

        static void Currency(object conn, GlLine line, Dictionary<string, object> acct, HashSet<string> seen, string at)
        {
            string exch = GlSql.Col(acct, "cexch_name");
            if (exch.Length == 0 && line.Currency.Length > 0)
            {
                throw GlReq.Bad(at + "科目 " + line.Account + " 不核算外币，不能填写币种");
            }
            if (exch.Length > 0 && !exch.Equals(line.Currency, StringComparison.OrdinalIgnoreCase))
            {
                throw GlReq.Bad(at + "科目 " + line.Account + " 核算外币 " + exch + "，需要填写该币种和汇率");
            }
            Exists(conn, seen, "SELECT TOP 1 'x' x FROM foreigncurrency WHERE cexch_name=?", line.Currency,
                at + "币种 " + line.Currency + " 不存在");
            if (seen.Add("bcal\n" + line.Currency))
            {
                CurrencyCalc.RequireMultiply(conn, line.Currency);
            }
        }

        // 同一请求里同一个编码只查一次。键带上 SQL，避免不同档案的同名编码互相顶替。
        static void Exists(object conn, HashSet<string> seen, string sql, string code, string message)
        {
            if (code == null || code.Length == 0 || seen.Contains(sql + "\n" + code))
            {
                return;
            }
            if (Rows.Scalar(conn, sql, new object[] { code }) == null)
            {
                throw GlReq.Bad(message);
            }
            seen.Add(sql + "\n" + code);
        }

        const string OrderBase = " FROM GL_accvouch WHERE iyear=? AND iperiod=? AND csign=?";

        // 制单序时（bMakShtSort）：新凭证日期不早于本期同类别最后一张；修改时夹在前后两张之间。
        public static void Order(object conn, GlKey key, string date, bool update)
        {
            NotFuture(conn, date);
            if (!GlState.Option(conn, "bMakShtSort", true))
            {
                return;
            }
            OrderBounds(conn, key, date, update);
        }

        // 指定空号新增时的制单序时（bMakShtSort）：夹在前后两张之间，且不早于本期同类别已制单的最新日期（与 U8 导入器新增规则一致）。
        public static void OrderForFixedNo(object conn, GlKey key, string date)
        {
            NotFuture(conn, date);
            if (!GlState.Option(conn, "bMakShtSort", true))
            {
                return;
            }
            OrderBounds(conn, key, date, true);
            string latest = OrderDate(conn, "MAX(dbill_date)", "", new object[] { key.Year, key.Period, key.Sign });
            string err = LatestRefusal(key.Sign, date, latest);
            if (err != null)
            {
                throw GlState.Refuse(err);
            }
        }

        // U8 应用服务保存时拒绝晚于服务器当天的凭证日期（「日期不能滞后系统日期」）；这里先查，预演也能得到同样的拒绝。
        static void NotFuture(object conn, string date)
        {
            string err = FutureRefusal(date, Rows.Scalar(conn, "SELECT CONVERT(varchar(10), GETDATE(), 23) d", new object[0]));
            if (err != null)
            {
                throw new BridgeException(409, "u8_rejected", err);
            }
        }

        internal static string FutureRefusal(string date, string today)
        {
            return today != null && string.CompareOrdinal(date, today.Trim()) > 0
                ? "凭证日期 " + date + " 不能晚于服务器当天日期 " + today.Trim() : null;
        }

        static void OrderBounds(object conn, GlKey key, string date, bool update)
        {
            object[] args = new object[] { key.Year, key.Period, key.Sign };
            string before = update
                ? OrderDate(conn, "MAX(dbill_date)", " AND ino_id<?", GlSql.With(args, new object[] { key.No }))
                : OrderDate(conn, "MAX(dbill_date)", "", args);
            string after = update
                ? OrderDate(conn, "MIN(dbill_date)", " AND ino_id>?", GlSql.With(args, new object[] { key.No }))
                : null;
            string err = OrderRefusal(key.Sign, date, before, after);
            if (err != null)
            {
                throw GlState.Refuse(err);
            }
        }

        static string OrderDate(object conn, string agg, string extra, object[] args)
        {
            string raw = Rows.Scalar(conn, "SELECT CONVERT(varchar(10), " + agg + ", 23) d" + OrderBase + extra, args);
            return raw == null ? null : raw.Trim();
        }

        internal static string OrderRefusal(string sign, string date, string before, string after)
        {
            if (before != null && string.CompareOrdinal(date, before) < 0)
            {
                return "制单序时控制：凭证日期不能早于本期 " + sign + " 字前一张凭证的日期 " + before;
            }
            if (after != null && string.CompareOrdinal(date, after) > 0)
            {
                return "制单序时控制：凭证日期不能晚于本期 " + sign + " 字后一张凭证的日期 " + after;
            }
            return null;
        }

        internal static string LatestRefusal(string sign, string date, string latest)
        {
            if (latest != null && string.CompareOrdinal(date, latest) < 0)
            {
                return "制单序时控制：凭证日期不能早于本期 " + sign + " 字已制单的最新日期 " + latest + "（U8 新增凭证要求序时）";
            }
            return null;
        }
    }
}
