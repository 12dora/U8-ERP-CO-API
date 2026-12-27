using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的多来源生单通用部分：新声明一个目标类型后，解析、来源校验、开关、负数量、锁键和行数都按声明走。
    // 用表外的临时声明（销售订单参照销售报价单），不开放任何目标。不连库。
    internal static class GenSourcesSelfTest
    {
        public static void Run()
        {
            CheckTable();
            CheckDeclared();
            CheckGate();
            CheckKeys();
        }

        static void CheckTable()
        {
            Expect("sale invoice declared", GenSources.Find("sale_invoice") != null);
            Expect("others not declared", GenSources.Find("sale_order") == null && GenSources.Find((string)null) == null);
            WorkItem item = Item("sale_order");
            Refused("undeclared", "销售订单不支持多来源生单", delegate { GenSources.Apply(Body(Line(1)), item, null); });
        }

        static void CheckDeclared()
        {
            GenSourceTarget target = Target();
            WorkItem item = Item("sale_order");
            AuditDraft draft = new AuditDraft();
            GenSources.Apply(Body(Line(1)), item, draft, target);
            Expect("apply", item.HasId && item.Id == 801 && draft.Id == 801 && item.GenSources.Length == 2);
            Expect("counts", GenSources.LineCount(item.GenSources) == 2 && GenSources.Ids(item.GenSources).Length == 2
                && GenSources.BodyLineCount(Body(Line(1))) == 2);
            CheckRows(item);
            Dictionary<string, object> both = Body(Line(1));
            both["source_ids"] = new object[] { 7 };
            Refused("source ids too", "sources 不能与 id、lines、source_ids 同时给出", delegate { GenSources.Apply(both, Item("sale_order"), null, target); });
            item.Source = Kinds.Find("sale_quote");
            GenSources.CheckSource(item, target);
            Expect("keys", Keys(item, target) == "sale_quote:801,sale_quote:802,new:sale_order");
            item.Source = Kinds.Find("dispatch");
            Refused("wrong source", "sources 只用于参照销售报价单生成销售订单", delegate { GenSources.CheckSource(item, target); });
            Refused("negative refused", null, delegate { GenSources.Apply(Body(Line(-1)), Item("sale_order"), null, target); });
        }

        // 各来源的行接成一列，以及每行在请求里的路径。
        static void CheckRows(WorkItem item)
        {
            WorkItem single = Item("sale_order");
            single.Lines = new object[] { "a" };
            object[] all = GenSources.AllLines(item);
            Expect("all lines", all.Length == 2 && ReferenceEquals(all[0], item.GenSources[0].Lines[0])
                && ReferenceEquals(all[1], item.GenSources[1].Lines[0]));
            Expect("all lines single", (string)GenSources.AllLines(single)[0] == "a" && GenSources.AllLines(Item("sale_order")).Length == 0);
            Expect("row path", GenSources.RowPath(item, 1) == "sources.1.lines.0" && GenSources.RowPath(single, 1) == "lines.1");
        }

        // 开关关闭时没有附加来源和负数量；打开后按声明放开。
        static void CheckGate()
        {
            bool open = false;
            GenSourceTarget target = Target();
            target.GatedSources = new string[] { "dispatch" };
            target.SignedSources = new string[] { "sale_quote" };
            target.Gate = delegate(WorkItem one) { return open; };
            Refused("gate off negative", null, delegate { GenSources.Apply(Body(Line(-1)), Item("sale_order"), null, target); });
            Expect("gate off sources", string.Join(",", target.Allowed(null)) == "sale_quote");
            open = true;
            WorkItem item = Item("sale_order");
            GenSources.Apply(Body(Line(-1)), item, null, target);
            Expect("gate on negative", item.GenSources.Length == 2);
            Expect("gate on sources", string.Join(",", target.Allowed(null)) == "sale_quote,dispatch");
        }

        static void CheckKeys()
        {
            GenSourceTarget target = Target();
            target.Keys = delegate(string source, GenSource one)
            {
                return one.Id == 801 ? new string[] { "a:801", "b:801" } : null;
            };
            WorkItem item = Item("sale_order");
            GenSources.Apply(Body(Line(1)), item, null, target);
            Expect("own keys", Keys(item, target) == "a:801,b:801,sale_quote:802,new:sale_order");
            WorkItem single = Item("sale_order");
            single.Id = 7;
            Expect("single keys", Keys(single, Target()) == "sale_quote:7,new:sale_order");
        }

        static GenSourceTarget Target()
        {
            GenSourceTarget target = new GenSourceTarget();
            target.Kind = "sale_order";
            target.Sources = new string[] { "sale_quote" };
            return target;
        }

        static string Keys(WorkItem item, GenSourceTarget target)
        {
            return string.Join(",", GenSources.LockKeys(item, target));
        }

        static WorkItem Item(string kind)
        {
            WorkItem item = new WorkItem();
            item.Type = Kinds.Find(kind);
            return item;
        }

        static Dictionary<string, object> Line(int qty)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["source_line_id"] = 1;
            line["quantity"] = qty;
            return line;
        }

        static Dictionary<string, object> Body(Dictionary<string, object> line)
        {
            ArrayList sources = new ArrayList();
            for (int id = 801; id <= 802; id++)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["id"] = id;
                one["lines"] = new ArrayList(new object[] { line });
                sources.Add(one);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body[GenSources.Field] = sources;
            return body;
        }

        delegate void Act();

        // message 为 null 时只要求 400。
        static void Refused(string name, string message, Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " " + ex.Message, ex.Status == 400 && (message == null || ex.Message == message));
                return;
            }
            throw new InvalidOperationException("gen_sources " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("gen_sources " + name);
            }
        }
    }
}
