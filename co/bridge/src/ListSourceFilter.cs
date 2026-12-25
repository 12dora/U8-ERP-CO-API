using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // vouchers/list、vouchers/search 的来源单据筛选：source_type 加 source_id（来源单据主键）或 source_code（来源单号）。
    // 关联取单据追溯的边表（ReportsTraceMap），即明细行或生成单据上记录的来源。调用方的值只进 ? 参数。
    // 来源单据的权限与单据追溯相同：要求来源类型的读取功能权限，来源表头套记录级条件和类型条件。
    internal static class ListSourceFilter
    {
        public const string TypeKey = "source_type";
        public const string IdKey = "source_id";
        public const string CodeKey = "source_code";
        const int TextMax = 60;

        public static bool Owns(string key)
        {
            return key == TypeKey || key == IdKey || key == CodeKey;
        }

        // 该类型可用的来源单据类型。
        public static List<string> Types(ListKind kind)
        {
            List<string> types = new List<string>();
            TraceEdge[] edges = ReportsTraceMap.All();
            for (int i = 0; i < edges.Length; i++)
            {
                if (edges[i].To == kind[ListKind.Name] && !types.Contains(edges[i].From))
                {
                    types.Add(edges[i].From);
                }
            }
            return types;
        }

        // 校验三个键并写进 filters；都没给时不动。
        public static void Parse(ListKind kind, Dictionary<string, object> input, Dictionary<string, object> filters)
        {
            object type = Requests.Field(input, TypeKey);
            object id = Requests.Field(input, IdKey);
            object code = Requests.Field(input, CodeKey);
            if (type == null && id == null && code == null)
            {
                return;
            }
            filters[TypeKey] = CheckType(kind, type as string);
            if ((id == null) == (code == null))
            {
                throw BridgeException.BadField(IdKey, "source_type 要和 source_id、source_code 之一同时给");
            }
            if (id != null)
            {
                filters[IdKey] = GlReq.IntIn(id, IdKey, 1, int.MaxValue);
                return;
            }
            string text = code as string;
            if (text == null || text.Length == 0 || text.Length > TextMax)
            {
                throw BridgeException.BadField(CodeKey, "source_code 必须是 1 到 60 个字符的字符串");
            }
            filters[CodeKey] = text;
        }

        static string CheckType(ListKind kind, string type)
        {
            List<string> types = Types(kind);
            if (types.Count == 0)
            {
                throw BridgeException.BadField(TypeKey, "该单据类型不支持按来源单据筛选");
            }
            if (type == null || !types.Contains(type))
            {
                throw BridgeException.BadField(TypeKey,
                    "source_type 只能是 " + string.Join("、", types.ToArray()));
            }
            return type;
        }

        // ctx 为 null（自检拼 SQL）时不带权限条件。
        public static void Append(StringBuilder sb, ListKind kind, Dictionary<string, object> filters, List<object> ps,
            WorkContext ctx)
        {
            object type;
            if (!filters.TryGetValue(TypeKey, out type))
            {
                return;
            }
            PermContext p = ctx == null ? null : PermCheck.Of(ctx);
            if (p != null)
            {
                PermCheck.RequireRule(p, PermRegistry.ForKey("voucher:" + (string)type));
            }
            TraceEdge[] edges = ReportsTraceMap.All();
            string join = " AND (";
            for (int i = 0; i < edges.Length; i++)
            {
                if (edges[i].To != kind[ListKind.Name] || edges[i].From != (string)type)
                {
                    continue;
                }
                sb.Append(join).Append("h.").Append(kind[ListKind.Id]).Append(" IN (SELECT ").Append(edges[i].Down)
                    .Append(" FROM ").Append(edges[i].Source).Append(" WHERE ").Append(edges[i].Up)
                    .Append(" IN (");
                AppendHeads(sb, edges[i].From, filters, ps, p);
                sb.Append(")").Append(edges[i].Cond).Append(")");
                join = " OR ";
            }
            sb.Append(")");
        }

        // 符合条件的来源单据主键：按主键或单号，套类型条件和记录级条件。
        static void AppendHeads(StringBuilder sb, string from, Dictionary<string, object> filters, List<object> ps,
            PermContext p)
        {
            TraceNode node = ReportsTraceMap.Node(from);
            sb.Append("SELECT h.").Append(node.Id).Append(" FROM ").Append(node.Head).Append(" h WHERE ");
            object value;
            if (filters.TryGetValue(IdKey, out value))
            {
                sb.Append("h.").Append(node.Id);
            }
            else
            {
                value = filters[CodeKey];
                sb.Append(node.Code);
            }
            sb.Append(" = ?");
            ps.Add(value);
            sb.Append(node.Cond);
            PermSql.AppendRule(sb, ps, p, PermRegistry.ForKey("voucher:" + from), "h");
        }
    }
}
