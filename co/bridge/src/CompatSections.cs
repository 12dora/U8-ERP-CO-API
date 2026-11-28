using System;
using System.Collections.Generic;
using System.IO;

namespace U8Co
{
    // 服务器侧的五节清单（不登录、不创建 COM 对象、不写注册表）：
    // signatures：SigCheck 逐行结果，键 <功能>|<ProgID>|<成员>，值是该行状态；
    // components：SigTable 里每个 ProgID 登记的服务器文件，键 ProgID（.NET 组件没有 CodeBase 时为 {unresolved, assembly}）；
    // assemblies：桥从 u8Home 加载的 .NET 程序集与本机 DLL（CompatAssemblies.Declared），键文件名；
    // eai：ArcMap 读的 EAI\XML\RsXml 报文文件（CompatAssemblies.RsFiles），键文件名；
    // patches：Windows「卸载程序」里厂商匹配 compatPatchVendors 的条目（CompatPatches），键显示名。
    internal static class CompatSections
    {
        public const string Signatures = "signatures";
        public const string Components = "components";
        public const string Assemblies = "assemblies";
        public const string Eai = "eai";
        public const string Patches = "patches";
        public static readonly string[] Names = new string[] { Signatures, Components, Assemblies, Eai, Patches };

        // 一节出错只把这一节记成失败（Error），不影响其他节。
        public static CompatScope Guard(string name, Func<SortedDictionary<string, object>> build)
        {
            try
            {
                CompatScope scope = new CompatScope();
                scope.Name = name;
                scope.Items = build();
                scope.CheckedAt = CompatTime.Now();
                return scope;
            }
            catch (Exception ex)
            {
                return CompatScope.Failed(name, "探测出错 " + ex.GetType().Name);
            }
        }

        public static CompatScope FromSignatures(List<SigEntry> entries)
        {
            CompatScope scope = new CompatScope();
            scope.Name = Signatures;
            scope.CheckedAt = CompatTime.Now();
            scope.Items = SignatureItems(entries);
            scope.Absolute = SigReport.Summary(entries) != "ok";
            return scope;
        }

        // 同一功能、ProgID、成员出现两次时（调用方式不同），第二个起在键后加 |<调用方式>，仍重复再加序号。
        internal static SortedDictionary<string, object> SignatureItems(List<SigEntry> entries)
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            for (int i = 0; i < entries.Count; i++)
            {
                SigNeed need = entries[i].Need;
                string key = need.Feature + "|" + need.ProgId + "|" + need.Member;
                if (items.ContainsKey(key))
                {
                    key = key + "|" + need.Invoke;
                }
                string unique = key;
                for (int n = 2; items.ContainsKey(unique); n++)
                {
                    unique = key + "#" + n;
                }
                items[unique] = entries[i].Status;
            }
            return items;
        }

        public static SortedDictionary<string, object> ComponentItems()
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            SigNeed[] table = SigTable.Build();
            for (int i = 0; i < table.Length; i++)
            {
                string progId = table[i].ProgId;
                if (!items.ContainsKey(progId))
                {
                    items[progId] = Component(progId);
                }
            }
            return items;
        }

        // 单个 ProgID 出错只记这一项 {error: 异常类型名}。
        static Dictionary<string, object> Component(string progId)
        {
            try
            {
                return ComponentFacts(SigReg.Lookup(progId));
            }
            catch (Exception ex)
            {
                Dictionary<string, object> err = new Dictionary<string, object>();
                err["error"] = ex.GetType().Name;
                return err;
            }
        }

        static Dictionary<string, object> ComponentFacts(SigComp comp)
        {
            if (comp.Missing != null)
            {
                return CompatFacts.Missing(comp.Missing);
            }
            if (!comp.Managed)
            {
                return CompatFacts.OfBinary(ServerFile(comp.Server));
            }
            Dictionary<string, object> value = comp.CodeBase.Length > 0
                ? CompatFacts.OfBinary(comp.CodeBase) : Unresolved("登记里没有 CodeBase，按程序集名加载，文件不能确定");
            value["assembly"] = comp.AssemblyName;
            return value;
        }

        // 认不出是哪个文件：明确记一项 {unresolved: 原因}，而不是空值。
        internal static Dictionary<string, object> Unresolved(string reason)
        {
            Dictionary<string, object> value = new Dictionary<string, object>();
            value["unresolved"] = reason;
            return value;
        }

        // InprocServer32 / LocalServer32 的值 → 文件路径：展开环境变量；只有文件名的按系统目录找；LocalServer32 去掉命令行参数。
        internal static string ServerFile(string server)
        {
            string path = Environment.ExpandEnvironmentVariables(server ?? "").Trim();
            if (!File.Exists(path))
            {
                int cut = ArgStart(path);
                if (cut > 0)
                {
                    path = path.Substring(0, cut).Trim().Trim('"');
                }
            }
            if (path.Length > 0 && !Path.IsPathRooted(path))
            {
                path = Path.Combine(Environment.SystemDirectory, path);
            }
            return path;
        }

        static int ArgStart(string path)
        {
            int slash = path.IndexOf(" /", StringComparison.Ordinal);
            int dash = path.IndexOf(" -", StringComparison.Ordinal);
            if (slash < 0)
            {
                return dash;
            }
            return dash < 0 ? slash : Math.Min(slash, dash);
        }
    }
}
