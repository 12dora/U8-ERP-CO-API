using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的组装单、拆卸单部分：类型登记、白名单、套件 / 散件结构、配套件补齐、08/09 的来源判断。不连库、不建 COM。
    internal static class StockAssemSelfTest
    {
        public static void Run()
        {
            VoucherKind asm = Kinds.Find("assembly");
            VoucherKind dis = Kinds.Find("disassembly");
            Expect("kit kinds", asm != null && dis != null && asm.StType == "13" && dis.StType == "14");
            CheckRegistry(asm, dis);
            CheckKits();
            CheckKitHead(asm);
            VoucherKind other = Kinds.Find("other_in");
            Expect("made asm", StockMisc.MadeBy(other, Head("组装", "组装入库")) == "组装单");
            Expect("made dis", StockMisc.MadeBy(other, Head("", "拆卸出库")) == "拆卸单");
        }

        static void CheckRegistry(VoucherKind asm, VoucherKind dis)
        {
            Expect("kit handled", StockMisc.Handles(asm) && StockMisc.Handles(dis) && StockMisc.Kit("13") && !StockMisc.Kit("15"));
            Expect("kit table", asm.HeadTable == "AssemVouch" && dis.CodeColumn == "cAVCode" && asm.LineIdColumn == "autoID");
            Expect("kit ops", asm.Creatable && asm.Updatable && asm.Deletable && asm.Verifiable && dis.Verifiable);
            CheckLists(asm, dis);
        }

        static void CheckLists(VoucherKind asm, VoucherKind dis)
        {
            Expect("kit fields", StockDom.MetaAllowed(asm, true, "caccpcode") && StockDom.MetaAllowed(dis, false, "bavtype"));
            Expect("shape no kit field", !StockDom.MetaAllowed(Kinds.Find("shape_change"), true, "caccpcode"));
            Expect("kit no group", !StockDom.MetaAllowed(asm, false, "igroupno"));
            Expect("kit required", StockMisc.RequiredLine(asm).Length == 4);
            Expect("kit views", StockDom.HeadView(asm) == "groupvouchm" && StockDom.HeadView(dis) == "sepvouchm");
            Expect("kit list", ListKinds.Find("assembly") != null && ListKinds.Find("disassembly") != null);
            Expect("kit perm", PermRegistry.ForKey("voucher:assembly") != null && PermRegistry.ForKey("voucher:disassembly") != null);
        }

        static void CheckKits()
        {
            List<string[]> ok = new List<string[]>();
            ok.Add(Row(StockDom.AvKit, "I0001"));
            ok.Add(Row(StockDom.AvPart, "I0002"));
            ok.Add(Row(StockDom.AvPart, "I0003"));
            StockDom.CheckAssem("13", ok);
            List<string[]> two = new List<string[]>(ok);
            two.Add(Row(StockDom.AvKit, "I0004"));
            Expect("kit two refused", Refused(two));
            List<string[]> lone = new List<string[]>();
            lone.Add(Row(StockDom.AvKit, "I0001"));
            Expect("kit lone refused", Refused(lone));
            List<string[]> same = new List<string[]>();
            same.Add(Row(StockDom.AvKit, "I0001"));
            same.Add(Row(StockDom.AvPart, "i0001"));
            Expect("kit same refused", Refused(same));
            List<string[]> shape = new List<string[]>();
            shape.Add(Row(StockDom.AvBefore, "I0001"));
            shape.Add(Row(StockDom.AvAfter, "I0002"));
            Expect("kit shape type refused", Refused(shape));
        }

        static void CheckKitHead(VoucherKind asm)
        {
            Dictionary<string, object> kit = new Dictionary<string, object>();
            kit["bAVType"] = StockDom.AvKit;
            kit["cInvCode"] = "I0001";
            object[] lines = new object[] { kit };
            Dictionary<string, object> head = StockDom.KitHead(asm, new Dictionary<string, object>(), lines);
            Expect("kit head filled", (string)head["caccpcode"] == "I0001");
            Dictionary<string, object> wrong = new Dictionary<string, object>();
            wrong["cAccPCode"] = "I0009";
            bool refused = false;
            try
            {
                StockDom.KitHead(asm, wrong, lines);
            }
            catch (BridgeException)
            {
                refused = true;
            }
            Expect("kit head mismatch", refused);
            Dictionary<string, object> twice = new Dictionary<string, object>();
            twice["cAccPCode"] = "I0009";
            twice["caccpcode"] = "I0001";
            refused = false;
            try
            {
                StockDom.KitHead(asm, twice, lines);
            }
            catch (BridgeException)
            {
                refused = true;
            }
            Expect("kit head duplicate key", refused);
        }

        static string[] Row(string type, string inv)
        {
            return new string[] { type, "1", inv };
        }

        static bool Refused(List<string[]> pairs)
        {
            try
            {
                StockDom.CheckAssem("13", pairs);
                return false;
            }
            catch (BridgeException)
            {
                return true;
            }
        }

        static Dictionary<string, object> Head(string source, string bus)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cSource"] = source;
            head["cBusType"] = bus;
            return head;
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
