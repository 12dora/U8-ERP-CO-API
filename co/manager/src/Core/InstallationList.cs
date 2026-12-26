using System;
using System.Collections.Generic;
using System.IO;

namespace U8CoManager
{
    /// <summary>从服务清单找出本机的安装，并把同组的两个服务配成一套，纯函数。</summary>
    public sealed class InstallationList
    {
        const string BridgeFile = "u8co-bridge.exe";
        const string ApiFile = "u8co-api-service.exe";
        const string DefaultName = "u8co";
        const string ApiSuffix = "-api";

        readonly List<Installation> _bridges = new List<Installation>();
        readonly List<Installation> _apis = new List<Installation>();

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
        }

        static bool IsFile(string path, string name)
        {
            return path.EndsWith("\\" + name, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>名称为「连接服务名-api」的 API 服务与该连接服务配对；各只剩一个时也配成一套。默认名称排在最前。</summary>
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
                    Join(bridge, api, alone);
                }
            }
            if (single.Count == 1 && alone.Count == 1)
            {
                Join(single[0], alone[0], alone);
            }
            List<Installation> all = new List<Installation>(_bridges);
            all.AddRange(alone);
            all.Sort(delegate(Installation a, Installation b)
            {
                int first = Rank(a).CompareTo(Rank(b));
                return first != 0 ? first : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return all;
        }

        static void Join(Installation bridge, Installation api, List<Installation> alone)
        {
            bridge.ApiService = api.ApiService;
            bridge.ApiExe = api.ApiExe;
            bridge.ApiRoot = api.ApiRoot;
            alone.Remove(api);
        }

        static int Rank(Installation item)
        {
            return Same(item.Name, DefaultName) || Same(item.Name, DefaultName + ApiSuffix) ? 0 : 1;
        }

        static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
