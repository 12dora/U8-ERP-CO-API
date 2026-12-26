using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 把 JSON 顶层对象里几个键的值换掉，其余字符（顺序、缩进、别的键、数字写法）原样保留；没有的键追加在最后。
    // 只认标准 JSON（键和字符串用双引号、没有注释），否则抛 FormatException。
    internal sealed class JsonSplice
    {
        sealed class Member
        {
            public string Key;
            public int KeyAt;
            public int From;
            public int To;
        }

        readonly string _text;
        readonly List<Member> _members = new List<Member>();
        int _at;

        JsonSplice(string text)
        {
            _text = text;
        }

        public static string Set(string text, IList<KeyValuePair<string, string>> edits)
        {
            string result = text;
            foreach (KeyValuePair<string, string> edit in edits)
            {
                result = SetOne(result, edit.Key, edit.Value);
            }
            return result;
        }

        static string SetOne(string text, string key, string value)
        {
            JsonSplice scan = new JsonSplice(text);
            int close = scan.ReadObject();
            StringBuilder result = new StringBuilder(text);
            bool found = false;
            // 从后往前换，前面的位置不受影响；重复的键一并换掉（解析器取最后一个）。
            for (int i = scan._members.Count - 1; i >= 0; i--)
            {
                Member m = scan._members[i];
                if (m.Key == key)
                {
                    result.Remove(m.From, m.To - m.From).Insert(m.From, value);
                    found = true;
                }
            }
            if (!found)
            {
                scan.Append(result, close, "\"" + key + "\": " + value);
            }
            return result.ToString();
        }

        // 接在最后一个成员后面，缩进和换行照第一个成员。
        void Append(StringBuilder result, int close, string member)
        {
            if (_members.Count == 0)
            {
                result.Insert(close, member);
                return;
            }
            int first = _members[0].KeyAt;
            int start = first;
            while (start > 0 && char.IsWhiteSpace(_text[start - 1]))
            {
                start--;
            }
            result.Insert(_members[_members.Count - 1].To, "," + _text.Substring(start, first - start) + member);
        }

        // 返回右花括号的位置。
        int ReadObject()
        {
            Expect('{');
            Space();
            while (Peek() != '}')
            {
                Member m = new Member();
                m.KeyAt = _at;
                m.Key = new JavaScriptSerializer().Deserialize<string>(ReadString());
                Expect(':');
                Space();
                m.From = _at;
                SkipValue();
                m.To = _at;
                _members.Add(m);
                Space();
                if (Peek() != '}')
                {
                    Expect(',');
                    Space();
                }
            }
            return _at;
        }

        char Peek()
        {
            if (_at >= _text.Length)
            {
                throw new FormatException("unexpected end");
            }
            return _text[_at];
        }

        void Space()
        {
            while (_at < _text.Length && char.IsWhiteSpace(_text[_at]))
            {
                _at++;
            }
        }

        void Expect(char c)
        {
            Space();
            if (Peek() != c)
            {
                throw new FormatException("expected " + c);
            }
            _at++;
        }

        string ReadString()
        {
            int from = _at;
            if (Peek() != '"')
            {
                throw new FormatException("expected string");
            }
            for (_at++; Peek() != '"'; _at++)
            {
                if (Peek() == '\\')
                {
                    _at++;
                }
            }
            _at++;
            return _text.Substring(from, _at - from);
        }

        void SkipValue()
        {
            int depth = 0;
            do
            {
                Space();
                char c = Peek();
                if (c == '"')
                {
                    ReadString();
                }
                else if (c == '{' || c == '[')
                {
                    depth++;
                    _at++;
                }
                else if (depth > 0 && "}],:".IndexOf(c) >= 0)
                {
                    depth -= c == '}' || c == ']' ? 1 : 0;
                    _at++;
                }
                else
                {
                    SkipLiteral();
                }
            }
            while (depth > 0);
        }

        // 数字、true、false、null。
        void SkipLiteral()
        {
            int from = _at;
            while (_at < _text.Length && (char.IsLetterOrDigit(_text[_at]) || "+-.".IndexOf(_text[_at]) >= 0))
            {
                _at++;
            }
            if (_at == from)
            {
                throw new FormatException("unexpected value");
            }
        }
    }
}
