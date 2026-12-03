using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的 meta/view 部分：显示模板的取舍与顺序（MetaView.Pick）、模板输出（enum 与 vouchers/view 的 display 同条件）、
    // 跨模板的字段权限遮蔽（MetaView.Mask）、路由登记（读路由、登录即可、纯 SQL、出口不遮、不带 id）。不连库、不建 COM。
    // 由 VoucherViewSelfTest.Run 调用。名字、模板号都是示例。
    internal static class MetaViewSelfTest
    {
        public static void Run()
        {
            CheckPick();
            CheckTemplate();
            CheckMask();
            CheckRoute();
        }

        // 只收 VT_TemplateMode 为 0 的；缺省模板不论模式都收且在第一张；同号只收一次；空白名为 null。
        static void CheckPick()
        {
            List<string[]> rows = new List<string[]>
            {
                new string[] { "9105", "1", "示例打印B" },
                new string[] { "9103", "0", "示例显示B" },
                new string[] { "9001", "0", "示例显示A" },
                new string[] { "9554", "1", "示例打印A" },
                new string[] { "9162", "0", " " },
                new string[] { "9103", "0", "重复" },
                new string[] { "x", "0", "坏号" },
                new string[] { "0", "0", "零" }
            };
            List<ViewTpl> list = MetaView.Pick(rows, 9001);
            Expect("meta view pick", Ids(list) == "9001,9103,9162");
            Expect("meta view pick names", list[0].Name == "示例显示A" && list[1].Name == "示例显示B" && list[2].Name == null);
            Expect("meta view default first", Ids(MetaView.Pick(rows, 9162)) == "9162,9001,9103");
            Expect("meta view default print mode", Ids(MetaView.Pick(rows, 9554)) == "9554,9001,9103,9162");
            List<ViewTpl> missing = MetaView.Pick(rows, 9999);
            Expect("meta view default missing", Ids(missing) == "9999,9001,9103,9162" && missing[0].Name == null);
            Expect("meta view no default", Ids(MetaView.Pick(rows, 0)) == "9001,9103,9162");
            Expect("meta view empty", MetaView.Pick(new List<string[]>(), 0).Count == 0);
        }

        // 模板输出：name 小写、label、enum（AA_Enum 有取值的枚举项才为 true）、skipped。
        static void CheckTemplate()
        {
            ViewDoc doc = new ViewDoc();
            doc.VtId = 9001;
            doc.VtName = "示例显示A";
            doc.Skipped = 2;
            ViewItem code = Item("cCheckCode", false);
            code.Label = "示例标题";
            ViewItem flag = Item("iResult", false);
            flag.IsEnum = true;
            flag.EnumType = "DEMO.RESULT";
            ViewItem empty = Item("iEmpty", true);
            empty.IsEnum = true;
            empty.EnumType = "DEMO.EMPTY";
            doc.Head = new List<ViewItem> { code, flag };
            doc.Body = new List<ViewItem> { empty };
            doc.Enums = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            doc.Enums["DEMO.RESULT"] = new Dictionary<string, string> { { "0", "甲" } };
            doc.Enums["DEMO.EMPTY"] = new Dictionary<string, string>();
            Dictionary<string, object> tpl = MetaView.Template(doc);
            List<object> head = (List<object>)tpl["head"];
            List<object> cols = (List<object>)tpl["columns"];
            Dictionary<string, object> first = (Dictionary<string, object>)head[0];
            Expect("meta view tpl keys", (int)tpl["vt_id"] == 9001 && (string)tpl["vt_name"] == "示例显示A" && (int)tpl["skipped"] == 2);
            Expect("meta view tpl head", head.Count == 2 && (string)first["name"] == "ccheckcode" && (string)first["label"] == "示例标题"
                && !(bool)first["enum"] && first.Count == 3);
            Expect("meta view tpl enum", (bool)((Dictionary<string, object>)head[1])["enum"] && ((Dictionary<string, object>)head[1])["label"] == null);
            Expect("meta view tpl enum empty", cols.Count == 1 && !(bool)((Dictionary<string, object>)cols[0])["enum"]);
        }

        // 销售出库单两张模板：拒绝 iPrice（金额组展开到 iUnitCost），两张模板的表头、表体都去掉；备注 masked=2 只记一次。
        static void CheckMask()
        {
            ViewCard card = new ViewCard();
            card.CodeField = "cCode";
            VoucherKind kind = Kinds.Find("sale_out");
            ViewDoc a = new ViewDoc();
            a.Head = new List<ViewItem> { Item("cCode", false), Item("iPrice", false) };
            a.Body = new List<ViewItem> { Item("iQuantity", true), Item("iPrice", true) };
            ViewDoc b = new ViewDoc();
            b.Body = new List<ViewItem> { Item("iUnitCost", true), Item("iQuantity", true) };
            PermContext p = Context();
            p.Columns["0303"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "iPrice" };
            WorkItem item = new WorkItem();
            HashSet<string> masked = MetaView.Mask(p, item, kind, card, new List<ViewDoc> { a, b });
            List<string> names = new List<string>(masked);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            Expect("meta view mask names", string.Join(",", names.ToArray()).ToLowerInvariant() == "iprice,iunitcost");
            Expect("meta view mask a", Names(a.Head) == "cCode" && Names(a.Body) == "iQuantity");
            Expect("meta view mask b", Names(b.Body) == "iQuantity");
            Expect("meta view mask note", item.Detail != null && item.Detail.IndexOf("masked=2", StringComparison.Ordinal) >= 0
                && item.Detail.IndexOf("masked=", StringComparison.Ordinal) == item.Detail.LastIndexOf("masked=", StringComparison.Ordinal));
            PermContext boss = Context();
            boss.Supervisor = true;
            ViewDoc c = new ViewDoc();
            c.Head = new List<ViewItem> { Item("iPrice", false) };
            Expect("meta view mask supervisor", MetaView.Mask(boss, new WorkItem(), kind, card, new List<ViewDoc> { c }).Count == 0
                && c.Head.Count == 1);
        }

        static void CheckRoute()
        {
            WorkItem item = new WorkItem();
            item.Path = MetaView.Path;
            item.Type = Kinds.Find("qm_product_check");
            PermRule rule = PermRegistry.Find(item);
            Expect("meta view perm read", PermRegistry.IsRead(MetaView.Path) && !PermRegistry.PerItem(MetaView.Path));
            Expect("meta view rule login only", rule != null && rule.Key == MetaView.RuleKey && rule.Auths.Length == 0 && rule.Objs.Length == 0);
            Expect("meta view sql read", RouteClass.IsSqlRead(item));
            Expect("meta view no exit mask", PermColumnMap.Plan(item).Count == 0);
            bool refused = false;
            try
            {
                VoucherKind none = new VoucherKind();
                none.Name = "no_such_kind";
                VoucherView.GuardKind(none);
            }
            catch (BridgeException ex)
            {
                refused = ex.Status == 400 && ex.Message == VoucherView.NoTemplate;
            }
            Expect("meta view guard", refused);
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

        static string Ids(List<ViewTpl> list)
        {
            List<string> ids = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                ids.Add(list[i].Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return string.Join(",", ids.ToArray());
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
