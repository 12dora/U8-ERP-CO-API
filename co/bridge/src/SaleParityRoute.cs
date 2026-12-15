using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // vouchers/parity：按单据类型和主键批量执行只读一致性校验（与写后校验共用 SaleParityRules / SaleParitySql）。
    // 纯 SQL 读路由，进读线程池（RouteClass），权限同 vouchers/load（PermRegistry voucher:<type> + PermHook.Readable），
    // 只读账套允许调用。不存在、同表另一类型或无记录级数据权限的主键列入 missing，不暴露越权单据的存在。
    internal static class SaleParityRoute
    {
        internal const string Path = "/u8co/v1/vouchers/parity";
        internal const string Action = "parity";
        internal const int MaxIds = 200;

        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Type == null)
            {
                throw BridgeException.BadField("type", "缺少单据类型");
            }
            VoucherKind kind = ctx.Item.Type;
            int[] ids = Parse(kind, ctx.Item.Body);
            List<object> items = new List<object>();
            List<object> missing = new List<object>();
            for (int i = 0; i < ids.Length; i++)
            {
                int id = ids[i];
                if (!PermHook.Readable(ctx.Conn, ctx.Perm, ctx.PermRule, kind, id))
                {
                    missing.Add(id);
                    continue;
                }
                ParityCheckResult res = SaleParity.CheckDoc(ctx.Conn, kind.Name, id, false, false);
                if (res == null)
                {
                    missing.Add(id);
                    continue;
                }
                List<ParityViolation> warns = SaleParity.CheckProfileWarnings(
                    ctx.Config, ctx.Item.Acc, ctx.Conn, kind.Name, id);
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["id"] = id;
                row["code"] = res.Code;
                row["version"] = res.Version;
                row["violations"] = SaleParity.ToMaps(res.Violations);
                row["warnings"] = SaleParity.ToMaps(warns);
                items.Add(row);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name;
            body["items"] = items;
            body["missing"] = missing;
            return ApiResult.Ok(body);
        }

        public static int[] Parse(VoucherKind kind, Dictionary<string, object> body)
        {
            if (kind == null || !SaleParity.Supports(kind.Name))
            {
                throw BridgeException.BadField("type", "该单据类型不支持一致性校验");
            }
            IList list = IdList(body);
            int[] ids = new int[list.Count];
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < list.Count; i++)
            {
                string at = FieldPath.Item("ids", i);
                ids[i] = Id(list[i], at);
                if (!seen.Add(ids[i]))
                {
                    throw BridgeException.BadField(at, "ids 有重复");
                }
            }
            return ids;
        }

        static IList IdList(Dictionary<string, object> body)
        {
            object raw = Requests.Field(body, "ids");
            if (raw == null)
            {
                throw BridgeException.BadField("ids", "缺少字段 ids");
            }
            IList list = raw as IList;
            if (list == null || raw is string)
            {
                throw BridgeException.BadField("ids", "ids 必须是 JSON 数组");
            }
            if (list.Count < 1 || list.Count > MaxIds)
            {
                throw BridgeException.BadField("ids", "ids 必须是 1 到 200 个");
            }
            return list;
        }

        static int Id(object value, string at)
        {
            long number = value is int ? (int)value : value is long ? (long)value : long.MinValue;
            if (number == long.MinValue)
            {
                throw BridgeException.BadField(at, "单据 id 必须是整数");
            }
            if (number < 1 || number > int.MaxValue)
            {
                throw BridgeException.BadField(at, "单据 id 无效");
            }
            return (int)number;
        }

        public static void Note(WorkItem item, int[] ids)
        {
            StringBuilder sb = new StringBuilder("一致性校验 ");
            sb.Append(ids.Length.ToString(CultureInfo.InvariantCulture)).Append(" 张");
            CoRows.Note(item, sb.ToString());
        }
    }
}
