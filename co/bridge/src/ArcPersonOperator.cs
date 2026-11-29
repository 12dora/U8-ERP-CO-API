using System;
using System.Collections.Generic;

namespace U8Co
{
    // 人员与操作员的对应（archives/person_operator，U8 人员档案「对应操作员」AS020R）：受控 SQL 只写账套库
    // UserHrPersonContro（cPsn_Num ↔ cUser_Id）一张表，UFSYSTEM 只读。
    // 不走 EAI / 人员档案组件：人员档案修改会整卡重写，勾「是操作员」还可能新增 UFSystem 操作员。
    // U8 自己的规则（人员档案保存时）：操作员须在 UA_User 里；一个操作员只能对应一个人员；一个人员只对应一条记录（修改即替换）。
    // 这里更严：已对应的人员或操作员一律 409，调用方先 unlink 再 link，不静默替换；停用的操作员不能对应。
    // 人事参数 HM_IsLogoutCpsnNum 打开时，U8 会停用离职人员的操作员（写 UFSYSTEM），桥不写，所以这种账套上不对应在职之外的人员。
    // 写入范围同其他档案受控 SQL 路由（客户专管业务员、字段、收货地址）：不加测试账套闸门，按账套的写入策略和只读设置放行。
    internal static class ArcPersonOperator
    {
        public const string Op = "person_operator";
        public const string Path = Requests.ArcRoot + Op;
        internal const string RuleKey = "write:archive:person:person_operator";
        internal const string Link = "link";
        internal const string Unlink = "unlink";
        // UA_User.cUser_Id nvarchar(20)。
        const int OperatorMax = 20;

        public static ArcPersonOperatorAsk Parse(Dictionary<string, object> body)
        {
            ArcPersonOperatorAsk ask = new ArcPersonOperatorAsk();
            ask.Person = ArcReq.CheckCode(ArcCustomerRow.Text(body, "person"), "person");
            ask.Operator = ArcReq.CheckCode(ArcCustomerRow.Text(body, "user"), "user", OperatorMax);
            string action = ArcCustomerRow.Text(body, "action");
            if (action != Link && action != Unlink)
            {
                throw ArcReq.Bad("action 必须是 link 或 unlink", "action");
            }
            ask.Linked = action == Link;
            return ask;
        }

        public static ApiResult Run(WorkContext ctx, string op)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Body == null)
            {
                throw new BridgeException(500, "internal", "档案请求缺少请求体");
            }
            ArcPersonOperatorAsk ask = Parse(ctx.Item.Body);
            PermContext perm = PermCheck.Of(ctx);
            PermCheck.RequireRule(perm, PermRegistry.ForKey(RuleKey));
            if (!PermCheck.Allow(perm, PermObj.Person, ask.Person))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
            ApiResult result = ArcCustomerRow.Transact(ctx, "person_operator " + ask.Person,
                delegate(object conn) { return ArcPersonOperatorSql.Apply(conn, perm, ask); });
            ArcPersonOperatorSql.Confirm(ctx, ask);
            return result;
        }

        internal static Dictionary<string, object> Body(ArcPersonOperatorAsk ask)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["person"] = ask.Person;
            body["user"] = ask.Operator;
            body["linked"] = ask.Linked;
            return body;
        }

        // 409 state_mismatch：detail.current 给当前的对应（person 或 user，空串表示没有）。
        internal static BridgeException Mismatch(string message, string key, string value)
        {
            Dictionary<string, object> now = new Dictionary<string, object>();
            now[key] = value;
            return ArcCustomerRow.Mismatch(message, now);
        }
    }

    internal sealed class ArcPersonOperatorAsk
    {
        public string Person;
        public string Operator;
        // true 建立对应（link），false 解除（unlink）。
        public bool Linked;
    }
}
