using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>事件推送服务的一个账套。</summary>
    public sealed class EventAccount
    {
        public string Account { get; set; }

        /// <summary>读取 U8 用的操作员；操作员文件读不出来时为 null。</summary>
        public string Operator { get; set; }
    }

    /// <summary>事件推送服务的设置，只用于显示。</summary>
    public sealed class EventSettings
    {
        public EventSettings()
        {
            Accounts = new List<EventAccount>();
        }

        /// <summary>用 HTTP 推送；为假时由手工配置的 Redis 等方式发布，推送地址和签名密钥都用不到。</summary>
        public bool Http { get; set; }

        public string Url { get; set; }
        public List<EventAccount> Accounts { get; private set; }

        /// <summary>配置文件和签名密钥的指纹：任何一处改动后都不同，测试结果只对同一份设置有效。</summary>
        public string Revision { get; set; }
    }

    /// <summary>排在最前、还没有发出的事件。</summary>
    public sealed class EventHead
    {
        public string Account { get; set; }
        public string Type { get; set; }

        /// <summary>单据编号；没有为 null。</summary>
        public string Code { get; set; }
        public string Id { get; set; }
        public string Kind { get; set; }

        /// <summary>服务发现这次变化的时间。</summary>
        public DateTime? Since { get; set; }
    }

    /// <summary>一条读取错误；同一账套、同一原因的各种类型合成一条。</summary>
    public sealed class EventError
    {
        public string Account { get; set; }
        public string Types { get; set; }

        /// <summary>全部类型，鼠标停留时显示。</summary>
        public string AllTypes { get; set; }
        public string Text { get; set; }
        public string Time { get; set; }
    }

    /// <summary>服务状态：--health 或 status 命令的结果。</summary>
    public sealed class EventReport
    {
        public EventReport()
        {
            Errors = new List<EventError>();
            LastRead = new Dictionary<string, DateTime>();
        }

        /// <summary>没有读到状态的原因；读到时为 null。</summary>
        public string Failure { get; set; }

        /// <summary>服务在运行而状态地址没有给出状态的原因；没有问题为 null。</summary>
        public string LiveFailure { get; set; }

        /// <summary>服务在运行而内容取自状态库时，读取的时间；取自服务本身时为 null。</summary>
        public DateTime? Stored { get; set; }

        public long Waiting { get; set; }

        /// <summary>服务没有给出时为 null。</summary>
        public EventHead Head { get; set; }

        /// <summary>最前面的事件连续发送失败的原因（服务的原文）；没有失败为 null。</summary>
        public string PushError { get; set; }

        /// <summary>服务报告的问题，不含发送失败。</summary>
        public bool HasProblems { get; set; }

        public List<EventError> Errors { get; private set; }

        /// <summary>每个账套最近一次成功读取的时间；没有读过的账套不在里面。</summary>
        public Dictionary<string, DateTime> LastRead { get; private set; }
    }

    /// <summary>增加账套或更改密码时填写的内容。</summary>
    public sealed class EventLogin
    {
        public string Account { get; set; }
        public string Operator { get; set; }
        public string Password { get; set; }

        /// <summary>不填时不写：新账套按当年登录，已有账套保持原值。</summary>
        public string Year { get; set; }
    }

    /// <summary>改动设置的结果。</summary>
    public sealed class EventChange : ScriptResult
    {
        public EventChange(JsonMap map)
            : base(map)
        {
            Restarted = map.Flag("restarted");
        }

        /// <summary>改动前服务在运行，已经重新启动。</summary>
        public bool Restarted { get; private set; }
    }

    public interface IEventsCommands
    {
        EventSettings Settings();

        /// <summary>读不出来时原因写在 Failure 里。</summary>
        EventReport Report(bool running);

        /// <summary>发一个测试事件。送达时为 null，没有送达时为原因；不能确定是否送达时抛出 ToolException。</summary>
        string Test();

        string Secret();

        /// <summary>生成新的签名密钥，用 Secret 查看。</summary>
        EventChange NewSecret();
        EventChange SaveUrl(string url);
        EventChange SaveAccount(EventLogin login);
        EventChange RemoveAccount(string account);
        string LogFolder();
    }
}
