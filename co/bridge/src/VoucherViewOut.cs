using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // vouchers/view 的响应：读表头、表体视图的值，按模板项排好，枚举给显示名。
    // {ok, type, id, code, vt_id, vt_name, head:[{name, label, value, display?}], columns:[{name, label}], lines:[{列: 值}],
    //  skipped, truncated, masked_fields?}。name 一律小写；表体行只带 columns 里的键，枚举列直接给显示名（找不到时给原值）。
    internal static class VoucherViewOut
    {
        internal static Dictionary<string, object> Build(object conn, ViewDoc doc)
        {
            doc.Enums = Enums(conn, doc);
            Dictionary<string, object> body = Reports.Body();
            body["type"] = doc.Kind.Name;
            body["id"] = doc.Id;
            body["code"] = doc.Code;
            body["vt_id"] = doc.VtId;
            body["vt_name"] = doc.VtName;
            body["head"] = Head(doc, HeadRow(conn, doc));
            body["columns"] = Columns(doc.Body);
            bool truncated;
            body["lines"] = Lines(doc, BodyRows(conn, doc, out truncated));
            body["skipped"] = doc.Skipped;
            body["truncated"] = truncated;
            PutMasked(body, doc.Masked);
            return body;
        }

        // 有被拒绝的字段时写 masked_fields（小写、排序）；meta/view（MetaView）同样用它。
        internal static void PutMasked(Dictionary<string, object> body, HashSet<string> masked)
        {
            if (masked.Count == 0)
            {
                return;
            }
            List<string> names = new List<string>();
            foreach (string name in masked)
            {
                names.Add(name.ToLowerInvariant());
            }
            names.Sort(StringComparer.Ordinal);
            body[PermMask.Key] = names;
        }

        // 所选模板里标为枚举的项的取值（AA_Enum，zh-CN，与 meta/fields 同一查询），按账套/年度|模板号缓存。
        // 按模板的全部可见项查（不是遮蔽后的），缓存内容因此与操作员无关。meta/view（MetaView）逐张模板同样用它。
        internal static Dictionary<string, Dictionary<string, string>> Enums(object conn, ViewDoc doc)
        {
            string key = ViewMetaCache<Dictionary<string, Dictionary<string, string>>>.Key(
                doc.Acc, doc.VtId.ToString(CultureInfo.InvariantCulture));
            Dictionary<string, Dictionary<string, string>> map = VoucherViewCache.Enums.Get(key);
            if (map == null)
            {
                map = LoadEnums(conn, doc.Items);
                VoucherViewCache.Enums.Put(key, map);
            }
            return map;
        }

        static Dictionary<string, Dictionary<string, string>> LoadEnums(object conn, List<ViewItem> all)
        {
            List<TplRow> used = new List<TplRow>();
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].IsEnum && all[i].EnumType.Length > 0)
                {
                    TplRow row = new TplRow();
                    row.Name = all[i].Name;
                    row.IsEnum = true;
                    row.EnumType = all[i].EnumType;
                    used.Add(row);
                }
            }
            if (used.Count == 0)
            {
                return VoucherViewShape.EnumNames(null);
            }
            return VoucherViewShape.EnumNames(MetaFieldsTpl.Enums(conn, used));
        }

        static Dictionary<string, object> HeadRow(object conn, ViewDoc doc)
        {
            if (doc.Head.Count == 0)
            {
                return null;
            }
            ViewCard card = doc.Card;
            string sql = VoucherViewSql.Select("TOP 1 ", Names(doc.Head, card.HeadCols), card.HeadView,
                card.HeadCols[card.Pk].Name, VoucherView.Where(card));
            return Rows.One(conn, sql, new object[] { doc.Key });
        }

        // 表体行：按卡片主键（或 BodyFKName）过滤，按 VoucherViewSql.OrderColumn 排序，最多 MaxLines 行。
        static List<Dictionary<string, object>> BodyRows(object conn, ViewDoc doc, out bool truncated)
        {
            truncated = false;
            ViewCard card = doc.Card;
            string fk = BodyKey(card);
            if (doc.Body.Count == 0 || fk == null)
            {
                return new List<Dictionary<string, object>>();
            }
            string order = VoucherViewSql.OrderColumn(card, doc.Kind);
            string tail = order == null ? "" : " ORDER BY " + VoucherViewShape.Quote(order);
            string sql = VoucherViewSql.Select("TOP (?) ", Names(doc.Body, card.BodyCols), card.BodyView, fk, tail);
            int cap = VoucherView.MaxLines + 1;
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { cap, doc.Key }, cap);
            truncated = rows.Count > VoucherView.MaxLines;
            if (truncated)
            {
                rows.RemoveRange(VoucherView.MaxLines, rows.Count - VoucherView.MaxLines);
            }
            return rows;
        }

        // 表体视图里与表头相连的列：vouchers.BodyFKName（有且在视图里时），否则卡片主键列；都不在视图里返回 null（不读表体）。
        internal static string BodyKey(ViewCard card)
        {
            ViewCol col;
            if (VoucherViewShape.Ident(card.BodyFk) && card.BodyCols.TryGetValue(card.BodyFk, out col))
            {
                return col.Name;
            }
            return card.BodyCols.TryGetValue(card.Pk, out col) ? col.Name : null;
        }

        static List<string> Names(List<ViewItem> items, Dictionary<string, ViewCol> cols)
        {
            List<string> names = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                names.Add(cols[items[i].Name].Name);
            }
            return names;
        }

        static List<object> Head(ViewDoc doc, Dictionary<string, object> row)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < doc.Head.Count; i++)
            {
                ViewItem item = doc.Head[i];
                ViewCol col = doc.Card.HeadCols[item.Name];
                string raw = VoucherView.Raw(row, col.Name);
                Dictionary<string, object> entry = new Dictionary<string, object>();
                entry["name"] = item.Name.ToLowerInvariant();
                entry["label"] = item.Label;
                entry["value"] = VoucherViewShape.Value(raw, col.Type);
                Dictionary<string, string> names = NamesOf(doc, item);
                if (names != null)
                {
                    entry["display"] = VoucherViewShape.Display(raw, entry["value"], names);
                }
                list.Add(entry);
            }
            return list;
        }

        static List<object> Columns(List<ViewItem> items)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < items.Count; i++)
            {
                Dictionary<string, object> entry = new Dictionary<string, object>();
                entry["name"] = items[i].Name.ToLowerInvariant();
                entry["label"] = items[i].Label;
                list.Add(entry);
            }
            return list;
        }

        static List<object> Lines(ViewDoc doc, List<Dictionary<string, object>> rows)
        {
            List<object> list = new List<object>();
            for (int r = 0; r < rows.Count; r++)
            {
                Dictionary<string, object> line = new Dictionary<string, object>();
                for (int i = 0; i < doc.Body.Count; i++)
                {
                    ViewItem item = doc.Body[i];
                    ViewCol col = doc.Card.BodyCols[item.Name];
                    string raw = VoucherView.Raw(rows[r], col.Name);
                    object value = VoucherViewShape.Value(raw, col.Type);
                    string shown = VoucherViewShape.Display(raw, value, NamesOf(doc, item));
                    line[item.Name.ToLowerInvariant()] = shown ?? value;
                }
                list.Add(line);
            }
            return list;
        }

        // 该项的枚举取值（code → name）；不是枚举或 AA_Enum 里没有取值时 null。meta/view 的 enum 即它不为 null。
        internal static Dictionary<string, string> NamesOf(ViewDoc doc, ViewItem item)
        {
            Dictionary<string, string> names;
            if (!item.IsEnum || doc.Enums == null || !doc.Enums.TryGetValue(item.EnumType, out names) || names.Count == 0)
            {
                return null;
            }
            return names;
        }
    }
}
