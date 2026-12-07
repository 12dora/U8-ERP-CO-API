using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace U8Co
{
    // --dump-meta：把 meta 路由的静态、与账套无关的部分（BridgeMeta.Schema，同一个构建函数，不另建表）
    // 加上 test_only_sites（WriteClassSelfTest.TestOnlySites）输出成确定的 JSON，供文档生成器使用。
    // 不登录 U8、不建 COM、不连库、不读 config.json 和运行目录；features、只读账套这些运行时部分不在其中。
    // 档案字段表读 U8 安装目录的 RsXml（--u8-home）；读不到时该档案 tags 为 null、顶层 complete 为 false，退出码仍是 0。
    internal static class MetaDump
    {
        const string RoutePrefix = "/u8co/v1/";

        // 入口。outFile 为 null 写标准输出；否则写文件（UTF-8 无 BOM、LF）。
        internal static int RunCli(string outFile)
        {
            try
            {
                SortedDictionary<string, object> doc = Build();
                byte[] bytes = new UTF8Encoding(false).GetBytes(Render(doc));
                Emit(outFile, bytes);
                if (!(bool)doc["complete"])
                {
                    Console.Error.WriteLine("提示：U8 EAI 字段表（RsXml）没读到，档案的 tags / writable 为空；用 --u8-home 指向 U8 安装目录可补全。");
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("--dump-meta 失败：" + ex.Message);
                return 1;
            }
        }

        static void Emit(string outFile, byte[] bytes)
        {
            if (outFile != null)
            {
                File.WriteAllBytes(outFile, bytes);
                return;
            }
            using (Stream stdout = Console.OpenStandardOutput())
            {
                stdout.Write(bytes, 0, bytes.Length);
                stdout.Flush();
            }
        }

        // meta 路由的静态部分（含 revision）+ test_only_sites。复制一份再加，不动 BridgeMeta 缓存的那份。
        internal static SortedDictionary<string, object> Build()
        {
            string revision;
            SortedDictionary<string, object> schema = BridgeMeta.Schema(out revision);
            SortedDictionary<string, object> doc = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> pair in schema)
            {
                doc[pair.Key] = pair.Value;
            }
            doc["revision"] = revision;
            doc["test_only_sites"] = TestOnlySites();
            return doc;
        }

        // 第二级写入（默认关闭）的调用点：route 去掉 /u8co/v1/ 前缀，按登记表顺序。
        static List<object> TestOnlySites()
        {
            List<object> list = new List<object>();
            foreach (string[] site in WriteClassSelfTest.TestOnlySites)
            {
                SortedDictionary<string, object> row = new SortedDictionary<string, object>(StringComparer.Ordinal);
                row["route"] = site[0].StartsWith(RoutePrefix, StringComparison.Ordinal) ? site[0].Substring(RoutePrefix.Length) : site[0];
                row["kind"] = site[1];
                row["text"] = site[2];
                list.Add(row);
            }
            return list;
        }

        // 规范 JSON：键按序数排序、数组保持原序、缩进 1 个空格、LF 换行、末尾一个换行。
        internal static string Render(object value)
        {
            StringBuilder sb = new StringBuilder();
            Write(sb, value, 0);
            sb.Append('\n');
            return sb.ToString();
        }

        static void Write(StringBuilder sb, object value, int depth)
        {
            if (value == null)
            {
                sb.Append("null");
            }
            else if (value is string)
            {
                Quote(sb, (string)value);
            }
            else if (value is bool)
            {
                sb.Append((bool)value ? "true" : "false");
            }
            else if (value is IDictionary)
            {
                WriteMap(sb, (IDictionary)value, depth);
            }
            else if (value is IEnumerable)
            {
                WriteList(sb, (IEnumerable)value, depth);
            }
            else if (IsNumber(value))
            {
                sb.Append(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
            }
            else
            {
                Quote(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
            }
        }

        // 只有整数、decimal 和有限浮点数写成 JSON 数字；其他（日期、枚举、NaN 等）一律写成字符串。
        static bool IsNumber(object value)
        {
            if (value is int || value is long || value is short || value is byte || value is decimal)
            {
                return true;
            }
            if (value is double)
            {
                return !double.IsNaN((double)value) && !double.IsInfinity((double)value);
            }
            return false;
        }

        static void WriteMap(StringBuilder sb, IDictionary map, int depth)
        {
            List<string> keys = new List<string>();
            foreach (DictionaryEntry entry in map)
            {
                keys.Add(entry.Key.ToString());
            }
            keys.Sort(StringComparer.Ordinal);
            if (keys.Count == 0)
            {
                sb.Append("{}");
                return;
            }
            sb.Append("{\n");
            for (int i = 0; i < keys.Count; i++)
            {
                Indent(sb, depth + 1);
                Quote(sb, keys[i]);
                sb.Append(": ");
                Write(sb, map[keys[i]], depth + 1);
                sb.Append(i + 1 < keys.Count ? ",\n" : "\n");
            }
            Indent(sb, depth);
            sb.Append('}');
        }

        static void WriteList(StringBuilder sb, IEnumerable list, int depth)
        {
            List<object> items = new List<object>();
            foreach (object item in list)
            {
                items.Add(item);
            }
            if (items.Count == 0)
            {
                sb.Append("[]");
                return;
            }
            sb.Append("[\n");
            for (int i = 0; i < items.Count; i++)
            {
                Indent(sb, depth + 1);
                Write(sb, items[i], depth + 1);
                sb.Append(i + 1 < items.Count ? ",\n" : "\n");
            }
            Indent(sb, depth);
            sb.Append(']');
        }

        static void Indent(StringBuilder sb, int depth)
        {
            sb.Append(' ', depth);
        }

        // 只转义必须转义的字符；非 ASCII 原样输出（文件是 UTF-8）。
        static void Quote(StringBuilder sb, string text)
        {
            sb.Append('"');
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
