using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的审批节点部分：流程定义 XML 的节点名和移动审批标记（WfNodeXml）、待办上的两个字段（WfNodes.Fill）、U8 拒绝审批时的提示（WfProxy.Refused）。
    // 夹具照实测形状缩写，名称都是示例，不连库。
    internal static class WfNodesSelfTest
    {
        const string MobileId = "0a1b2c3d-0000-4000-8000-000000000001";
        const string PlainId = "0a1b2c3d-0000-4000-8000-000000000002";
        const string OtherDelayId = "0a1b2c3d-0000-4000-8000-000000000003";

        const string Fixture = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\r\n"
            + "<Process id=\"9f000000-0000-4000-8000-000000000000\" name=\"示例流程\" version=\"\">\r\r\n"
            + "  <Variables><Variable name=\"KeySet\" /></Variables>\r\r\n"
            + "  <LocalComponents><LocalComponent id=\"9f000000-0000-4000-8000-0000000000aa\" name=\"TimeTaskMAAudit\" /></LocalComponents>\r\r\n"
            + "  <Sequence>\r\r\n"
            + "    <Activity id=\"9f000000-0000-4000-8000-000000000010\" name=\"开始节点\" priority=\"3\" initial=\"false\">\r\r\n"
            + "      <Notify><Performer id=\"员工[示例]\" name=\"员工[示例]\" /></Notify>\r\r\n"
            + "    </Activity>\r\r\n"
            + "    <Activity id=\"" + MobileId + "\" name=\"示例审批甲\" priority=\"3\">\r\r\n"
            + "      <Performer id=\"员工[示例甲]\" name=\"员工[示例甲]\" />\r\r\n"
            + "      <Delays><Delay id=\"9f000000-0000-4000-8000-000000000020\" name=\"移动审批\" type=\"1\">\r\r\n"
            + "        <Limit><Relative day=\"0\" hour=\"0\" minute=\"0\" /></Limit>\r\r\n"
            + "        <InvokeComponent id=\"9f000000-0000-4000-8000-000000000021\" name=\"\" component=\"TimeTaskMAAudit\" />\r\r\n"
            + "      </Delay></Delays>\r\r\n"
            + "    </Activity>\r\r\n"
            + "    <Activity id=\"" + PlainId + "\" name=\" 示例审批乙 \" priority=\"3\"><Performer id=\"员工[示例乙]\" /></Activity>\r\r\n"
            + "    <Activity id=\"" + OtherDelayId + "\" name=\"示例审批丙\">\r\r\n"
            + "      <Delays><Delay id=\"9f000000-0000-4000-8000-000000000030\" name=\"超时提醒\" type=\"1\" /></Delays>\r\r\n"
            + "    </Activity>\r\r\n"
            + "    <Finish id=\"9f000000-0000-4000-8000-000000000099\" name=\"结束节点\" />\r\r\n"
            + "  </Sequence>\r\r\n"
            + "</Process>";

        public static void Run()
        {
            CheckParse();
            CheckBroken();
            CheckFill();
            CheckDefinition();
            CheckLookup();
            CheckRefused();
        }

        static void CheckRefused()
        {
            BridgeException plugged = WfProxy.Refused("disagree", "更新审核标志失败！");
            Expect("refused disagree plugin", plugged.Status == 409 && plugged.Code == "u8_rejected"
                && plugged.Message == "更新审核标志失败！" && plugged.Hint == WfProxy.PluginDisagreeHint);
            Expect("refused disagree other", string.IsNullOrEmpty(WfProxy.Refused("disagree", "没有权限").Hint));
            BridgeException otherLang = WfProxy.Refused("disagree", "Failed to update audit flag");
            Expect("refused other lang keeps status", otherLang.Status == 409 && otherLang.Code == "u8_rejected"
                && otherLang.Message == "Failed to update audit flag" && string.IsNullOrEmpty(otherLang.Hint));
            Expect("refused text one line", WfProxy.Lines("甲！&#xD;&#xA;甲！\r\n 乙 &#xA;") == "甲！；乙");
            Expect("refused approve same text", string.IsNullOrEmpty(WfProxy.Refused("approve", "更新审核标志失败！").Hint));
        }

        static void CheckParse()
        {
            Dictionary<string, WfNode> map = WfNodeXml.Parse(Fixture);
            Expect("wf nodes count", map.Count == 4);
            WfNode mobile = Node(map, "{" + MobileId.ToUpperInvariant() + "}");
            Expect("wf node mobile name", mobile != null && mobile.Name == "示例审批甲");
            Expect("wf node mobile flag", mobile != null && mobile.Mobile);
            WfNode plain = Node(map, PlainId);
            Expect("wf node plain name", plain != null && plain.Name == "示例审批乙");
            Expect("wf node plain flag", plain != null && !plain.Mobile);
            WfNode other = Node(map, OtherDelayId);
            Expect("wf node other delay", other != null && !other.Mobile);
            Expect("wf node finish not activity", Node(map, "9f000000-0000-4000-8000-000000000099") == null);
            Expect("wf node unknown", Node(map, "9f000000-0000-4000-8000-0000000000ff") == null);
        }

        static void CheckBroken()
        {
            Expect("wf nodes null", WfNodeXml.Parse(null).Count == 0);
            Expect("wf nodes blank", WfNodeXml.Parse(" \r\n").Count == 0);
            Expect("wf nodes broken", WfNodeXml.Parse("<Process><Activity id=\"x\"").Count == 0);
            Expect("wf node key", WfNodeXml.Key(" {AB-CD} ") == "ab-cd");
            string dtd = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\r\n"
                + "<!DOCTYPE Process [<!ENTITY a \"示例\"><!ENTITY b \"&a;&a;&a;&a;\">]>\r\r\n"
                + "<Process><Activity id=\"" + PlainId + "\" name=\"&b;\" /></Process>";
            Expect("wf nodes dtd rejected", WfNodeXml.Parse(dtd).Count == 0);
        }

        // 取定义出错（这里是没有连接）时按没找到处理，不抛。
        static void CheckDefinition()
        {
            Dictionary<string, WfNode> map = WfNodes.Definition(null, "", "9f000000-0000-4000-8000-000000000000", 1);
            Expect("wf definition no conn", map != null && map.Count == 0);
            map = WfNodes.Definition(null, "", "9f000000-0000-4000-8000-000000000000", WfNodes.NoVersion);
            Expect("wf definition no conn no version", map != null && map.Count == 0);
        }

        // 实例没有版本时仍按 PDID 找当前发布的定义；没有 PDID 不找。
        static void CheckLookup()
        {
            List<int> asked = new List<int>();
            WfNodeLookup lookup = new WfNodeLookup(delegate(string pdid, int version)
            {
                asked.Add(version);
                return WfNodeXml.Parse(Fixture);
            });
            Dictionary<string, object> item = new Dictionary<string, object>();
            lookup.Apply(item, Row("9f000000-0000-4000-8000-000000000000", "", MobileId));
            Expect("wf lookup no version asked", asked.Count == 1 && asked[0] == WfNodes.NoVersion);
            Expect("wf lookup no version name", (item["node_name"] as string) == "示例审批甲");
            lookup.Apply(item, Row("9f000000-0000-4000-8000-000000000000", "7", PlainId));
            Expect("wf lookup version asked", asked.Count == 2 && asked[1] == 7);
            lookup.Apply(item, Row("", "7", PlainId));
            Expect("wf lookup no pdid", asked.Count == 2 && item["node_name"] == null);
        }

        static Dictionary<string, object> Row(string pdid, string version, string activity)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["pdid"] = pdid;
            row["wf_version"] = version;
            row["activity_id"] = "{" + activity.ToUpperInvariant() + "}";
            return row;
        }

        static void CheckFill()
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            WfNodes.Fill(item, null);
            Expect("wf fill missing name", item.ContainsKey("node_name") && item["node_name"] == null);
            Expect("wf fill missing mobile", item["mobile"] is bool && !(bool)item["mobile"]);
            WfNode node = new WfNode();
            node.Name = "示例审批甲";
            node.Mobile = true;
            WfNodes.Fill(item, node);
            Expect("wf fill name", (item["node_name"] as string) == "示例审批甲");
            Expect("wf fill mobile", item["mobile"] is bool && (bool)item["mobile"]);
        }

        static WfNode Node(Dictionary<string, WfNode> map, string id)
        {
            WfNode node;
            return map.TryGetValue(WfNodeXml.Key(id), out node) ? node : null;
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
