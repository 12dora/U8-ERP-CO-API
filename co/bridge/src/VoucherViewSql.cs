using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一张卡片的显示元数据：vouchers 表的一行，加两个显示视图的列。
    internal sealed class ViewCard
    {
        public string Card;
        public int DefVt;
        public string HeadView;
        public string BodyView;
        public string BodyTable;
        public string Pk;
        public string BodyFk;
        public string CodeField;
        public string DefWhere;
        // 表体表（BWTblName）的标识列，没有为 null；表体行排序的后备（VoucherViewSql.OrderColumn）。
        public string BodyIdent;
        public Dictionary<string, ViewCol> HeadCols = Cols();
        public Dictionary<string, ViewCol> BodyCols = Cols();

        internal static Dictionary<string, ViewCol> Cols()
        {
            return new Dictionary<string, ViewCol>(StringComparer.OrdinalIgnoreCase);
        }
    }

    // vouchers/view 的取数：全是参数化 SQL；视图名、列名只来自 U8 元数据（vouchers、sys.columns、voucheritems），
    // 经 VoucherViewShape.Quote 校验后加方括号拼进 SQL。卡片、模板项按账套/年度缓存 10 分钟（VoucherViewCache），单据数据每次现读。
    internal static class VoucherViewSql
    {
        const int MaxItems = 3000;
        const string CardSql = "SELECT TOP 1 DEF_ID AS d, BTQName AS h, BWQName AS b, BWTblName AS bt, "
            + "VchTblPrimarykeyNames AS k, BodyFKName AS fk, ReceiptNOFieldName AS r, cDefWhere AS w FROM vouchers "
            + "WHERE CardNumber=?";
        const string ColSql = "SELECT c.name AS n, TYPE_NAME(c.system_type_id) AS t FROM sys.columns c "
            + "WHERE c.object_id=OBJECT_ID(?) ORDER BY c.column_id";
        const string IdentSql = "SELECT TOP 1 c.name AS n FROM sys.identity_columns c WHERE c.object_id=OBJECT_ID(?)";
        const string ItemSql = "SELECT vi.FieldName AS f, vi.CardSection AS s, vi.TabIndex AS ti, vi.COX AS x, vi.COY AS y, "
            + "vi.IsEnum AS e, vi.EnumType AS et, vi.carditemname AS c0, vl.carditemname AS c FROM voucheritems vi "
            + "LEFT JOIN voucheritems_lang vl ON vl.vt_id=vi.VT_ID AND vl.fieldname=vi.FieldName "
            + "AND vl.cardsection=vi.CardSection AND vl.localeid='zh-cn' "
            + "WHERE vi.VT_ID=? AND vi.ShowIt=1 AND vi.CardSection IN ('T','B')";
        const string VtSql = "SELECT vt_id AS v, vt_cardnumber AS c, vt_name AS n FROM vouchertemplates_lang "
            + "WHERE localeid='zh-cn' AND vt_id IN (?,?)";
        // 表头带模板号的列（IVTID：质量、销售、采购单据；VT_ID：库存、应收应付单据），按这个顺序找第一个。
        static readonly string[] VtColumns = new string[] { "IVTID", "VT_ID" };

        // 卡片的元数据（acc 为 WfNodes.AccKey，空时不缓存）；没有这一行、没有表头显示视图或主键列不合格时
        // 400「该单据类型没有显示模板」（不缓存）。
        internal static ViewCard CardOf(object conn, string acc, string card)
        {
            string key = ViewMetaCache<ViewCard>.Key(acc, card);
            ViewCard c = VoucherViewCache.Cards.Get(key);
            if (c == null)
            {
                c = LoadCard(conn, card);
                VoucherViewCache.Cards.Put(key, c);
            }
            return c;
        }

        static ViewCard LoadCard(object conn, string card)
        {
            Dictionary<string, object> row = Rows.One(conn, CardSql, new object[] { card });
            ViewCard c = new ViewCard();
            c.Card = card;
            c.HeadView = Text(row, "h");
            c.Pk = Text(row, "k");
            if (row == null || !VoucherViewShape.Ident(c.HeadView) || !VoucherViewShape.Ident(c.Pk))
            {
                throw new BridgeException(400, "bad_request", VoucherView.NoTemplate, "type")
                    .WithHint("U8 卡片 " + card + " 没有表头显示视图");
            }
            c.DefVt = MetaFieldsVt.ParseVt(Text(row, "d"));
            c.BodyView = Text(row, "b");
            c.BodyTable = Text(row, "bt");
            c.BodyFk = Text(row, "fk");
            c.CodeField = VoucherViewShape.CodeField(Text(row, "r"));
            c.DefWhere = Text(row, "w");
            c.HeadCols = Columns(conn, c.HeadView);
            c.BodyCols = VoucherViewShape.Ident(c.BodyView) ? Columns(conn, c.BodyView) : ViewCard.Cols();
            if (!c.HeadCols.ContainsKey(c.Pk))
            {
                throw new BridgeException(400, "bad_request", VoucherView.NoTemplate, "type")
                    .WithHint("U8 卡片 " + card + " 的表头显示视图没有主键列 " + c.Pk);
            }
            string ident = VoucherViewShape.Ident(c.BodyTable) ? Rows.Scalar(conn, IdentSql, new object[] { c.BodyTable }) : null;
            c.BodyIdent = ident == null || ident.Trim().Length == 0 ? null : ident.Trim();
            return c;
        }

        static string Text(Dictionary<string, object> row, string name)
        {
            return row == null ? "" : CoRows.Col(row, name);
        }

        // 视图的列（名字不合格的不收，同名只收第一列）。
        internal static Dictionary<string, ViewCol> Columns(object conn, string view)
        {
            Dictionary<string, ViewCol> cols = ViewCard.Cols();
            List<Dictionary<string, object>> raw = Rows.Query(conn, ColSql, new object[] { view }, MaxItems);
            for (int i = 0; i < raw.Count; i++)
            {
                ViewCol col = new ViewCol();
                col.Name = CoRows.Col(raw[i], "n");
                col.Type = CoRows.Col(raw[i], "t").ToLowerInvariant();
                if (VoucherViewShape.Ident(col.Name) && !cols.ContainsKey(col.Name))
                {
                    cols[col.Name] = col;
                }
            }
            return cols;
        }

        // 表体行的顺序列，按这个顺序取第一个在表体视图里、又不是表体关联列（VoucherViewOut.BodyKey）的：
        // 桥的表体行主键（kind.LineIdColumn）、表体表的标识列、autoid；都没有返回 null（不排序）。纯函数。
        internal static string OrderColumn(ViewCard card, VoucherKind kind)
        {
            string link = VoucherViewOut.BodyKey(card);
            string[] tries = new string[] { kind == null ? null : kind.LineIdColumn, card.BodyIdent, "autoid" };
            for (int i = 0; i < tries.Length; i++)
            {
                ViewCol col;
                if (tries[i] != null && card.BodyCols.TryGetValue(tries[i], out col)
                    && !string.Equals(col.Name, link, StringComparison.OrdinalIgnoreCase))
                {
                    return col.Name;
                }
            }
            return null;
        }

        // 表头视图里的模板号列；没有返回 null。
        internal static string VtColumn(ViewCard card)
        {
            for (int i = 0; i < VtColumns.Length; i++)
            {
                ViewCol col;
                if (card.HeadCols.TryGetValue(VtColumns[i], out col))
                {
                    return col.Name;
                }
            }
            return null;
        }

        // 视图主键列的过滤值：主键列就是桥的单据主键（kind.IdColumn）时用请求的 id，否则按 id 从表头表取主键列的值（文本）。
        // 同一张表头表分几个类型（收付款单、应收应付单、质量单据、形态转换等）时，表头表这一行还要满足本类型的列表条件
        // （ListKinds 的 Cond，与列表、记录级权限同一口径），不满足返回 null（404），不靠视图或 cDefWhere 区分类型。
        // 取到的主键值为空白也返回 null（否则 [pk]='' 会匹配别的单据）。
        internal static object KeyOf(object conn, VoucherKind kind, int id, string pk)
        {
            string cond = TypeCond(kind);
            bool same = string.Equals(pk, kind.IdColumn, StringComparison.OrdinalIgnoreCase);
            if (same && cond == null)
            {
                return id;
            }
            string text = Rows.Scalar(conn, KeySql(kind, same ? kind.IdColumn : pk, cond), new object[] { id });
            if (text == null || text.Trim().Length == 0)
            {
                return null;
            }
            return same ? (object)id : text.Trim();
        }

        // 按 id 从表头表取一列（文本）；cond 是 ListKinds 常量表里的类型条件（表别名 h），可为 null。纯函数。
        internal static string KeySql(VoucherKind kind, string col, string cond)
        {
            return "SELECT TOP 1 CONVERT(nvarchar(160), h." + VoucherViewShape.Quote(col) + ") AS k FROM "
                + VoucherViewShape.Quote(kind.HeadTable) + " h WHERE h." + VoucherViewShape.Quote(kind.IdColumn) + "=?"
                + (cond == null ? "" : " AND (" + cond + ")");
        }

        // 本类型的列表类型条件（ListKind.Cond）；没有列表定义或没有条件时 null。
        internal static string TypeCond(VoucherKind kind)
        {
            ListKind list = kind == null ? null : ListKinds.Find(kind.Name);
            return list == null || !list.Has(ListKind.Cond) || list[ListKind.Cond].Trim().Length == 0 ? null : list[ListKind.Cond];
        }

        // SELECT [top][列…] FROM [视图] WHERE [列]=? …；top 如 "TOP 1 "、"TOP (?) "（常量），tail 是 WHERE 之后的常量或校验过的文本。
        internal static string Select(string top, List<string> cols, string view, string keyCol, string tail)
        {
            return "SELECT " + (top ?? "") + VoucherViewShape.Columns(cols) + " FROM " + VoucherViewShape.Quote(view)
                + " WHERE " + VoucherViewShape.Quote(keyCol) + "=?" + (tail ?? "");
        }

        // 模板的可见项（ShowIt=1）的副本，按账套/年度|模板号缓存（acc 为空时不缓存）。缓存的是模板原标题，
        // 自定义项名称在副本上套用（ViewUserDef），两者各自 10 分钟内生效，不叠加。
        internal static List<ViewItem> Items(object conn, string acc, int vt)
        {
            string key = ViewMetaCache<List<ViewItem>>.Key(acc, vt.ToString(CultureInfo.InvariantCulture));
            List<ViewItem> items = VoucherViewCache.Items.Get(key);
            if (items == null)
            {
                items = LoadItems(conn, vt);
                VoucherViewCache.Items.Put(key, items);
            }
            List<ViewItem> copy = VoucherViewCache.Copy(items);
            if (copy.Count > 0)
            {
                ViewUserDef.Apply(copy, ViewUserDef.Names(conn, acc));
            }
            return copy;
        }

        // 表头 T、表体 B；同一段里同名的只留第一项。标题：voucheritems_lang（zh-cn）→ voucheritems → null。
        static List<ViewItem> LoadItems(object conn, int vt)
        {
            List<ViewItem> items = new List<ViewItem>();
            if (vt <= 0)
            {
                return items;
            }
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<Dictionary<string, object>> raw = Rows.Query(conn, ItemSql, new object[] { vt }, MaxItems);
            for (int i = 0; i < raw.Count; i++)
            {
                ViewItem item = ItemOf(raw[i]);
                if (item != null && seen.Add((item.Body ? "B:" : "T:") + item.Name))
                {
                    items.Add(item);
                }
            }
            return items;
        }

        internal static ViewItem ItemOf(Dictionary<string, object> raw)
        {
            string name = CoRows.Col(raw, "f");
            if (name.Length == 0)
            {
                return null;
            }
            ViewItem item = new ViewItem();
            item.Name = name;
            item.Body = string.Equals(CoRows.Col(raw, "s"), "B", StringComparison.OrdinalIgnoreCase);
            item.Tab = Int(CoRows.Col(raw, "ti"));
            item.X = Int(CoRows.Col(raw, "x"));
            item.Y = Int(CoRows.Col(raw, "y"));
            item.IsEnum = CoRows.Col(raw, "e") == "1" || string.Equals(CoRows.Col(raw, "e"), "true", StringComparison.OrdinalIgnoreCase);
            item.EnumType = CoRows.Col(raw, "et");
            string label = CoRows.Col(raw, "c");
            if (label.Length == 0)
            {
                label = CoRows.Col(raw, "c0");
            }
            item.Label = label.Length == 0 ? null : label;
            return item;
        }

        // 模板号 → { 卡片号, 模板名 }（vouchertemplates_lang，zh-cn）。
        internal static Dictionary<int, string[]> VtNames(object conn, int a, int b)
        {
            Dictionary<int, string[]> map = new Dictionary<int, string[]>();
            List<Dictionary<string, object>> raw = Rows.Query(conn, VtSql, new object[] { a, b }, 10);
            for (int i = 0; i < raw.Count; i++)
            {
                int vt = MetaFieldsVt.ParseVt(CoRows.Col(raw[i], "v"));
                if (vt > 0 && !map.ContainsKey(vt))
                {
                    map[vt] = new string[] { CoRows.Col(raw[i], "c"), CoRows.Col(raw[i], "n") };
                }
            }
            return map;
        }

        static int Int(string text)
        {
            int value;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                return 0;
            }
            return value;
        }
    }
}
