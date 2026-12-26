using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Win32;

namespace U8Co
{
    // patches 节：HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall 的 64 位与 32 位（WOW6432Node）两个视图里
    // 有显示名的全部条目，键是 <视图>|<注册表子键>，值是 {name, publisher, version, installed}（InstallDate 原样）。
    // 只比较匹配 compatPatchVendors 的（Relevant），所以改这个配置不影响清单和基线。只读注册表，不记安装路径。
    internal static class CompatPatches
    {
        const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        // 任何一处读不出就抛出：兼容性自检的整节按出错处理，少读的条目不会被当成已删除。
        public static SortedDictionary<string, object> Read()
        {
            return Read(null);
        }

        // 给了 unreadable 时，读不出的视图或条目记进去，其余照常读。
        public static SortedDictionary<string, object> Read(List<string> unreadable)
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            Each(new string[] { "64", "32" }, delegate(string label)
            {
                ReadView(label == "64" ? RegistryView.Registry64 : RegistryView.Registry32, label, items, unreadable);
            }, unreadable);
            return items;
        }

        // 逐项单独读取。unreadable 为 null 时异常照常抛出。
        internal static void Each(string[] names, Action<string> read, List<string> unreadable)
        {
            foreach (string name in names)
            {
                try
                {
                    read(name);
                }
                catch (Exception)
                {
                    if (unreadable == null)
                    {
                        throw;
                    }
                    unreadable.Add(name);
                }
            }
        }

        static void ReadView(RegistryView view, string label, SortedDictionary<string, object> items, List<string> unreadable)
        {
            using (RegistryKey hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (RegistryKey root = hive.OpenSubKey(Key, false))
            {
                string[] names = root == null ? new string[0] : root.GetSubKeyNames();
                Each(names, delegate(string name) { ReadEntry(root, name, label, items); }, unreadable);
            }
        }

        static void ReadEntry(RegistryKey root, string name, string label, SortedDictionary<string, object> items)
        {
            using (RegistryKey k = root.OpenSubKey(name, false))
            {
                if (k != null && Value(k, "DisplayName").Length > 0)
                {
                    items[label + "|" + name] = Row(Value(k, "DisplayName"), Value(k, "Publisher"),
                        Value(k, "DisplayVersion"), Value(k, "InstallDate"));
                }
            }
        }

        static string Value(RegistryKey k, string name)
        {
            object raw = k.GetValue(name);
            return raw == null ? "" : Convert.ToString(raw, CultureInfo.InvariantCulture).Trim();
        }

        internal static Dictionary<string, object> Row(string name, string publisher, string version, string installed)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["name"] = name;
            row["publisher"] = publisher;
            row["version"] = version;
            row["installed"] = installed;
            return row;
        }

        // 发行者或显示名含其中一个厂商关键字（不区分大小写）。
        internal static bool Relevant(string[] vendors, object row)
        {
            string text = Text(row, "publisher") + "\n" + Text(row, "name");
            return Array.Exists(vendors, delegate(string vendor)
            {
                return text.IndexOf(vendor, StringComparison.OrdinalIgnoreCase) >= 0;
            });
        }

        // 条目的一个字段；不是对象或没有这个字段为空串。
        internal static string Text(object row, string field)
        {
            Dictionary<string, object> facts = row as Dictionary<string, object>;
            object value;
            return facts != null && facts.TryGetValue(field, out value) ? value as string ?? "" : "";
        }
    }
}
