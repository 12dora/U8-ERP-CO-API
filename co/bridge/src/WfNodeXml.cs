using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace U8Co
{
    // 流程定义里的一个活动（节点）：显示名，以及是否带 U8 移动审批标记。
    internal sealed class WfNode
    {
        public string Name;
        public bool Mobile;
    }

    // 解析已发布流程定义的 XML（Table_WorkFlowRelease.XML）。实测形状：
    // Process/…/Activity[@id, @name]，移动审批节点在活动下多一个 Delays/Delay[@name="移动审批"]
    // （其 InvokeComponent 调 TimeTaskMAAudit）。只认这个标记，不看节点名。
    internal static class WfNodeXml
    {
        internal const string MobileDelay = "移动审批";

        // 活动 id（小写、去花括号）→ 节点。XML 为空或解析不了时返回空表。
        public static Dictionary<string, WfNode> Parse(string xml)
        {
            Dictionary<string, WfNode> map = new Dictionary<string, WfNode>(StringComparer.Ordinal);
            XmlDocument doc = Load(xml);
            if (doc == null) return map;
            XmlNodeList list = doc.SelectNodes("//*[local-name()='Activity']");
            if (list == null) return map;
            foreach (XmlNode node in list)
            {
                XmlElement el = node as XmlElement;
                if (el == null) continue;
                string id = Key(el.GetAttribute("id"));
                if (id.Length == 0 || map.ContainsKey(id)) continue;
                WfNode one = new WfNode();
                one.Name = el.GetAttribute("name").Trim();
                one.Mobile = HasMobileDelay(el);
                map[id] = one;
            }
            return map;
        }

        // 活动 id 的比较键：Table_Task.cActivityInstID 是大写 GUID，XML 里是小写。
        public static string Key(string id)
        {
            if (id == null) return "";
            return id.Trim().TrimStart('{').TrimEnd('}').ToLowerInvariant();
        }

        static bool HasMobileDelay(XmlElement activity)
        {
            XmlNodeList delays = activity.SelectNodes("*[local-name()='Delays']/*[local-name()='Delay']");
            if (delays == null) return false;
            foreach (XmlNode node in delays)
            {
                XmlElement delay = node as XmlElement;
                if (delay != null && delay.GetAttribute("name").Trim() == MobileDelay) return true;
            }
            return false;
        }

        // 存的 XML 带 encoding="utf-8" 声明；从字符串读时声明的编码不起作用，照常解析。
        // 不解析 DTD（带 DOCTYPE 的按解析不了处理，防实体展开）、不取外部实体。
        static XmlDocument Load(string xml)
        {
            if (xml == null) return null;
            string text = xml.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (text.Length == 0) return null;
            XmlReaderSettings settings = new XmlReaderSettings();
            settings.DtdProcessing = DtdProcessing.Prohibit;
            settings.XmlResolver = null;
            XmlDocument doc = new XmlDocument();
            doc.XmlResolver = null;
            try
            {
                using (XmlReader reader = XmlReader.Create(new StringReader(text), settings))
                {
                    doc.Load(reader);
                }
                return doc;
            }
            catch (XmlException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }
}
