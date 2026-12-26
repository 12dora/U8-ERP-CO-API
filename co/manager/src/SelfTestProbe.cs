using System.Collections.Generic;

namespace U8CoManager
{
    public static partial class SelfTest
    {
        // 主机探测的 U8 版本和签名问题在诊断页上的名称。
        static void ReadsU8Checks()
        {
            List<CheckItem> host = Readers.Host(JsonMap.Parse("{\"checks\":[{\"id\":\"u8_version\",\"state\":\"warn\",\"text\":\"t\"}]}"));
            Same("U8 版本|Warn", host[0].Name + "|" + host[0].Level);
            List<CheckItem> parts = Readers.Components(JsonMap.Parse(
                "{\"summary\":\"mismatch:1\",\"features\":{\"sa\":{\"title\":\"销售单据\",\"status\":\"mismatch\",\"routes\":[\"/x\"]}}}"));
            Same("销售单据", parts[0].Name);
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
