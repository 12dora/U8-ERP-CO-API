using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 多来源生单的一张来源：来源单据主键和要参照的行（同 vouchers/generate 的 lines 形状）。
    internal sealed class GenSource
    {
        public int Id;
        public object[] Lines;
    }

    // 一个目标单据类型的多来源声明（声明表见 GenSourceTargets）。
    internal sealed class GenSourceTarget
    {
        public string Kind;
        // 总是可用的来源类型；第一个是缺省。
        public string[] Sources;
        // 开关打开时另可用的来源类型。
        public string[] GatedSources = new string[0];
        // 开关打开时行数量可为负的来源类型。
        public string[] SignedSources = new string[0];
        // 单张 id + lines 是否同样收负数；false 时负数只用于 sources（一张来源没有可混合的红字）。
        public bool SignedSingle = true;
        // 开关；null 视为打开。
        public Func<WorkItem, bool> Gate;
        // 一张来源要锁的键（来源类型，来源）；null 或返回 null 时是 "<来源类型>:<id>"。
        public Func<string, GenSource, string[]> Keys;

        internal bool Open(WorkItem item)
        {
            return Gate == null || Gate(item);
        }

        internal string[] Allowed(WorkItem item)
        {
            List<string> names = new List<string>(Sources);
            if (Open(item))
            {
                names.AddRange(GatedSources);
            }
            return names.ToArray();
        }

        internal bool Signed(WorkItem item, string source)
        {
            return Array.IndexOf(SignedSources, source) >= 0 && Open(item);
        }
    }

    // vouchers/generate 的多来源形状：sources = [{id, lines: [...]}, ...]，与单张的 id + lines 互斥；单张的 id + lines
    // 是 n = 1 的同一条路径（Of）。来源 1 到 200 张、id 不重复，各行合计 1 到 LineCap.MaxLines 行，行形状同 Json.GenerateLines。
    // 审计、幂等和失败时的单据 id 取第一张来源；审计另有 source_ids 记全部来源（AuditIds）。每张来源按声明加锁，另锁 "new:<目标类型>"（DocLocks.GenerateKeys）。
    internal static class GenSources
    {
        internal const string Field = "sources";
        const string Path = "/u8co/v1/vouchers/generate";
        internal const int MaxSources = 200;

        internal static bool Asked(Dictionary<string, object> body, string path)
        {
            return path == Path && body != null && body.ContainsKey(Field);
        }

        // 目标类型的声明；不支持多来源时 null。
        internal static GenSourceTarget Find(string kind)
        {
            return GenSourceTargets.Find(kind);
        }

        internal static GenSourceTarget Find(WorkItem item)
        {
            return item == null || item.Type == null ? null : Find(item.Type.Name);
        }

        // 登录前（Requests.ApplyId）：解析 sources，id 取第一张来源。
        internal static void Apply(Dictionary<string, object> body, WorkItem item, AuditDraft draft)
        {
            Apply(body, item, draft, Find(item));
        }

        internal static void Apply(Dictionary<string, object> body, WorkItem item, AuditDraft draft, GenSourceTarget target)
        {
            if (target == null)
            {
                throw Unsupported(item);
            }
            if (body.ContainsKey("id") || body.ContainsKey("lines") || body.ContainsKey(QmMergeReq.Field))
            {
                throw BridgeException.BadField(Field, "sources 不能与 id、lines、source_ids 同时给出");
            }
            object raw;
            string source = body.TryGetValue("source_type", out raw) ? raw as string : null;
            item.GenSources = Parse(body[Field], item.Type, target.Signed(item, source ?? target.Sources[0]));
            item.HasId = true;
            item.Id = item.GenSources[0].Id;
            if (draft != null)
            {
                draft.HasId = true;
                draft.Id = item.Id;
                draft.SourceIds = AuditIds(item);
            }
        }

        // 来源类型已按 Kinds.Sources 定下（Requests.FillGenerate）：多来源只收声明里当前可用的来源类型。
        internal static void CheckSource(WorkItem item)
        {
            CheckSource(item, Find(item));
        }

        internal static void CheckSource(WorkItem item, GenSourceTarget target)
        {
            if (item.GenSources == null)
            {
                return;
            }
            if (target == null || item.Source == null || Array.IndexOf(target.Allowed(item), item.Source.Name) < 0)
            {
                throw WrongSource(item, target);
            }
        }

        internal static BridgeException WrongSource(WorkItem item)
        {
            return WrongSource(item, Find(item));
        }

        static BridgeException WrongSource(WorkItem item, GenSourceTarget target)
        {
            if (target == null)
            {
                return Unsupported(item);
            }
            string[] allowed = target.Allowed(item);
            for (int i = 0; i < allowed.Length; i++)
            {
                allowed[i] = Title(Kinds.Find(allowed[i]));
            }
            return BridgeException.BadField(Field,
                "sources 只用于参照" + string.Join("或", allowed) + "生成" + Title(Kinds.Find(target.Kind)));
        }

        static BridgeException Unsupported(WorkItem item)
        {
            return BridgeException.BadField(Field, Title(item == null ? null : item.Type) + "不支持多来源生单");
        }

        // 单据名称，不带括号里的说明。
        static string Title(VoucherKind kind)
        {
            if (kind == null)
            {
                return "该单据";
            }
            int at = kind.Title.IndexOf('(');
            return at < 0 ? kind.Title : kind.Title.Substring(0, at);
        }

        // 单张 id + lines 的行数量能否为负（SignedSingle）。
        internal static bool Signed(WorkItem item)
        {
            GenSourceTarget target = Find(item);
            return target != null && target.SignedSingle && item.Source != null && target.Signed(item, item.Source.Name);
        }

        internal static bool HasNegativeLine(object[] lines)
        {
            if (lines == null)
            {
                return false;
            }
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> row = lines[i] as Dictionary<string, object>;
                object raw;
                decimal qty;
                if (row != null && row.TryGetValue("quantity", out raw) && Json.TryQty(raw, out qty) && qty < 0m)
                {
                    return true;
                }
            }
            return false;
        }

        // 纯解析；allowNegative 为 false 时要求正数数量。
        internal static GenSource[] Parse(object raw, VoucherKind kind, bool allowNegative)
        {
            IList list = raw as IList;
            if (list == null)
            {
                throw BridgeException.BadField(Field, "sources 必须是 JSON 数组");
            }
            if (list.Count < 1 || list.Count > MaxSources)
            {
                throw BridgeException.BadField(Field,
                    "sources 必须是 1 到 " + MaxSources.ToString(CultureInfo.InvariantCulture) + " 张来源单据");
            }
            GenSource[] sources = new GenSource[list.Count];
            HashSet<int> ids = new HashSet<int>();
            int total = 0;
            for (int i = 0; i < list.Count; i++)
            {
                sources[i] = One(list[i], kind, FieldPath.Item(Field, i), allowNegative);
                if (!ids.Add(sources[i].Id))
                {
                    throw BridgeException.BadField(IdField(i), "来源单据重复");
                }
                total += sources[i].Lines.Length;
            }
            if (total > LineCap.MaxLines)
            {
                throw BridgeException.BadField(Field, "各来源合计的明细必须是 1 到 " + LineCap.Num() + " 行");
            }
            return sources;
        }

        static GenSource One(object raw, VoucherKind kind, string at, bool allowNegative)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw BridgeException.BadField(at, "来源必须是对象");
            }
            foreach (string key in map.Keys)
            {
                if (key != "id" && key != "lines")
                {
                    throw BridgeException.BadField(FieldPath.Join(at, key), "含未知字段");
                }
            }
            GenSource source = new GenSource();
            source.Id = IdOf(map, at);
            try
            {
                source.Lines = Json.GenerateLines(map, kind, false, allowNegative);
            }
            catch (BridgeException ex)
            {
                // field 写成 sources.<i>.lines.<j>.x。
                throw FieldPath.Under(ex, at);
            }
            return source;
        }

        static int IdOf(Dictionary<string, object> map, string at)
        {
            string field = FieldPath.Join(at, "id");
            object value;
            if (!map.TryGetValue("id", out value))
            {
                throw BridgeException.BadField(field, "缺少来源单据 id");
            }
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
                throw BridgeException.BadField(field, "来源单据 id 必须是整数");
            }
            if (number < 1 || number > int.MaxValue)
            {
                throw BridgeException.BadField(field, "来源单据 id 无效");
            }
            return (int)number;
        }

        // 出错字段路径。
        internal static string IdField(int source)
        {
            return FieldPath.Join(FieldPath.Item(Field, source), "id");
        }

        internal static string LineField(int source, int line)
        {
            return FieldPath.Join(FieldPath.Item(Field, source), FieldPath.Item("lines", line));
        }

        // 生单的锁键（单张与多张同一条路径）：各来源按声明加锁，另锁 "new:<目标类型>"。
        internal static string[] LockKeys(WorkItem item, GenSourceTarget target)
        {
            string name = item.Source != null && item.Source.Name != null ? item.Source.Name : target.Sources[0];
            GenSource[] sources = Of(item, item.Id, item.Lines);
            List<string> keys = new List<string>(sources.Length + 1);
            for (int i = 0; i < sources.Length; i++)
            {
                string[] own = target.Keys == null ? null : target.Keys(name, sources[i]);
                if (own == null)
                {
                    keys.Add(name + ":" + sources[i].Id.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    keys.AddRange(own);
                }
            }
            keys.Add("new:" + target.Kind);
            return keys.ToArray();
        }

        // 单张的 id + lines 包成一个来源（n = 1）。
        internal static GenSource[] Of(WorkItem item, int sourceId, object[] lines)
        {
            if (item != null && item.GenSources != null)
            {
                return item.GenSources;
            }
            GenSource one = new GenSource();
            one.Id = sourceId;
            one.Lines = lines ?? new object[0];
            return new GenSource[] { one };
        }

        // 各来源的请求行按来源顺序连成一串，与目标单据表体行一一对应；单张来源就是请求的 lines。
        internal static object[] AllLines(WorkItem item)
        {
            List<object> all = new List<object>();
            foreach (GenSource one in Of(item, item.Id, item.Lines))
            {
                all.AddRange(one.Lines);
            }
            return all.ToArray();
        }

        // 组合写入取锁键：请求解析不通过时只取各来源的 id（行为空）；一个也没有时 null。
        internal static GenSource[] IdsOnly(Dictionary<string, object> body)
        {
            IList list = Requests.Field(body, Field) as IList;
            if (list == null)
            {
                return null;
            }
            List<GenSource> parsed = new List<GenSource>();
            for (int i = 0; i < list.Count; i++)
            {
                int id = CoRows.AsId(Requests.Field(list[i] as Dictionary<string, object>, "id"));
                if (id > 0)
                {
                    GenSource one = new GenSource();
                    one.Id = id;
                    one.Lines = new object[0];
                    parsed.Add(one);
                }
            }
            return parsed.Count > 0 ? parsed.ToArray() : null;
        }

        // 请求里的来源单据 id（响应 source_ids），按请求顺序。
        internal static object[] Ids(GenSource[] sources)
        {
            object[] ids = new object[sources.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                ids[i] = sources[i].Id;
            }
            return ids;
        }

        // 审计行的 source_ids：请求用 sources 时是全部来源 id（id 只是第一张）；否则为 null，不写。
        internal static object[] AuditIds(WorkItem item)
        {
            return item == null || item.GenSources == null ? null : Ids(item.GenSources);
        }

        // 逐张来源执行：请求用 sources 时，错误的 field 补上 sources.<i>；单张的 id + lines 原样抛出。
        // 表头字段（head.x）不属于某一张来源，不补。
        internal static void Each(WorkItem item, GenSource[] sources, Action<GenSource> act)
        {
            for (int i = 0; i < sources.Length; i++)
            {
                try
                {
                    act(sources[i]);
                }
                catch (BridgeException ex)
                {
                    if (item != null && item.GenSources != null && ex.Status >= 400 && ex.Status < 500)
                    {
                        AtSource(ex, i);
                    }
                    throw;
                }
            }
        }

        static void AtSource(BridgeException ex, int source)
        {
            string field = ex.Field ?? "";
            if (field != "head" && !field.StartsWith("head.", StringComparison.Ordinal))
            {
                ex.WithField(FieldPath.Join(FieldPath.Item(Field, source), field));
            }
        }

        // 一张来源里逐行执行（配合 Each）：请求用 sources 时，400 的 field 补上行下标；单张原样抛出。
        internal static void EachLine(WorkItem item, object[] lines, Action<object> act)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    act(lines[i]);
                }
                catch (BridgeException ex)
                {
                    if (item != null && item.GenSources != null)
                    {
                        FieldPath.Index(ex, "lines", i);
                    }
                    throw;
                }
            }
        }

        // 逐张来源接成一列时的第 flat 行出错：field 补上该行路径（多张来源带 sources.<i>）。
        // 多张来源的 409（如 U8 拒绝重算）没有 field 时写该行路径；已有 field 的 409 和单张来源的不动。
        internal static BridgeException AtRow(WorkItem item, BridgeException ex, int flat)
        {
            if (ex.Status == 409 && string.IsNullOrEmpty(ex.Field) && item != null && item.GenSources != null)
            {
                return ex.WithField(RowPath(item, flat));
            }
            int at = SourceOf(item, ref flat);
            FieldPath.Index(ex, "lines", flat);
            return at < 0 ? ex : FieldPath.Under(ex, FieldPath.Item(Field, at));
        }

        // 第 flat 行的字段路径：单张来源 lines.<j>，多张来源 sources.<i>.lines.<j>。
        internal static string RowPath(WorkItem item, int flat)
        {
            int at = SourceOf(item, ref flat);
            return at < 0 ? FieldPath.Item("lines", flat) : LineField(at, flat);
        }

        // flat 换成所在来源里的行下标，返回来源下标；请求没用 sources 时返回 -1，flat 不变。
        static int SourceOf(WorkItem item, ref int flat)
        {
            GenSource[] sources = item == null ? null : item.GenSources;
            if (sources == null)
            {
                return -1;
            }
            int at = 0;
            while (at < sources.Length - 1 && flat >= sources[at].Lines.Length)
            {
                flat -= sources[at].Lines.Length;
                at++;
            }
            return at;
        }

        // 预演预览要列出的来源单据。
        internal static void Touched(VoucherKind source, GenSource[] sources)
        {
            for (int i = 0; i < sources.Length; i++)
            {
                DryRun.Touched(source, sources[i].Id);
            }
        }

        // 请求用 sources 时响应另带 source_ids（按请求顺序）；source_id 是第一张。
        internal static ApiResult WithIds(WorkItem item, ApiResult result)
        {
            if (item != null && item.GenSources != null && result != null && result.Body != null)
            {
                result.Body["source_ids"] = Ids(item.GenSources);
            }
            return result;
        }

        internal static int LineCount(GenSource[] sources)
        {
            int n = 0;
            for (int i = 0; i < sources.Length; i++)
            {
                n += sources[i].Lines == null ? 0 : sources[i].Lines.Length;
            }
            return n;
        }

        // 未解析请求体里 sources 各张 lines 的合计行数（写入分类用）。
        internal static int BodyLineCount(Dictionary<string, object> body)
        {
            ICollection sources = Requests.Field(body, Field) as ICollection;
            int n = 0;
            if (sources == null)
            {
                return 0;
            }
            foreach (object raw in sources)
            {
                Dictionary<string, object> one = raw as Dictionary<string, object>;
                object lines;
                if (one != null && one.TryGetValue("lines", out lines) && lines is ICollection)
                {
                    n += ((ICollection)lines).Count;
                }
            }
            return n;
        }
    }
}
