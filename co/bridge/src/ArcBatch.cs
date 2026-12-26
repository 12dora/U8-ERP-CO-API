using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 批次档案 batch_property（AA_BatchProperty，可改批次属性，见 ArcBatchWrite）：一行对应存货、批号和自由项 1..10。
    // 编码写成 "<存货编码>:<批号>[:<自由项1>…:<自由项n>]"，末尾的空自由项省略；段内的冒号写成 \:，反斜杠写成 \\。
    // 批次属性的名称取账套的自定义项设置（UserDef_Base 类别「批次属性」）。
    internal static class ArcBatch
    {
        internal const string Name = "batch_property";
        // 编码的最大长度：各段取最长且每个字符都要转义，再加分隔的冒号。
        internal const int CodeMax = 2 * (InvMax + BatchMax + Frees * FreeMax) + Parts - 1;
        const int InvMax = 60;
        const int BatchMax = 120;
        const int FreeMax = 20;
        const int Frees = 10;
        const int Parts = Frees + 2;
        const string Form = "<存货编码>:<批号>[:<自由项1>…]";

        internal const string TitleSql = "SELECT b.cDicDbName AS f, ISNULL(NULLIF(l.cItemName, N''), b.cItem) AS n "
            + "FROM UserDef_Base b LEFT JOIN UserDef_Lang l ON l.cId = b.cID AND l.LocaleID = N'zh-CN' "
            + "WHERE b.cClass = N'批次属性' ORDER BY b.cID";

        static readonly string[] Columns = BuildColumns();

        static string[] BuildColumns()
        {
            string[] columns = new string[Parts];
            columns[0] = "h.cInvCode";
            columns[1] = "h.cBatch";
            for (int i = 1; i <= Frees; i++)
            {
                columns[i + 1] = "ISNULL(h.cFree" + i.ToString(CultureInfo.InvariantCulture) + ", N'')";
            }
            return columns;
        }

        internal static bool Is(ArcKind kind)
        {
            return kind != null && kind.Name == Name;
        }

        // 编码拆成 12 段（存货、批号、自由项 1..10），没给的自由项是空串。
        internal static string[] Split(string code, string label)
        {
            List<string> parts = Segments(code);
            if (parts == null || parts.Count < 2 || parts.Count > Parts)
            {
                throw Invalid(label);
            }
            string[] full = new string[Parts];
            for (int i = 0; i < Parts; i++)
            {
                string part = i < parts.Count ? parts[i] : "";
                if (part.Length > MaxOf(i) || (i < 2 && part.Length == 0))
                {
                    throw Invalid(label);
                }
                full[i] = part;
            }
            return full;
        }

        static int MaxOf(int i)
        {
            return i == 0 ? InvMax : i == 1 ? BatchMax : FreeMax;
        }

        static BridgeException Invalid(string label)
        {
            return ArcReq.Bad(label + " 必须写成 " + Form, FieldPath.Clean(label));
        }

        // 按未转义的冒号分段；反斜杠后不是冒号或反斜杠返回 null。
        internal static List<string> Segments(string code)
        {
            List<string> parts = new List<string>();
            StringBuilder part = new StringBuilder();
            for (int i = 0; code != null && i < code.Length; i++)
            {
                char c = code[i];
                if (c == ':')
                {
                    parts.Add(part.ToString());
                    part.Length = 0;
                    continue;
                }
                if (c == '\\')
                {
                    i++;
                    if (i >= code.Length || (code[i] != ':' && code[i] != '\\'))
                    {
                        return null;
                    }
                    c = code[i];
                }
                part.Append(c);
            }
            parts.Add(part.ToString());
            return parts;
        }

        // 一段的转义写法：反斜杠写成 \\，冒号写成 \:。
        internal static string Escape(string part)
        {
            return part.Replace("\\", "\\\\").Replace(":", "\\:");
        }

        // 与 Escape 一致的 SQL 表达式（列表里拼编码用）。
        internal static string EscapeSql(string column)
        {
            return "REPLACE(REPLACE(" + column + ", N'\\', N'\\\\'), N':', N'\\:')";
        }

        internal static string Join(string[] parts)
        {
            int count = parts.Length;
            while (count > 2 && string.IsNullOrEmpty(parts[count - 1]))
            {
                count--;
            }
            StringBuilder code = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                code.Append(i == 0 ? "" : ":").Append(Escape(parts[i] ?? ""));
            }
            return code.ToString();
        }

        public static ApiResult Get(WorkContext ctx, ArcReq req)
        {
            string[] parts = Split(req.Code, "code");
            List<object> args = new List<object>();
            StringBuilder sql = new StringBuilder("SELECT TOP 1 h.*, CONVERT(varchar(20), CONVERT(bigint, h.pubufts)) AS ");
            sql.Append(ArcReadRo.UftsAlias).Append(" FROM AA_BatchProperty h WHERE 1=1");
            KeyWhere(sql, args, parts);
            Dictionary<string, object> row = Rows.One(ctx.Conn, sql.ToString(), args.ToArray());
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "档案不存在");
            }
            if (!PermHook.Allows(ctx, PermObj.Inventory, parts[0]))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
            }
            Dictionary<string, object> body = ArcRead.Head(req);
            body["fields"] = ArcReadRo.Fields(row, req.Kind.Ts);
            body["ufts"] = ArcRead.Cell(row, ArcReadRo.UftsAlias);
            return ApiResult.Ok(body);
        }

        // 按编码的 12 段定位行（表别名 h）。
        internal static void KeyWhere(StringBuilder sql, List<object> args, string[] parts)
        {
            for (int i = 0; i < Parts; i++)
            {
                sql.Append(" AND ").Append(Columns[i]).Append(" = ?");
                args.Add(parts[i]);
            }
        }

        public static ApiResult List(WorkContext ctx, ArcReq req)
        {
            object conn = ctx.Conn;
            string watermark = Rows.Scalar(conn, ArcRead.WatermarkSql, null);
            List<object> args = new List<object>();
            string sql = ListSql(ctx, req, args);
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, args.ToArray(), req.Limit + 1);
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i]["code"] = Code(rows[i]);
            }
            return ApiResult.Ok(ArcReadRo.Page(req, rows, watermark));
        }

        static string Code(Dictionary<string, object> row)
        {
            string[] parts = new string[Parts];
            for (int i = 0; i < Parts; i++)
            {
                parts[i] = ArcRead.Cell(row, "k" + i.ToString(CultureInfo.InvariantCulture));
            }
            return Join(parts);
        }

        // 一页列表的 SQL 和参数（自检也调：不连库）。name 是批号，class_code 是存货编码。
        internal static string ListSql(WorkContext ctx, ArcReq req, List<object> args)
        {
            args.Add(req.Limit + 1);
            StringBuilder sql = new StringBuilder("SELECT TOP (?) h.cBatch AS name, h.cInvCode AS class_code, ");
            for (int i = 0; i < Parts; i++)
            {
                sql.Append(Columns[i]).Append(" AS k").Append(i.ToString(CultureInfo.InvariantCulture)).Append(", ");
            }
            sql.Append("CONVERT(varchar(20), CONVERT(bigint, h.pubufts)) AS ufts FROM AA_BatchProperty h WHERE 1=1");
            AddAfter(sql, args, req.After);
            AddPrefix(sql, args, req.Prefix);
            ArcRead.AddFilter(sql, args, " AND h.cBatch LIKE ? ESCAPE '\\'", ArcRead.Like(req.NameLike, true));
            ArcRead.AddFilter(sql, args, " AND h.pubufts > CONVERT(binary(8), CONVERT(bigint, ?))", req.Since);
            PermHook.Where(sql, args, ctx, "h");
            sql.Append(" ORDER BY ").Append(string.Join(", ", Columns));
            return sql.ToString();
        }

        // code_prefix：没有冒号按存货编码前缀，有冒号按这个存货的批号前缀（存货编码不能空，批号前缀可空）。
        static void AddPrefix(StringBuilder sql, List<object> args, string prefix)
        {
            if (string.IsNullOrEmpty(prefix))
            {
                return;
            }
            List<string> parts = Segments(prefix);
            if (parts == null || parts.Count > 2 || (parts.Count == 2 && parts[0].Length == 0))
            {
                throw ArcReq.Bad("code_prefix 必须是 <存货编码前缀> 或 <存货编码>:<批号前缀>", "code_prefix");
            }
            if (parts.Count == 1)
            {
                ArcRead.AddFilter(sql, args, " AND h.cInvCode LIKE ? ESCAPE '\\'", ArcRead.Like(parts[0], false));
                return;
            }
            ArcRead.AddFilter(sql, args, " AND h.cInvCode = ?", parts[0]);
            ArcRead.AddFilter(sql, args, " AND h.cBatch LIKE ? ESCAPE '\\'", ArcRead.Like(parts[1], false));
        }

        // 与 ORDER BY 同序的续读条件；首列另加下界，便于走索引。
        static void AddAfter(StringBuilder sql, List<object> args, string after)
        {
            if (string.IsNullOrEmpty(after))
            {
                return;
            }
            string[] parts = Split(after, "after");
            sql.Append(" AND h.cInvCode >= ?");
            args.Add(parts[0]);
            int last = Parts - 1;
            for (int i = 0; i < last; i++)
            {
                sql.Append(i == 0 ? " AND (" : "(").Append(Columns[i]).Append(" > ? OR (").Append(Columns[i])
                    .Append(" = ? AND ");
                args.Add(parts[i]);
                args.Add(parts[i]);
            }
            sql.Append(Columns[last]).Append(" > ?").Append(')', last * 2);
            args.Add(parts[last]);
        }

        // meta/fields：账套定义了名称的批次属性列。
        internal static List<object> PropertyFields(object conn)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, TitleSql, null, 100);
            List<object> fields = new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                Dictionary<string, object> field = new Dictionary<string, object>();
                field["name"] = CoRows.Col(rows[i], "f");
                field["label"] = CoRows.Col(rows[i], "n");
                field["type"] = null;
                field["required"] = false;
                fields.Add(field);
            }
            return fields;
        }
    }

    // --selftest 的批次档案部分：编码、列表 SQL，不连库。
    internal static class ArcBatchSelfTest
    {
        public static void Run()
        {
            Codes();
            Lists();
            Prefixes();
        }

        static void Codes()
        {
            ArcKind kind = ArcKind.Find(ArcBatch.Name);
            Expect("kind", kind != null && !kind.ReadOnly && kind.Ts == "pubufts" && kind.ClassCol == "cInvCode");
            string[] parts = ArcBatch.Split("M1:B1", "code");
            Expect("two", parts.Length == 12 && parts[0] == "M1" && parts[1] == "B1" && parts[11] == "");
            parts[3] = "a:b\\c";
            string code = ArcBatch.Join(parts);
            Expect("escape", code == "M1:B1::a\\:b\\\\c");
            Expect("round trip", ArcBatch.Split(code, "code")[3] == "a:b\\c");
            Refused("one part", "M1");
            Refused("empty batch", "M1:");
            Refused("bad escape", "M1:B\\1");
            Refused("long free", "M1:B1:" + new string('x', 21));
            Refused("too many", "M1:B1:1:2:3:4:5:6:7:8:9:10:11");
            LongestCode();
            Writes();
        }

        static void Writes()
        {
            Expect("tags", ArcBatchWrite.Tags().Length == 20 && ArcBatchWrite.Tags()[19] == "cBatchProperty10");
            Dictionary<string, object> flags = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            flags["bBatchProperty2"] = "1";
            Expect("enabled", ArcBatchWrite.Enabled(flags, "cBatchProperty2") && !ArcBatchWrite.Enabled(flags, "cBatchProperty1")
                && !ArcBatchWrite.Enabled(null, "cBatchProperty2"));
            Dictionary<string, object> row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            row["cBatchPropertyGUID"] = "G1";
            row["cFree1"] = "F1";
            row["cBatchProperty6"] = "a";
            row["cBatchProperty7"] = "b";
            row["pubufts"] = "00";
            ArcColDef def = new ArcColDef();
            def.Col = new ArcCusCol();
            def.Col.Column = "cBatchProperty6";
            List<ArcProjectCell> cells = new List<ArcProjectCell>();
            cells.Add(ArcProjectCols.Cell(def, "文本A&<"));
            Expect("xml", ArcBatchWrite.Xml(row, cells) == "<data><aa_batchproperty><cbatchpropertyguid>G1</cbatchpropertyguid>"
                + "<cbatchproperty6>文本A&amp;&lt;</cbatchproperty6></aa_batchproperty></data>");
            Dictionary<string, object> after = new Dictionary<string, object>(row, StringComparer.OrdinalIgnoreCase);
            after["cBatchProperty6"] = "文本A&<";
            Expect("readback", ArcBatchWrite.Differs(cells, after) == null);
            after["cBatchProperty7"] = "别处改动";
            Expect("readback other", ArcBatchWrite.Differs(cells, after) == null);
            Expect("readback written", ArcBatchWrite.Differs(cells, row) == "cBatchProperty6");
            ArcKind kind = ArcKind.Find(ArcBatch.Name);
            Expect("capability", kind.NoDelete && kind.Blocked("cBatchProperty1") && kind.Blocked("cBatchProperty10")
                && !kind.Blocked("cBatchProperty6") && MetaFieldsArc.Writable(kind).Length == 4);
            ArcReq req = new ArcReq();
            req.Op = "delete";
            try
            {
                ArcBatchWrite.Check(req);
            }
            catch (BridgeException ex)
            {
                Expect("update only", ex.Status == 400);
                return;
            }
            Expect("update only", false);
        }

        static void LongestCode()
        {
            string[] parts = new string[12];
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = new string(':', i == 0 ? 60 : i == 1 ? 120 : 20);
            }
            string code = ArcBatch.Join(parts);
            Expect("longest", code.Length == ArcBatch.CodeMax && ArcBatch.CodeMax == 771);
            Expect("longest split", ArcBatch.Split(code, "code")[11] == parts[11]);
        }

        static void Prefixes()
        {
            ArcReq req = new ArcReq();
            req.Kind = ArcKind.Find(ArcBatch.Name);
            req.Prefix = "M1:";
            List<object> args = new List<object>();
            Expect("inventory only", ArcBatch.ListSql(null, req, args).Contains(" AND h.cInvCode = ?") && args.Count == 2);
            foreach (string bad in new string[] { ":", ":B1" })
            {
                req.Prefix = bad;
                try
                {
                    ArcBatch.ListSql(null, req, new List<object>());
                }
                catch (BridgeException ex)
                {
                    Expect("empty inventory", ex.Status == 400);
                    continue;
                }
                Expect("empty inventory", false);
            }
        }

        static void Lists()
        {
            ArcReq req = new ArcReq();
            req.Kind = ArcKind.Find(ArcBatch.Name);
            req.After = "M1:B1";
            req.Prefix = "M1:B";
            req.Since = "5";
            List<object> args = new List<object>();
            string sql = ArcBatch.ListSql(null, req, args);
            Expect("args", args.Count == Count(sql, '?') && args.Count == 28);
            Expect("brackets", Count(sql, '(') == Count(sql, ')'));
            Expect("since", sql.Contains("h.pubufts > CONVERT(binary(8)"));
            Expect("prefix", sql.Contains(" AND h.cInvCode = ?") && sql.Contains("h.cBatch LIKE ?"));
        }

        static int Count(string text, char wanted)
        {
            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                count += text[i] == wanted ? 1 : 0;
            }
            return count;
        }

        static void Refused(string name, string code)
        {
            try
            {
                ArcBatch.Split(code, "code");
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400);
                return;
            }
            Expect(name, false);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
