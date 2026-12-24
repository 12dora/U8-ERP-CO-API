using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一张发票的一行表体拼出的收入分录（预演、响应的 income_lines）：来源单据下标、表体 AutoID、存货、金额、
    // 默认科目（对方科目设置 / 基本科目设置的结果，改写时取不到为空）、实际科目、所在分录号（合并之后）。
    internal sealed class IncomeLine
    {
        public int Bill;
        public string LineId = "";
        public string Inventory = "";
        public decimal Amount;
        public string Default = "";
        public string Account = "";
        public bool Overridden;
        public int Entry;
    }

    // 销售发票制单的收入科目改写（arap/voucher 的 income_accounts = {发票表体 SaleBillVouchs.AutoID: 科目编码}）：
    // 该表体行拼出的收入（贷方）分录用给的科目，不查对方科目设置；税金、往来分录不改。科目照常校验（存在、末级、未封存、
    // 不核算外币，辅助项按科目要求从单据取，取不到 409 并点名该行）；本单内合并（ArapVoucherPlan.MergeOption，销售发票总合并）按改写后的科目分组。
    // 给的行不属于本次制单的发票 400（field income_accounts.<AutoID>）。不猜科目：没给的行照旧按 U8 规则取。
    // 混合类型合并只收一张销售发票加一张应收单，键只认发票的表体行（两张表的行主键可能相同，Owns）。
    internal static class ArapVoucherIncome
    {
        public const string Field = "income_accounts";
        public static int Max { get { return LineCap.MaxLines; } }
        public const int AccountMax = 40;

        public static bool Supports(string kind)
        {
            return kind == "sale_invoice" || kind == "purchase_invoice" || kind == "ar_bill" || kind == "ap_bill";
        }

        // 登录前校验（400）：不给或 JSON null 是空表；必须是对象、最多 Max 项、只收发票或应收应付单；键是正整数（表体行主键），
        // 值是不含空白、不超过 40 位的科目编码（首尾空格去掉）。
        public static Dictionary<int, string> Parse(object value, string kind)
        {
            return Parse(value, kind, null);
        }

        public static Dictionary<int, string> Parse(object value, string kind, List<VoucherDocRef> refs)
        {
            Dictionary<int, string> map = new Dictionary<int, string>();
            if (value == null)
            {
                return map;
            }
            Dictionary<string, object> body = value as Dictionary<string, object>;
            if (body == null)
            {
                throw BridgeException.BadField(Field, "income_accounts 必须是 {表体行主键: 科目编码} 对象");
            }
            if (ArapVoucherReq.MixedKinds(refs) && !InvoiceWithBill(refs))
            {
                throw BridgeException.BadField(Field, "混合类型合并制单只有一张销售发票加一张应收单时支持 income_accounts");
            }
            if (!AnySupports(kind, refs))
            {
                throw BridgeException.BadField(Field, "income_accounts 只用于销售发票、采购发票、应收单、应付单");
            }
            if (body.Count > Max)
            {
                throw BridgeException.BadField(Field, "income_accounts 最多 " + Max.ToString(CultureInfo.InvariantCulture) + " 行");
            }
            foreach (KeyValuePair<string, object> pair in body)
            {
                string at = FieldPath.Join(Field, pair.Key);
                int line = LineId(pair.Key);
                if (line <= 0)
                {
                    throw BridgeException.BadField(at, "income_accounts 的键必须是单据表体行的主键（正整数）");
                }
                string account = Code(pair.Value as string);
                if (account == null)
                {
                    throw BridgeException.BadField(at, "income_accounts 的值必须是不超过 40 位、不含空白的科目编码");
                }
                if (map.ContainsKey(line))
                {
                    throw BridgeException.BadField(at, "income_accounts 有重复的行 " + line.ToString(CultureInfo.InvariantCulture));
                }
                map[line] = account;
            }
            return map;
        }

        static bool InvoiceWithBill(List<VoucherDocRef> refs)
        {
            return refs.Count == 2 && ArapVoucherReq.HasKind(refs, "sale_invoice") && ArapVoucherReq.HasKind(refs, "ar_bill");
        }

        // income_accounts 的键是不是这张单据的表体行主键：发票与应收单合并时只认发票。
        static bool Owns(VoucherDoc doc)
        {
            return !ArapVoucherReq.MixedKinds(doc.Ask.Refs) || doc.DocKind == "sale_invoice";
        }

        // 给这一行指定的科目；没给，或键不属于这张单据时为 null。
        internal static string Given(VoucherDoc doc, VoucherPart part)
        {
            string given = null;
            int line;
            if (Owns(doc) && part.BillLine.Length > 0
                && int.TryParse(part.BillLine, NumberStyles.None, CultureInfo.InvariantCulture, out line))
            {
                doc.Ask.Income.TryGetValue(line, out given);
            }
            return given;
        }

        static bool AnySupports(string kind, List<VoucherDocRef> refs)
        {
            if (refs != null && refs.Count > 0)
            {
                foreach (VoucherDocRef one in refs)
                {
                    if (Supports(one.Kind))
                    {
                        return true;
                    }
                }
                return false;
            }
            return Supports(kind);
        }

        internal static int LineId(string key)
        {
            int id;
            if (key == null || key.Length == 0 || key.Length > 10 || key[0] == '0')
            {
                return 0;
            }
            foreach (char c in key)
            {
                if (c < '0' || c > '9')
                {
                    return 0;
                }
            }
            return int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out id) ? id : 0;
        }

        internal static string Code(string text)
        {
            string code = text == null ? "" : text.Trim();
            if (code.Length == 0 || code.Length > AccountMax)
            {
                return null;
            }
            foreach (char c in code)
            {
                if (char.IsControl(c) || char.IsWhiteSpace(c))
                {
                    return null;
                }
            }
            return code;
        }

        // 收入（采购）分录的科目。part.BillLine 是销售发票表体 AutoID（采购发票为空，不改写）。
        // 没改写：按 U8 规则取，取不到 409（同原来）。改写：用给的科目；默认科目只为预览取，取不到为空。
        public static void Assign(object conn, VoucherDoc doc, int year, string column, OppKeys keys, VoucherPart part)
        {
            string given = Given(doc, part);
            if (given == null)
            {
                part.Account = ArapVoucherAcct.Need(conn, doc.Flag, year, column, keys);
                part.Default = part.Account;
                return;
            }
            part.Default = DefaultOf(conn, doc, year, column, keys);
            part.Account = given;
            part.Overridden = true;
        }

        // 应收单 / 应付单的对方分录科目：默认取表体 Ap_Vouchs.cCode，给了 income_accounts 时覆盖。
        public static void AssignBill(VoucherDoc doc, string defaultCode, VoucherPart part, int rowIndex)
        {
            string given = Given(doc, part);
            if (given == null)
            {
                if (defaultCode.Length == 0)
                {
                    throw ArapVoucherDoc.Refuse("表体第 " + rowIndex.ToString(CultureInfo.InvariantCulture) + " 行没有科目");
                }
                part.Account = defaultCode;
                part.Default = defaultCode;
                return;
            }
            part.Default = defaultCode;
            part.Account = given;
            part.Overridden = true;
        }

        // 改写行的默认科目只给预览看：对方科目设置有同样具体、科目不同的几行（409）时也不拦改写，默认科目为空。
        static string DefaultOf(object conn, VoucherDoc doc, int year, string column, OppKeys keys)
        {
            try
            {
                return ArapVoucherAcct.Find(conn, doc.Flag, year, column, keys) ?? "";
            }
            catch (BridgeException ex)
            {
                if (ex.Status != 409)
                {
                    throw;
                }
                return "";
            }
        }

        // 改写的科目校验不过（不存在、非末级、封存、外币、辅助项取不到）：409 点名发票行，field 指向该键。
        public static BridgeException Named(VoucherPart part, BridgeException ex)
        {
            if (!part.Overridden || ex.Status != 409)
            {
                return ex;
            }
            return new BridgeException(409, ex.Code, "income_accounts 发票行 " + part.BillLine + " 指定的收入科目：" + ex.Message,
                FieldPath.Join(Field, part.BillLine));
        }

        // 拼完全部单据后：income_accounts 的每一行都要是本次制单发票的表体行，否则 400。
        public static void CheckUsed(List<VoucherDoc> docs)
        {
            Dictionary<int, string> asked = docs[0].Ask.Income;
            if (asked.Count == 0)
            {
                return;
            }
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (VoucherDoc doc in docs)
            {
                if (Owns(doc))
                {
                    seen.UnionWith(doc.BodyLines);
                }
            }
            foreach (int line in asked.Keys)
            {
                string key = line.ToString(CultureInfo.InvariantCulture);
                if (!seen.Contains(key))
                {
                    throw BridgeException.BadField(FieldPath.Join(Field, key), "发票行 " + key
                        + " 不属于本次制单的发票，或该行本币无税金额为 0、没有收入分录");
                }
            }
        }

        // 合并、排好序之后：记下每条收入分录的来源表体行和分录号（plan.Income）。
        public static void Remember(VoucherPlan plan, VoucherRow row, int entry)
        {
            foreach (VoucherPart part in row.Income)
            {
                IncomeLine one = new IncomeLine();
                one.Bill = row.Bill;
                one.LineId = part.BillLine;
                one.Inventory = part.Ctx.Inventory;
                one.Amount = part.Amount;
                one.Default = part.Default;
                one.Account = part.Account;
                one.Overridden = part.Overridden;
                one.Entry = entry;
                plan.Income.Add(one);
            }
        }

        // income_lines：[{bill_code, line_id, inventory, amount, default_account, account, overridden, entry}]，按表体顺序。
        public static List<object> View(VoucherPlan plan)
        {
            List<IncomeLine> sorted = new List<IncomeLine>(plan.Income);
            sorted.Sort(delegate(IncomeLine a, IncomeLine b)
            {
                int bill = a.Bill.CompareTo(b.Bill);
                return bill != 0 ? bill : CoRows.AsId(a.LineId).CompareTo(CoRows.AsId(b.LineId));
            });
            List<object> list = new List<object>();
            foreach (IncomeLine line in sorted)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["bill_code"] = plan.Docs[line.Bill].Code;
                one["line_id"] = CoRows.AsId(line.LineId);
                one["inventory"] = line.Inventory;
                one["amount"] = line.Amount;
                one["default_account"] = line.Default.Length > 0 ? line.Default : null;
                one["account"] = line.Account;
                one["overridden"] = line.Overridden;
                one["entry"] = line.Entry;
                list.Add(one);
            }
            return list;
        }
    }
}
