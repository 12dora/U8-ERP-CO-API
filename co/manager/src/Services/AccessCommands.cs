using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace U8CoManager
{
    /// <summary>账套与访问设置：读取用两个程序的命令，保存用 set-access.ps1（同时改两边的配置、防火墙并重启服务）。</summary>
    public sealed class AccessCommands : IAccessCommands
    {
        const string FirewallGroup = "U8Co";

        readonly Installation _place;
        readonly BridgeCommands _bridge;
        readonly ApiCommands _api;

        public AccessCommands(Installation place, BridgeCommands bridge, ApiCommands api)
        {
            _place = place;
            _bridge = bridge;
            _api = api;
        }

        public AccessSettings Read()
        {
            AccessSettings settings = new AccessSettings();
            JsonMap bridge = _place.HasBridge ? _bridge.Access() : null;
            JsonMap api = _place.HasApi ? _api.Settings() : null;
            if (bridge != null)
            {
                Readers.AddAccounts(settings, bridge.List("accounts"), bridge.List("read_only_accounts"));
                settings.BridgeClients.AddRange(bridge.List("clients") ?? new string[0]);
                settings.WritePermission = bridge.Text("write_permission");
            }
            else if (api != null)
            {
                Readers.AddAccounts(settings, Texts.Split(api.Text("U8CO_ACCOUNTS")), Texts.Split(api.Text("U8CO_READONLY_ACCOUNTS")));
            }
            if (api != null)
            {
                settings.Network = !IsLocal(api.Text("U8CO_API_HOST"));
                settings.ApiClients.AddRange(Readers.FirewallClients(FirewallAddresses(_place.ApiService)));
            }
            return settings;
        }

        public static bool IsLocal(string host)
        {
            return host != null && (host.StartsWith("127.", StringComparison.Ordinal) || host == "::1" || host == "localhost");
        }

        // 只读防火墙规则（系统自带的 COM 接口，与系统语言无关）；改规则由脚本做。
        static string FirewallAddresses(string rule)
        {
            Type type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type == null)
            {
                return null;
            }
            dynamic policy = Activator.CreateInstance(type);
            try
            {
                foreach (dynamic item in policy.Rules)
                {
                    if (item.Name == rule && item.Grouping == FirewallGroup)
                    {
                        return item.RemoteAddresses;
                    }
                }
                return null;
            }
            catch (COMException)
            {
                return null;
            }
        }

        public void Save(AccessSettings before, AccessSettings after)
        {
            Scripts.Run("api\\windows\\set-access.ps1", Arguments.SaveAccess(_place, before, after), null);
        }
    }
}
