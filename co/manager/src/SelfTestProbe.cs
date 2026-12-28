using System.Collections.Generic;

namespace U8CoManager
{
    public static partial class SelfTest
    {
        // 主机探测的 U8 版本和签名问题在诊断页上的名称。
        static void ReadsU8Checks()
        {
            List<CheckItem> host = Readers.Host(JsonMap.Parse(
                "{\"checks\":[{\"id\":\"u8_version\",\"state\":\"warn\",\"text\":\"t\"},{\"id\":\"u8_app_service\",\"state\":\"warn\",\"text\":\"s\"}]}"));
            Same("U8 版本|Warn", host[0].Name + "|" + host[0].Level);
            Same("U8 应用服务|Warn", host[1].Name + "|" + host[1].Level);
            List<CheckItem> parts = Readers.Components(JsonMap.Parse(
                "{\"summary\":\"mismatch:1\",\"features\":{\"sa\":{\"title\":\"销售单据\",\"status\":\"mismatch\",\"routes\":[\"/x\"]}}}"));
            Same("销售单据", parts[0].Name);
        }

        // 兼容报告：读不到的版本号不传。
        static void BuildsCompatReportArguments()
        {
            Same("--compat-report --root D:\\u8co --out C:\\r.json --api-version 0.3.0 --manager-version 0.3.1 --json",
                string.Join(" ", Arguments.CompatReport("D:\\u8co", "C:\\r.json", "0.3.0", "0.3.1")));
            Same("--compat-report --root D:\\u8co --out C:\\r.json --json",
                string.Join(" ", Arguments.CompatReport("D:\\u8co", "C:\\r.json", null, "")));
        }

        // 诊断页的探测按已安装桥的 u8Home。
        static void ProbesConfiguredHome()
        {
            Same("--probe-host --u8-home D:\\U8SOFT --json", string.Join(" ", Arguments.ProbeHost("{\"u8Home\":\"D:\\\\U8SOFT\"}")));
            Same("--probe-host --json", string.Join(" ", Arguments.ProbeHost("{}")));
            Same("--probe-host --json", string.Join(" ", Arguments.ProbeHost("")));
        }
    }
}
