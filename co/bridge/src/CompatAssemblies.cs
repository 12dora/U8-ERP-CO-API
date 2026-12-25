using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8Co
{
    // 桥从 U8 安装目录加载的一个 .NET 程序集或本机 DLL，以及各自的查找目录（相对 u8Home，按顺序取第一个存在的）。
    internal sealed class CompatAsm
    {
        public string File;
        public string[] Dirs;
        // 本机 DLL 同 LicenseUfpa 的加载顺序：先按 LoadLibraryEx 的标准搜索顺序
        // （程序目录、系统目录、Windows 目录、当前目录、PATH），再按 Dirs。
        public bool Native;
    }

    // assemblies 与 eai 两节的清单。程序集名单只在这里登记一份，查找目录与各自的加载点一致；加了新的加载点要在这里加一行。
    internal static class CompatAssemblies
    {
        const string RsDir = @"EAI\XML\RsXml";
        internal static readonly CompatAsm[] Declared = new CompatAsm[]
        {
            // 总账 .NET 组件（GlNet：记账 GlPostNet、凭证整理 GlCompact、总账选项 GlOptions）：每个程序集只在一个子目录里找。
            Asm("UFIDA.U8.GL.Dal", "LZW"),
            Asm("UFIDA.U8.GL.Rules", "LZW"),
            Asm("UFIDA.U8.U8HttpPoolContext", "LServer"),
            Asm("UFSoft.U8.Framework.LoginContext", "Framework"),
            // 汇兑损益、期间损益结转（GlFxDto.Serialize）：凭证 JSON 用 U8 自己的 Newtonsoft.Json。
            Asm("Newtonsoft.Json", "Framework"),
            // 读许可总数（LicenseTotalsCall，在 LicenseDomain 的专用 AppDomain 里）：u8Home\Framework。
            Asm("UFSoft.U8.Framework.Login.BO", "Framework"),
            // 生产订单生单（MoGenU8 经 U8Resolve.FromU8）：按 U8Resolve.SubDirs 的顺序。
            Many(MoGenU8.Dispatcher, U8Resolve.SubDirs),
            Many(MoGenU8.ContextSrv, U8Resolve.SubDirs),
            Many(MoGenU8.DbConn, U8Resolve.SubDirs),
            // 通用报表（UapEngine.Load）：u8Home\UAP。
            Asm("UFIDA.U8.UAP.Services.ReportFilterService", "UAP"),
            // 生产订单修改（MoOrderU8）：合并子件数据集的 DataObjectReBuilder。
            Many(MoOrderU8.Common, U8Resolve.SubDirs),
            Many(MoOrderBe.Be, U8Resolve.SubDirs),
            // 许可租约（LicenseUfpa）：先按短名加载，找不到再试 u8Home、u8Home\U8Framework。
            Native("UFPAClient.dll"),
            Native("UMiscell.dll")
        };

        static CompatAsm Asm(string name, string dir)
        {
            return Many(name, new string[] { dir });
        }

        static CompatAsm Many(string name, string[] dirs)
        {
            CompatAsm a = new CompatAsm();
            a.File = name + ".dll";
            a.Dirs = dirs;
            return a;
        }

        static CompatAsm Native(string file)
        {
            CompatAsm a = new CompatAsm();
            a.File = file;
            a.Dirs = new string[] { "", "U8Framework" };
            a.Native = true;
            return a;
        }

        public static SortedDictionary<string, object> AssemblyItems()
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            for (int i = 0; i < Declared.Length; i++)
            {
                string path = Resolve(Declared[i]);
                items[Declared[i].File] = path == null ? CompatFacts.Missing("找不到文件") : CompatFacts.OfBinary(path);
            }
            return items;
        }

        // 第一个存在的文件的完整路径；都没有返回 null。
        internal static string Resolve(CompatAsm a)
        {
            List<string> dirs = new List<string>();
            // 本地 DLL 只按搜索顺序认定，不看本进程已加载的副本：许可采样会时而加载、时而卸载它，
            // 两种认法指向的文件不同，结果会来回变（误报差异）。
            if (a.Native)
            {
                dirs.AddRange(SystemSearch());
            }
            for (int i = 0; i < a.Dirs.Length; i++)
            {
                dirs.Add(a.Dirs[i].Length == 0 ? Paths.U8Home : Path.Combine(Paths.U8Home, a.Dirs[i]));
            }
            for (int i = 0; i < dirs.Count; i++)
            {
                string path = SafeCombine(dirs[i], a.File);
                if (path != null && File.Exists(path))
                {
                    return path;
                }
            }
            return null;
        }

        static string SafeCombine(string dir, string file)
        {
            try
            {
                return dir.Length == 0 ? null : Path.GetFullPath(Path.Combine(dir, file));
            }
            catch (Exception)
            {
                return null;
            }
        }


        // LoadLibraryEx 按短名查找的标准顺序（安全搜索模式）：程序目录、系统目录、Windows 目录、当前目录、PATH。
        static List<string> SystemSearch()
        {
            List<string> dirs = new List<string>();
            dirs.Add(AppDomain.CurrentDomain.BaseDirectory ?? "");
            dirs.Add(Environment.SystemDirectory ?? "");
            dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? "");
            dirs.Add(Environment.CurrentDirectory ?? "");
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            string[] parts = path.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                dirs.Add(Environment.ExpandEnvironmentVariables(parts[i].Trim().Trim('"')));
            }
            return dirs;
        }

        // ArcMap 会读的 RsXml 文件：档案表（ArcKind.List）里登记的全部 RsFile，去重后按不区分大小写排序。
        internal static List<string> RsFiles()
        {
            List<string> files = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ArcKind kind in ArcKind.List())
            {
                if (!string.IsNullOrEmpty(kind.RsFile) && seen.Add(kind.RsFile))
                {
                    files.Add(kind.RsFile);
                }
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }

        public static SortedDictionary<string, object> EaiItems()
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            string dir = Path.Combine(Paths.U8Home, RsDir);
            List<string> files = RsFiles();
            for (int i = 0; i < files.Count; i++)
            {
                items[files[i]] = CompatFacts.OfPlain(Path.Combine(dir, files[i]));
            }
            return items;
        }
    }
}
