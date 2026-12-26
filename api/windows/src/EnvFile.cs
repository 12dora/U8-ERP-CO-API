using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace U8Co.ServiceHost
{
    internal sealed class SettingsException : Exception
    {
        // --check-config --json 的 code。
        public readonly string Code;

        public SettingsException(string message) : this(message, CheckProblem.ConfigInvalid)
        {
        }

        public SettingsException(string message, string code) : base(message)
        {
            Code = code;
        }
    }

    // api.env：一行一个「名称=值」，# 开头是注释，值原样使用（不去引号、不转义）。
    // 名称就是 API 服务的环境变量名，另放行代理和证书库几个通用变量。
    internal sealed class EnvFile
    {
        static readonly Regex Own = new Regex(@"^U8CO_[A-Z0-9_]+\z", RegexOptions.CultureInvariant);
        static readonly string[] Common = { "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "SSL_CERT_FILE", "SSL_CERT_DIR" };

        readonly List<string> _lines = new List<string>();
        readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

        public IDictionary<string, string> Values
        {
            get { return _values; }
        }

        public string Get(string name)
        {
            string value;
            return _values.TryGetValue(name, out value) ? value : "";
        }

        public static bool NameAllowed(string name)
        {
            return Own.IsMatch(name) || Array.IndexOf(Common, name) >= 0;
        }

        public static EnvFile Load(string path)
        {
            string text;
            try
            {
                text = File.ReadAllText(path, new UTF8Encoding(false, true));
            }
            catch (DecoderFallbackException)
            {
                throw new SettingsException("配置文件不是 UTF-8：" + path);
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new SettingsException("无法读取配置文件：" + path);
                }
                throw;
            }
            return Parse(text);
        }

        public static EnvFile Parse(string text)
        {
            EnvFile file = new EnvFile();
            string[] lines = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                file.AddLine(lines[i], i + 1);
            }
            file.DropTrailingBlank();
            return file;
        }

        void DropTrailingBlank()
        {
            while (_lines.Count > 0 && _lines[_lines.Count - 1].Trim().Length == 0)
            {
                _lines.RemoveAt(_lines.Count - 1);
            }
        }

        void AddLine(string raw, int number)
        {
            _lines.Add(raw);
            string name = LineName(raw);
            if (name == null)
            {
                return;
            }
            string where = "第 " + number + " 行：";
            if (name.Length == 0)
            {
                throw new SettingsException(where + "应为 名称=值");
            }
            if (_values.ContainsKey(name))
            {
                throw new SettingsException(where + name + " 重复");
            }
            string value = raw.Substring(raw.IndexOf('=') + 1).Trim();
            CheckPair(name, value, where);
            _values.Add(name, value);
        }

        // null：空行或注释；空串：不是「名称=值」。
        static string LineName(string raw)
        {
            string text = raw.Trim();
            if (text.Length == 0 || text[0] == '#')
            {
                return null;
            }
            int cut = text.IndexOf('=');
            return cut <= 0 ? "" : text.Substring(0, cut).Trim();
        }

        static void CheckPair(string name, string value, string where)
        {
            if (!NameAllowed(name))
            {
                throw new SettingsException(where + "无法识别的名称 " + name);
            }
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
            {
                throw new SettingsException(where + name + " 的值不要加引号");
            }
            foreach (char c in value)
            {
                if (char.IsControl(c))
                {
                    throw new SettingsException(where + name + " 的值含控制字符");
                }
            }
        }

        // 改一个值；null 为删除。注释和其他行不动。
        public void Set(string name, string value)
        {
            if (value != null)
            {
                value = value.Trim();
                CheckPair(name, value, "");
            }
            else if (!NameAllowed(name))
            {
                throw new SettingsException("无法识别的名称 " + name);
            }
            int at = _lines.FindIndex(delegate(string line) { return LineName(line) == name; });
            if (value == null)
            {
                if (at >= 0)
                {
                    _lines.RemoveAt(at);
                }
                _values.Remove(name);
                return;
            }
            string text = name + "=" + value;
            if (at >= 0)
            {
                _lines[at] = text;
            }
            else
            {
                _lines.Add(text);
            }
            _values[name] = value;
        }

        // 去掉 HTTPS 证书的各项设置。
        public void RemoveTls()
        {
            foreach (string name in new List<string>(_values.Keys))
            {
                if (name.StartsWith("U8CO_TLS_", StringComparison.Ordinal))
                {
                    Set(name, null);
                }
            }
        }

        public string Text()
        {
            return string.Join("\r\n", _lines.ToArray()) + "\r\n";
        }

        // 先写同目录的临时文件再替换；File.Replace 保留原文件的 ACL。
        public void Save(string path)
        {
            string temp = path + "." + Guid.NewGuid().ToString("n") + ".tmp";
            try
            {
                File.WriteAllText(temp, Text(), new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    File.Replace(temp, path, null);
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
    }
}
