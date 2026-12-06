using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的模板标签改名部分（ViewUserDef）：默认标题识别、类别与段的对应、改过的标题优先、空名称不用。
    // 不连库。由 VoucherViewSelfTest.Run 调用。名称都是示例。
    internal static class ViewUserDefSelfTest
    {
        public static void Run()
        {
            CheckDefault();
            CheckMap();
            CheckLabel();
            CheckCross();
            CheckApply();
        }

        // 默认标题：前缀 + 项名，或项名本身（bare）；「自定义项」也写作「自定义」；改过的、编号不符的不算。
        static void CheckDefault()
        {
            Expect("ud default head", ViewUserDef.IsDefault("表头自定义项14", ViewUserDef.Head, "自定义项14", true));
            Expect("ud default head ext", ViewUserDef.IsDefault("表头扩展自定义项11", ViewUserDef.Head, "扩展自定义项11", true));
            Expect("ud default body", ViewUserDef.IsDefault("表体自定义项11", ViewUserDef.Body, "自定义项11", true));
            Expect("ud default body ext", ViewUserDef.IsDefault(" 表体扩展自定义项2 ", ViewUserDef.Body, "扩展自定义项2", true));
            Expect("ud default short", ViewUserDef.IsDefault("表头自定义12", ViewUserDef.Head, "自定义项12", true));
            Expect("ud default bare", ViewUserDef.IsDefault("自定义项1", ViewUserDef.Head, "自定义项1", true));
            Expect("ud default bare off", !ViewUserDef.IsDefault("自定义项1", ViewUserDef.Body, "自定义项1", false));
            Expect("ud default batch", ViewUserDef.IsDefault("批次属性6", ViewUserDef.Batch, "属性6", true));
            Expect("ud default batch lot", ViewUserDef.IsDefault("批号属性6", ViewUserDef.Batch, "属性6", true));
            Expect("ud default batch bare", ViewUserDef.IsDefault("属性6", ViewUserDef.Batch, "属性6", true));
            Expect("ud default wrong prefix", !ViewUserDef.IsDefault("表体自定义项14", ViewUserDef.Head, "自定义项14", true));
            Expect("ud default wrong number", !ViewUserDef.IsDefault("表体自定义项22", ViewUserDef.Body, "自定义项1", true));
            Expect("ud default custom", !ViewUserDef.IsDefault("示例标题", ViewUserDef.Head, "自定义项14", true));
            Expect("ud default blank", !ViewUserDef.IsDefault(" ", ViewUserDef.Head, "自定义项14", true)
                && !ViewUserDef.IsDefault("表头自定义项14", ViewUserDef.Head, "", true));
        }

        // 名称、项名、字段名空白的行不收；同键只收第一行；键不分大小写。
        static void CheckMap()
        {
            Dictionary<string, ViewUdName> map = Names();
            Expect("ud map count", map.Count == 6);
            Expect("ud map first wins", map[ViewUserDef.Head + "|cdefine14"].Name == "示例标题");
        }

        // 段对应类别：表头项找单据头、表体项找单据体，批次属性两段都找；改过的标题优先；没设名称的照用模板标题。
        static void CheckLabel()
        {
            Dictionary<string, ViewUdName> map = Names();
            Expect("ud label head", ViewUserDef.Label(map, false, "CDEFINE14", "表头自定义项14") == "示例标题");
            Expect("ud label head ext", ViewUserDef.Label(map, false, "chdefine11", "表头扩展自定义项11") == "示例标题B");
            Expect("ud label body", ViewUserDef.Label(map, true, "cDefine32", "表体自定义项11") == "示例标题C");
            Expect("ud label body bare", ViewUserDef.Label(map, true, "cDefine32", "自定义项11") == "示例标题C");
            Expect("ud label batch head", ViewUserDef.Label(map, false, "cBatchProperty6", "批次属性6") == "示例标题D");
            Expect("ud label batch body", ViewUserDef.Label(map, true, "cbatchproperty6", "属性6") == "示例标题D");
            Expect("ud label custom wins", ViewUserDef.Label(map, false, "cDefine14", "示例改名") == "示例改名");
            Expect("ud label empty name", ViewUserDef.Label(map, false, "cDefine3", "表头自定义项3") == "表头自定义项3");
            Expect("ud label not userdef", ViewUserDef.Label(map, false, "cCode", "单据号") == "单据号");
            Expect("ud label null caption", ViewUserDef.Label(map, false, "cDefine14", null) == null);
            Expect("ud label no names", ViewUserDef.Label(null, false, "cDefine14", "表头自定义项14") == "表头自定义项14"
                && ViewUserDef.Label(new Dictionary<string, ViewUdName>(), false, "cDefine14", "表头自定义项14") == "表头自定义项14");
        }

        // 另一段的类别只在标题带那一段的前缀时用：表体里的表头自定义项按单据头找；不带前缀的不跨段。
        static void CheckCross()
        {
            Dictionary<string, ViewUdName> map = Names();
            Expect("ud cross prefixed", ViewUserDef.Label(map, true, "cDefine14", "表头自定义项14") == "示例标题");
            Expect("ud cross bare", ViewUserDef.Label(map, true, "cDefine14", "自定义项14") == "自定义项14");
            Expect("ud cross body in head", ViewUserDef.Label(map, false, "cDefine32", "表体自定义项11") == "示例标题C");
            Expect("ud cross wrong section", ViewUserDef.Label(map, false, "cDefine32", "表头自定义项11") == "表头自定义项11");
        }

        static void CheckApply()
        {
            ViewItem a = Item("cDefine14", false, "表头自定义项14");
            ViewItem b = Item("cDefine32", true, "示例改名");
            ViewItem c = Item("cCode", false, null);
            List<ViewItem> items = new List<ViewItem> { a, b, c };
            ViewUserDef.Apply(items, Names());
            Expect("ud apply", a.Label == "示例标题" && b.Label == "示例改名" && c.Label == null);
        }

        static Dictionary<string, ViewUdName> Names()
        {
            List<string[]> rows = new List<string[]>
            {
                new string[] { ViewUserDef.Head, "自定义项14", "cDefine14", "示例标题" },
                new string[] { ViewUserDef.Head, "自定义项14", "CDEFINE14", "重复" },
                new string[] { ViewUserDef.Head, "扩展自定义项11", "cHDefine11", " 示例标题B " },
                new string[] { ViewUserDef.Head, "自定义项3", "cDefine3", " " },
                new string[] { ViewUserDef.Head, "自定义项4", "cDefine4", null },
                new string[] { ViewUserDef.Body, "自定义项11", "cDefine32", "示例标题C" },
                new string[] { ViewUserDef.Body, "扩展自定义项2", "cBDefine2", "示例标题E" },
                new string[] { ViewUserDef.Batch, "属性6", "cBatchProperty6", "示例标题D" },
                new string[] { ViewUserDef.Batch, "", "cBatchProperty7", "示例标题F" },
                new string[] { "示例类别", "自定义项1", "cExtra1", "示例标题G" },
                new string[] { ViewUserDef.Body, "自定义项1" }
            };
            return ViewUserDef.Map(rows);
        }

        static ViewItem Item(string name, bool body, string label)
        {
            ViewItem item = new ViewItem();
            item.Name = name;
            item.Body = body;
            item.Label = label;
            return item;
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
