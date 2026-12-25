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
            CheckTake();
            CheckTakeGenerate();
            CheckNested();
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

        static void CheckTake()
        {
            Dictionary<string, object> first = Map("cInvCode", "A", "iQuantity", 2, "Serials", new object[] { " S1 ", "S2" });
            Dictionary<string, object> second = Map("cInvCode", "B", "iQuantity", 1);
            StockSnPlan plan = StockSnReq.Take(Item("other_in", "create", first, second));
            Expect("plan", plan != null && plan.Lines.Length == 2 && plan.Lines[1] == null && plan.Paths[0] == "lines.0.serials");
            Expect("trimmed", plan.Lines[0][0] == "S1" && plan.Lines[0][1] == "S2");
            Expect("removed", !first.ContainsKey("Serials") && first.Count == 2);
            Expect("none", StockSnReq.Take(Item("other_in", "create", Map("cInvCode", "A", "iQuantity", 1))) == null);
            Dictionary<string, object> tr = Map("cInvCode", "A", "iTVQuantity", "1", "serials", new ArrayList { "T1" });
            Expect("transfer qty", StockSnReq.Take(Item("transfer", "create", tr)).Lines[0].Length == 1);
            Dictionary<string, object> red = Map("cInvCode", "A", "iQuantity", -2, "serials", new object[] { "S1", "S2" });
            Expect("red qty", StockSnReq.Take(Item("other_out", "create", red)).Lines[0].Length == 2);
        }

        // 生单：数量取 quantity，多来源的行按来源顺序相接。
        static void CheckTakeGenerate()
        {
            string[] names = { "purchase_in", "product_in", "material_out", "sale_out", "transfer" };
            for (int i = 0; i < names.Length; i++)
            {
                Dictionary<string, object> row = Map("source_line_id", 1, "quantity", 1, "serials", new object[] { "S1" });
                Expect("generate " + names[i], StockSnReq.Take(Item(names[i], "generate", row)).Lines[0][0] == "S1");
            }
            WorkItem item = Item("product_in", "generate");
            item.GenSources = new GenSource[] { Source(1, Map("source_line_id", 1, "quantity", 3)),
                Source(2, Map("source_line_id", 2, "quantity", 1, "serials", new object[] { "S9" })) };
            StockSnPlan plan = StockSnReq.Take(item);
            Expect("sources", plan.Lines.Length == 2 && plan.Lines[0] == null && plan.Lines[1][0] == "S9"
                && plan.Paths[1] == "sources.1.lines.0.serials");
        }

        static GenSource Source(int id, Dictionary<string, object> line)
        {
            GenSource source = new GenSource();
            source.Id = id;
            source.Lines = new object[] { line };
            return source;
        }

        // 数组只在登记的单据明细行放行。
        static void CheckNested()
        {
            object[] list = new object[] { "S1" };
            Expect("nested", NestedFields.Allowed(Kinds.Find("transfer"), false, "Serials", list)
                && NestedFields.Allowed(Kinds.Find("product_in"), false, "serials", list));
            Expect("nested refused", !NestedFields.Allowed(Kinds.Find("transfer"), true, "serials", list)
                && !NestedFields.Allowed(Kinds.Find("dispatch"), false, "serials", list));
        }

        static void CheckRefused()
        {
            string oin = "other_in";
            Refused("count", oin, Map("cInvCode", "A", "iQuantity", 2, "serials", new object[] { "S1" }));
            Refused("fraction", oin, Map("cInvCode", "A", "iQuantity", 1.5m, "serials", new object[] { "S1" }));
            Refused("empty", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[0]));
            Refused("not text", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { 5 }));
            Refused("blank", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { " " }));
            Refused("control", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S\u00071" }));
            Refused("huge", oin, Map("cInvCode", "A", "iQuantity", "1000000", "serials", new object[] { "S1" }));
            Refused("long", oin, Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { new string('x', StockSn.MaxLength + 1) }));
            Refused("dup", oin, Map("cInvCode", "A", "iQuantity", 2, "serials", new object[] { "S1", "s1" }));
            Dictionary<string, object> line = Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S1" });
            RefusedAt("change", Item("purchase_in", "change", line));
            RefusedAt("kind", Item("shape_change", "create", Map("cInvCode", "A", "iQuantity", 1, "serials", new object[] { "S1" })));
        }

        static void CheckMeta()
        {
            string[] names = { "purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out", "transfer" };
            for (int i = 0; i < names.Length; i++)
            {
                Expect("meta " + names[i], InMeta(names[i], "create") && InMeta(names[i], "update"));
            }
            Expect("meta product_in update", InMeta("product_in", "update"));
            foreach (string source in Kinds.Find("product_in").Sources)
            {
                Dictionary<string, object> gen = MetaWritable.Generate(Kinds.Find("product_in"), source);
                Expect("meta generate " + source, gen == null
                    || Array.IndexOf((string[])((Dictionary<string, object>)gen["lines"])["exact"], StockSn.Key) >= 0);
            }
            Dictionary<string, object> plain = Map("lines", Map("exact", new string[] { "cInvCode" }));
            StockSnReq.Meta(Kinds.Find("dispatch"), plain);
            Expect("meta dispatch", ((string[])((Dictionary<string, object>)plain["lines"])["exact"]).Length == 1);
        }

        static bool InMeta(string kind, string action)
        {
            Dictionary<string, object> spec = MetaWritable.Of(Kinds.Find(kind))[action] as Dictionary<string, object>;
            Dictionary<string, object> lines = spec == null ? null : spec["lines"] as Dictionary<string, object>;
            string[] exact = lines == null ? null : lines["exact"] as string[];
            return exact != null && Array.IndexOf(exact, StockSn.Key) >= 0;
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

        static void Refused(string name, string kind, Dictionary<string, object> line)
        {
            RefusedAt(name, Item(kind, "create", line));
        }

        static void RefusedAt(string name, WorkItem item)
        {
            try
            {
                StockSnReq.Take(item);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Field == "lines.0.serials");
                return;
            }
            throw new InvalidOperationException("stock sn " + name);
        }

        static WorkItem Item(string kind, string action, params object[] lines)
        {
            WorkItem item = new WorkItem();
            item.Type = Kinds.Find(kind);
            item.Path = "/u8co/v1/vouchers/" + action;
            item.Lines = lines;
            return item;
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
