using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一次制单的反向列示科目（opposite_accounts）。Used：实际改了列示方向的科目；Kept：重做时按原凭证沿用的，凭证上没有也不报错。
    internal sealed class OppositeSet
    {
        public readonly List<string> Codes = new List<string>();
        public readonly HashSet<string> Used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool Kept;

        public bool Has(string account)
        {
            return Codes.FindIndex(delegate(string c) { return c.Equals(account, StringComparison.OrdinalIgnoreCase); }) >= 0;
        }
    }

    // 对方分录换到借贷另一方、金额取负（arap/voucher、arap/voucher/redo 的 opposite_accounts = [科目编码]）：贷 100 记成借 -100，
    // 借 100 记成贷 -100，原币、数量同样取负，借贷差额不变。只作用于发票和应收应付单的对方分录（收入、采购、税金、表体科目），
    // 往来分录和收付款单的结算分录不动；按最终科目认（income_accounts 改写之后）。分录仍排在原来的位置（同 U8 客户端里手工改方向）。
    // U8 制单引擎（AP_ZD）和导入组件都不按科目性质换方向，所以缺省不换，由调用方指定科目。
    // 列示方向的规则都在这里：制单（Apply）、合并与排序（RuleDebit）、重做时沿用和认回（Keep / Ruled）。
    internal static class ArapVoucherOpposite
    {
        public const string Field = "opposite_accounts";
        public const int Max = 100;

        // 登录前校验（400）：不给或 JSON null 是 null；非空数组、最多 Max 个、不重复的科目编码，单据里要有发票或应收应付单。
        public static OppositeSet Parse(object value, List<VoucherDocRef> refs)
        {
            if (value == null)
            {
                return null;
            }
            IList list = value as IList;
            if (list == null || list.Count == 0 || list.Count > Max)
            {
                throw BridgeException.BadField(Field, "opposite_accounts 必须是 1 到 " + Max.ToString(CultureInfo.InvariantCulture)
                    + " 个科目编码的数组");
            }
            if (!refs.Exists(delegate(VoucherDocRef one) { return ArapVoucherIncome.Supports(one.Kind); }))
            {
                throw BridgeException.BadField(Field, "opposite_accounts 只用于销售发票、采购发票、应收单、应付单");
            }
            OppositeSet set = new OppositeSet();
            for (int i = 0; i < list.Count; i++)
            {
                string code = ArapVoucherIncome.Code(list[i] as string);
                if (code == null)
                {
                    throw BridgeException.BadField(FieldPath.Item(Field, i), "opposite_accounts 的每一项必须是不超过 40 位、不含空白的科目编码");
                }
                if (set.Has(code))
                {
                    throw BridgeException.BadField(FieldPath.Item(Field, i), "opposite_accounts 有重复的科目 " + code);
                }
                set.Codes.Add(code);
            }
            return set;
        }

        // 合并之前：指定科目的对方分录换到另一方。
        public static void Apply(OppositeSet set, List<VoucherRow> rows)
        {
            if (set == null)
            {
                return;
            }
            foreach (VoucherRow row in rows)
            {
                GlLine line = row.Line;
                if (!row.Contra || !set.Has(line.Account))
                {
                    continue;
                }
                // 0m - x：避免留下 -0。
                decimal debit = line.Debit;
                line.Debit = 0m - line.Credit;
                line.Credit = 0m - debit;
                line.Fc = 0m - line.Fc;
                line.Qty = 0m - line.Qty;
                row.Opposite = true;
                set.Used.Add(line.Account);
            }
        }

        // 拼完全部单据后：给的每个科目都要有对方分录，否则 400（重做沿用的不查）。
        public static void CheckUsed(OppositeSet set)
        {
            if (set == null || set.Kept)
            {
                return;
            }
            for (int i = 0; i < set.Codes.Count; i++)
            {
                if (!set.Used.Contains(set.Codes[i]))
                {
                    throw BridgeException.BadField(FieldPath.Item(Field, i), "科目 " + set.Codes[i] + " 在本次凭证上没有对方分录");
                }
            }
        }

        // 换方向之前是不是借方：合并键与排序按它，换了方向的分录不和另一方的分录合并，也不改变位置。
        public static bool RuleDebit(VoucherRow row)
        {
            return (row.Line.Debit != 0) != row.Opposite;
        }

        // 原凭证上全部列在另一方的对方科目：重做没给 opposite_accounts 时沿用；没有时为 null。
        public static OppositeSet Keep(List<RedoRow> before, string kind)
        {
            OppositeSet set = new OppositeSet();
            set.Kept = true;
            foreach (RedoRow row in before)
            {
                if (Crossed(row, kind) && !set.Has(row.Account) && !before.Exists(delegate(RedoRow r)
                {
                    return r.Account == row.Account && !Crossed(r, kind);
                }))
                {
                    set.Codes.Add(row.Account);
                }
            }
            return set.Codes.Count > 0 ? set : null;
        }

        // 列在另一方的对方分录换回规则方向的副本，其余行是原行（认收入科目、摘要和比较借贷合计用）。
        public static List<RedoRow> Ruled(List<RedoRow> rows, string kind)
        {
            return rows.ConvertAll<RedoRow>(delegate(RedoRow row)
            {
                if (!Crossed(row, kind))
                {
                    return row;
                }
                RedoRow back = row.Copy();
                back.Debit = 0m - row.Credit;
                back.Credit = 0m - row.Debit;
                back.Qty = 0m - row.Qty;
                return back;
            });
        }

        // 对方分录（非受控科目）列在往来分录那一方：应收在借方、应付在贷方。只看发票和应收应付单。
        static bool Crossed(RedoRow row, string kind)
        {
            if (row.Other.Length > 0 || !ArapVoucherIncome.Supports(kind))
            {
                return false;
            }
            return ArapVoucherReq.FlagOf(kind) == "AP" ? row.Credit != 0 : row.Debit != 0;
        }
    }
}
