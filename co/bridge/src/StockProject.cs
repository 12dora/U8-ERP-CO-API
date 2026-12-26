using System;
using System.Collections.Generic;

namespace U8Co
{
    // 库存出入库单（01/08/09/10/11/32）表体项目 citem_class + citemcode 的唯一写入口：新增、参照生单、修改共用。
    // 项目是否存在、是否关闭由 ArcProjectSql.Find 查；大类名称 citemcname、项目名称 cname 按档案补（U8 组件只原样存行上的值）。
    // 通用字段写入（StockDom、StockEditSrc）跳过这两个键。新引用的项目在写入事务里锁住项目行再查一次（Recheck，StockCall.RunAt 和复合修改 StockEditSrc.RunJoint 调用）。
    internal sealed class StockProject
    {
        internal const string ClassKey = "citem_class";
        internal const string CodeKey = "citemcode";
        const string ClassNameCol = "citemcname";
        const string NameCol = "cname";

        readonly WorkContext _ctx;
        readonly Dictionary<string, ArcProjectRef> _seen = new Dictionary<string, ArcProjectRef>(StringComparer.OrdinalIgnoreCase);
        // 新引用的项目 → 第一处引用的字段前缀。
        readonly SortedDictionary<string, string> _used = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal StockProject(WorkContext ctx)
        {
            _ctx = ctx;
        }

        // 不分大小写。
        internal static bool IsKey(string name)
        {
            return string.Equals(name, ClassKey, StringComparison.OrdinalIgnoreCase) || string.Equals(name, CodeKey, StringComparison.OrdinalIgnoreCase);
        }

        // 新增、生单：表体 DOM 的第 i 行对应请求的第 i 行。请求没有行（整单生成）时项目随 U8 或来源，不处理。
        internal static void Stamp(WorkContext ctx, object dom, object[] lines)
        {
            if (!AnySent(lines))
            {
                return;
            }
            StockProject project = new StockProject(ctx);
            List<string> schema = DomRows.Schema(dom);
            List<object> rows = DomRows.RowsOf(dom);
            try
            {
                if (rows.Count != lines.Length)
                {
                    throw new BridgeException(500, "internal", "表体行数与请求不一致");
                }
                for (int i = 0; i < rows.Count; i++)
                {
                    Dictionary<string, string> cells = project.Resolve(lines[i] as Dictionary<string, object>, CodeKey, new string[] { "", "" },
                        GenSources.RowPath(ctx.Item, i));
                    Put(dom, rows[i], cells, schema);
                }
            }
            finally
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
        }

        // 修改已有行、新增行：按行上原来的项目判断有没有变化，结果用 Put 落到行上。at 是带行下标的字段前缀。
        internal Dictionary<string, string> Resolve(Dictionary<string, object> fields, object row, string at)
        {
            if (!Sent(fields))
            {
                return null;
            }
            return Resolve(fields, CodeKey, new string[] { DomRows.Get(row, ClassKey), DomRows.Get(row, CodeKey) }, at);
        }

        internal static void Put(object dom, object row, Dictionary<string, string> cells, List<string> schema)
        {
            if (cells == null)
            {
                return;
            }
            foreach (KeyValuePair<string, string> kv in cells)
            {
                StockDom.SetCell(dom, row, kv.Key, kv.Value, schema);
            }
        }

        // 表头的项目（限额领料单）：编码列叫 codeName，规则与表体行相同。没有传、没有变化时返回 null。
        internal Dictionary<string, string> ResolveHead(Dictionary<string, object> head, string codeName, string oldClass, string oldCode)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            foreach (string key in new string[] { ClassKey, codeName })
            {
                if (StockPurIn.Sent(head, key))
                {
                    fields[key == ClassKey ? ClassKey : CodeKey] = CoRows.Col(head, key);
                }
            }
            Dictionary<string, string> cells;
            try
            {
                cells = Resolve(fields, codeName, new string[] { oldClass, oldCode }, "head");
            }
            catch (BridgeException ex)
            {
                throw ex.Field == "head." + CodeKey ? ex.WithField("head." + codeName) : ex;
            }
            if (cells != null)
            {
                cells[codeName] = cells[CodeKey];
                cells.Remove(CodeKey);
            }
            return cells;
        }

