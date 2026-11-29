using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 一个要改的总账选项。Name 是 AccInformation.cName（登录后换成库里的写法），Raw 是请求里的值，
    // Type 是 cType，YearRow 为真时存在 AccInformation_Year（登录年度），Value 是按类型规整后要交给 U8 的文本。
    internal sealed class GlOptionItem
    {
        public string Name = "";
        public object Raw;
        public string Type = "";
        public bool YearRow;
        public string Value = "";
        // 调用前库里的值（回读核对用），以及 U8 选项字典里的原值（预演用）。
        public string Before = "";
        public object DictBefore;
    }

    // gl/options 的请求：items 是 {选项名: 值}，1 到 30 个。
    internal sealed class GlOptionsAsk
    {
        public int Year;
        public List<GlOptionItem> Items = new List<GlOptionItem>();

        public string Summary()
        {
            List<string> names = new List<string>();
            for (int i = 0; i < Items.Count && i < 10; i++)
            {
                names.Add(Items[i].Name);
            }
            return string.Join(",", names.ToArray()) + (Items.Count > 10 ? " 等 " + Items.Count.ToString(CultureInfo.InvariantCulture) + " 项" : "");
        }
    }

    // 登录前的字段校验（只抛 400）、锁键和常量。处理在 GlOptions。第二级写入：只对测试账套开放（TestAccountGate）。
    internal static class GlOptionsReq
    {
        public const string Path = "/u8co/v1/gl/options";
        public const string Action = "gl_options";
        public const string Sub = "GL";
        // 权限规则键（PermRegistryGlNet）：U8「选项」保存 GL010802；查询仍是 reports/options 的 GL010801。
        public const string Rule = "write:gl:options";
        public const string TestOnly = "总账选项修改只对配置为测试账套的账套开放";
        public const int Max = 30;
        internal static readonly string[] Spec = new string[] { Path, "items" };
        static readonly Regex NamePattern = new Regex("^[A-Za-z][A-Za-z0-9_]{0,63}\\z", RegexOptions.CultureInvariant);

        public static bool IsPath(string path)
        {
            return path == Path;
        }

        // 只校验形状；名字是否存在、值是否合类型在登录后（GlOptionsCheck）。loginYear 为 0 时是登录前。
        public static GlOptionsAsk Parse(Dictionary<string, object> body, int loginYear)
        {
            GlOptionsAsk ask = new GlOptionsAsk();
            ask.Year = loginYear;
            Dictionary<string, object> items = GlReq.Field(body, "items") as Dictionary<string, object>;
            if (items == null)
            {
                throw GlReq.Bad("items 必须是对象 {选项名: 值}", "items");
            }
            if (items.Count < 1 || items.Count > Max)
            {
                throw GlReq.Bad("items 必须有 1 到 " + Max.ToString(CultureInfo.InvariantCulture) + " 项", "items");
            }
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, object> kv in items)
            {
                ask.Items.Add(Item(kv, seen));
            }
            return ask;
        }

        static GlOptionItem Item(KeyValuePair<string, object> kv, HashSet<string> seen)
        {
            string field = "items." + kv.Key;
            if (kv.Key == null || !NamePattern.IsMatch(kv.Key))
            {
                throw GlReq.Bad("选项名必须是 U8 总账选项的英文名（字母开头，字母、数字或下划线）", "items");
            }
            if (!seen.Add(kv.Key))
            {
                throw GlReq.Bad("选项 " + kv.Key + " 重复（不区分大小写）", field);
            }
            if (!(kv.Value is string || kv.Value is bool || kv.Value is int || kv.Value is long))
            {
                throw GlReq.Bad("选项 " + kv.Key + " 的值只能是字符串、整数或布尔值", field);
            }
            GlOptionItem item = new GlOptionItem();
            item.Name = kv.Key;
            item.Raw = kv.Value;
            return item;
        }

        // 锁键 "gl:options"：两次改选项串行（U8 每次整份覆盖）。
        public static string[] LockKeys()
        {
            return new string[] { "gl:options" };
        }
    }
}
