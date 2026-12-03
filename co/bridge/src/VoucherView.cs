using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一次 vouchers/view 读到的东西。
    internal sealed class ViewDoc
    {
        public VoucherKind Kind;
        public int Id;
        // 元数据缓存的账套键（WfNodes.AccKey，账套/年度）；空串不缓存。
        public string Acc = "";
        public ViewCard Card;
        public object Key;
        public string Code;
        public int VtId;
        public string VtName;
        public List<ViewItem> Head = new List<ViewItem>();
        public List<ViewItem> Body = new List<ViewItem>();
        // 所选模板的全部可见项（遮蔽、跳过之前），枚举取值按它查，与操作员无关，可按模板号缓存。
        public List<ViewItem> Items = new List<ViewItem>();
        public int Skipped;
        public HashSet<string> Masked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Dictionary<string, string>> Enums;
    }

    // 按显示模板读取单据 vouchers/view（只读，全是 SQL，走读线程）：U8 客户端打开这张单据时显示模板上看得见的字段。
    // - 模板：表头显示视图有模板号列（IVTID / VT_ID，见 VoucherViewSql.VtColumn）、值大于 0 且 vouchertemplates_lang 里
    //   该模板属于本卡片时用它，否则卡片缺省显示模板 vouchers.DEF_ID。卡片号与 meta/fields 同一张登记表（MetaFieldsVt.Plan）。
    // - 字段：模板里 ShowIt=1 的项，表头 CardSection='T'、表体 'B'，顺序见 VoucherViewShape.OrderHead / OrderBody。
    // - 值：卡片的显示查询视图（表头 vouchers.BTQName、表体 BWQName，带名称列），按卡片主键 VchTblPrimarykeyNames 过滤，
    //   表头另加 vouchers.cDefWhere（VoucherViewShape.SafeWhere 认可时）。视图里没有的模板项跳过，个数记 skipped。
    // - 权限同 vouchers/load：功能权限（PermRegistry voucher:<type>）、记录级（PermHook，越权 403），字段权限拒绝的字段不出现
    //   （按 vouchers/load 同一遮蔽范围算出，PermRead.Mask），名字列在 masked_fields。
    internal static class VoucherView
    {
        internal const string Path = "/u8co/v1/vouchers/view";
        internal const string NoTemplate = "该单据类型没有显示模板";
        internal const int MaxLines = 500;

        // 登录前的类型闸门（Requests.KindGuards）：没有登记卡片的类型 400。
        internal static void GuardKind(VoucherKind kind)
        {
            if (Card(kind) == null)
            {
                throw new BridgeException(400, "bad_request", NoTemplate, "type");
            }
        }

        // 卡片号（vouchers.CardNumber）；未登记的类型返回 null。
        internal static string Card(VoucherKind kind)
        {
            string[] plan = kind == null ? null : MetaFieldsVt.Plan(kind);
            return plan == null || string.IsNullOrEmpty(plan[0]) ? null : plan[0];
        }

        public static ApiResult Handle(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Type == null)
            {
                throw new BridgeException(400, "bad_request", "缺少单据类型");
            }
            VoucherKind kind = ctx.Item.Type;
            GuardKind(kind);
            ViewDoc doc = new ViewDoc();
            doc.Kind = kind;
            doc.Id = ctx.Item.Id;
            doc.Acc = WfNodes.AccKey(ctx);
            doc.Card = VoucherViewSql.CardOf(ctx.Conn, doc.Acc, Card(kind));
            Dictionary<string, object> head = Guarded(ctx, doc);
            PickVt(ctx.Conn, doc, head);
            Mask(PermCheck.Of(ctx), ctx.Item, doc);
            Dictionary<string, object> body = VoucherViewOut.Build(ctx.Conn, doc);
            CoRows.Note(ctx.Item, "显示模板 " + doc.VtId.ToString(CultureInfo.InvariantCulture));
            return ApiResult.Ok(body);
        }

        // 记录级权限与 vouchers/load 一致：先带类型条件探；同表另一类型的单据 400；单据不存在 404；事先没探到的读到后再核对。
        static Dictionary<string, object> Guarded(WorkContext ctx, ViewDoc doc)
        {
            bool permitted = PermHook.VoucherBefore(ctx, doc.Kind, doc.Id);
            BridgeException foreign = VoucherScope.Check(ctx.Conn, doc.Kind, doc.Id);
            if (foreign != null)
            {
                if (!permitted)
                {
                    PermHook.Voucher(ctx, doc.Kind, doc.Id);
                }
                throw foreign;
            }
            Dictionary<string, object> head = HeadKey(ctx.Conn, doc);
            if (head == null)
            {
                throw new BridgeException(404, "not_found",
                    doc.Kind.Title + "不存在：" + doc.Id.ToString(CultureInfo.InvariantCulture));
            }
            if (!permitted)
            {
                PermHook.Voucher(ctx, doc.Kind, doc.Id);
            }
            return head;
        }

        // 表头视图里这张单据的主键、模板号、单号三列；没有这张单据返回 null。
        static Dictionary<string, object> HeadKey(object conn, ViewDoc doc)
        {
            ViewCard card = doc.Card;
            doc.Key = VoucherViewSql.KeyOf(conn, doc.Kind, doc.Id, card.Pk);
            if (doc.Key == null)
            {
                return null;
            }
            List<string> cols = new List<string>();
            cols.Add(card.HeadCols[card.Pk].Name);
            AddCol(cols, VoucherViewSql.VtColumn(card));
            AddCol(cols, CodeColumn(doc));
            string sql = VoucherViewSql.Select("TOP 1 ", cols, card.HeadView, card.HeadCols[card.Pk].Name, Where(card));
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { doc.Key }, 1);
            if (rows.Count == 0)
            {
                return null;
            }
            string code = CodeColumn(doc);
            doc.Code = code == null ? null : VoucherViewShape.Value(Raw(rows[0], code), "nvarchar") as string;
            return rows[0];
        }

        // cDefWhere 能用时的 " AND (…)"，否则空串。
        internal static string Where(ViewCard card)
        {
            string w = VoucherViewShape.SafeWhere(card.DefWhere, card.HeadCols);
            return w == null ? "" : " AND (" + w + ")";
        }

        // 单号列：卡片的回执号列（ReceiptNOFieldName 的表头部分），视图里没有时用桥的单号列（kind.CodeColumn）。
        internal static string CodeColumn(ViewDoc doc)
        {
            ViewCol col;
            if (doc.Card.CodeField != null && doc.Card.HeadCols.TryGetValue(doc.Card.CodeField, out col))
            {
                return col.Name;
            }
            string own = doc.Kind.CodeColumn;
            return own != null && doc.Card.HeadCols.TryGetValue(own, out col) ? col.Name : null;
        }

        static void AddCol(List<string> cols, string name)
        {
            if (name != null && !cols.Contains(name))
            {
                cols.Add(name);
            }
        }

        internal static string Raw(Dictionary<string, object> row, string name)
        {
            object value;
            return row != null && name != null && row.TryGetValue(name, out value) ? value as string : null;
        }

        // 候选：单据自己的模板（属于本卡片时），再卡片缺省；取第一张有可见项的。都没有候选时 400。
        static void PickVt(object conn, ViewDoc doc, Dictionary<string, object> head)
        {
            ViewCard card = doc.Card;
            int own = MetaFieldsVt.ParseVt(Raw(head, VoucherViewSql.VtColumn(card)));
            Dictionary<int, string[]> names = VoucherViewSql.VtNames(conn, own, card.DefVt);
            List<int> tries = Candidates(card, own, names);
            if (tries.Count == 0)
            {
                throw new BridgeException(400, "bad_request", NoTemplate, "type").WithHint("U8 卡片 " + card.Card + " 没有缺省显示模板");
            }
            List<ViewItem> items = new List<ViewItem>();
            for (int i = 0; i < tries.Count && (i == 0 || items.Count == 0); i++)
            {
                doc.VtId = tries[i];
                items = VoucherViewSql.Items(conn, doc.Acc, tries[i]);
            }
            doc.Items = items;
            string[] chosen;
            doc.VtName = names.TryGetValue(doc.VtId, out chosen) && chosen[1].Length > 0 ? chosen[1] : null;
            Split(doc, items);
        }

        // 单据表头的模板号在 vouchertemplates_lang 里属于本卡片才排在前面；卡片缺省模板总在候选里。纯函数。
        internal static List<int> Candidates(ViewCard card, int own, Dictionary<int, string[]> names)
        {
            List<int> tries = new List<int>();
            string[] ownName;
            if (own > 0 && own != card.DefVt && names.TryGetValue(own, out ownName)
                && string.Equals(ownName[0], card.Card, StringComparison.OrdinalIgnoreCase))
            {
                tries.Add(own);
            }
            if (card.DefVt > 0)
            {
                tries.Add(card.DefVt);
            }
            return tries;
        }

        // 模板项分表头、表体，去掉视图里没有的（记 skipped）和口令类列名，再按版面排序。meta/view（MetaView）逐张模板同样用它。
        internal static void Split(ViewDoc doc, List<ViewItem> items)
        {
            List<ViewItem> head = new List<ViewItem>();
            List<ViewItem> body = new List<ViewItem>();
            for (int i = 0; i < items.Count; i++)
            {
                ViewItem item = items[i];
                Dictionary<string, ViewCol> cols = item.Body ? doc.Card.BodyCols : doc.Card.HeadCols;
                if (!cols.ContainsKey(item.Name) || Rows.Hidden(item.Name))
                {
                    doc.Skipped++;
                    continue;
                }
                (item.Body ? body : head).Add(item);
            }
            doc.Head = VoucherViewShape.OrderHead(head);
            doc.Body = VoucherViewShape.OrderBody(body);
        }

        // 字段权限：按 vouchers/load 同一遮蔽范围（PermRead.Mask）判断每个字段名，被拒绝的从表头、表体列里去掉，
        // 审计备注记 masked=N（同 vouchers/load 的 PermMask.Apply）。路由出口不再过 PermMask.Apply（PermColumnMap.Plan 对本路由为空）。
        internal static void Mask(PermContext p, WorkItem item, ViewDoc doc)
        {
            string code = CodeColumn(doc);
            doc.Masked.UnionWith(Denied(p, item, doc, code));
            if (doc.Masked.Count == 0)
            {
                return;
            }
            CoRows.Note(item, "masked=" + doc.Masked.Count.ToString(CultureInfo.InvariantCulture));
            doc.Head.RemoveAll(one => doc.Masked.Contains(one.Name));
            doc.Body.RemoveAll(one => doc.Masked.Contains(one.Name));
            if (code != null && doc.Masked.Contains(code))
            {
                doc.Code = null;
            }
        }

        // 把表头、表体字段名（值都为 null）交给 PermRead.Mask，返回被置空的字段名（小写）。
        static List<string> Denied(PermContext p, WorkItem item, ViewDoc doc, string code)
        {
            Dictionary<string, object> head = Keys(doc.Head);
            if (code != null)
            {
                head[code.ToLowerInvariant()] = null;
            }
            Dictionary<string, object> probe = new Dictionary<string, object>();
            probe["head"] = head;
            probe["lines"] = new List<object> { Keys(doc.Body) };
            List<string> hit = new List<string>();
            object raw;
            if (PermRead.Mask(p, item, doc.Kind, probe) > 0 && probe.TryGetValue(PermMask.Key, out raw))
            {
                IEnumerable<string> names = raw as IEnumerable<string>;
                hit.AddRange(names ?? new string[0]);
            }
            return hit;
        }

        static Dictionary<string, object> Keys(List<ViewItem> items)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < items.Count; i++)
            {
                map[items[i].Name.ToLowerInvariant()] = null;
            }
            return map;
        }
    }
}
