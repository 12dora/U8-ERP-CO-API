using System;
using System.IO;
using System.Text;

namespace U8Co
{
    // 读内嵌的文本资源（res 下的 .txt / .json）。
    internal static class EmbeddedText
    {
        internal static string Read(string name)
        {
            Stream stream = typeof(EmbeddedText).Assembly.GetManifestResourceStream(name);
            if (stream == null)
            {
                throw new InvalidOperationException("缺少内嵌资源 " + name);
            }
            using (StreamReader reader = new StreamReader(stream, new UTF8Encoding(false), true))
            {
                return reader.ReadToEnd();
            }
        }
    }
}
