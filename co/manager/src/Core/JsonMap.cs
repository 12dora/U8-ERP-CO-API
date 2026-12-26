using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace U8CoManager
{
    /// <summary>JSON 对象的只读包装：缺少的键和类型不符的值一律按没有处理。</summary>
    public sealed class JsonMap
    {
        readonly Dictionary<string, object> _map;

        JsonMap(Dictionary<string, object> map)
        {
            _map = map;
        }

        /// <summary>不是 JSON 对象时返回 null。</summary>
        public static JsonMap Parse(string text)
        {
            try
            {
                JavaScriptSerializer reader = new JavaScriptSerializer();
                reader.MaxJsonLength = int.MaxValue;
                return Wrap(reader.DeserializeObject(text));
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>命令输出里最后一行 JSON 对象；没有返回 null。</summary>
        public static JsonMap LastLine(string output)
        {
            string[] lines = (output ?? "").Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i].Trim();
                if (line.Length > 0)
                {
                    return line[0] == '{' ? Parse(line) : null;
                }
            }
            return null;
        }

        static JsonMap Wrap(object value)
        {
            Dictionary<string, object> map = value as Dictionary<string, object>;
            return map == null ? null : new JsonMap(map);
        }

        object Get(string key)
        {
            object value;
            return _map.TryGetValue(key, out value) ? value : null;
        }

        public ICollection<string> Keys
        {
            get { return _map.Keys; }
        }

        public string Text(string key)
        {
            object value = Get(key);
            return value == null || value is IDictionary || value is object[] ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        public bool Flag(string key)
        {
            object value = Get(key);
            return value is bool && (bool)value;
        }

        public JsonMap Map(string key)
        {
            return Wrap(Get(key));
        }

        public List<JsonMap> Maps(string key)
        {
            List<JsonMap> found = new List<JsonMap>();
            foreach (object item in Get(key) as object[] ?? new object[0])
            {
                JsonMap map = Wrap(item);
                if (map != null)
                {
                    found.Add(map);
                }
            }
            return found;
        }

        /// <summary>全部元素都是对象的数组；键不存在、不是数组或含有其他值时返回 null。</summary>
        public List<JsonMap> Objects(string key)
        {
            object[] items = Get(key) as object[];
            List<JsonMap> found = Maps(key);
            return items == null || items.Length != found.Count ? null : found;
        }

        /// <summary>整数；其他类型返回 null。</summary>
        public long? Integer(string key)
        {
            object value = Get(key);
            return value is int || value is long ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : (long?)null;
        }

        /// <summary>字符串数组；值不是数组时返回 null。</summary>
        public string[] List(string key)
        {
            object[] items = Get(key) as object[];
            return items == null ? null : Array.ConvertAll(items, delegate(object x) { return Convert.ToString(x, CultureInfo.InvariantCulture); });
        }

        public DateTime? Time(string key)
        {
            DateTime time;
            return DateTime.TryParse(Text(key), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out time)
                ? time : (DateTime?)null;
        }
    }
}
