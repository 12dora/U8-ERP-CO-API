using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 健康检查的产品版本字段 release：有版本号才出现，协议版本 version 不变。
    internal static class ReleaseSelfTest
    {
        public static void Run()
        {
            True("release omitted", AppInfo.ReleaseFragment("") == "" && AppInfo.ReleaseFragment(null) == "");
            True("release field", AppInfo.ReleaseFragment("1.2.3") == ",\"release\":\"1.2.3\"");
            Dictionary<string, object> health =
                new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(StaWorker.HealthJson());
            True("health version", Convert.ToString(health["version"]) == AppInfo.Version);
            True("health release", health.ContainsKey("release") == (AppInfo.Release.Length > 0));
        }

        static void True(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("release " + name);
            }
        }
    }
}
