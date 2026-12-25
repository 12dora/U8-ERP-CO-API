using System;
using System.Collections.Generic;

namespace U8Co
{
    // 写路由里读单据内容（预演映像、生单前读来源单据）用的读取权限：与同类型 vouchers/load 同一套规则，
    // 即功能权限（voucher:<类型>）、记录级数据权限（PermHook.Readable）、字段权限遮蔽（PermColumnMap.Plan + PermMask.Mask）。
    // 读不了的单据只给类型和 id，不给内容；规则缺失或权限快照取不到一律按读不了处理（失败即拒绝）。
    internal static class PermRead
    {
        internal const string LoadPath = "/u8co/v1/vouchers/load";
        public const string Denied = "no_permission";

        static PermRule RuleOf(VoucherKind kind)
        {
            return kind == null ? null : PermRegistry.ForKey("voucher:" + kind.Name);
        }

        // 生单读来源单据之前：功能权限不足、或单据存在但不在数据权限内都是 403；单据不存在放行（调用方回 404）。
        public static void Require(WorkContext ctx, VoucherKind kind, int id)
        {
            PermRule rule = RuleOf(kind);
            PermContext p = PermCheck.Of(ctx);
            PermCheck.RequireRule(p, rule);
            if (!PermHook.Readable(ctx.Conn, p, rule, kind, id))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedData);
            }
        }

        // 操作员能否读取这张单据（同 vouchers/load）：功能权限和记录级数据权限都满足；规则或权限快照缺失按读不了。
        internal static bool CanRead(object conn, PermContext p, VoucherKind kind, int id)
        {
            PermRule rule = RuleOf(kind);
            return p != null && rule != null && p.HasAny(rule.Auths) && PermHook.Readable(conn, p, rule, kind, id);
        }

        internal static bool CanRead(object conn, DryRunState s, VoucherKind kind, int id)
        {
            WorkContext ctx = s == null ? null : s.Ctx;
            return CanRead(conn, ctx == null || ctx.Item == null ? null : PermCheck.Of(ctx), kind, id);
        }

        // 预演映像：读不了的只给 type / id / state=no_permission；读得了的按该类型的字段权限遮蔽后给出。
        public static Dictionary<string, object> Preview(object conn, DryRunState s, VoucherKind kind, int id)
        {
            if (!CanRead(conn, s, kind, id))
            {
                return Hidden(kind, id);
            }
            Dictionary<string, object> doc = DryRunPreview.Doc(conn, kind, id);
            Mask(PermCheck.Of(s.Ctx), s.Ctx.Item, kind, doc);
            return doc;
        }

        internal static Dictionary<string, object> Hidden(VoucherKind kind, int id)
        {
            Dictionary<string, object> doc = new Dictionary<string, object>();
            doc["type"] = kind.Name;
            doc["id"] = id;
            doc["state"] = Denied;
            return doc;
        }

        // 顶层单号、表头、表体、合并检验的 merge_sources 按 vouchers/load 同一范围遮字段，masked_fields 标在单据映像上。
        internal static int Mask(PermContext p, WorkItem request, VoucherKind kind, Dictionary<string, object> doc)
        {
            WorkItem asLoad = new WorkItem();
            asLoad.Path = LoadPath;
            asLoad.Type = kind;
            asLoad.Acc = request == null ? null : request.Acc;
            asLoad.Config = request == null ? null : request.Config;
            Dictionary<string, object> body = new Dictionary<string, object>();
            object part;
            foreach (string name in new string[] { "code", "head", "lines", QmMergeRead.Key })
            {
                if (doc.TryGetValue(name, out part))
                {
                    body[name] = part;
                }
            }
            int n = PermMask.Mask(p, LoadPath, PermColumnMap.Plan(asLoad), body);
            if (n > 0)
            {
                // 表头、表体就地置空；单号是标量，连同 masked_fields 写回。
                foreach (string name in new string[] { "code", PermMask.Key })
                {
                    if (body.TryGetValue(name, out part))
                    {
                        doc[name] = part;
                    }
                }
            }
            return n;
        }
    }
}
