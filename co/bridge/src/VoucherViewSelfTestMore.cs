using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的 vouchers/view 部分（续）：字段权限遮蔽（VoucherView.Mask）与出口不再遮、同表类型条件（KeySql / TypeCond）、
    // 表体排序列、元数据缓存。不连库、不建 COM。由 VoucherViewSelfTest.Run 调用。
    internal static class VoucherViewSelfTestMore
    {
        public static void Run()
        {
            CheckMask();
            CheckMaskNone();
            CheckKeySql();
            CheckOrderColumn();
            CheckCache();
        }

        // 销售出库单：拒绝 iPrice（金额组展开到 iUnitCost），表头、表体列里都去掉，masked_fields 记名字，审计备注 masked=2。
        static void CheckMask()
        {
            ViewDoc doc = MaskDoc();
            WorkItem item = new WorkItem();
            PermContext p = Context();
            p.Columns["0303"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "iPrice" };
            VoucherView.Mask(p, item, doc);
            List<string> masked = new List<string>(doc.Masked);
            masked.Sort(StringComparer.OrdinalIgnoreCase);
            Expect("view mask names", string.Join(",", masked.ToArray()).ToLowerInvariant() == "iprice,iunitcost");
            Expect("view mask head", Names(doc.Head) == "cCode");
            Expect("view mask body", Names(doc.Body) == "iQuantity");
            Expect("view mask code kept", doc.Code == "DEMO-001");
            Expect("view mask note", item.Detail != null && item.Detail.Contains("masked=2"));
            WorkItem view = new WorkItem();
            view.Path = VoucherView.Path;
            view.Type = doc.Kind;
            Expect("view no exit mask", PermColumnMap.Plan(view).Count == 0);
        }

        // 主管：不遮，不记备注。
        static void CheckMaskNone()
        {
            ViewDoc doc = MaskDoc();
            WorkItem item = new WorkItem();
            PermContext boss = Context();
            boss.Supervisor = true;
            VoucherView.Mask(boss, item, doc);
            Expect("view mask supervisor", doc.Masked.Count == 0 && doc.Head.Count == 2 && doc.Body.Count == 3
                && string.IsNullOrEmpty(item.Detail));
        }

        static ViewDoc MaskDoc()
        {
            ViewDoc doc = new ViewDoc();
            doc.Kind = Kinds.Find("sale_out");
            doc.Code = "DEMO-001";
            doc.Card = new ViewCard();
            doc.Card.CodeField = "cCode";
            doc.Card.HeadCols = Cols("cCode", "iPrice");
            doc.Card.BodyCols = Cols("iQuantity", "iPrice", "iUnitCost");
            doc.Head = new List<ViewItem> { Item("cCode", false), Item("iPrice", false) };
            doc.Body = new List<ViewItem> { Item("iQuantity", true), Item("iPrice", true), Item("iUnitCost", true) };
            return doc;
        }

        // 同表多类型的单据：取视图主键前在表头表上带本类型的列表条件；没有列表条件的类型不带。
        static void CheckKeySql()
        {
            string[] shared = new string[] { "ar_bill", "ap_bill", "qm_incoming_check", "qm_product_check", "ar_receipt" };
            for (int i = 0; i < shared.Length; i++)
            {
                VoucherKind kind = Kinds.Find(shared[i]);
                string cond = VoucherViewSql.TypeCond(kind);
                Expect("view type cond " + shared[i], kind != null && cond != null);
                string sql = VoucherViewSql.KeySql(kind, "cLink", cond);
                Expect("view key sql " + shared[i], sql.StartsWith("SELECT TOP 1 CONVERT(nvarchar(160), h.[cLink]) AS k FROM [",
                    StringComparison.Ordinal) && sql.EndsWith("]=? AND (" + cond + ")", StringComparison.Ordinal));
            }
            VoucherKind none = new VoucherKind();
            none.Name = "no_such_kind";
            none.HeadTable = "T1";
            none.IdColumn = "ID";
            Expect("view type cond none", VoucherViewSql.TypeCond(none) == null && VoucherViewSql.TypeCond(null) == null);
            Expect("view key sql plain", VoucherViewSql.KeySql(none, "ID", null)
                == "SELECT TOP 1 CONVERT(nvarchar(160), h.[ID]) AS k FROM [T1] h WHERE h.[ID]=?");
        }

        // 表体排序：kind.LineIdColumn → 表体表标识列 → autoid；与表体关联列同名的不用。
        static void CheckOrderColumn()
        {
            ViewCard card = new ViewCard();
            card.Pk = "ID";
            card.BodyFk = "";
            card.BodyCols = Cols("ID", "AUTOID", "iDLsID");
            VoucherKind kind = new VoucherKind();
            kind.LineIdColumn = "idlsid";
            Expect("view order line id", VoucherViewSql.OrderColumn(card, kind) == "iDLsID");
            card.BodyCols = Cols("ID", "AUTOID", "irowid");
            card.BodyIdent = "IROWID";
            Expect("view order ident", VoucherViewSql.OrderColumn(card, kind) == "irowid");
            card.BodyIdent = null;
            kind.LineIdColumn = "ID";
            Expect("view order autoid", VoucherViewSql.OrderColumn(card, kind) == "AUTOID");
            Expect("view order no kind", VoucherViewSql.OrderColumn(card, null) == "AUTOID");
            card.BodyCols = Cols("ID");
            Expect("view order none", VoucherViewSql.OrderColumn(card, kind) == null);
        }

        static void CheckCache()
        {
            ViewMetaCache<string> cache = new ViewMetaCache<string>(ViewMetaCache<string>.DefaultTtl);
            Expect("view cache no acc", ViewMetaCache<string>.Key("", "QM04") == null && ViewMetaCache<string>.Key(null, "QM04") == null);
            cache.Put(null, "x");
            Expect("view cache skip", cache.Count == 0 && cache.Get(null) == null);
            string key = ViewMetaCache<string>.Key("801/2024", "QM04");
            cache.Put(key, "a");
            Expect("view cache hit", cache.Get(key) == "a" && cache.Get(ViewMetaCache<string>.Key("801/2024", "qm04")) == "a");
            Expect("view cache year", cache.Get(ViewMetaCache<string>.Key("801/2025", "QM04")) == null);
            for (int i = 0; i <= ViewMetaCache<string>.Max; i++)
            {
                cache.Put(ViewMetaCache<string>.Key("801/2024", "C" + i), "v");
            }
            Expect("view cache bounded", cache.Count <= ViewMetaCache<string>.Max);
            ViewMetaCache<string> stale = new ViewMetaCache<string>(TimeSpan.Zero);
            stale.Put(key, "a");
            Expect("view cache ttl", stale.Get(key) == null && stale.Count == 0);
            List<ViewItem> items = new List<ViewItem> { Item("cCode", false) };
            List<ViewItem> copy = VoucherViewCache.Copy(items);
            copy[0].Row = 5;
            Expect("view cache copy", copy.Count == 1 && !ReferenceEquals(copy[0], items[0]) && items[0].Row == 0
                && copy[0].Name == "cCode");
        }

        static PermContext Context()
        {
            PermContext p = new PermContext();
            p.Acc = "998";
            p.Operator = "op001";
            p.Year = 2024;
            p.DateYear = 2024;
            p.AcctYear = 2024;
            return p;
        }

        static ViewItem Item(string name, bool body)
        {
            ViewItem item = new ViewItem();
            item.Name = name;
            item.Body = body;
            return item;
        }

        static Dictionary<string, ViewCol> Cols(params string[] names)
        {
            Dictionary<string, ViewCol> cols = ViewCard.Cols();
            for (int i = 0; i < names.Length; i++)
            {
                ViewCol col = new ViewCol();
                col.Name = names[i];
                col.Type = "nvarchar";
                cols[names[i]] = col;
            }
            return cols;
        }

        static string Names(List<ViewItem> items)
        {
            List<string> names = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                names.Add(items[i].Name);
            }
            return string.Join(",", names.ToArray());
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
