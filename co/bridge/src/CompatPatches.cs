using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Win32;

namespace U8Co
{
    // 「卸载程序」里的一条：显示名、版本、安装日期（InstallDate 原样）。不记 GUID 和安装路径。
    internal sealed class CompatPatchRow
    {
        public string Name;
        public string Version;
        public string Installed;
    }

    // patches 节：HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall 的 64 位与 32 位（WOW6432Node）两个视图，
    // 发行者或显示名含 compatPatchVendors 之一（不区分大小写）的条目。只读注册表。
    internal static class CompatPatches
    {
        const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        public static SortedDictionary<string, object> Read(string[] vendors)
        {
            List<CompatPatchRow> rows = new List<CompatPatchRow>();
            ReadView(RegistryView.Registry64, vendors, rows);
            ReadView(RegistryView.Registry32, vendors, rows);
            return Items(rows);
        }

        static void ReadView(RegistryView view, string[] vendors, List<CompatPatchRow> rows)
        {
            using (RegistryKey hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (RegistryKey root = hive.OpenSubKey(Key, false))
            {
                if (root == null)
                {
                    return;
                }
                string[] names = root.GetSubKeyNames();
                for (int i = 0; i < names.Length; i++)
                {
                    CompatPatchRow row = ReadOne(root, names[i], vendors);
                    if (row != null)
                    {
                        rows.Add(row);
                    }
                }
            }
        }

        static CompatPatchRow ReadOne(RegistryKey root, string sub, string[] vendors)
        {
            using (RegistryKey k = root.OpenSubKey(sub, false))
            {
                if (k == null)
                {
                    return null;
                }
                string name = Value(k, "DisplayName");
                if (name.Length == 0 || !Matches(vendors, Value(k, "Publisher"), name))
                {
                    return null;
                }
                CompatPatchRow row = new CompatPatchRow();
                row.Name = name;
                row.Version = Value(k, "DisplayVersion");
                row.Installed = Value(k, "InstallDate");
                return row;
            }
        }

        static string Value(RegistryKey k, string name)
        {
            object raw = k.GetValue(name);
            return raw == null ? "" : Convert.ToString(raw, CultureInfo.InvariantCulture).Trim();
        }

        internal static bool Matches(string[] vendors, string publisher, string name)
        {
            for (int i = 0; i < vendors.Length; i++)
            {
                if ((publisher ?? "").IndexOf(vendors[i], StringComparison.OrdinalIgnoreCase) >= 0
                    || (name ?? "").IndexOf(vendors[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        // 两个视图里完全相同的条目只算一条。键是显示名；同名的多条用 显示名|版本，仍重复再加 |安装日期、序号。
        internal static SortedDictionary<string, object> Items(List<CompatPatchRow> rows)
        {
            List<CompatPatchRow> list = Distinct(rows);
            Dictionary<string, int> names = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
            {
                int n;
                names.TryGetValue(list[i].Name, out n);
                names[list[i].Name] = n + 1;
            }
            SortedDictionary<string, object> items = CompatScope.NewItems();
            for (int i = 0; i < list.Count; i++)
            {
                CompatPatchRow row = list[i];
                string key = names[row.Name] > 1 ? row.Name + "|" + row.Version : row.Name;
                if (items.ContainsKey(key))
                {
                    key = key + "|" + row.Installed;
                }
                string unique = key;
                for (int n = 2; items.ContainsKey(unique); n++)
                {
                    unique = key + "#" + n.ToString(CultureInfo.InvariantCulture);
                }
                Dictionary<string, object> value = new Dictionary<string, object>();
                value["version"] = row.Version;
                value["installed"] = row.Installed;
                items[unique] = value;
            }
            return items;
        }

        static List<CompatPatchRow> Distinct(List<CompatPatchRow> rows)
        {
            List<CompatPatchRow> sorted = new List<CompatPatchRow>(rows);
            sorted.Sort(CompareRows);
            List<CompatPatchRow> list = new List<CompatPatchRow>();
            for (int i = 0; i < sorted.Count; i++)
            {
                if (list.Count == 0 || CompareRows(list[list.Count - 1], sorted[i]) != 0)
                {
                    list.Add(sorted[i]);
                }
            }
            return list;
        }

        static int CompareRows(CompatPatchRow a, CompatPatchRow b)
        {
            int c = string.CompareOrdinal(a.Name, b.Name);
            if (c == 0)
            {
                c = string.CompareOrdinal(a.Version, b.Version);
            }
            return c != 0 ? c : string.CompareOrdinal(a.Installed, b.Installed);
        }
    }
}
