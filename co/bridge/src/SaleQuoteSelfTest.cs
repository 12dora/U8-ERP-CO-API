using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的销售报价单 sale_quote 部分：种类登记、销售订单的来源、字段名单与必填、预演模式、列表列、查找、权限规则、
    // 模板取法、整单生成与单据追溯的节点和边。不连库。
    internal static class SaleQuoteSelfTest
    {
        public static void Run()
        {
            CheckKind();
            CheckFields();
            CheckWiring();
            CheckTrace();
        }

        static void CheckKind()
        {
            VoucherKind k = Kinds.Find(SaleQuoteRead.KindName);
            Expect("sq kind", k != null);
            Expect("sq kind cols", All(k.HeadTable == "SA_QuoMain", k.IdColumn == "ID", k.CodeColumn == "cCode",
                k.BodyTable == "SA_QuoDetails", k.BodyFk == "ID", k.LineIdColumn == "AutoID", k.Family == "sa"));
            Expect("sq writable", All(k.Creatable, k.Updatable, k.Deletable, k.Verifiable, k.Closable,
                k.Sources.Length == 0, k.SubId == "SA", k.SaVt == 21, k.SaCard == "16", k.VerifyDateColumn == "dverifydate"));
            VoucherKind so = Kinds.Find("sale_order");
            Expect("sq order source", Array.IndexOf(so.Sources, SaleQuoteRead.KindName) >= 0);
            string[] ops = new string[] { "create", "update", "delete", "verify", "close" };
            for (int i = 0; i < ops.Length; i++)
            {
                Expect("sq dry " + ops[i], DryRunModes.Lookup("vouchers/" + ops[i], SaleQuoteRead.KindName, ops[i], "")
                    == "rollback");
            }
            Expect("sq dry gen", DryRunModes.Lookup("vouchers/generate", "sale_order", "generate", SaleQuoteRead.KindName)
                == "rollback");
        }

        static void CheckFields()
        {
            Expect("sq head", All(SaleQuoteFields.Allowed("ccuscode", true), SaleQuoteFields.Allowed("cdefine16", true),
                !SaleQuoteFields.Allowed("cdefine17", true), !SaleQuoteFields.Allowed("dpredatebt", true),
                !SaleQuoteFields.Allowed("ccode", true)));
            Expect("sq line", All(SaleQuoteFields.Allowed("iquantity", false), SaleQuoteFields.Allowed("cfree10", false),
                SaleQuoteFields.Allowed("cdefine22", false), !SaleQuoteFields.Allowed("cwhcode", false),
                !SaleQuoteFields.Allowed("dpredate", false), !SaleQuoteFields.Allowed("cdefine01", true)));
            Expect("sq required", Refused(null, "{\"cInvCode\":\"I0001\",\"iQuantity\":1}", "head.cstcode")
                && Refused("{\"cCusCode\":\"C1\",\"cSTCode\":\"01\"}", "{\"cInvCode\":\"I0001\"}", "lines.0.iquantity")
                && Refused("{\"cCusCode\":\"C1\",\"cSTCode\":\"01\"}", "{\"cInvCode\":\"I0001\",\"iQuantity\":0}", "lines.0.iquantity")
                && Refused("{\"cCusCode\":\"C1\",\"cSTCode\":\"01\"}", "{\"cInvCode\":\"I0001\",\"iQuantity\":1}", null));
            Expect("sq gen keys", All(SaleGen.MetaQuote("ddate", true), SaleGen.MetaQuote("cdefine3", true), SaleGen.MetaQuote("cdepcode", true),
                !SaleGen.MetaQuote("ccuscode", true), SaleGen.MetaQuote("dpredate", false), !SaleGen.MetaQuote("cwhcode", false)));
            WorkItem whole = new WorkItem();
            whole.Type = Kinds.Find("sale_order");
            whole.Source = Kinds.Find(SaleQuoteRead.KindName);
            WorkItem other = new WorkItem();
            other.Type = Kinds.Find("dispatch");
            other.Source = Kinds.Find("sale_order");
            Expect("sq whole", SaleGen.FromQuote(whole) && !SaleGen.FromQuote(other));
        }

        // head 为 null 时只带 ccuscode。field 为 null 表示应当通过。
        static bool Refused(string head, string line, string field)
        {
            Dictionary<string, object> h = head == null ? Body("{\"cCusCode\":\"C1\"}") : Body(head);
            try
            {
                SaleQuoteFields.RequireCreate(h, new object[] { Body(line) });
            }
            catch (BridgeException ex)
            {
                return field != null && ex.Status == 400 && ex.Field == field;
            }
            return field == null;
        }

        static void CheckWiring()
        {
            string name = SaleQuoteRead.KindName;
            VoucherKind kind = Kinds.Find(name);
            PermRule rule = PermRegistry.ForKey("voucher:" + name);
            Expect("sq rule", rule != null && Array.IndexOf(rule.Auths, "SA03000101") >= 0
                && Array.IndexOf(rule.Auths, "SA03000201") >= 0 && rule.Auths.Length == 2);
            ListKind listKind = ListKinds.Find(name);
            Expect("sq list", listKind != null && !listKind.HasBodyUfts && listKind.Has(ListKind.Apply)
                && !listKind.Has(ListKind.Red) && listKind.ClosedSql() != null);
            string keys = string.Join(",", ListSql.FullKeys(listKind));
            Expect("sq list keys", keys.EndsWith(",ufts,sale_type,bus_type,wf,verify_state,currency,memo,line_count,quantity,"
                + "amount,ordered_quantity,created_at,modified_at", StringComparison.Ordinal));
            CheckSearchAndVt(kind, listKind);
        }

        static void CheckSearchAndVt(VoucherKind kind, ListKind listKind)
        {
            Expect("sq search", All(VoucherSearchSql.HasInventory(listKind), VoucherSearchSql.HasPartner(listKind),
                VoucherSearchDefines.Supports(listKind)));
            Expect("sq load com", !RouteClass.IsSqlLoad(kind));
            string[] plan = MetaFieldsVt.Plan(kind);
            Expect("sq vt", plan != null && plan[0] == "16" && plan[2] == MetaFieldsVt.Com);
        }

        static void CheckTrace()
        {
            TraceNode node = ReportsTraceMap.Node(SaleQuoteRead.KindName);
            Expect("sq trace node", node != null && node.Head == "SA_QuoMain" && node.Id == "ID");
            bool toOrder = false;
            TraceEdge[] edges = ReportsTraceMap.All();
            for (int i = 0; i < edges.Length; i++)
            {
                toOrder |= edges[i].From == SaleQuoteRead.KindName && edges[i].To == "sale_order"
                    && edges[i].Source.Contains("d.iQuoID=u.AutoID");
            }
            Expect("sq trace edge", toOrder);
        }

        static bool All(params bool[] checks)
        {
            return Array.IndexOf(checks, false) < 0;
        }

        static Dictionary<string, object> Body(string json)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(json));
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
