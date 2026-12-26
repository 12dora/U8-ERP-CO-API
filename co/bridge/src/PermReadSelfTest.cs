using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：写路由里读单据内容的权限（PermRead）：预演映像按同类型 vouchers/load 的字段权限遮蔽、
    // 读不了的只给 type / id、规则缺失按读不了处理；不连库。由 PermSelfTest.Run 调用。
    internal static class PermReadSelfTest
    {
        public static void Run()
        {
            VoucherKind kind = Kinds.Find("sale_out");
            CheckHidden(kind);
            PermContext p = Context();
            p.Columns["0303"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "iPrice" };
            CheckMask(p, kind);
            CheckRules(p, kind);
            CheckReload();
        }

        // 锁后复查：Of 沿用本请求的快照；Reload 丢掉它重读，这里没有数据库，读不到时不能沿用旧快照。
        static void CheckReload()
        {
            using (WorkContext ctx = new WorkContext())
            {
                WorkItem item = new WorkItem();
                item.Path = "/u8co/v1/vouchers/generate";
                item.Acc = "998";
                item.Year = "2024";
                item.Operator = "op1";
                ctx.Item = item;
                PermContext held = Context();
                ctx.Perm = held;
                Expect("memo", PermCheck.Of(ctx) == held);
                bool failed = false;
                try
                {
                    PermCheck.Reload(ctx);
                }
                catch (Exception)
                {
                    failed = true;
                }
                Expect("reload drops memo", failed && ctx.Perm == null);
            }
        }

        static void CheckHidden(VoucherKind kind)
        {
            Dictionary<string, object> hidden = PermRead.Hidden(kind, 7);
            Expect("hidden shape", hidden.Count == 3 && (string)hidden["type"] == "sale_out" && (int)hidden["id"] == 7
                && (string)hidden["state"] == PermRead.Denied && !hidden.ContainsKey("head") && !hidden.ContainsKey("lines"));
        }

        static void CheckMask(PermContext p, VoucherKind kind)
        {
            Dictionary<string, object> doc = Doc();
            int n = PermRead.Mask(p, null, kind, doc);
            Dictionary<string, object> head = (Dictionary<string, object>)doc["head"];
            Dictionary<string, object> line = (Dictionary<string, object>)((List<object>)doc["lines"])[0];
            List<string> masked = doc[PermMask.Key] as List<string>;
            Expect("mask money", n == 2 && line["iprice"] == null && line["iunitcost"] == null && head["iprice"] == null);
            Expect("mask keeps", (string)line["iquantity"] == "-2" && (string)head["ccode"] == "XS01" && (int)doc["id"] == 7);
            PermContext number = Context();
            number.Columns["0303"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cCode" };
            Dictionary<string, object> hidden = Doc();
            hidden["code"] = "XS01";
            PermRead.Mask(number, null, kind, hidden);
            Expect("mask code", hidden["code"] == null && ((Dictionary<string, object>)hidden["head"])["ccode"] == null
                && (string)hidden["state"] == "exists" && ((List<string>)hidden[PermMask.Key]).Contains("code"));
            Expect("mask names", masked != null && string.Join(",", masked.ToArray()) == "iprice,iunitcost");
        }

        static void CheckRules(PermContext p, VoucherKind kind)
        {
            PermContext boss = Context();
            boss.Supervisor = true;
            Dictionary<string, object> clean = Doc();
            Expect("mask supervisor", PermRead.Mask(boss, null, kind, clean) == 0 && !clean.ContainsKey(PermMask.Key));
            Dictionary<string, object> other = Doc();
            Expect("mask other object", PermRead.Mask(p, null, Kinds.Find("purchase_in"), other) == 0);
            PermRule rule = PermRegistry.ForKey("voucher:sale_out");
            PermContext none = Context();
            Expect("function perm", rule != null && !none.HasAny(rule.Auths) && boss.HasAny(rule.Auths));
            Expect("source rule", PermRegistry.ForKey("voucher:" + SaleReturn.KindName) != null);
        }

        static PermContext Context()
        {
            PermContext p = new PermContext();
            p.Acc = "998";
            p.Operator = "op1";
            p.Year = 2024;
            p.DateYear = 2024;
            p.AcctYear = 2024;
            return p;
        }

        // 预演映像的形状：列名为小写。
        static Dictionary<string, object> Doc()
        {
            Dictionary<string, object> doc = new Dictionary<string, object>();
            doc["type"] = "sale_out";
            doc["id"] = 7;
            doc["state"] = "exists";
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["ccode"] = "XS01";
            head["iprice"] = "-4.55";
            doc["head"] = head;
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["iquantity"] = "-2";
            line["iprice"] = "-4.55";
            line["iunitcost"] = "2.27";
            doc["lines"] = new List<object> { line };
            return doc;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("perm read " + name);
            }
        }
    }
}
