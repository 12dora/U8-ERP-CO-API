using System;
using System.Collections.Generic;
using System.Xml;

namespace U8Co
{
    // 过滤定义里的一个条件项（flt_DefineMeta_Base.XMLExpression 的 //items/item）。
    internal sealed class UapFilterItem
    {
        public string Name;
        public string Caption;
        public int RefType;
        public bool Range;
        public bool Required;
        public bool Multi;
        // defaultvalue；空或 OLE 空日期（1899-12-30 / 1899-12-01）为 null。
        public string Default;
        // 枚举：内联的 {value, label}，或 enumtype 指向账套库 AA_Enum（取值在登录后补进 Options）。
        public string EnumType;
        public List<string[]> Options;

        public string Type
        {
            get { return UapFilterXml.TypeOf(RefType); }
        }
    }

    // 解析过滤定义 XML 与 zh-cn 显示名称（flt_DefineMeta_lang）。纯文本处理，不连库，自检直接喂样例。
    internal static class UapFilterXml
    {
        const string InlineSep = "{##}";
        const string ItemSep = "{#}";

        public static List<UapFilterItem> Parse(string xml, string langXml)
        {
            XmlDocument doc = Load(xml);
            Dictionary<string, string> captions = Captions(langXml);
            List<UapFilterItem> items = new List<UapFilterItem>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (XmlNode node in doc.SelectNodes("//items/item"))
            {
                XmlElement el = node as XmlElement;
                string name = el == null ? "" : el.GetAttribute("name").Trim();
                if (name.Length == 0 || !seen.Add(name))
                {
                    continue;
                }
                items.Add(ItemOf(el, name, captions));
            }
            Relabel(items, captions);
            return items;
        }

        static XmlDocument Load(string xml)
        {
            XmlDocument doc = new XmlDocument();
            doc.XmlResolver = null;
            try
            {
                doc.LoadXml((xml ?? "").Trim());
            }
            catch (XmlException)
            {
                throw new BridgeException(502, "report_failed", "报表的过滤定义无法解析");
            }
            return doc;
        }

        static UapFilterItem ItemOf(XmlElement el, string name, Dictionary<string, string> captions)
        {
            UapFilterItem it = new UapFilterItem();
            it.Name = name;
            string caption;
            if (!captions.TryGetValue(name, out caption) || caption.Length == 0)
            {
                caption = First(el.GetAttribute("caption"), el.GetAttribute("commoncaption"), name);
            }
            it.Caption = caption;
            int rt;
            it.RefType = int.TryParse(el.GetAttribute("reftype"), out rt) ? rt : 0;
            it.Range = el.GetAttribute("rangeinput") == "1";
            it.Required = el.GetAttribute("mustinput") == "1";
            it.Multi = el.GetAttribute("multselect") == "1";
            it.Default = DefaultOf(el.GetAttribute("defaultvalue"));
            XmlElement en = el.SelectSingleNode("enum") as XmlElement;
            if (en != null)
            {
                it.Options = Inline(en.InnerText);
                string type = en.GetAttribute("enumtype").Trim();
                it.EnumType = it.Options == null && type.Length > 0 ? type : null;
            }
            return it;
        }

        static string First(params string[] texts)
        {
            for (int i = 0; i < texts.Length; i++)
            {
                string t = (texts[i] ?? "").Trim();
                if (t.Length > 0)
                {
                    return t;
                }
            }
            return "";
        }

        // OLE 的空日期（U8 过滤界面里的「空」）不当缺省值。
        internal static string DefaultOf(string raw)
        {
            string text = (raw ?? "").Trim();
            if (text.Length == 0 || text.StartsWith("1899-12-30", StringComparison.Ordinal)
                || text.StartsWith("1899-12-01", StringComparison.Ordinal))
            {
                return null;
            }
            return text;
        }

        // 内联枚举「0{#}1{#}2{##}名称1{#}名称2{#}名称3」：前半是值，后半是名称；名称缺的用值。格式不对返回 null。
        internal static List<string[]> Inline(string text)
        {
            string raw = (text ?? "").Trim();
            int mark = raw.IndexOf(InlineSep, StringComparison.Ordinal);
            if (mark < 0)
            {
                return null;
            }
            string[] values = raw.Substring(0, mark).Split(new string[] { ItemSep }, StringSplitOptions.None);
            string[] labels = raw.Substring(mark + InlineSep.Length).Split(new string[] { ItemSep }, StringSplitOptions.None);
            List<string[]> list = new List<string[]>();
            for (int i = 0; i < values.Length; i++)
            {
                string v = values[i].Trim();
                if (v.Length == 0)
                {
                    continue;
                }
                string label = i < labels.Length && labels[i].Trim().Length > 0 ? labels[i].Trim() : v;
                list.Add(new string[] { v, label });
            }
            return list.Count == 0 ? null : list;
        }

        static Dictionary<string, string> Captions(string langXml)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (langXml == null || langXml.Trim().Length == 0)
            {
                return map;
            }
            XmlDocument doc = new XmlDocument();
            doc.XmlResolver = null;
            try
            {
                doc.LoadXml(langXml.Trim());
            }
            catch (XmlException)
            {
                return map;
            }
            foreach (XmlNode node in doc.SelectNodes("//items/item"))
            {
                AddCaption(map, node as XmlElement);
            }
            return map;
        }

        // zh-cn 的内联枚举名称（@enum）在名单里另存，键前加 EnumKey。
        const string EnumKey = "\u0001enum:";

        static void AddCaption(Dictionary<string, string> map, XmlElement el)
        {
            if (el == null)
            {
                return;
            }
            string name = el.GetAttribute("name").Trim();
            string en = el.GetAttribute("enum").Trim();
            if (name.Length > 0 && en.Length > 0 && en != InlineSep)
            {
                map[EnumKey + name] = en;
            }
            string caption = el.GetAttribute("caption").Trim();
            if (name.Length > 0 && caption.Length > 0 && !map.ContainsKey(name))
            {
                map[name] = caption;
            }
        }

        // 过滤定义里的内联枚举名称可能是繁体或英文：zh-cn 名单里有同值的名称时换成它。
        internal static void Relabel(List<UapFilterItem> items, Dictionary<string, string> lang)
        {
            for (int i = 0; i < items.Count; i++)
            {
                string text;
                if (items[i].Options == null || !lang.TryGetValue(EnumKey + items[i].Name, out text))
                {
                    continue;
                }
                List<string[]> zh = Inline(text);
                if (zh != null)
                {
                    RelabelOne(items[i].Options, zh);
                }
            }
        }

        static void RelabelOne(List<string[]> options, List<string[]> zh)
        {
            for (int i = 0; i < options.Count; i++)
            {
                for (int j = 0; j < zh.Count; j++)
                {
                    if (zh[j][0] == options[i][0])
                    {
                        options[i][1] = zh[j][1];
                    }
                }
            }
        }

        // U8 参照类型 → 说明里的 type。
        internal static string TypeOf(int refType)
        {
            switch (refType)
            {
                case 1:
                    return "ref";
                case 2:
                    return "date";
                case 3:
                    return "number";
                case 4:
                    return "enum";
                case 22:
                    return "period";
                default:
                    return "text";
            }
        }
    }
}