        // codeColumn 是项目编码的实际列名（字段权限按它查）；old 是原来的大类、编码。没有传、或与原来相同时返回 null（原来的项目后来关闭了，也不影响改别的字段）；两个都清空时四列一起清空。
        Dictionary<string, string> Resolve(Dictionary<string, object> fields, string codeColumn, string[] old, string at)
        {
            if (!Sent(fields))
            {
                return null;
            }
            string cls = Next(fields, ClassKey, old[0]);
            string code = Next(fields, CodeKey, old[1]);
            RequirePair(cls, code, at);
            if (Same(cls, old[0]) && Same(code, old[1]))
            {
                return null;
            }
            PermitFields(codeColumn);
            if (cls.Length == 0)
            {
                return Cells("", "", "", "");
            }
            ArcProjectRef found = Find(cls, code, at);
            return Cells(found.Class, found.ClassName, found.Code, found.Name);
        }

        internal static void RequirePair(string cls, string code, string at)
        {
            if ((cls.Length == 0) != (code.Length == 0))
            {
                throw BridgeException.BadField(FieldPath.Join(at, cls.Length == 0 ? ClassKey : CodeKey),
                    "项目大类 citem_class 和项目编码必须同时填写或同时清空");
            }
        }

        ArcProjectRef Find(string cls, string code, string at)
        {
            string key = cls + "\u0001" + code;
            ArcProjectRef found;
            if (_seen.TryGetValue(key, out found))
            {
                return found;
            }
            found = ArcProjectSql.Find(_ctx.Conn, cls, code, at, false);
            RequireOpen(found, at);
            PermitRecord(found);
            _seen[key] = found;
            _used[key] = at;
            _ctx.Projects = this;
            return found;
        }

        // 写入事务里、第一次写之前：给本次新引用的项目行加共享锁直到提交，再查一次存在和关闭。
        // 共享锁互相兼容，不同单据可以同时引用同一批项目；项目档案的修改、删除要等它释放。
        internal static void Recheck(WorkContext ctx, object conn)
        {
            if (ctx.Projects != null)
            {
                ctx.Projects.Recheck(conn);
            }
        }

        void Recheck(object conn)
        {
            foreach (KeyValuePair<string, string> kv in _used)
            {
                string[] parts = kv.Key.Split('\u0001');
                RequireOpen(ArcProjectSql.Find(conn, parts[0], parts[1], kv.Value, true), kv.Value);
            }
        }

        static void RequireOpen(ArcProjectRef found, string at)
        {
            if (found.Closed)
            {
                throw BridgeException.BadField(FieldPath.Join(at, CodeKey), "项目 " + found.Class + ":" + found.Code + " 已关闭（结算）");
            }
        }

        // 字段权限按该单据类型的字段权限对象，被拒绝的字段不能改，清空也不行。
        void PermitFields(string codeColumn)
        {
            PermContext perm = PermCheck.Of(_ctx);
            string type = _ctx.Item.Type == null ? null : _ctx.Item.Type.Name;
            if (PermColumnMap.FieldDenied(perm, type, ClassKey) || PermColumnMap.FieldDenied(perm, type, codeColumn))
            {
                throw new BridgeException(403, "no_permission", "没有项目字段的字段权限");
            }
        }

        // 记录级权限按项目档案（大类 + 编码）。
        void PermitRecord(ArcProjectRef found)
        {
            if (!PermHook.AllowsItem(_ctx, PermCheck.Of(_ctx), found.Class, found.Code))
            {
                throw new BridgeException(403, "no_permission", "没有项目 " + found.Class + ":" + found.Code + " 的数据权限");
            }
        }

        static Dictionary<string, string> Cells(string cls, string className, string code, string name)
        {
            Dictionary<string, string> cells = new Dictionary<string, string>();
            cells[ClassKey] = cls;
            cells[ClassNameCol] = className;
            cells[CodeKey] = code;
            cells[NameCol] = name;
            return cells;
        }

        static bool AnySent(object[] lines)
        {
            for (int i = 0; lines != null && i < lines.Length; i++)
            {
                if (Sent(lines[i] as Dictionary<string, object>))
                {
                    return true;
                }
            }
            return false;
        }

        static bool Sent(Dictionary<string, object> fields)
        {
            return StockPurIn.Sent(fields, ClassKey) || StockPurIn.Sent(fields, CodeKey);
        }

        static string Next(Dictionary<string, object> fields, string key, string old)
        {
            return StockPurIn.Sent(fields, key) ? CoRows.Col(fields, key) : (old ?? "").Trim();
        }

        static bool Same(string next, string old)
        {
            return string.Equals(next, (old ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
