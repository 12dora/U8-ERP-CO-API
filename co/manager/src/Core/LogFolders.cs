using System;

namespace U8CoManager
{
    /// <summary>服务日志所在的文件夹，纯函数。</summary>
    public static class LogFolders
    {
        /// <summary>config.json 的 auditLog（须在运行目录之下），没有写或写在别处时为运行目录的 logs；与 U8 连接服务一致。</summary>
        public static string Bridge(string root, JsonMap config)
        {
            string set = config == null ? null : config.Text("auditLog");
            string under = root.TrimEnd('\\') + "\\";
            return !string.IsNullOrEmpty(set) && set.StartsWith(under, StringComparison.OrdinalIgnoreCase) ? set : under + "logs";
        }

        /// <summary>API 服务和事件推送服务的日志文件夹。</summary>
        public static string Service(string root)
        {
            return root.TrimEnd('\\') + "\\logs";
        }
    }
}
