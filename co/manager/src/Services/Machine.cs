using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using Microsoft.Win32;

namespace U8CoManager
{
    /// <summary>本机的安装清单、系统组件和地址。只读注册表。</summary>
    public sealed class MachineSource : IBackendSource
    {
        const string ServicesKey = "SYSTEM\\CurrentControlSet\\Services";
        const string FrameworkKey = "SOFTWARE\\Microsoft\\NET Framework Setup\\NDP\\v4\\Full";
        const int Framework48 = 528040;

        public IList<Installation> Find()
        {
            InstallationList list = new InstallationList();
            using (RegistryKey services = Registry.LocalMachine.OpenSubKey(ServicesKey))
            {
                foreach (string name in services.GetSubKeyNames())
                {
                    using (RegistryKey service = services.OpenSubKey(name))
                    {
                        string path = service == null ? null : service.GetValue("ImagePath") as string;
                        if (path != null)
                        {
                            list.Add(name, path);
                        }
                    }
                }
            }
            return list.Pair();
        }

        public MissingComponent Missing()
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(FrameworkKey))
            {
                object release = key == null ? null : key.GetValue("Release");
                return release is int && (int)release >= Framework48
                    ? null
                    : new MissingComponent { Name = ".NET Framework 4.8", Url = "https://dotnet.microsoft.com/download/dotnet-framework/net48" };
            }
        }

        public Backend Open(Installation place)
        {
            BridgeCommands bridge = new BridgeCommands(place);
            ApiCommands api = new ApiCommands(place);
            EventsCommands events = new EventsCommands(place);
            ServiceControl services = new ServiceControl(place, bridge, api, events);
            AccountNames names = new AccountNames(delegate
            {
                if (place.HasBridge)
                {
                    return AccountNames.Parse(bridge.Accounts());
                }
                return place.HasApi ? AccountNames.Parse(api.Accounts()) : null;
            });
            return new Backend
            {
                Installation = place, Bridge = bridge, Keys = api, Api = api, Oidc = new OidcCommands(api),
                Services = services, Access = new AccessCommands(place, bridge, api),
                Policy = new PolicyCommands(place, api), Usage = new UsageCommands(place, api, services), Maintenance = new MaintenanceCommands(place),
                Database = new DatabaseCommands(place), AppServer = new AppServerCommands(place),
                Caller = new ApiCaller(), Events = events, AccountNames = names
            };
        }
    }

    public static class Machine
    {
        /// <summary>本机的全部地址，含回环地址。</summary>
        public static ICollection<string> Addresses()
        {
            HashSet<string> found = new HashSet<string> { "127.0.0.1", "::1" };
            try
            {
                foreach (IPAddress address in Dns.GetHostAddresses(Dns.GetHostName()))
                {
                    found.Add(address.ToString());
                }
            }
            catch (SocketException)
            {
            }
            return found;
        }

        /// <summary>其他计算机访问本机用的 IPv4 地址；没有时用计算机名。</summary>
        public static string Address()
        {
            try
            {
                foreach (IPAddress address in Dns.GetHostAddresses(Dns.GetHostName()))
                {
                    if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                    {
                        return address.ToString();
                    }
                }
            }
            catch (SocketException)
            {
            }
            return Environment.MachineName;
        }
    }
}
