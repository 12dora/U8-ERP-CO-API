using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8CoManager
{
    /// <summary>各页共用的显示文字和文本换算，纯函数。</summary>
    public static class Texts
    {
        public const string RestartEffect = "重新启动期间调用会失败。正在执行的调用最多等待约一分钟，超时的长时间写入可能被中断。";

        public const string Product = "U8 接口管理工具";
        public const string Separator = "、";

        static readonly char[] Splitters = new char[] { ',', '，', ';', '；', '、', ' ', '\t', '\r', '\n' };

        public static string Service(ServiceKind kind)
        {
            switch (kind)
            {
                case ServiceKind.Bridge:
                    return "U8 连接服务";
                case ServiceKind.Events:
                    return "事件推送服务";
                default:
                    return "API 服务";
            }
        }

        public static string CheckLevel(Level level)
        {
            switch (level)
            {
                case Level.Good:
                    return "正常";
                case Level.Warn:
                    return "注意";
                case Level.Bad:
                    return "异常";
                default:
                    return "未检查";
            }
        }

        public static Level Worst(IEnumerable<CheckItem> items)
        {
            Level worst = Level.Neutral;
            foreach (CheckItem item in items)
            {
                if (item.Level > worst)
                {
                    worst = item.Level;
                }
            }
            return worst;
        }

        /// <summary>检查结果的一句话：几项异常、几项注意，或全部正常。</summary>
        public static string Summary(ICollection<CheckItem> items)
        {
            int bad = 0;
            int warn = 0;
            foreach (CheckItem item in items)
            {
                bad += item.Level == Level.Bad ? 1 : 0;
                warn += item.Level == Level.Warn ? 1 : 0;
            }
            if (bad + warn == 0)
            {
                return "共 " + items.Count + " 项，全部正常";
            }
            List<string> parts = new List<string>();
            if (bad > 0)
            {
                parts.Add(bad + " 项异常");
            }
            if (warn > 0)
            {
                parts.Add(warn + " 项需要注意");
            }
            return "共 " + items.Count + " 项，" + string.Join("，", parts.ToArray());
        }

        public static string[] Split(string text)
        {
            return (text ?? "").Split(Splitters, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>把用户输入的一列值整理成命令要的逗号分隔形式；没有值返回 null。</summary>
        public static string CommaList(string text)
        {
            string[] parts = Split(text);
            return parts.Length == 0 ? null : string.Join(",", parts);
        }

        public static string Accounts(string[] accounts)
        {
            return accounts == null ? "全部" : string.Join(Separator, accounts);
        }

        public static string Rights(KeyInfo key)
        {
            List<string> parts = new List<string>();
            if (key.Read || key.Write)
            {
                parts.Add(!key.Write ? "只读" : key.Read ? "读写" : "只写");
            }
            if (key.Mgmt)
            {
                parts.Add("经营数据");
            }
            return string.Join(Separator, parts.ToArray());
        }

        public static string KeyState(string state)
        {
            switch (state)
            {
                case "active":
                    return "有效";
                case "disabled":
                    return "已停用";
                case "expired":
                    return "已到期";
                default:
                    return state;
            }
        }

        public static Level KeyLevel(string state)
        {
            return state == "active" ? Level.Good : state == "expired" ? Level.Warn : Level.Neutral;
        }

        public static string Day(DateTime? utc)
        {
            return utc == null ? "长期" : utc.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        public static string Elapsed(int seconds)
        {
            return seconds < 60 ? seconds + " 秒" : (seconds / 60) + " 分 " + (seconds % 60) + " 秒";
        }
    }
}
