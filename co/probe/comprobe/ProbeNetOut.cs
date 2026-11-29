using System;
using System.Collections;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace U8Co
{
    // net.* 结果的 JSON：标量原样；DataTable → columns / count / 前 max 行；DataSet 逐表；列表、字典 → count + 前 max 项；
    // 其他对象 → 类型名 + 公共属性和字段（只展开一层，最多 60 个；嵌套列表给 count 和第一项的一层展开，嵌套对象只给类型名）。
    // 口令、连接串类的字符串（值和字典的键）按 ProbeSecret 一律换成 ***。
    internal sealed class NetOut
    {
        const int MaxMembers = 60;
        const int MaxText = 4000;
        const int MaxCount = 100000;
        readonly int _max;

        public NetOut(int max)
        {
            _max = max;
        }

        public string Value(object value)
        {
            string json;
            if (Scalar(value, out json))
            {
                return json;
            }
            DataSet set = value as DataSet;
            if (set != null)
            {
                return Set(set);
            }
            DataTable table = value as DataTable;
            if (table != null)
            {
                return Table(table);
            }
            return Item(value, 0);
        }

        // 列表或字典的一项、或顶层的其他对象：depth 0 展开一层，depth 1 只展开标量成员。
        string Item(object value, int depth)
        {
            string json;
            if (Scalar(value, out json))
            {
                return json;
            }
            IDictionary map = value as IDictionary;
            if (map != null)
            {
                return depth == 0 ? Map(map) : Count(value, -1);
            }
            DataTable table = value as DataTable;
            if (table != null)
            {
                return Count(value, table.Rows.Count);
            }
            IEnumerable seq = value as IEnumerable;
            if (seq != null)
            {
                return depth == 0 ? Seq(seq, value) : Count(value, -1);
            }
            return Flat(value, depth);
        }

        bool Scalar(object value, out string json)
        {
            json = null;
            if (value == null || value is DBNull)
            {
                json = "null";
            }
            else if (value is bool)
            {
                json = (bool)value ? "true" : "false";
            }
            else if (value is string)
            {
                json = Text((string)value);
            }
            else if (IsNumber(value))
            {
                json = Number(value);
            }
            else if (value is DateTime)
            {
                json = Line.Quote(((DateTime)value).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            }
            else
            {
                json = Other(value);
            }
            return json != null;
        }

        static string Other(object value)
        {
            if (value is Enum || value is char || value is Guid || value is TimeSpan || value is DateTimeOffset)
            {
                return Line.Quote(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
            Type type = value as Type;
            if (type != null)
            {
                return Line.Quote(type.FullName ?? type.Name);
            }
            if (Marshal.IsComObject(value))
            {
                return "{\"com\":true}";
            }
            if (ProbeGuard.IsOpaque(value))
            {
                return "{\"type\":" + Line.Quote(ProbeNetList.Display(value.GetType())) + ",\"opaque\":true}";
            }
            return null;
        }

        string Text(string text)
        {
            if (ProbeSecret.IsSecret(text))
            {
                return "\"***\"";
            }
            return Line.Quote(ProbeOut.Cut(text, MaxText));
        }

        // 字典的键：带密句柄不调 ToString，只给类型名；其余按字符串规则擦除。
        string Key(object key)
        {
            if (ProbeGuard.IsOpaque(key))
            {
                return Line.Quote("<opaque:" + ProbeGuard.Display(key) + ">");
            }
            return Text(Convert.ToString(key, CultureInfo.InvariantCulture));
        }

        static bool IsNumber(object value)
        {
            TypeCode code = value == null ? TypeCode.Empty : Type.GetTypeCode(value.GetType());
            return code >= TypeCode.SByte && code <= TypeCode.Decimal;
        }

        static string Number(object value)
        {
            if (value is double || value is float)
            {
                double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    return Line.Quote(Nums.Invariant(value));
                }
                return d.ToString("R", CultureInfo.InvariantCulture);
            }
            return Nums.Invariant(value);
        }

        string Set(DataSet set)
        {
            StringBuilder buf = new StringBuilder();
            buf.Append("{\"type\":\"DataSet\",\"tables\":[");
            for (int i = 0; i < set.Tables.Count; i++)
            {
                buf.Append(i > 0 ? "," : "").Append(Table(set.Tables[i]));
            }
            buf.Append("]}");
            return buf.ToString();
        }

        string Table(DataTable table)
        {
            StringBuilder buf = new StringBuilder();
            buf.Append("{\"type\":\"DataTable\",\"table\":").Append(Line.Quote(table.TableName));
            buf.Append(",\"columns\":[");
            for (int c = 0; c < table.Columns.Count; c++)
            {
                buf.Append(c > 0 ? "," : "").Append(Line.Quote(table.Columns[c].ColumnName));
            }
            buf.Append("],\"count\":").Append(table.Rows.Count.ToString(CultureInfo.InvariantCulture));
            buf.Append(",\"rows\":[");
            int rows = Math.Min(_max, table.Rows.Count);
            for (int r = 0; r < rows; r++)
            {
                buf.Append(r > 0 ? "," : "").Append(Row(table, table.Rows[r]));
            }
            buf.Append("]}");
            return buf.ToString();
        }

        string Row(DataTable table, DataRow row)
        {
            StringBuilder buf = new StringBuilder();
            buf.Append('{');
            for (int c = 0; c < table.Columns.Count; c++)
            {
                buf.Append(c > 0 ? "," : "").Append(Line.Quote(table.Columns[c].ColumnName)).Append(':');
                buf.Append(Cell(row[c]));
            }
            buf.Append('}');
            return buf.ToString();
        }

        string Cell(object value)
        {
            string json;
            if (Scalar(value, out json))
            {
                return json;
            }
            return Line.Quote(value.GetType().Name);
        }

        string Seq(IEnumerable seq, object owner)
        {
            StringBuilder items = new StringBuilder();
            int count = 0;
            foreach (object item in seq)
            {
                if (count < _max)
                {
                    items.Append(count > 0 ? "," : "").Append(Item(item, 1));
                }
                count++;
                if (count >= MaxCount)
                {
                    break;
                }
            }
            return "{\"type\":" + Line.Quote(TypeName(owner)) + ",\"count\":" + count.ToString(CultureInfo.InvariantCulture)
                + ",\"items\":[" + items.ToString() + "]}";
        }

        string Map(IDictionary map)
        {
            StringBuilder items = new StringBuilder();
            int count = 0;
            foreach (DictionaryEntry entry in map)
            {
                if (count >= _max)
                {
                    break;
                }
                items.Append(count > 0 ? "," : "").Append(Key(entry.Key));
                bool hidden = entry.Key is string && ProbeGuard.Secretish((string)entry.Key);
                items.Append(':').Append(hidden ? "\"***\"" : Item(entry.Value, 1));
                count++;
            }
            return "{\"type\":" + Line.Quote(TypeName(map)) + ",\"count\":" + map.Count.ToString(CultureInfo.InvariantCulture)
                + ",\"items\":{" + items.ToString() + "}}";
        }

        // 嵌套的列表 / 字典 / 表：只给类型名和行数或项数（数不出就不给）。
        static string Count(object value, int known)
        {
            int count = known;
            ICollection coll = value as ICollection;
            if (count < 0 && coll != null)
            {
                count = coll.Count;
            }
            string head = "{\"type\":" + Line.Quote(TypeName(value));
            return count < 0 ? head + "}" : head + ",\"count\":" + count.ToString(CultureInfo.InvariantCulture) + "}";
        }

        string Flat(object value, int depth)
        {
            StringBuilder buf = new StringBuilder();
            int count = 0;
            Type type = value.GetType();
            foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (count >= MaxMembers || prop.GetIndexParameters().Length > 0 || prop.GetGetMethod() == null)
                {
                    continue;
                }
                AppendMember(buf, count++, prop.Name, ReadProp(prop, value), depth);
            }
            foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (count >= MaxMembers)
                {
                    break;
                }
                AppendMember(buf, count++, field.Name, ReadField(field, value), depth);
            }
            return "{\"type\":" + Line.Quote(TypeName(value)) + ",\"members\":{" + buf.ToString() + "}}";
        }

        void AppendMember(StringBuilder buf, int index, string name, object value, int depth)
        {
            buf.Append(index > 0 ? "," : "").Append(Line.Quote(name)).Append(':');
            Failed failed = value as Failed;
            if (failed != null)
            {
                buf.Append("{\"error\":").Append(Text(failed.Message)).Append('}');
                return;
            }
            buf.Append(Nested(value, depth));
        }

        // 成员的值：标量原样；depth 0 时列表给 count 和第一项（只含标量成员），其余只给类型名。
        string Nested(object value, int depth)
        {
            string json;
            if (Scalar(value, out json))
            {
                return json;
            }
            IEnumerable seq = value as IEnumerable;
            if (depth == 0 && seq != null && !(value is IDictionary))
            {
                return First(seq, value);
            }
            DataTable table = value as DataTable;
            if (table != null || seq != null)
            {
                return Count(value, table != null ? table.Rows.Count : -1);
            }
            return "{\"type\":" + Line.Quote(TypeName(value)) + "}";
        }

        string First(IEnumerable seq, object owner)
        {
            int count = 0;
            string first = null;
            foreach (object item in seq)
            {
                if (count == 0)
                {
                    first = Item(item, 1);
                }
                count++;
                if (count >= MaxCount)
                {
                    break;
                }
            }
            string head = "{\"type\":" + Line.Quote(TypeName(owner)) + ",\"count\":" + count.ToString(CultureInfo.InvariantCulture);
            return first == null ? head + "}" : head + ",\"first\":" + first + "}";
        }

        static object ReadProp(PropertyInfo prop, object owner)
        {
            try
            {
                return prop.GetValue(owner, null);
            }
            catch (Exception ex)
            {
                return new Failed(Inner(ex));
            }
        }

        static object ReadField(FieldInfo field, object owner)
        {
            try
            {
                return field.GetValue(owner);
            }
            catch (Exception ex)
            {
                return new Failed(Inner(ex));
            }
        }

        static string Inner(Exception ex)
        {
            Exception cur = ex;
            while (cur is TargetInvocationException && cur.InnerException != null)
            {
                cur = cur.InnerException;
            }
            return ProbeNetHost.FirstLine(cur.Message);
        }

        static string TypeName(object value)
        {
            return ProbeNetList.Display(value.GetType());
        }

        sealed class Failed
        {
            public readonly string Message;

            public Failed(string message)
            {
                Message = message ?? "";
            }
        }
    }
}
