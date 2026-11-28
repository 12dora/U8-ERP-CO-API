using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 人员设置 / 取消业务员（archives/person_salesperson，U8「设置业务员」AS020T）：走现有人员档案的 EAI 修改（ArcWrite），
    // 只带是否业务员 bpsnperson（设为业务员时另带业务部门 cdepcode、有效日期 dpvaliddate）。实测：取消业务员置 hr_hi_person.bPsnPerson=0 并删除
    // Person 行，U8 拒绝已在总账辅助核算中使用的人员；设为业务员必须有部门，并重建 Person 行。
    // EAI 自己提交，所以先在这里校验完再调用，之后在新连接上回读 hr_hi_person 与 Person，不符 504。
    internal static class ArcSalesperson
    {
        public const string Op = "person_salesperson";
        public const string Path = Requests.ArcRoot + Op;
        internal const string RuleKey = "write:archive:person:person_salesperson";
        // Person.cDepCode 的列宽。
        const int MaxDept = 12;
        const string DateFormat = "yyyy-MM-dd";

        public static ArcSalespersonAsk Parse(Dictionary<string, object> body)
        {
            ArcSalespersonAsk ask = new ArcSalespersonAsk();
            ask.Code = ArcReq.CheckCode(ArcCustomerRow.Text(body, "code"), "code");
            ask.Salesperson = Flag(Requests.Field(body, "salesperson"), "salesperson", true).Value;
            ask.Expect = Flag(Requests.Field(body, "expect"), "expect", false);
            string dept = ArcCustomerRow.Text(body, "dept");
            string date = ArcCustomerRow.Text(body, "valid_date");
            if (!ask.Salesperson && (dept != null || date != null))
            {
                throw ArcReq.Bad("dept、valid_date 只在设为业务员时使用", dept != null ? "dept" : "valid_date");
            }
            ask.Dept = dept == null ? null : ArcReq.CheckCode(dept, "dept", MaxDept);
            ask.ValidDate = date == null ? null : Date(date);
            return ask;
        }

        public static ApiResult Run(WorkContext ctx, string op)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Body == null)
            {
                throw new BridgeException(500, "internal", "档案请求缺少请求体");
            }
            ArcSalespersonAsk ask = Parse(ctx.Item.Body);
            PermContext perm = PermCheck.Of(ctx);
            PermCheck.RequireRule(perm, PermRegistry.ForKey(RuleKey));
            if (!PermCheck.Allow(perm, PermObj.Person, ask.Code))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
            Dictionary<string, object> row = Rows.One(ctx.Conn, ArcSalespersonSql.CurrentSql, new object[] { ask.Code });
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "档案不存在");
            }
            bool current = ArcCustomerRow.Cell(row, "flag") == "1";
            CheckExpect(ask, current);
            bool change = current != ask.Salesperson;
            string dept = DeptFor(ctx, perm, ask, row, change);
            if (DryRun.Active)
            {
                DryRun.StopWith(ctx, Body(ask, change, true));
            }
            if (!change)
            {
                return ApiResult.Ok(Body(ask, false, false));
            }
            Write(ctx, ask, dept);
            ArcSalespersonSql.Confirm(ctx, ask, dept);
            return ApiResult.Ok(Body(ask, true, false));
        }

        // 只有真要设为业务员时才需要部门。
        static string DeptFor(WorkContext ctx, PermContext perm, ArcSalespersonAsk ask, Dictionary<string, object> row, bool change)
        {
            return change && ask.Salesperson ? Dept(ctx, perm, ask, row) : null;
        }

        // expect 与当前是否业务员不符：409 state_mismatch，detail.current.salesperson 给当前值。
        static void CheckExpect(ArcSalespersonAsk ask, bool current)
        {
            if (!ask.Expect.HasValue || ask.Expect.Value == current)
            {
                return;
            }
            Dictionary<string, object> now = new Dictionary<string, object>();
            now["salesperson"] = current;
            throw ArcCustomerRow.Mismatch("与 expect 不符：当前" + (current ? "是" : "不是") + "业务员", now);
        }

        // 设为业务员时的业务部门：请求的 dept，缺省取人员档案的部门；必须存在且是末级，并在操作员的部门数据权限内。
        static string Dept(WorkContext ctx, PermContext perm, ArcSalespersonAsk ask, Dictionary<string, object> row)
        {
            string dept = ask.Dept ?? ArcCustomerRow.Cell(row, "dept");
            if (dept.Length == 0)
            {
                throw new BridgeException(409, "dept_required", "设为业务员必须有业务部门，请给出 dept", "dept");
            }
            Dictionary<string, object> found = dept.Length > MaxDept
                ? null : Rows.One(ctx.Conn, ArcSalespersonSql.DeptSql, new object[] { dept });
            if (found == null)
            {
                throw new BridgeException(409, "dept_invalid", "部门不存在或不是末级：" + dept, "dept");
            }
            string stored = ArcCustomerRow.Cell(found, "code");
            if (!PermCheck.Allow(perm, PermObj.Department, stored))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
            return stored;
        }

        // 走人员档案的 EAI diffedit（功能权限已按本路由的规则判过，不再按 archives/update）。
        static void Write(WorkContext ctx, ArcSalespersonAsk ask, string dept)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["bpsnperson"] = ask.Salesperson ? "1" : "0";
            if (ask.Salesperson)
            {
                fields["cdepcode"] = dept;
                if (ask.ValidDate != null)
                {
                    fields["dpvaliddate"] = ask.ValidDate;
                }
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["archive"] = "person";
            body["code"] = ask.Code;
            body["fields"] = fields;
            ArcWrite.Apply(ctx, ArcReq.Parse("update", body));
        }

        internal static Dictionary<string, object> Body(ArcSalespersonAsk ask, bool changed, bool dry)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            if (dry)
            {
                body["dry_run"] = true;
                body["mode"] = DryRunModes.Validate;
            }
            body["archive"] = "person";
            body["code"] = ask.Code;
            body["salesperson"] = ask.Salesperson;
            body["changed"] = changed;
            return body;
        }

        // 布尔值：required 为真时缺少即 400；可选的缺少或 null 当没有。
        static bool? Flag(object raw, string key, bool required)
        {
            if (raw == null)
            {
                if (required)
                {
                    throw ArcReq.Bad("缺少 " + key, key);
                }
                return null;
            }
            if (!(raw is bool))
            {
                throw ArcReq.Bad(key + " 必须是布尔值", key);
            }
            return (bool)raw;
        }

        static string Date(string text)
        {
            DateTime day;
            if (!DateTime.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
                || day.Year < 1900)
            {
                throw ArcReq.Bad("valid_date 必须是 yyyy-MM-dd 日期", "valid_date");
            }
            return text;
        }
    }

    internal sealed class ArcSalespersonAsk
    {
        public string Code;
        public bool Salesperson;
        // 业务部门（设为业务员时）；null 表示取人员档案的部门。
        public string Dept;
        public string ValidDate;
        public bool? Expect;
    }
}
