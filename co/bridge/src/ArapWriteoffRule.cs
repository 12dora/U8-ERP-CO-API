using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 核销规则单个字段在明细表、收付款表（表体优先、表头兜底）与 <vouch> XML 上的映射。
    internal sealed class WriteoffRulePart
    {
        public string Key;
        public string Attr;
        public string DetailCol;
        public string CloseBodyCol;
        public string CloseHeadCol;
    }

    // AccInformation.iHxRule 单个位定义（位值、适用侧、自动核销行别名、组成字段）。
    internal sealed class WriteoffRuleBit
    {
        public int Bit;
        public int Sides;
        public string RowCol;
        public WriteoffRulePart[] Parts;
    }

    // AccInformation.iHxRule 核销规则位表与 SQL / 字段派生（AR / AP 共用单一来源）：
    // 测试通道实测：AR 支持 1–63（部门、业务员、合同、订单、项目、发货单；6 个单比特实测，组合掩码由单比特探针推断），
    // AP 支持 1–31（部门、业务员、合同、订单、项目；单比特与组合掩码 31 均已实测，bit 32 不在 AP.HxRule 中且被 U8 AP Save 忽略）。
    // AR 与 AP 的 cLsCancel.Save 均只读 <vouch> 上与明细表同名的规则属性，忽略 <close> 上的规则属性。
    internal static class WriteoffRuleSpec
    {
        const int ArOnly = 1;
        const int Both = 3;

        public static readonly WriteoffRuleBit[] Bits = new WriteoffRuleBit[]
        {
            Make(1, Both, "r_dept", new WriteoffRulePart[]
            {
                Part("dept", "cdeptcode", "d.cDeptCode", "b.cDepCode", "h.cDeptCode"),
            }),
            Make(2, Both, "r_person", new WriteoffRulePart[]
            {
                Part("person", "cperson", "d.cPerson", "b.cPersonCode", "h.cPerson"),
            }),
            Make(4, Both, "r_contract", new WriteoffRulePart[]
            {
                Part("contract", "ccontractid", "d.cContractID", "b.cConID", "h.cContractID"),
            }),
            Make(8, Both, "r_order", new WriteoffRulePart[]
            {
                Part("ord", "corderno", "d.cOrderNo", "b.cOrderID", "h.cOrderNo"),
            }),
            Make(16, Both, "r_item", new WriteoffRulePart[]
            {
                Part("item_class", "citem_class", "d.cItem_Class", "b.cXmClass", "h.cItem_Class"),
                Part("item_code", "citemcode", "d.cItemCode", "b.cXm", "h.cItemCode"),
            }),
            Make(32, ArOnly, "r_dl", new WriteoffRulePart[]
            {
                Part("dl", "cdlcode", "d.cDLCode", "b.cDLCode", "h.sDLCode"),
            }),
        };

        public static int AllowedMask(string flag)
        {
            int want = flag == "AP" ? 2 : 1;
            int mask = 0;
            foreach (WriteoffRuleBit b in Bits)
            {
                if ((b.Sides & want) != 0)
                {
                    mask |= b.Bit;
                }
            }
            return mask;
        }

        public static string[] AllKeys()
        {
            List<string> keys = new List<string>();
            foreach (WriteoffRuleBit b in Bits)
            {
                foreach (WriteoffRulePart p in b.Parts)
                {
                    keys.Add(p.Key);
                }
            }
            return keys.ToArray();
        }

        public static string ReceiptAutoCols()
        {
            List<string> cols = new List<string>();
            foreach (WriteoffRuleBit b in Bits)
            {
                cols.Add(CloseBitExpr(b) + " as " + b.RowCol);
            }
            return string.Join(", ", cols.ToArray());
        }

        public static string ReceiptRuleSelect()
        {
            List<string> cols = new List<string>();
            foreach (WriteoffRuleBit b in Bits)
            {
                foreach (WriteoffRulePart p in b.Parts)
                {
                    cols.Add(ClosePartExpr(p) + " as " + p.Key);
                }
            }
            return string.Join(", ", cols.ToArray());
        }

        public static string TargetRuleSelect()
        {
            List<string> cols = new List<string>();
            foreach (WriteoffRuleBit b in Bits)
            {
                foreach (WriteoffRulePart p in b.Parts)
                {
                    cols.Add(DetailPartExpr(p) + " as " + p.Key);
                }
            }
            return string.Join(", ", cols.ToArray());
        }

        public static string RowCols(string alias)
        {
            List<string> cols = new List<string>();
            foreach (WriteoffRuleBit b in Bits)
            {
                cols.Add(alias + "." + b.RowCol);
            }
            return string.Join(", ", cols.ToArray());
        }

        public static string RuleColsO1()
        {
            List<string> cols = new List<string>();
            foreach (WriteoffRuleBit b in Bits)
            {
                string expr = DetailBitExpr(b);
                cols.Add("max(case when d.cProcStyle=d.cVouchType then " + expr + " end) as " + b.RowCol);
                cols.Add("min(case when d.cProcStyle=d.cVouchType then " + expr + " end) as " + b.RowCol + "_min");
            }
            return string.Join(", ", cols.ToArray());
        }

        public static string RuleColsO()
        {
            List<string> cols = new List<string>();
            foreach (WriteoffRuleBit b in Bits)
            {
                cols.Add("isnull(max(" + b.RowCol + ")," + EmptySql(b) + ") as " + b.RowCol);
            }
            cols.Add(DiffMaskExpr() + " as r_diff");
            return string.Join(", ", cols.ToArray());
        }

        // 各规则位在多行单据上是否存在不同值（按位汇总成掩码 r_diff；忽略大小写差异按库排序规则）。
        public static string DiffMaskExpr()
        {
            List<string> terms = new List<string>();
            foreach (WriteoffRuleBit b in Bits)
            {
                string empty = EmptySql(b);
                terms.Add("case when isnull(min(" + b.RowCol + "_min)," + empty + ")<>isnull(max(" + b.RowCol + "),"
                    + empty + ") then " + b.Bit.ToString(CultureInfo.InvariantCulture) + " else 0 end");
            }
            return "(" + string.Join(" + ", terms.ToArray()) + ")";
        }

        static string ClosePartExpr(WriteoffRulePart p)
        {
            return "coalesce(nullif(ltrim(rtrim(" + p.CloseBodyCol + ")),N''), ltrim(rtrim(isnull(" + p.CloseHeadCol + ",N''))))";
        }

        static string CloseBitExpr(WriteoffRuleBit b)
        {
            string[] parts = new string[b.Parts.Length];
            for (int i = 0; i < b.Parts.Length; i++)
            {
                parts[i] = ClosePartExpr(b.Parts[i]);
            }
            return string.Join("+N'|'+", parts);
        }

        static string DetailPartExpr(WriteoffRulePart p)
        {
            return "ltrim(rtrim(isnull(" + p.DetailCol + ",N'')))";
        }

        static string DetailBitExpr(WriteoffRuleBit b)
        {
            string[] parts = new string[b.Parts.Length];
            for (int i = 0; i < b.Parts.Length; i++)
            {
                parts[i] = DetailPartExpr(b.Parts[i]);
            }
            return string.Join("+N'|'+", parts);
        }

        static string EmptySql(WriteoffRuleBit b)
        {
            return b.Parts.Length == 1 ? "N''" : "N'" + new string('|', b.Parts.Length - 1) + "'";
        }

        static WriteoffRuleBit Make(int bit, int sides, string rowCol, WriteoffRulePart[] parts)
        {
            WriteoffRuleBit b = new WriteoffRuleBit();
            b.Bit = bit;
            b.Sides = sides;
            b.RowCol = rowCol;
            b.Parts = parts;
            return b;
        }

        static WriteoffRulePart Part(string key, string attr, string detailCol, string closeBodyCol, string closeHeadCol)
        {
            WriteoffRulePart p = new WriteoffRulePart();
            p.Key = key;
            p.Attr = attr;
            p.DetailCol = detailCol;
            p.CloseBodyCol = closeBodyCol;
            p.CloseHeadCol = closeHeadCol;
            return p;
        }
    }
}
