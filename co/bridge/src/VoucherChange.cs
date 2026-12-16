using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 已审核单据变更（vouchers/change）：发货单、销售订单、采购订单。与 U8 客户端「变更」同一做法，单据保持已审核。
    // 请求体同 vouchers/update（type、id、head、lines，行 op 为 add / update / delete，可写字段同修改），另收 reason
    // （≤120 字，只有发货单写表头 cChangeMemo）。复用修改的管线（发货单 SaleEditMore、销售订单 SaleEdit + SoSave、
    // 采购订单 PurchaseEdit），区别只在：闸门反过来要求已审核（未审核 409 请用修改）、跳过未审核专用的闸门；
    // 销售 Save 状态 2 + 表头 cchanger；采购 m_bAlterPO=true + 表头 cchanger，另由桥核对数量不低于已到货 / 已入库 / 已开票
    // （U8 不查）。保存后回读仍已审核，否则回滚 409 u8_rejected。单据锁同修改（DocLocks 按 type + id）。
    internal static class VoucherChange
    {
        public const string Op = "change";
        public const string Path = "/u8co/v1/vouchers/" + Op;
        public const string ReasonKey = "reason";
        public const int ReasonMax = 120;
        internal const string UnverifiedMsg = "单据未审核，请用修改";
        internal const string KeptMsg = "U8 保存后单据不再是已审核状态";
        // 登录前字段表（Requests.RouteSpecs）。
        internal static readonly string[] Spec = new string[] { Path, "type", "id", "head", "lines", ReasonKey };
        static readonly string[] Kinds = new string[] { "dispatch", "sale_order", "purchase_order", "arrival" };

        public static bool Handles(VoucherKind kind)
        {
            return kind != null && Array.IndexOf(Kinds, kind.Name) >= 0;
        }

        // 登录前的类型闸门（Requests.KindGuards）。
        public static void GuardKind(VoucherKind kind)
        {
            if (!Handles(kind))
            {
                throw new BridgeException(400, "bad_request", "变更只支持 type=dispatch、sale_order、purchase_order、arrival", "type");
            }
        }

        public static string RuleKey(string kind)
        {
            return "write:voucher:" + kind + ":" + Op;
        }

        // 登录前（Requests.ApplyPayload）：head / lines 同修改，reason 校验。
        public static void Fill(Dictionary<string, object> body, WorkItem item)
        {
            item.Head = Json.OptionalHead(body, item.Type);
            item.Lines = Json.UpdateLines(body, item.Type);
            bool headEmpty = item.Head == null || item.Head.Count == 0;
            bool linesEmpty = item.Lines == null || item.Lines.Length == 0;
            if (headEmpty && linesEmpty)
            {
                throw new BridgeException(400, "bad_request", "没有要变更的内容");
            }
            ReasonOf(body, item.Type);
        }

        // reason：省略或 null 视为不写；字符串，去两端空格后 1–120 字、不含控制字符；只有发货单收。
        public static string ReasonOf(Dictionary<string, object> body, VoucherKind kind)
        {
            object raw = body == null ? null : Requests.Field(body, ReasonKey);
            if (raw == null)
            {
                return null;
            }
            if (kind == null || kind.Name != "dispatch")
            {
                throw ArcReq.Bad("只有发货单可以填写变更原因", ReasonKey);
            }
            string text = raw as string;
            if (text == null)
            {
                throw ArcReq.Bad("reason 必须是字符串", ReasonKey);
            }
            return CheckReason(text.Trim());
        }

        // 去空白后的 reason：1–120 字，不含控制字符。
        static string CheckReason(string text)
        {
            if (text.Length == 0 || text.Length > ReasonMax)
            {
                throw ArcReq.Bad("reason 长度必须在 1 到 " + ReasonMax.ToString(CultureInfo.InvariantCulture) + " 之间", ReasonKey);
            }
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < ' ' || text[i] == '\x7f')
                {
                    throw ArcReq.Bad("reason 含有控制字符", ReasonKey);
                }
            }
            return text;
        }

        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null)
            {
                throw new BridgeException(500, "internal", "变更请求缺少上下文");
            }
            WorkItem item = ctx.Item;
            GuardKind(item.Type);
            ChangeAsk ask = new ChangeAsk();
            ask.Reason = ReasonOf(item.Body, item.Type);
            Dictionary<string, object> head = item.Head ?? new Dictionary<string, object>();
            object[] lines = item.Lines ?? new object[0];
            VoucherChangeGate.Permit(ctx, item.Type, item.Id);
            switch (item.Type.Name)
            {
                case "dispatch":
                    return SaleEditMore.Change(ctx, item.Type, item.Id, head, lines, ask);
                case "sale_order":
                    return SaleEdit.Change(ctx, item.Type, item.Id, head, lines, ask);
                case "arrival":
                    return PuEditMore.Change(ctx, item.Type, item.Id, head, lines, ask);
            }
            return PurchaseEdit.Change(ctx, item.Type, item.Id, head, lines, ask);
        }

        // 变更人：与修改人戳记同一来源（登录名，取不到时用操作员编码）。
        internal static string UserOf(WorkContext ctx)
        {
            string user = ctx.Session == null || ctx.Session.OperatorName == null ? "" : ctx.Session.OperatorName.Trim();
            if (user.Length == 0 && ctx.Item != null && ctx.Item.Operator != null)
            {
                user = ctx.Item.Operator.Trim();
            }
            return user;
        }

        // 表头写变更人 cchanger（实测 Save 照写 cChanger），发货单另写变更原因 cchangememo（请求带了才写）。
        internal static void StampHead(WorkContext ctx, object dom, ChangeAsk ask)
        {
            if (ask == null)
            {
                return;
            }
            List<object> rows = DomRows.RowsOf(dom);
            if (rows == null || rows.Count < 1)
            {
                throw new BridgeException(500, "internal", "模板没有字段");
            }
            List<string> schema = DomRows.Schema(dom);
            DomRows.Set(dom, rows[0], "cchanger", UserOf(ctx), schema);
            if (ask.Reason != null)
            {
                DomRows.Set(dom, rows[0], "cchangememo", ask.Reason, schema);
            }
        }
    }

    // 变更模式的参数。null 表示普通修改（vouchers/update）。
    internal sealed class ChangeAsk
    {
        internal string Reason;
    }
}
