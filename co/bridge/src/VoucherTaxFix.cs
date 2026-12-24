using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售发票行税额拆分修正（vouchers/tax_fix）：按调用方给的无税金额改发票行的无税金额与税额，价税合计不变。
    // 等同在发票卡片上改无税金额、让税额 = 价税合计 − 无税金额，但不走 BodyCheck("imoney")（它会按新金额反算单价）。
    // 只写 SaleBillVouchs 的 iMoney、iTax、iNatMoney、iNatTax；数量、价税合计、本币价税合计、各单价、折扣、扣率、
    // 累计收款（iExchSum / iMoneySum）不动；表头只做 cMemo 自赋值以推进 ufts。只修蓝字、未作废、未应收审核、没有应收明细、
    // 表体无凭证线索号 / 凭证号且发票日期所在月份销售管理未结账的发票（复核与否都可以）。
    // 一个事务里 UPDLOCK 锁发票表头，核对状态与每行 expect，预演（validate）到此回滚，否则逐行 UPDATE 并回读核对。
    // 单据锁与修改销售发票相同（"sale_invoice:<id>"，DocLocks 按 type + id 派生）。金额由调用方决定，这里只负责安全地写入。
    internal static class VoucherTaxFix
    {
        public const string Op = "tax_fix";
        public const string Path = "/u8co/v1/vouchers/" + Op;
        public const string Kind = "sale_invoice";
        // 一次请求在一个事务里锁行、逐行更新，行数固定限制，不随 maxLines。
        public const int MaxLines = 200;
        // 登录前字段表（Requests.RouteSpecs）：路径加除公共字段外的顶层键。
        internal static readonly string[] Spec = new string[] { Path, "type", "id", "lines" };
        static readonly string[] LineKeys = new string[] { "id", "imoney", "expect" };
        const decimal AmountMax = 1000000000000m;

        // 规则键按发票类型：专用发票 26、普通发票 27 各自的「修改」功能权限（PermRegistryTaxFix）。
        internal static string RuleKey(string vouchType)
        {
            return "write:voucher:" + Kind + ":" + Op + ":" + vouchType;
        }

        // 登录前的类型闸门（Requests.KeyGuards）：只认销售发票。
        public static void GuardKind(VoucherKind kind)
        {
            if (kind == null || kind.Name != Kind)
            {
                throw new BridgeException(400, "bad_request", "税额拆分修正只支持 type=" + Kind, "type");
            }
        }

        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Body == null)
            {
                throw new BridgeException(500, "internal", "税额拆分修正请求缺少请求体");
            }
            GuardKind(ctx.Item.Type);
            TaxFixAsk ask = Parse(ctx.Item.Body);
            ask.Id = ctx.Item.Id;
            return VoucherTaxFixSql.Run(ctx, ask);
        }

        // lines：1 到 200 行，每行 {id, imoney, expect: {imoney}}，id 不重复；金额最多两位小数（id、type 已由 Requests 校验）。
        public static TaxFixAsk Parse(Dictionary<string, object> body)
        {
            IList list = Requests.Field(body, "lines") as IList;
            if (list == null || list.Count == 0 || list.Count > MaxLines)
            {
                throw ArcReq.Bad("lines 必须是 1 到 " + MaxLines.ToString(CultureInfo.InvariantCulture) + " 行的数组", "lines");
            }
            TaxFixAsk ask = new TaxFixAsk();
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < list.Count; i++)
            {
                string at = FieldPath.Item("lines", i);
                TaxFixLine line = Line(list[i], at);
                if (!seen.Add(line.Id))
                {
                    throw ArcReq.Bad("lines 有重复的行 id", FieldPath.Join(at, "id"));
                }
                ask.Lines.Add(line);
            }
            return ask;
        }

        static TaxFixLine Line(object raw, string at)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw ArcReq.Bad("lines 的每一项必须是对象", at);
            }
            CheckKeys(map, LineKeys, at);
            Dictionary<string, object> expect = Requests.Field(map, "expect") as Dictionary<string, object>;
            if (expect == null)
            {
                throw ArcReq.Bad("expect 必须是对象，带当前的无税金额 imoney", FieldPath.Join(at, "expect"));
            }
            string expectAt = FieldPath.Join(at, "expect");
            CheckKeys(expect, new string[] { "imoney" }, expectAt);
            TaxFixLine line = new TaxFixLine();
            line.Id = Id(Requests.Field(map, "id"), FieldPath.Join(at, "id"));
            line.Money = Amount(Requests.Field(map, "imoney"), FieldPath.Join(at, "imoney"));
            line.Expect = Amount(Requests.Field(expect, "imoney"), FieldPath.Join(expectAt, "imoney"));
            return line;
        }

        // 只收列出的键，且都必须给出。
        static void CheckKeys(Dictionary<string, object> map, string[] keys, string at)
        {
            foreach (string key in map.Keys)
            {
                if (Array.IndexOf(keys, key) < 0)
                {
                    throw ArcReq.Bad("未知字段 " + key, FieldPath.Join(at, key));
                }
            }
            for (int i = 0; i < keys.Length; i++)
            {
                if (!map.ContainsKey(keys[i]))
                {
                    throw ArcReq.Bad("缺少 " + keys[i], FieldPath.Join(at, keys[i]));
                }
            }
        }

        static int Id(object value, string at)
        {
            long number;
            if (value is int)
            {
                number = (int)value;
            }
            else if (value is long)
            {
                number = (long)value;
            }
            else
            {
                throw ArcReq.Bad("id 必须是整数", at);
            }
            if (number < 1 || number > int.MaxValue)
            {
                throw ArcReq.Bad("id 无效", at);
            }
            return (int)number;
        }

        // 有限数，绝对值不超过 1000000000000，最多两位小数。
        internal static decimal Amount(object value, string at)
        {
            decimal amount;
            if (value is bool || !GlReq.TryNumber(value, out amount) || Math.Abs(amount) > AmountMax)
            {
                throw ArcReq.Bad("金额必须是绝对值不超过 1000000000000 的数", at);
            }
            if (CurrencyCalc.Money(amount) != amount)
            {
                throw ArcReq.Bad("金额最多两位小数", at);
            }
            return amount;
        }

        // 功能权限按发票类型（专用 26、普通 27 的「修改」）+ 表头数据权限（客户、部门、业务员、销售类型）。
        internal static void Permit(WorkContext ctx, Dictionary<string, object> head)
        {
            string vt = GlSql.Col(head, "vt");
            PermRule rule = PermRegistry.ForKey(RuleKey(vt));
            if (rule == null)
            {
                throw new BridgeException(409, "state_mismatch", "发票类型 " + vt + " 不支持税额拆分修正");
            }
            PermContext p = PermCheck.Of(ctx);
            PermCheck.RequireRule(p, rule);
            if (!PermCheck.RowAllowed(p, rule, head))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
        }

        // 响应：changed 是有没有（会不会）写；lines 逐行给出 before / after。
        internal static Dictionary<string, object> Body(TaxFixAsk ask, string code, bool changed)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = Kind;
            body["id"] = ask.Id;
            body["code"] = code;
            body["changed"] = changed;
            body["lines"] = Lines(ask);
            return body;
        }

        // 预演（validate）：检查和计划都已在事务里做完；detail 带逐行计划，changed 是「真写会不会改」。
        internal static Dictionary<string, object> DryBody(TaxFixAsk ask, string code, bool changed)
        {
            Dictionary<string, object> body = Body(ask, code, changed);
            body["dry_run"] = true;
            body["mode"] = DryRunModes.Validate;
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["changed"] = changed;
            detail["lines"] = Lines(ask);
            body["detail"] = detail;
            return body;
        }

        static List<object> Lines(TaxFixAsk ask)
        {
            List<object> lines = new List<object>();
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                lines.Add(TaxFixPlan.Map(ask.Lines[i]));
            }
            return lines;
        }
    }
}
