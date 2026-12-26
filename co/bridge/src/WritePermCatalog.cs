using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 一组功能权限：组内任一即可。Source：bridge 由各处理函数检查；u8 按 U8 的按钮权限表登记，写入交给 U8 组件，
    // 由 WritePermGate 按配置检查（组件里只有库存组件自己检查功能权限）。
    internal sealed class PermNeed
    {
        public const string Bridge = "bridge";
        public const string U8 = "u8";

        public readonly string[] Any;
        public readonly string Source;
        // 只对单据的一种子类型需要（如专用发票、普通发票）；null 表示不分子类型。
        public readonly string Subtype;

        public PermNeed(string[] any, string source, string subtype)
        {
            Any = any;
            Source = source;
            Subtype = subtype;
        }
    }

    // 写入操作编号 → 所需功能权限的唯一登记（WritePermGate 和 perm/check_operations 用）。组之间是「且」。
    // 数据在内嵌资源 res/write-perm-catalog.json，每行一个操作：
    // bridge：PermRegistry 规则键的组（功能 id 只写在 PermRegistry；含生单读来源单据的读取规则）；
    // u8：交给 U8 组件的写入，功能 id 取自 UFMeta..AA_FormButtonAuths，from 写窗体和按钮（按钮/菜单项）；
    // 单据按子类型分开授权的（专用发票与普通发票，生产订单子件的未审核与已审核订单），各子类型的组写 subtype：编号不分子类型，有一种齐全即可（Missing）。
    // 一组里写几个编码只用于能互相代替的权限（到达同一操作的几个按钮；「审批中修改单据」不能代替录入权限，桥不改审批中的单据）。
    // 参照生单的权限只在 U8 客户端的每个入口都要求时登记；有的入口只要目标单据的录入权限时不登记。bridge 的组写成规则键数组，要写 subtype 时是 {"any": [规则键], "subtype": ...}。
    // undeclared：查不到依据的原因。不在表里的编号同样是未登记，不当作通过。
    internal static class WritePermCatalog
    {
        internal const string Resource = "res/write-perm-catalog.json";
        internal const string SchemaName = "u8co.write-perm-catalog";
        const int SchemaVersion = 1;
        static readonly Regex AuthPattern = new Regex("^[A-Z]{2}[A-Za-z0-9_]{1,30}\\z", RegexOptions.CultureInvariant);
        static readonly Lazy<Dictionary<string, PermNeed[]>> Current =
            new Lazy<Dictionary<string, PermNeed[]>>(delegate { return Parse(EmbeddedText.Read(Resource)); });

        // 所需权限组；没有登记依据时返回空数组。
        internal static PermNeed[] Of(string id)
        {
            PermNeed[] needs;
            return id != null && Current.Value.TryGetValue(id, out needs) ? needs : new PermNeed[0];
        }

        internal static bool Listed(string id)
        {
            return id != null && Current.Value.ContainsKey(id);
        }

        internal static ICollection<string> Ids()
        {
            return Current.Value.Keys;
        }

        // 操作员缺的权限组。不分子类型的组都要有；分子类型的，有一种子类型的组齐全就不算缺（编号里看不出是哪种），
        // 一种都不齐时列出各子类型缺的组。写入前的检查（WritePermGate）和 perm/check_operations 都用它判断。
        internal static List<PermNeed> Missing(PermContext p, PermNeed[] needs)
        {
            PermNeed[] lacking = Array.FindAll(needs, delegate(PermNeed need) { return !p.HasAny(need.Any); });
            bool complete = Array.Exists(needs, delegate(PermNeed one)
            {
                return one.Subtype != null
                    && !Array.Exists(lacking, delegate(PermNeed need) { return need.Subtype == one.Subtype; });
            });
            return new List<PermNeed>(Array.FindAll(lacking, delegate(PermNeed need) { return need.Subtype == null || !complete; }));
        }

        // 解析与校验（--selftest 直接测）。
        internal static Dictionary<string, PermNeed[]> Parse(string json)
        {
            Dictionary<string, object> root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            object[] rows = root == null ? null : Value(root, "operations") as object[];
            if (rows == null || !SchemaName.Equals(Value(root, "schema")) || !SchemaVersion.Equals(Value(root, "version")))
            {
                throw Bad("schema、version 或 operations 不对");
            }
            Dictionary<string, PermNeed[]> map = new Dictionary<string, PermNeed[]>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Length; i++)
            {
                Dictionary<string, object> row = rows[i] as Dictionary<string, object>;
                string id = row == null ? null : Value(row, "id") as string;
                if (string.IsNullOrEmpty(id) || map.ContainsKey(id))
                {
                    throw Bad("第 " + (i + 1).ToString() + " 行没有 id 或重复");
                }
                map.Add(id, Needs(id, row));
            }
            return map;
        }

        static PermNeed[] Needs(string id, Dictionary<string, object> row)
        {
            List<PermNeed> needs = new List<PermNeed>();
            AddBridge(id, Value(row, "bridge"), needs);
            AddU8(id, Value(row, "u8"), needs);
            bool reason = !string.IsNullOrEmpty(Value(row, "undeclared") as string);
            if (reason == needs.Count > 0)
            {
                throw Bad(id + " 须写 bridge / u8，或只写 undeclared 原因");
            }
            return needs.ToArray();
        }

        static void AddBridge(string id, object raw, List<PermNeed> needs)
        {
            object[] groups = raw as object[] ?? new object[0];
            for (int i = 0; i < groups.Length; i++)
            {
                List<string> auths = new List<string>();
                Dictionary<string, object> group = groups[i] as Dictionary<string, object>;
                foreach (string key in Texts(id, group == null ? groups[i] : Value(group, "any")))
                {
                    PermRule rule = PermRegistry.ForKey(key);
                    if (rule == null || rule.Auths.Length == 0)
                    {
                        throw Bad(id + " 引用的规则不存在或没有功能 id：" + key);
                    }
                    auths.AddRange(rule.Auths);
                }
                needs.Add(new PermNeed(auths.ToArray(), PermNeed.Bridge, group == null ? null : Subtype(id, group)));
            }
        }

        static void AddU8(string id, object raw, List<PermNeed> needs)
        {
            object[] groups = raw as object[] ?? new object[0];
            for (int i = 0; i < groups.Length; i++)
            {
                Dictionary<string, object> group = groups[i] as Dictionary<string, object>;
                if (group == null || string.IsNullOrEmpty(Value(group, "from") as string))
                {
                    throw Bad(id + " 的 u8 项没有写出处 from");
                }
                string[] auths = Texts(id, Value(group, "any"));
                for (int j = 0; j < auths.Length; j++)
                {
                    if (!AuthPattern.IsMatch(auths[j]))
                    {
                        throw Bad(id + " 的功能 id 写法不对：" + auths[j]);
                    }
                }
                needs.Add(new PermNeed(auths, PermNeed.U8, Subtype(id, group)));
            }
        }

        static string Subtype(string id, Dictionary<string, object> group)
        {
            object raw = Value(group, "subtype");
            string text = raw as string;
            if (raw != null && string.IsNullOrEmpty(text))
            {
                throw Bad(id + " 的 subtype 必须是非空字符串");
            }
            return text;
        }

        static string[] Texts(string id, object raw)
        {
            object[] items = raw as object[];
            string[] texts = items == null ? new string[0] : Array.ConvertAll(items, delegate(object o) { return o as string; });
            if (texts.Length == 0 || Array.Exists(texts, string.IsNullOrEmpty))
            {
                throw Bad(id + " 的权限组必须是非空字符串数组");
            }
            return texts;
        }

        static object Value(Dictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) ? value : null;
        }

        static InvalidOperationException Bad(string message)
        {
            return new InvalidOperationException(Resource + "：" + message);
        }
    }
}
