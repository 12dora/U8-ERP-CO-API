using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 卡片的一张显示模板：模板号、模板名（vouchertemplates_lang，zh-cn；没有为 null）。缓存里的对象只读。
    internal sealed class ViewTpl
    {
        public int Id;
        public string Name;
    }

    // POST /u8co/v1/meta/view：一个单据类型（卡片）全部显示模板的结构，不需要单据。只读、全是 SQL，走读线程；
    // 登录即可（PermRegistry 规则 meta:view 不要求功能权限，同 meta/fields 只要有效登录），登录子系统 AS。
    // - 模板：vouchertemplates_base 里 VT_CardNumber 为本卡片且 VT_TemplateMode=0 的（0 显示模板、1 打印模板；打印模板在
    //   voucheritems 里没有可见项）。不按 vouchers.DEF_ID_PRN 排除：不少卡片的缺省显示模板同时就是缺省打印模板。
    //   卡片缺省显示模板 vouchers.DEF_ID 总在第一张（同 vouchers/view 的后备），其余按模板号升序；没有任何模板时 400。
    // - 字段：逐张模板按 vouchers/view 同一取法（VoucherViewSql.Items、VoucherView.Split：ShowIt=1、显示视图里没有的跳过并记
    //   skipped、口令类列名不出、表头按版面、表体按网格列序），标签同 vouchers/view；enum 为 true 即 vouchers/view 会给该字段
    //   枚举名（VoucherViewOut.NamesOf）。卡片、模板项、枚举名、模板清单都用 VoucherViewCache。
    // - 字段权限：全部模板的字段并在一起，按 vouchers/load 同一遮蔽范围判断一次（VoucherView.Mask），被拒绝的从每张模板里去掉，
    //   名字列在 masked_fields。
    internal static class MetaView
    {
        internal const string Path = "/u8co/v1/meta/view";
        internal const string RuleKey = "meta:view";
        internal const string Action = "meta_view";
        const string DisplayMode = "0";
        const int MaxTemplates = 500;
        const string TplSql = "SELECT b.VT_ID AS v, b.VT_TemplateMode AS m, vl.vt_name AS n FROM vouchertemplates_base b "
            + "LEFT JOIN vouchertemplates_lang vl ON vl.vt_id=b.VT_ID AND vl.localeid='zh-cn' WHERE b.VT_CardNumber=?";

        public static ApiResult Handle(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Type == null)
            {
                throw new BridgeException(400, "bad_request", "缺少单据类型");
            }
            VoucherKind kind = ctx.Item.Type;
            VoucherView.GuardKind(kind);
            string acc = WfNodes.AccKey(ctx);
            ViewCard card = VoucherViewSql.CardOf(ctx.Conn, acc, VoucherView.Card(kind));
            List<ViewTpl> tpls = Templates(ctx.Conn, acc, card);
            if (tpls.Count == 0)
            {
                throw new BridgeException(400, "bad_request", VoucherView.NoTemplate, "type")
                    .WithHint("U8 卡片 " + card.Card + " 没有显示模板");
            }
            List<ViewDoc> docs = Docs(ctx.Conn, kind, acc, card, tpls);
            HashSet<string> masked = Mask(PermCheck.Of(ctx), ctx.Item, kind, card, docs);
            Dictionary<string, object> body = Body(ctx.Conn, kind, card, docs);
            VoucherViewOut.PutMasked(body, masked);
            CoRows.Note(ctx.Item, "显示模板结构 " + card.Card + " " + tpls.Count.ToString(CultureInfo.InvariantCulture) + " 张");
            return ApiResult.Ok(body);
        }

        // 卡片的显示模板，按账套/年度|卡片号缓存（acc 为空时不缓存）。
        internal static List<ViewTpl> Templates(object conn, string acc, ViewCard card)
        {
            string key = ViewMetaCache<List<ViewTpl>>.Key(acc, card.Card);
            List<ViewTpl> list = VoucherViewCache.Templates.Get(key);
            if (list != null)
            {
                return list;
            }
            List<Dictionary<string, object>> raw = Rows.Query(conn, TplSql, new object[] { card.Card }, MaxTemplates);
            List<string[]> rows = new List<string[]>();
            for (int i = 0; i < raw.Count; i++)
            {
                rows.Add(new string[] { CoRows.Col(raw[i], "v"), CoRows.Col(raw[i], "m"), CoRows.Col(raw[i], "n") });
            }
            list = Pick(rows, card.DefVt);
            VoucherViewCache.Templates.Put(key, list);
            return list;
        }

        // { 模板号, VT_TemplateMode, 模板名 } 行 → 显示模板：只收 VT_TemplateMode 为 0 的，缺省模板（defVt > 0）不论模式都收且排第一，
        // 其余按模板号升序；同一模板号只收一次，模板名空白为 null。纯函数。
        internal static List<ViewTpl> Pick(List<string[]> rows, int defVt)
        {
            Dictionary<int, string> names = new Dictionary<int, string>();
            List<int> ids = new List<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                int vt = MetaFieldsVt.ParseVt(rows[i][0]);
                if (!Shown(vt, rows[i][1], defVt) || names.ContainsKey(vt))
                {
                    continue;
                }
                names[vt] = NameOf(rows[i][2]);
                if (vt != defVt)
                {
                    ids.Add(vt);
                }
            }
            ids.Sort();
            if (defVt > 0)
            {
                ids.Insert(0, defVt);
            }
            List<ViewTpl> list = new List<ViewTpl>();
            for (int i = 0; i < ids.Count; i++)
            {
                ViewTpl tpl = new ViewTpl();
                tpl.Id = ids[i];
                string name;
                tpl.Name = names.TryGetValue(ids[i], out name) ? name : null;
                list.Add(tpl);
            }
            return list;
        }

        // 模板号有效，且是缺省模板或显示模板（VT_TemplateMode 为 0）。
        static bool Shown(int vt, string mode, int defVt)
        {
            return vt > 0 && (vt == defVt || string.Equals((mode ?? "").Trim(), DisplayMode, StringComparison.Ordinal));
        }

        static string NameOf(string raw)
        {
            string name = (raw ?? "").Trim();
            return name.Length == 0 ? null : name;
        }

        // 每张模板一个 ViewDoc（没有单据），可见项分表头、表体并排序，同 vouchers/view。
        static List<ViewDoc> Docs(object conn, VoucherKind kind, string acc, ViewCard card, List<ViewTpl> tpls)
        {
            List<ViewDoc> docs = new List<ViewDoc>();
            for (int i = 0; i < tpls.Count; i++)
            {
                ViewDoc doc = new ViewDoc();
                doc.Kind = kind;
                doc.Acc = acc;
                doc.Card = card;
                doc.VtId = tpls[i].Id;
                doc.VtName = tpls[i].Name;
                doc.Items = VoucherViewSql.Items(conn, acc, tpls[i].Id);
                VoucherView.Split(doc, doc.Items);
                docs.Add(doc);
            }
            return docs;
        }

        // 全部模板的表头、表体字段并在一起按 vouchers/load 的遮蔽范围判断一次（审计备注 masked=N 只记一次），
        // 被拒绝的从每张模板里去掉；返回被拒绝的字段名。
        internal static HashSet<string> Mask(PermContext p, WorkItem item, VoucherKind kind, ViewCard card, List<ViewDoc> docs)
        {
            ViewDoc all = new ViewDoc();
            all.Kind = kind;
            all.Card = card;
            for (int i = 0; i < docs.Count; i++)
            {
                all.Head.AddRange(docs[i].Head);
                all.Body.AddRange(docs[i].Body);
            }
            VoucherView.Mask(p, item, all);
            HashSet<string> masked = all.Masked;
            for (int i = 0; i < docs.Count && masked.Count > 0; i++)
            {
                docs[i].Head.RemoveAll(one => masked.Contains(one.Name));
                docs[i].Body.RemoveAll(one => masked.Contains(one.Name));
            }
            return masked;
        }

        // {ok, type, card, default_vt, templates:[{vt_id, vt_name, head:[{name, label, enum}], columns:[…], skipped}]}。
        static Dictionary<string, object> Body(object conn, VoucherKind kind, ViewCard card, List<ViewDoc> docs)
        {
            Dictionary<string, object> body = Reports.Body();
            body["type"] = kind.Name;
            body["card"] = card.Card;
            body["default_vt"] = card.DefVt > 0 ? (object)card.DefVt : null;
            List<object> list = new List<object>();
            for (int i = 0; i < docs.Count; i++)
            {
                docs[i].Enums = VoucherViewOut.Enums(conn, docs[i]);
                list.Add(Template(docs[i]));
            }
            body["templates"] = list;
            return body;
        }

        internal static Dictionary<string, object> Template(ViewDoc doc)
        {
            Dictionary<string, object> tpl = new Dictionary<string, object>();
            tpl["vt_id"] = doc.VtId;
            tpl["vt_name"] = doc.VtName;
            tpl["head"] = Fields(doc, doc.Head);
            tpl["columns"] = Fields(doc, doc.Body);
            tpl["skipped"] = doc.Skipped;
            return tpl;
        }

        static List<object> Fields(ViewDoc doc, List<ViewItem> items)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < items.Count; i++)
            {
                Dictionary<string, object> entry = new Dictionary<string, object>();
                entry["name"] = items[i].Name.ToLowerInvariant();
                entry["label"] = items[i].Label;
                entry["enum"] = VoucherViewOut.NamesOf(doc, items[i]) != null;
                list.Add(entry);
            }
            return list;
        }
    }
}
