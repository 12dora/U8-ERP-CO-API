using System;
using System.Collections.Generic;
using System.IO;

namespace U8CoManager
{
    /// <summary>从服务清单找出本机的安装，并把同组的服务配成一套，纯函数。</summary>
    public sealed class InstallationList
    {
        const string BridgeFile = "u8co-bridge.exe";
        const string ApiFile = "u8co-api-service.exe";
        const string EventsFile = "u8co-events-service.exe";
        const string DefaultName = "u8co";
        const string ApiSuffix = "-api";
        const string EventsSuffix = "-events";

        readonly List<Installation> _bridges = new List<Installation>();
        readonly List<Installation> _apis = new List<Installation>();
        readonly List<Installation> _events = new List<Installation>();

        /// <summary>服务命令行没有 --root 时 u8co-bridge.exe 使用的运行目录。</summary>
        public static string DefaultBridgeRoot()
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            return Path.Combine(string.IsNullOrEmpty(data) ? "C:\\ProgramData" : data, "U8Co\\u8co");
        }

        public void Add(string service, string imagePath)
        {
            string[] args = CommandLine.Split(imagePath);
            if (args.Length == 0)
            {
                return;
            }
            string root = CommandLine.Option(args, "--root");
            if (IsFile(args[0], BridgeFile))
            {
                // 只有命令行里确实没有 --root 时用缺省运行目录；写了开关却没有值的服务不能管理。
                root = CommandLine.Has(args, "--root") ? root : DefaultBridgeRoot();
                if (root != null)
                {
                    _bridges.Add(new Installation { Name = service, BridgeService = service, BridgeExe = args[0], BridgeRoot = root });
                }
            }
            else if (root != null && IsFile(args[0], ApiFile))
            {
                _apis.Add(new Installation { Name = service, ApiService = service, ApiExe = args[0], ApiRoot = root });
            }
            else if (root != null && IsFile(args[0], EventsFile))
            {
                _events.Add(new Installation { Name = service, EventsService = service, EventsExe = args[0], EventsRoot = root });
            }
        }

        static bool IsFile(string path, string name)
        {
            return path.EndsWith("\\" + name, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>三种服务先按名称「安装名」「安装名-api」「安装名-events」配对；之后没有 API 服务的连接服务和没有同名服务的 API 服务各只剩一个时，也配成一套。事件推送服务只按名称加入，否则自成一套。默认名称排在最前。</summary>
        public List<Installation> Pair()
        {
            List<Installation> alone = new List<Installation>(_apis);
            List<Installation> single = new List<Installation>();
            foreach (Installation bridge in _bridges)
            {
                Installation api = alone.Find(delegate(Installation x) { return Same(x.ApiService, bridge.BridgeService + ApiSuffix); });
                if (api == null)
                {
                    single.Add(bridge);
                }
                else
                {
                    Join(bridge, api);
                    alone.Remove(api);
                }
            }
            List<Installation> all = new List<Installation>(_bridges);
            all.AddRange(alone);
            PairEvents(all);
            alone.RemoveAll(delegate(Installation x) { return x.HasEvents; });
            if (single.Count == 1 && alone.Count == 1)
            {
                Join(single[0], alone[0]);
                all.Remove(alone[0]);
            }
            all.Sort(delegate(Installation a, Installation b)
            {
                int first = Rank(a).CompareTo(Rank(b));
                return first != 0 ? first : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return all;
        }

        void PairEvents(List<Installation> all)
        {
            foreach (Installation events in _events)
            {
                Installation place = all.Find(delegate(Installation x) { return Belongs(x, events.EventsService); });
                if (place == null)
                {
                    all.Add(events);
                    continue;
                }
                place.EventsService = events.EventsService;
                place.EventsExe = events.EventsExe;
                place.EventsRoot = events.EventsRoot;
            }
        }

        // 名称为「安装名-events」；安装名是连接服务的名称，没有连接服务时 API 服务的名称为「安装名-api」。
        static bool Belongs(Installation place, string events)
        {
            if (!events.EndsWith(EventsSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string name = events.Substring(0, events.Length - EventsSuffix.Length);
            return place.HasBridge ? Same(place.BridgeService, name) : Same(place.ApiService, name + ApiSuffix);
        }

        static void Join(Installation bridge, Installation api)
        {
            bridge.ApiService = api.ApiService;
            bridge.ApiExe = api.ApiExe;
            bridge.ApiRoot = api.ApiRoot;
        }

        static int Rank(Installation item)
        {
            return Same(item.Name, DefaultName) || Same(item.Name, DefaultName + ApiSuffix) || Same(item.Name, DefaultName + EventsSuffix) ? 0 : 1;
        }

        static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
