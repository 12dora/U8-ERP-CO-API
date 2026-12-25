using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 请求 → 它执行的全部写入操作 id（WriteOperations）。编号与请求体字段的对应关系只在这里，与 API write_operation_ids 同一口径，
    // 共用向量 res/write-operation-vectors.json。第一个是主操作，其后是合并制单的其它类型、连带写入（WriteImplied）和制单预演先做的应收 / 应付审核。
    // 读不出的部分写成 ?：action、类型、来源只认目录里该路由出现过的值；带 ? 的 id 不在目录里，不会放行。
    internal static class WriteOperationIds
    {
        const string Root = "/u8co/v1/";
        const string Unknown = "?";
        // 一次请求含多种单据类型的制单 / 取消制单：每种类型的 id 都带这个后缀，代替单一类型的 id。
        const string Mixed = "+mixed";
        const string Compose = "transactions";
        const string Verify = "vouchers/verify";
        const string Generate = "vouchers/generate";
        const string Update = "vouchers/update";
        const string Create = "vouchers/create";
        const string Make = "arap/voucher";
        const string Drop = "arap/voucher/delete";
        const string Redo = "arap/voucher/redo";
        const string MoKind = "production_order";
        // 生产订单修改的行上不算写行字段的键。
        static readonly string[] MoOther = new string[]
        {
            "op", "line_id", "inv_code", MoUpdateSubsReq.Key, MoCompReq.Key, ComposeRef.Key
        };
        static readonly Regex Batch = new Regex("^([A-Z]+)[0-9]+\\z", RegexOptions.CultureInvariant);
        // 类型取自请求体的哪个字段：先看整条路由，再看路由的第一段。
        static readonly Dictionary<string, string> KindFields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "vouchers", "type" }, { "workflow", "type" }, { "archives", "archive" }, { "arap", "flag" }, { "notes", "flag" },
            { Redo, "type" }, { "openings/arap", "side" }, { "openings/post", "module" }, { "periods/close", "module" }
        };

        // path 是完整路径（/u8co/v1/…）。至少返回一个 id，不重复。
        internal static string[] Of(string path, Dictionary<string, object> body)
        {
            List<string> ids = new List<string>();
            string route = RouteOf(path);
            if (route == Compose)
            {
                Steps(ids, body);
            }
            else
            {
                Request(ids, route, body);
            }
            return ids.ToArray();
        }

        // 制单带 with_arap_verify: true（同一回滚事务里先审核再拼凭证）：只有预演才能放行。
        internal static bool DryOnly(string path, Dictionary<string, object> body)
        {
            return RouteOf(path) == Make && IsTrue(Requests.Field(body, ArapVoucherPreAudit.Field));
        }

        static string RouteOf(string path)
        {
            return path != null && path.StartsWith(Root, StringComparison.Ordinal) ? path.Substring(Root.Length) : path ?? "";
        }

        // 组合写入：各步骤 id 的并集；读不懂的步骤记 transactions:?。
        static void Steps(List<string> ids, Dictionary<string, object> body)
        {
            IList steps = Requests.Field(body, "steps") as IList;
            if (steps == null || steps.Count == 0)
            {
                Add(ids, Compose + ":" + Unknown);
                return;
            }
            foreach (object raw in steps)
            {
                Dictionary<string, object> step = raw as Dictionary<string, object>;
                string route = Requests.Field(step, "path") as string;
                Dictionary<string, object> own = Requests.Field(step, "body") as Dictionary<string, object>;
                if (own == null || WriteOperations.PartsOf(Canonical(route)) == null)
                {
                    Add(ids, Compose + ":" + Unknown);
                    continue;
                }
                Request(ids, route, own);
            }
        }

        static void Request(List<string> ids, string route, Dictionary<string, object> body)
        {
            string own = Canonical(route);
            Dictionary<string, object> map = own == route ? body : Rewritten(route, body);
            WriteOperations.Parts parts = WriteOperations.PartsOf(own);
            if (parts == null)
            {
                Add(ids, own + ":" + Unknown);
                return;
            }
            string head = own + ActionOf(own, parts, map);
            if (own == "periods/close" && ThroughOf(ids, head, map))
            {
                return;
            }
            List<string> kinds = KindsOf(own, parts, map);
            foreach (string kind in kinds)
            {
                Add(ids, head + ":" + kind + SourceOf(parts, map, kind));
            }
            if (kinds.Count == 0)
            {
                Add(ids, head);
            }
            AddJoined(ids, own, map, kinds);
        }

        // 按别的路由的 id 判定的写路由：旧版审核路由；intercompany/generate_buyer 只在 API 上有，向量两边共用。
        static string Canonical(string route)
        {
            if (route == "sale-orders/verify" || route == "dispatches/verify")
            {
                return Verify;
            }
            return route == "intercompany/generate_buyer" ? Generate : route;
        }

        static Dictionary<string, object> Rewritten(string route, Dictionary<string, object> body)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            if (Canonical(route) == Generate)
            {
                map["type"] = Requests.Field(body, "type");
                map["source_type"] = "purchase_order";
                return map;
            }
            string action = Requests.Field(body, "action") as string;
            map["type"] = route == "dispatches/verify" ? "dispatch" : "sale_order";
            map["action"] = action == "verify" || action == "unverify" ? action : null;
            return map;
        }

        static string ActionOf(string route, WriteOperations.Parts parts, Dictionary<string, object> map)
        {
            if (parts.Actions.Count == 0)
            {
                return "";
            }
            return "#" + Known(parts.Actions, Requests.Field(map, route == "notes/process" ? "op" : "action"));
        }

        // 月末结账的 through：true 时一次结多个模块，不看 module；不是布尔时按读不懂处理。
        static bool ThroughOf(List<string> ids, string head, Dictionary<string, object> map)
        {
            object through = Requests.Field(map, "through");
            if (through == null || false.Equals(through))
            {
                return false;
            }
            Add(ids, head + (IsTrue(through) ? "+through" : ":" + Unknown));
            return true;
        }

        // 请求涉及的类型（路由没有类型时为空表）。
        static List<string> KindsOf(string route, WriteOperations.Parts parts, Dictionary<string, object> map)
        {
            if (route == Make || route == Drop)
            {
                return MergedKinds(route, parts, map);
            }
            List<string> kinds = new List<string>();
            if (parts.Kinds.Count == 0)
            {
                return kinds;
            }
            foreach (object raw in RawKinds(route, map))
            {
                Add(kinds, Known(parts.Kinds, raw));
            }
            if (route == Redo && !SameSide(kinds, map))
            {
                Add(kinds, Unknown);
            }
            return (route == Update || route == Create) && kinds[0] == MoKind ? MoKinds(route, map) : kinds;
        }

        static IEnumerable RawKinds(string route, Dictionary<string, object> map)
        {
            if (route == "arap/process/voucher")
            {
                IList list = Requests.Field(map, "cancel_nos") as IList;
                return BatchKinds(list != null && list.Count > 0 ? list : new object[] { null });
            }
            if (route == "arap/process/cancel")
            {
                return BatchKinds(new object[] { Requests.Field(map, "cancel_no") });
            }
            if (route == "arap/writeoff")
            {
                return new object[] { Requests.Field(Requests.Field(map, "receipt") as Dictionary<string, object>, "type") };
            }
            string field;
            if (!KindFields.TryGetValue(route, out field))
            {
                field = KindFields[route.Split('/')[0]];
            }
            return new object[] { Requests.Field(map, field) };
        }

        // 处理号开头的字母就是处理类型。
        static List<object> BatchKinds(IList numbers)
        {
            List<object> kinds = new List<object>();
            foreach (object raw in numbers)
            {
                Match shape = Batch.Match(raw as string ?? "");
                kinds.Add(shape.Success ? shape.Groups[1].Value : null);
            }
            return kinds;
        }

        // 制单、取消制单覆盖的单据类型：顶层 type 在前，再是 ids 各项的 type。取消制单两者都没给时取 flag。
        static List<string> MergedKinds(string route, WriteOperations.Parts parts, Dictionary<string, object> map)
        {
            object top = Requests.Field(map, "type");
            List<string> listed = ListedKinds(parts, map);
            List<string> kinds = new List<string>();
            if (top != null)
            {
                Add(kinds, Known(parts.Kinds, top));
            }
            bool clear = MergeClear(route, map) && (kinds.Count == 0 || listed.Count == 0 || listed.Contains(kinds[0]));
            foreach (string kind in listed)
            {
                Add(kinds, kind);
            }
            if (kinds.Count == 0)
            {
                Add(kinds, route == Drop ? SideOf(map) : Unknown);
                return Marked(kinds, clear);
            }
            return Marked(kinds, clear && (route == Make || SameSide(kinds, map)));
        }

        static List<string> ListedKinds(WriteOperations.Parts parts, Dictionary<string, object> map)
        {
            IList list = Requests.Field(map, "ids") as IList;
            List<string> listed = new List<string>();
            for (int i = 0; list != null && i < list.Count; i++)
            {
                Add(listed, Known(parts.Kinds, Requests.Field(list[i] as Dictionary<string, object>, "type")));
            }
            return listed;
        }

        static string SideOf(Dictionary<string, object> map)
        {
            string flag = Requests.Field(map, "flag") as string;
            return flag == "AR" || flag == "AP" ? flag : Unknown;
        }

        // ids 给了须是数组；with_arap_verify、with_arap_unverify 给了须是布尔。
        static bool MergeClear(string route, Dictionary<string, object> map)
        {
            object ids = Requests.Field(map, "ids");
            object joined = Requests.Field(map, route == Drop ? ArapVoucherDrop.WithUnverifyField : ArapVoucherPreAudit.Field);
            return (ids == null || ids is IList) && (joined == null || joined is bool);
        }

        // 请求体 flag 与各单据类型同侧（AR / AP）。
        static bool SameSide(List<string> kinds, Dictionary<string, object> map)
        {
            string flag = Requests.Field(map, "flag") as string;
            foreach (string kind in kinds)
            {
                if (kind != Unknown && ArapVoucherReq.FlagOf(kind) != flag)
                {
                    return false;
                }
            }
            return true;
        }

        static List<string> Marked(List<string> kinds, bool clear)
        {
            List<string> known = kinds.FindAll(delegate(string kind) { return kind != Unknown; });
            clear = clear && known.Count == kinds.Count;
            List<string> marked = known.Count < 2 ? known : known.ConvertAll(delegate(string kind) { return kind + Mixed; });
            if (!clear)
            {
                marked.Add(Unknown);
            }
            return marked;
        }

        // 生产订单新增、修改：任一行带 allocations / components（键不分大小写，值不为 null）时按子件编号计；
        // 新增时它代替整单编号，修改时请求还写行字段、增删行或写表头（MoFields）就再加整单编号。
        // 整行是引用时看不到它带了哪些键，另记读不懂的编号。
        static List<string> MoKinds(string route, Dictionary<string, object> map)
        {
            List<string> kinds = new List<string>();
            IList lines = Requests.Field(map, "lines") as IList;
            foreach (string part in new string[] { MoUpdateSubsReq.Key, MoCompReq.Key })
            {
                for (int i = 0; lines != null && i < lines.Count; i++)
                {
                    if (MfgReq.Raw(lines[i] as Dictionary<string, object>, part) != null)
                    {
                        Add(kinds, MoKind + "+" + part);
                    }
                }
            }
            if (kinds.Count == 0 || (route == Update && MoFields(map, lines)))
            {
                kinds.Insert(0, MoKind);
            }
            for (int i = 0; lines != null && i < lines.Count; i++)
            {
                if (MfgReq.Raw(lines[i] as Dictionary<string, object>, ComposeRef.Key) != null)
                {
                    Add(kinds, Unknown);
                }
            }
            return kinds;
        }

        // 生产订单修改写了表头或行字段：表头、任一行有值不为 null 的键，行上的定位键、子件键和引用键除外。
        static bool MoFields(Dictionary<string, object> map, IList lines)
        {
            if (HasValue(Requests.Field(map, "head") as Dictionary<string, object>, new string[0]))
            {
                return true;
            }
            for (int i = 0; lines != null && i < lines.Count; i++)
            {
                Dictionary<string, object> row = lines[i] as Dictionary<string, object>;
                if (HasValue(row, MoOther) || Structural(row))
                {
                    return true;
                }
            }
            return false;
        }

        // op 不是 update 的行增删订单行，按整单编号算，不看行上还有没有别的字段。
        static bool Structural(Dictionary<string, object> row)
        {
            object op = MfgReq.Raw(row, "op");
            return op != null && !"update".Equals(op);
        }

        static bool HasValue(Dictionary<string, object> map, string[] except)
        {
            if (map == null)
            {
                return false;
            }
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (kv.Value != null && Array.IndexOf(except, kv.Key.ToLowerInvariant()) < 0)
                {
                    return true;
                }
            }
            return false;
        }

        // 省略 source_type 即该单据类型的缺省来源（Kinds.GenerateFrom）；写了 null 不算省略。
        static string SourceOf(WriteOperations.Parts parts, Dictionary<string, object> map, string kind)
        {
            if (parts.Sources.Count == 0)
            {
                return "";
            }
            object source;
            if (map == null || !map.TryGetValue("source_type", out source))
            {
                VoucherKind found = Kinds.Find(kind);
                source = found == null ? null : found.GenerateFrom;
            }
            return "<-" + Known(parts.Sources, source);
        }

        // 同一请求里另外执行的写入。
        static void AddJoined(List<string> ids, string route, Dictionary<string, object> map, List<string> kinds)
        {
            WriteRequestInfo info = new WriteRequestInfo();
            info.Path = Root + route;
            info.Type = Requests.Field(map, "type") as string;
            foreach (KeyValuePair<WriteRequestInfo, Dictionary<string, object>> one in WriteImplied.Of(info, map))
            {
                Request(ids, RouteOf(one.Key.Path), one.Value);
            }
            if (!DryOnly(Root + route, map))
            {
                return;
            }
            foreach (string kind in kinds)
            {
                Dictionary<string, object> audit = new Dictionary<string, object>();
                audit["type"] = kind.Split('+')[0];
                audit["action"] = "arap_verify";
                Request(ids, Verify, audit);
            }
        }

        static string Known(HashSet<string> values, object raw)
        {
            string text = raw as string;
            return text != null && values.Contains(text) ? text : Unknown;
        }

        static bool IsTrue(object raw)
        {
            return raw is bool && (bool)raw;
        }

        static void Add(List<string> list, string text)
        {
            if (!list.Contains(text))
            {
                list.Add(text);
            }
        }
    }
}
