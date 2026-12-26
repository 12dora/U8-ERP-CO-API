using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>改动系统的脚本执行成功后的结果：涉及哪些服务，有哪些提醒。更换密钥、恢复配置和改事件推送设置共用。</summary>
    public class ScriptResult
    {
        static readonly Dictionary<string, ServiceKind> Known = new Dictionary<string, ServiceKind>
        {
            { "bridge", ServiceKind.Bridge }, { "api", ServiceKind.Api }, { "events", ServiceKind.Events }
        };

        readonly List<string> _services = new List<string>();
        readonly string[] _warnings;

        // set-events.ps1 的 changed 是改了的设置，不是服务；restore-config.ps1 用 restored。
        public ScriptResult(JsonMap map)
        {
            foreach (string name in map.List("changed") ?? map.List("restored") ?? new string[0])
            {
                ServiceKind kind;
                if (Known.TryGetValue(name, out kind))
                {
                    _services.Add(Texts.Service(kind));
                }
            }
            _warnings = map.List("warnings") ?? new string[0];
        }

        public bool HasWarnings
        {
            get { return _warnings.Length > 0; }
        }

        /// <summary>done 是完整的句子，后面接上涉及的服务和脚本的提醒。</summary>
        public string Message(string done)
        {
            string services = _services.Count == 0 ? "" : "涉及：" + string.Join(Texts.Separator, _services.ToArray()) + "。";
            return done + services + string.Concat(Array.ConvertAll(_warnings, delegate(string x) { return x.TrimEnd('。') + "。"; }));
        }
    }
}
