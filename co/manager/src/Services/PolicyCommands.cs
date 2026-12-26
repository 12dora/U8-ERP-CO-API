using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8CoManager
{
    /// <summary>写入规则：查看和比较用服务程序的命令，保存用 set-policy.ps1（两个服务一起改，失败时放回）。</summary>
    public sealed class PolicyCommands : IPolicyCommands
    {
        const string Script = "api\\windows\\set-policy.ps1";
        const string NoResult = "没有读取到写入规则。";

        // 与服务读规则文件的上限相同，按文件的原始字节算。
        const int LongestFile = 1024 * 1024;
        readonly Installation _place;
        readonly ApiCommands _api;

        public PolicyCommands(Installation place, ApiCommands api)
        {
            _place = place;
            _api = api;
        }

        // 两个服务都装了时，以 U8 连接服务的规则为准显示。
        JsonMap Call(string action, string input)
        {
            return _place.HasBridge ? Bridge(action, input) : Api(action, input);
        }

        JsonMap Api(string action, string input)
        {
            return _api.Call(new string[] { "policy", action, "--json" }, input);
        }

        JsonMap Bridge(string action, string input)
        {
            return CommandRunner.Json(_place.BridgeExe, new string[] { "--write-policy", action, "--root", _place.BridgeRoot, "--json" }, input,
                CommandRunner.ShortSeconds, NoResult);
        }

        // 桥的说明在最外层，API 命令的在 error 里。
        static JsonMap Good(JsonMap map)
        {
            if (!map.Flag("ok"))
            {
                JsonMap error = map.Map("error") ?? map;
                throw new ToolException(error.Text("message") ?? NoResult, error.Text("code"));
            }
            return map;
        }

        public PolicyView Show()
        {
            PolicyView view = PolicyJson.View(Good(Call("show", null)));
            if (_place.HasBridge && _place.HasApi && !string.IsNullOrEmpty(view.Revision))
            {
                // 两边都按查看时的版本核对；API 服务一侧没有给出版本时只核对桥。
                string other = Good(Api("show", null)).Text("revision");
                view.Revision = string.IsNullOrEmpty(other) ? view.Revision : view.Revision + "," + other;
            }
            return view;
        }

        public string Previous()
        {
            string file = Good(Call("show", null)).Text("file") + ".prev";
            try
            {
                if (new FileInfo(file).Length > LongestFile)
                {
                    throw new ToolException("上一版写入规则超过 1 MiB，不能使用。");
                }
                return File.ReadAllText(file, Encoding.UTF8);
            }
            catch (IOException)
            {
                throw new ToolException("没有读取到上一版写入规则。");
            }
        }

        // 两边现有的规则可能不同（例如手工改过一边），保存时两边的放宽都要确认。
        public IList<PolicyChange> Check(string document)
        {
            List<PolicyChange> changes = PolicyJson.Changes(Good(_place.HasBridge ? Bridge("check", document) : CheckApi(document)));
            if (_place.HasBridge && _place.HasApi)
            {
                PolicyJson.Merge(changes, PolicyJson.Changes(Good(CheckApi(document))));
            }
            return changes;
        }

        // 没有启用而目录里留有旧规则文件时，启用会和它比较（与 set-policy.ps1 相同），放宽项要在这里先列出。
        JsonMap CheckApi(string document)
        {
            JsonMap shown = Good(Api("show", null));
            if (shown.Text("state") != "off")
            {
                return Api("check", document);
            }
            string file = shown.Text("file");
            file = string.IsNullOrEmpty(file) ? Path.Combine(_place.ApiRoot, "config", "write-policy.json") : file;
            return _api.Call(new string[] { "policy", "check", "--file", file, "--json" }, document);
        }

        void Set(string input, string revision, IList<string> confirmed, params string[] action)
        {
            Scripts.Run(Script, Arguments.SetPolicy(_place, action, revision, confirmed), input);
        }

        public void Save(string document, string revision, IList<string> confirmed)
        {
            Set(document, revision, confirmed, "-Policy", "-");
        }

        public void Undo(string revision, IList<string> confirmed)
        {
            Set(null, revision, confirmed, "-Undo");
        }

        public void Pause(IList<string> accounts, string reason)
        {
            List<string> action = new List<string> { "-Freeze", accounts == null ? "all" : string.Join(",", accounts) };
            if (!string.IsNullOrEmpty(reason))
            {
                action.AddRange(new string[] { "-Reason", reason });
            }
            Set(null, null, new string[0], action.ToArray());
        }

        public void Resume()
        {
            Set(null, null, new string[0], "-Unfreeze");
        }
    }
}
