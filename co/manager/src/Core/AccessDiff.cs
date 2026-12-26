using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>访问设置改动前后的比较：确认对话框的逐条说明，以及由只读改为可读写的账套。</summary>
    public static class AccessDiff
    {
        /// <summary>写入前检查功能权限的三个取值，与下拉框的顺序一致。</summary>
        public static readonly string[] PermissionModes = new string[] { "off", "log", "enforce" };
        static readonly string[] PermissionNames = new string[] { "不检查", "只记录", "缺权限时拒绝" };

        public static string[] Describe(AccessSettings before, AccessSettings after)
        {
            return Describe(before, after, null);
        }

        public static string[] Describe(AccessSettings before, AccessSettings after, AccountNames names)
        {
            List<string> lines = new List<string>();
            if (before == null)
            {
                return lines.ToArray();
            }
            Accounts(before, after, names, lines);
            if (before.Network != after.Network)
            {
                lines.Add(after.Network ? "API 服务允许其他计算机访问" : "API 服务仅允许本机访问");
            }
            Clients(before.ApiClients, after.ApiClients, "API 服务", lines);
            Clients(before.BridgeClients, after.BridgeClients, "U8 连接服务", lines);
            if (before.WritePermission != after.WritePermission)
            {
                lines.Add("操作员的 U8 功能权限由" + Permission(before.WritePermission) + "改为" + Permission(after.WritePermission));
            }
            return lines.ToArray();
        }

        /// <summary>原来只读、改后可读写的账套。命令要求逐个写明。</summary>
        public static string[] MadeWritable(AccessSettings before, AccessSettings after)
        {
            Dictionary<string, bool> old = Modes(before);
            List<string> found = new List<string>();
            foreach (AccountAccess item in after.Accounts)
            {
                bool was;
                if (!item.ReadOnly && old.TryGetValue(item.Account, out was) && was)
                {
                    found.Add(item.Account);
                }
            }
            return found.ToArray();
        }

        static Dictionary<string, bool> Modes(AccessSettings settings)
        {
            Dictionary<string, bool> modes = new Dictionary<string, bool>();
            foreach (AccountAccess item in settings.Accounts)
            {
                modes[item.Account] = item.ReadOnly;
            }
            return modes;
        }

        static void Accounts(AccessSettings before, AccessSettings after, AccountNames names, List<string> lines)
        {
            Dictionary<string, bool> old = Modes(before);
            foreach (AccountAccess item in after.Accounts)
            {
                string label = Label(names, item.Account);
                bool was;
                if (!old.TryGetValue(item.Account, out was))
                {
                    lines.Add("开放账套 " + label + "（" + Mode(item.ReadOnly) + "）");
                }
                else if (was != item.ReadOnly)
                {
                    lines.Add("账套 " + label + " 由" + Mode(was) + "改为" + Mode(item.ReadOnly));
                }
                old.Remove(item.Account);
            }
            foreach (AccountAccess item in before.Accounts)
            {
                if (old.ContainsKey(item.Account))
                {
                    lines.Add("不再开放账套 " + Label(names, item.Account));
                }
            }
        }

        static string Label(AccountNames names, string account)
        {
            return names == null ? account : names.Label(account);
        }

        static string Permission(string mode)
        {
            return "「" + PermissionNames[Math.Max(0, Array.IndexOf(PermissionModes, mode))] + "」";
        }

        static string Mode(bool readOnly)
        {
            return readOnly ? "只读" : "可读写";
        }

        static void Clients(List<string> before, List<string> after, string service, List<string> lines)
        {
            foreach (string client in after)
            {
                if (!before.Contains(client))
                {
                    lines.Add("允许 " + client + " 访问 " + service);
                }
            }
            foreach (string client in before)
            {
                if (!after.Contains(client))
                {
                    lines.Add("不再允许 " + client + " 访问 " + service);
                }
            }
        }
    }
}
