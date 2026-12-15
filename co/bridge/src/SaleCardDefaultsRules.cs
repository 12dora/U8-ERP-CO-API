using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // U8 单据卡片元数据缺省与单元格联动纯决策（模型见 SaleCardDefaultsModel.cs，遍历状态机见 SaleCardDefaultsEngine.cs）。
    internal static partial class SaleCardDefaultsRules
    {
        static readonly string[] HeadOrder = new string[]
        {
            "ddate", "dpredatebt", "dpremodatebt", "cbustype", "cstcode", "ccuscode"
        };

        static readonly HashSet<string> CalcOwnedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "iunitprice", "itaxunitprice", "iquotedprice", "imoney", "itax", "isum", "idiscount",
            "inatunitprice", "inatmoney", "inattax", "inatsum", "inatdiscount",
            "kl", "kl2", "dkl1", "dkl2", "iquantity", "inum", "iinvexchrate", "fsalecost", "fsaleprice"
        };

        static readonly HashSet<string> UnitProtectedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cgroupcode", "igrouptype", "ccomunitcode", "cunitid", "iinvexchrate", "inum", "iquantity"
        };

        // 解析 sa_voucherfieldconfig.addnewdefaultvalue（0: 常量或字段引用，1: 运行时标记，2: 只读查询，其余跳过）。
        public static CardDefaultPlan ParseDefault(string raw, CardContext ctx, Func<string, string, string> lookup)
        {
            string text = raw == null ? "" : raw.Trim();
            int colon = text.IndexOf(':');
            if (colon <= 0)
            {
                return SkipPlan("缺省格式无法识别");
            }
            string prefix = text.Substring(0, colon).Trim();
            string body = text.Substring(colon + 1).Trim();
            if (prefix == "0") { return ParseLiteralDefault(body, lookup); }
            if (prefix == "1") { return ParseTokenDefault(body, ctx); }
            if (prefix == "2") { return ParseSqlDefault(body); }
            return SkipPlan("未支持的缺省前缀 " + prefix);
        }

        // 分类 SA_VoucherCellCheck 规则（refer / calc / skip）。
        public static string ClassifyCellRule(CardCellRule rule, out string reason)
        {
            reason = "";
            if (rule == null)
            {
                reason = "空规则";
                return "skip";
            }
            string type = (rule.CheckType ?? "").Trim().ToLowerInvariant();
            if (type == "refercellcheck") { return "refer"; }
            if (type == "calc")
            {
                if (CalcOwnedFields.Contains((rule.TargetField ?? "").Trim()))
                {
                    reason = "金额与数量由单据计算负责";
                    return "skip";
                }
                return "calc";
            }
            return SkipRuleType(type, out reason);
        }

        public static List<string> OrderHeadTriggers(HashSet<string> callerKeys)
        {
            return OrderTriggers(callerKeys, HeadOrder);
        }

        public static List<string> OrderLineTriggers(HashSet<string> callerKeys)
        {
            return OrderTriggers(callerKeys, new string[] { "cinvcode" });
        }

        // 写入优先级：调用方显式传入的字段永远优先；币种汇率与计量单位不覆盖 SoUnits 已定值。
        public static bool CanWrite(string section, string field, HashSet<string> callerKeys,
            ICardRow row, bool overwriteNonCaller, string sourceTrigger)
        {
            if (row == null || string.IsNullOrEmpty(field) || !row.HasField(field))
            {
                return false;
            }
            if (callerKeys != null && callerKeys.Contains(field))
            {
                return false;
            }
            string cur = (row.Get(field) ?? "").Trim();
            if (IsProtected(section, field, cur, row, sourceTrigger))
            {
                return false;
            }
            return overwriteNonCaller || cur.Length == 0;
        }

        // 执行整单（先表头新增缺省与表头联动，再逐行表体新增缺省、表头到表体联动与表体联动）。
        public static CardReport ApplyPure(CardMeta meta, CardContext ctx, ICardDb db, CardDocState doc)
        {
            CardReport report = new CardReport();
            if (meta == null || doc == null || doc.Head == null)
            {
                return report;
            }
            ICardDb memo = (db == null || db is CardMemoDb) ? db : new CardMemoDb(db);
            Engine run = new Engine(meta, ctx ?? new CardContext(), memo, doc, report);
            run.RecordMetaErrors();
            run.RunHead();
            run.RunLines();
            return report;
        }

        static string SkipRuleType(string type, out string reason)
        {
            if (type == "check") { reason = "校验规则不填值"; }
            else if (type == "checkother") { reason = "联动校验未执行"; }
            else if (type == "function") { reason = "未支持的组件函数"; }
            else { reason = "未支持的规则类型 " + type; }
            return "skip";
        }

        static CardDefaultPlan ParseLiteralDefault(string body, Func<string, string, string> lookup)
        {
            string sec;
            string col;
            if (SaleCardDefaultsExpr.TryParseFieldRef(body, out sec, out col))
            {
                return ValuePlan(lookup == null ? "" : (lookup(sec, col) ?? ""));
            }
            if (body.IndexOf('[') >= 0 || body.IndexOf(']') >= 0 || body.IndexOf('@') >= 0)
            {
                return SkipPlan("未支持的缺省表达式");
            }
            return ValuePlan(body);
        }

        static CardDefaultPlan ParseTokenDefault(string body, CardContext ctx)
        {
            string token = body.ToLowerInvariant();
            CardContext c = ctx ?? new CardContext();
            if (token == "@curdate") { return ValueOrSkip(c.LoginDate, "登录日期为空"); }
            if (token == "@username") { return ValueOrSkip(c.OperatorName, "操作员姓名为空"); }
            if (token == "@bsaleprice") { return ValueOrSkip(c.SalePriceTaxed, "账套选项 SA.bSalePrice 不可用"); }
            if (token == "@ciyear")
            {
                DateTime dt;
                return SaleCardDefaultsExpr.TryParseDate(c.LoginDate, out dt)
                    ? ValuePlan(dt.Year.ToString(CultureInfo.InvariantCulture))
                    : SkipPlan("无法从登录日期解析年度");
            }
            return SkipPlan("未支持的运行时标记 " + body);
        }

        static CardDefaultPlan ParseSqlDefault(string body)
        {
            string reason;
            if (!SaleCardDefaultsExpr.IsSafeSelectSql(body, false, out reason))
            {
                return SkipPlan(reason);
            }
            CardDefaultPlan plan = new CardDefaultPlan();
            plan.Kind = "sql";
            plan.Sql = body;
            return plan;
        }

        static CardDefaultPlan ValueOrSkip(string value, string reason)
        {
            string v = value == null ? "" : value.Trim();
            return v.Length > 0 ? ValuePlan(v) : SkipPlan(reason);
        }

        static CardDefaultPlan ValuePlan(string value)
        {
            CardDefaultPlan plan = new CardDefaultPlan();
            plan.Kind = "value";
            plan.Value = value == null ? "" : value.Trim();
            return plan;
        }

        static CardDefaultPlan SkipPlan(string reason)
        {
            CardDefaultPlan plan = new CardDefaultPlan();
            plan.Kind = "skip";
            plan.Reason = reason ?? "";
            return plan;
        }

        static bool IsProtected(string section, string field, string cur, ICardRow row, string sourceTrigger)
        {
            if (section == "T")
            {
                return cur.Length > 0 && IsExchField(field);
            }
            if (section != "B")
            {
                return false;
            }
            if (IsUnitBlocked(field, cur, row))
            {
                return true;
            }
            return cur.Length > 0 && EqualsCi(field, "itaxrate") && EqualsCi(sourceTrigger, "cinvcode");
        }

        static bool IsUnitBlocked(string field, string cur, ICardRow row)
        {
            if (!UnitProtectedFields.Contains(field))
            {
                return false;
            }
            if (cur.Length > 0)
            {
                return true;
            }
            return IsAuxUnitField(field) && (row.Get("igrouptype") ?? "").Trim() == "0";
        }

        static bool IsAuxUnitField(string field)
        {
            return EqualsCi(field, "cunitid") || EqualsCi(field, "iinvexchrate");
        }

        static bool IsExchField(string field)
        {
            return EqualsCi(field, "cexch_name") || EqualsCi(field, "iexchrate");
        }

        static bool EqualsCi(string a, string b)
        {
            return string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
        }

        static List<string> OrderTriggers(HashSet<string> callerKeys, string[] priority)
        {
            List<string> ordered = new List<string>();
            if (callerKeys == null || callerKeys.Count == 0)
            {
                return ordered;
            }
            HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < priority.Length; i++)
            {
                if (callerKeys.Contains(priority[i]) && added.Add(priority[i]))
                {
                    ordered.Add(priority[i]);
                }
            }
            List<string> rest = new List<string>();
            foreach (string key in callerKeys)
            {
                if (added.Add(key))
                {
                    rest.Add(key);
                }
            }
            rest.Sort(StringComparer.OrdinalIgnoreCase);
            ordered.AddRange(rest);
            return ordered;
        }
    }
}
