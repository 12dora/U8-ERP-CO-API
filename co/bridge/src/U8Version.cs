using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 本机 U8 的版本。先看 U8 登录组件的文件版本（主、次版本号即 U8 版本），读不到时看补丁安装记录的名称
    // （CP-U8V18.0-…、KB-U8V18.0-…）；产品安装记录的版本号与 U8 版本无关。只用于提示，不影响安装、启动和写入。
    internal static class U8Version
    {
        // 本项目开发和测试所用的版本。
        public const string Verified = "18.0";
        const string LoginAssembly = @"Framework\UFSoft.U8.Framework.Login.BO.dll";
        // 更小的主版本号是组件自身的版本号，不是 U8 版本。
        const int OldestMajor = 8;
        static readonly Regex PatchName = new Regex("(?:CP|KB)-U8V([0-9]{1,2}\\.[0-9]{1,2})-", RegexOptions.IgnoreCase);

        // U8 登录组件的文件版本；读不到返回 null。
        public static string LoginFileVersion(string u8Home)
        {
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(Path.Combine(u8Home, LoginAssembly));
                return string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}",
                    info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // "18.0"、"16.5"；认不出返回 null。products 是补丁与产品的安装记录（CompatPatches 的条目）。
        public static string Recognize(string loginFileVersion, List<object> products)
        {
            return FromFile(loginFileVersion) ?? FromPatches(products);
        }

        static string FromFile(string text)
        {
            Version version;
            return Version.TryParse(text ?? "", out version) && version.Major >= OldestMajor ? Release(version) : null;
        }

        // 补丁名称里的版本一致时才算数：升级过的机器可能留着旧版本的记录。
        static string FromPatches(List<object> products)
        {
            string found = null;
            foreach (object row in products)
            {
                Match match = PatchName.Match(CompatPatches.Text(row, "name"));
                if (!match.Success)
                {
                    continue;
                }
                string release = Release(Version.Parse(match.Groups[1].Value));
                if (found != null && found != release)
                {
                    return null;
                }
                found = release;
            }
            return found;
        }

        static string Release(Version version)
        {
            return version.Major.ToString(CultureInfo.InvariantCulture) + "." + version.Minor.ToString(CultureInfo.InvariantCulture);
        }
    }
}
