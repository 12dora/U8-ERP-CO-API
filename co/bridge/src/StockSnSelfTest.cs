using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的序列号部分（StockSn*）：类型登记、请求里 serials 的取出与校验、读取时按行并入，不连库、不建 COM。
    internal static class StockSnSelfTest
    {
        public static void Run()
        {
            CheckSpecs();
            CheckStrip();
            CheckRefused();
            CheckAttach();
            CheckMeta();
            Expect("option", StockSnCheck.On("True") && StockSnCheck.On(" 1 ") && !StockSnCheck.On("False") && !StockSnCheck.On(null));
        }

        static void CheckSpecs()
        {
            string[] names = { "purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out", "transfer" };
            for (int i = 0; i < names.Length; i++)
            {
                Expect("spec " + names[i], StockSn.Find(Kinds.Find(names[i])) != null);
            }
            Expect("no spec", StockSn.Find(Kinds.Find("shape_change")) == null && StockSn.Find(null) == null);
            StockSnSpec tr = StockSn.Find(Kinds.Find("transfer"));
            Expect("transfer spec", tr.Transfer && tr.Detail == "ST_SNDetail_Tran" && tr.BodyTable == "TransVouchs");
        }

        static void CheckStrip()
        {
            Dictionary<string, object> first = Map("cInvCode", "A", "iQuantity", 2, "Serials", new object[] { " S1 ", "S2" });
            Dictionary<string, object> second = Map("cInvCode", "B", "iQuantity", 1);
            StockSnPlan plan = StockSnReq.Strip(Body(new object[] { first, second }), Kinds.Find("other_in"));
            Expect("plan", plan != null && plan.Count == 2 && plan.Lines.Length == 2 && plan.Lines[1] == null);
            Expect("trimmed", plan.Lines[0][0] == "S1" && plan.Lines[0][1] == "S2");
            Expect("removed", !first.ContainsKey("Serials") && first.Count == 2);
            Expect("none", StockSnReq.Strip(Body(new object[] { Map("cInvCode", "A", "iQuantity", 1) }), Kinds.Find("other_in")) == null);
            Dictionary<string, object> tr = Map("cInvCode", "A", "iTVQuantity", "1", "serials", new ArrayList { "T1" });
            Expect("transfer qty", StockSnReq.Strip(Body(new object[] { tr }), Kinds.Find("transfer")).Count == 1);
        }

        static void CheckRefused()
        {
            VoucherKind oin = Kinds.Find("other_in");
            Refused("count", oin, Map("cInvCode", "A", "iQuantity", 2, "serials", new object[] { "S1" }), null);
            Refused("fraction", oin, Map("cInvCode", "A", "iQuantity", 1.5m, "serials", new object[] { "S1" }), null);
            Refused("empty", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[0]), null);
            Refused("not text", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { 5 }), null);
            Refused("blank", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { " " }), null);
            Refused("control", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S\u00071" }), null);
            Refused("huge", oin, Map("cInvCode", "A", "iQuantity", "1000000", "serials", new object[] { "S1" }), null);
            Refused("long", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { new string('x', StockSn.MaxLength + 1) }), null);
            Refused("dup", oin, Map("cInvCode", "A", "iQuantity", 2, "serials", new object[] { "S1", "s1" }), null);
            Refused("product_in", Kinds.Find("product_in"), Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S1" }), null);
            Refused("red", Kinds.Find("purchase_in"), Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S1" }),
                Map("red", true));
        }

        static void CheckMeta()
        {
            string[] names = { "purchase_in", "other_in", "other_out", "material_out", "sale_out", "transfer" };
            for (int i = 0; i < names.Length; i++)
            {
                Dictionary<string, object> spec = MetaWritable.Of(Kinds.Find(names[i]))["create"] as Dictionary<string, object>;
                Dictionary<string, object> lines = spec == null ? null : spec["lines"] as Dictionary<string, object>;
                string[] exact = lines == null ? null : lines["exact"] as string[];
                Expect("meta " + names[i], exact != null && Array.IndexOf(exact, StockSn.Key) >= 0);
            }
            Dictionary<string, object> plain = Map("lines", Map("exact", new string[] { "cInvCode" }));
            StockSnReq.Meta(Kinds.Find("product_in"), plain);
            Expect("meta product_in", ((string[])((Dictionary<string, object>)plain["lines"])["exact"]).Length == 1);
        }

        static void CheckAttach()
        {
            List<object> lines = new List<object> { Map("AutoID", "11"), Map("autoid", 12) };
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>
            {
                Map("line_id", 11, "sn", "S1", "batch", "", "position", null, "memo", "m"),
                Map("line_id", 11, "sn", "S2")
            };
            StockSnRead.Attach(lines, rows, "AutoID");
            IList a = ((Dictionary<string, object>)lines[0])[StockSn.Key] as IList;
            IList b = ((Dictionary<string, object>)lines[1])[StockSn.Key] as IList;
            Expect("attach", a != null && a.Count == 2 && b != null && b.Count == 0);
            Dictionary<string, object> item = (Dictionary<string, object>)a[0];
            Expect("attach item", (string)item["sn"] == "S1" && (string)item["memo"] == "m" && !item.ContainsKey("batch")
                && !item.ContainsKey("position"));
        }

        static void Refused(string name, VoucherKind kind, Dictionary<string, object> line, Dictionary<string, object> head)
        {
            Dictionary<string, object> body = Body(new object[] { line });
            if (head != null)
            {
                body["head"] = head;
            }
            try
            {
                StockSnReq.Strip(body, kind);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Field == "lines.0.serials");
                return;
            }
            throw new InvalidOperationException("stock sn " + name);
        }

        static Dictionary<string, object> Body(object[] lines)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["lines"] = lines;
            return body;
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("stock sn " + name);
            }
        }
    }
}
