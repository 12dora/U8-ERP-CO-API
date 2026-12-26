using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>账套号与账套名称的对照。读取失败时为空，不向界面报错。</summary>
    public sealed class AccountNames
    {
        static readonly Dictionary<string, string> None = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Func<Dictionary<string, string>> _load;
        volatile Dictionary<string, string> _names = None;

        public AccountNames()
            : this((Func<Dictionary<string, string>>)null)
        {
        }

        public AccountNames(IDictionary<string, string> names)
        {
            _names = Copy(names);
        }

        public AccountNames(Func<Dictionary<string, string>> load)
        {
            _load = load;
        }

        /// <summary>按账套号查名称；未知时为 null。</summary>
        public string Name(string acc)
        {
            string code = (acc ?? "").Trim();
            string name;
            return code.Length > 0 && _names.TryGetValue(code, out name) ? name : null;
        }

        /// <summary>「801 示例制造」；名称未知时为「801」。</summary>
        public string Label(string acc)
        {
            string code = (acc ?? "").Trim();
            string name = Name(code);
            return name == null ? code : code + " " + name;
        }

        /// <summary>在后台任务中重新读取；任何失败都置为空，不抛出异常。</summary>
        public void Refresh()
        {
            if (_load == null)
            {
                return;
            }
            try
            {
                _names = Copy(_load());
            }
            catch (Exception)
            {
                _names = None;
            }
        }

        /// <summary>解析命令返回的 JSON；损坏、失败或缺少字段时返回空表。</summary>
        public static AccountNames Read(JsonMap map)
        {
            return new AccountNames(Parse(map));
        }

        public static Dictionary<string, string> Parse(JsonMap map)
        {
            Dictionary<string, string> found = new Dictionary<string, string>(StringComparer.Ordinal);
            if (map == null || !map.Flag("ok"))
            {
                return found;
            }
            foreach (JsonMap item in map.Maps("accounts"))
            {
                string acc = (item.Text("acc") ?? "").Trim();
                string name = (item.Text("name") ?? "").Trim();
                if (acc.Length > 0 && name.Length > 0)
                {
                    found[acc] = name;
                }
            }
            return found;
        }

        static Dictionary<string, string> Copy(IDictionary<string, string> source)
        {
            if (source == null || source.Count == 0)
            {
                return None;
            }
            Dictionary<string, string> copy = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in source)
            {
                string acc = (pair.Key ?? "").Trim();
                string name = (pair.Value ?? "").Trim();
                if (acc.Length > 0 && name.Length > 0)
                {
                    copy[acc] = name;
                }
            }
            return copy.Count == 0 ? None : copy;
        }
    }
}
