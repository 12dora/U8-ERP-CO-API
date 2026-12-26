using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>每个账套的写入上限，0 表示不限。</summary>
    public sealed class PolicyLimits
    {
        public decimal PerMinute { get; set; }
        public decimal PerDay { get; set; }
        public decimal Lines { get; set; }
        public decimal Amount { get; set; }
    }

    /// <summary>允许写入的一个时段。Days 为 1（星期一）到 7（星期日）。</summary>
    public sealed class PolicyWindow
    {
        public string Days { get; set; }
        public string Start { get; set; }
        public string End { get; set; }
    }

    /// <summary>一个账套现在生效的写入规则。</summary>
    public sealed class PolicyAccount
    {
        public PolicyAccount()
        {
            Allow = new List<Grant>();
            Limits = new PolicyLimits();
            AllowOperators = new string[0];
            DenyOperators = new string[0];
        }

        public string Account { get; set; }
        public bool ReadOnly { get; set; }

        /// <summary>只读账套另有例外放行的写入。</summary>
        public bool ReadOnlyExceptions { get; set; }

        public bool Frozen { get; set; }
        public List<Grant> Allow { get; private set; }
        public PolicyLimits Limits { get; set; }
        public string[] AllowOperators { get; set; }
        public string[] DenyOperators { get; set; }

        /// <summary>今天已写入的次数；没有记录时为 null。</summary>
        public int? UsedToday { get; set; }
    }

    /// <summary>放行的一种单据的一项操作，* 表示全部。</summary>
    public struct Grant
    {
        public const string Any = "*";
        public readonly string Type;
        public readonly string Op;

        public Grant(string type, string op)
        {
            Type = type;
            Op = op;
        }
    }

    /// <summary>代码及其中文名称。</summary>
    public sealed class Named
    {
        public Named(string code, string label)
        {
            Code = code;
            Label = label;
        }

        public string Code { get; private set; }
        public string Label { get; private set; }
    }

    public enum PolicyState
    {
        Off,
        On,
        Invalid
    }

    /// <summary>写入规则的现状，来自 --write-policy show。</summary>
    public sealed class PolicyView
    {
        public PolicyView()
        {
            FrozenAccounts = new string[0];
            Windows = new List<PolicyWindow>();
            DenyDates = new string[0];
            Accounts = new List<PolicyAccount>();
            Types = new List<Named>();
            TypeOps = new Dictionary<string, string[]>();
            Ops = new List<Named>();
        }

        public PolicyState State { get; set; }
        public string Error { get; set; }

        /// <summary>规则文件的原文；没有启用或文件缺失时为 null。</summary>
        public string Document { get; set; }

        /// <summary>显示的这一版规则文件的 SHA-256，没有文件为 none；保存时交给脚本核对。</summary>
        public string Revision { get; set; }

        /// <summary>规则文件里有本工具不能原样写回的数字，只能查看。</summary>
        public bool ReadOnly { get; set; }

        public bool HasPrevious { get; set; }
        public bool FrozenAll { get; set; }
        public string[] FrozenAccounts { get; set; }
        public string FreezeReason { get; set; }
        public List<PolicyWindow> Windows { get; private set; }
        public string[] DenyDates { get; set; }

        /// <summary>此刻在允许写入的时段内。</summary>
        public bool WindowOpen { get; set; }

        /// <summary>没有单独设置的账套允许全部写入。</summary>
        public bool UnlistedAllow { get; set; }

        public List<PolicyAccount> Accounts { get; private set; }
        public List<Named> Types { get; private set; }

        /// <summary>每种单据可以放行的操作。</summary>
        public Dictionary<string, string[]> TypeOps { get; private set; }
        public List<Named> Ops { get; private set; }

        public bool Paused
        {
            get { return FrozenAll || FrozenAccounts.Length > 0; }
        }
    }

    /// <summary>新旧规则的一处不同。Widens 为真表示比原来放得多，要逐项确认。</summary>
    public sealed class PolicyChange
    {
        public PolicyChange(string id, bool widens, string text)
        {
            Id = id;
            Widens = widens;
            Text = text;
        }

        public string Id { get; private set; }
        public bool Widens { get; private set; }
        public string Text { get; private set; }
    }

    public interface IPolicyCommands
    {
        PolicyView Show();

        /// <summary>上一版规则的原文。</summary>
        string Previous();

        /// <summary>新规则与现有规则的不同；内容不合规则时报错。</summary>
        IList<PolicyChange> Check(string document);

        /// <summary>revision 为核对时看到的那一版；现有规则已不是这一版时报错，不保存。</summary>
        void Save(string document, string revision, IList<string> confirmed);
        void Undo(string revision, IList<string> confirmed);

        /// <summary>accounts 为 null 时暂停全部账套。</summary>
        void Pause(IList<string> accounts, string reason);

        void Resume();
    }
}
