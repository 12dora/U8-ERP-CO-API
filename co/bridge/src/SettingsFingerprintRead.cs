using System;
using System.Collections.Generic;
using System.Data.SqlClient;

namespace U8Co
{
    // 表分块的单列元信息（来自 sys.columns；已排除计算列和时间戳列）。
    internal sealed class FingerprintColumn
    {
        public string Name;
        public string Type;
        public bool IsIdentity;
    }

    // 在只读连接上读取一个指纹分块：列清单、主键、复制范围、规范有序行与 SHA-256。只跑 SELECT。
    internal static class SettingsFingerprintRead
    {
        const string ColumnMetaSql = "SELECT c.[name], t.[name], c.[is_identity], c.[is_computed] FROM sys.columns c "
            + "JOIN sys.types t ON t.[user_type_id]=c.[system_type_id] WHERE c.[object_id]=OBJECT_ID(@t) ORDER BY c.[column_id]";

        const string PrimaryKeySql = "SELECT c.[name] FROM sys.indexes i "
            + "JOIN sys.index_columns ic ON ic.[object_id]=i.[object_id] AND ic.[index_id]=i.[index_id] "
            + "JOIN sys.columns c ON c.[object_id]=ic.[object_id] AND c.[column_id]=ic.[column_id] "
            + "WHERE i.[object_id]=OBJECT_ID(@t) AND i.[is_primary_key]=1 ORDER BY ic.[key_ordinal]";

        // 每个分块各自读取：失败的分块只带简短中文原因（不含服务器原文），其余分块不受影响。
        public static FingerprintPartData ReadSafe(SqlConnection conn, FingerprintPartSpec spec, int timeoutSeconds)
        {
            try
            {
                return Read(conn, spec, timeoutSeconds);
            }
            catch (SqlException ex)
            {
                return Failed(spec, SettingsFingerprintCodec.ReasonOf(ex.Number), ex.Number);
            }
            catch (Exception)
            {
                return Failed(spec, "读取失败", 0);
            }
        }

        public static FingerprintPartData Read(SqlConnection conn, FingerprintPartSpec spec, int timeoutSeconds)
        {
            FingerprintPartData data = new FingerprintPartData();
            data.Id = spec.Id;
            data.Label = spec.Label;
            if (spec.Table.Length == 0)
            {
                data.Columns = spec.Columns;
                data.Rows = Query(conn, spec.Sql, spec.Columns.Length, timeoutSeconds);
            }
            else
            {
                FillTable(conn, spec, data, timeoutSeconds);
            }
            data.Hash = SettingsFingerprintCodec.ComputeHash(data.Columns, data.Rows);
            return data;
        }

        static FingerprintPartData Failed(FingerprintPartSpec spec, string reason, int number)
        {
            FingerprintPartData data = new FingerprintPartData();
            data.Id = spec.Id;
            data.Label = spec.Label;
            data.Error = reason;
            data.ErrorNumber = number;
            return data;
        }

        static void FillTable(SqlConnection conn, FingerprintPartSpec spec, FingerprintPartData data, int timeout)
        {
            List<FingerprintColumn> all = ReadColumnMeta(conn, spec.Table, timeout);
            if (all.Count == 0)
            {
                throw new InvalidOperationException("表结构不可读");
            }
            List<FingerprintColumn> use = Pick(all, spec.Columns);
            string[] names = Names(use);
            string[] key = ReadKey(conn, spec, names, timeout);
            data.Table = spec.Table;
            data.Columns = names;
            data.Key = key;
            data.Identity = IdentityOf(use);
            data.Scopes = ResolveScopes(conn, spec, names, timeout);
            data.Copyable = spec.Copyable && use.Count == all.Count && AllCopyable(use)
                && (spec.Replace != SettingsFingerprintParts.ReplaceKey || key.Length > 0) && ScopesFilled(data.Scopes);
            data.Replace = data.Copyable ? spec.Replace : "";
            data.Rows = Query(conn, SettingsFingerprintCodec.SelectSql(spec, names, key), names.Length, timeout);
        }

        static List<FingerprintColumn> ReadColumnMeta(SqlConnection conn, string table, int timeout)
        {
            List<FingerprintColumn> list = new List<FingerprintColumn>();
            using (SqlCommand cmd = new SqlCommand(ColumnMetaSql, conn))
            {
                cmd.CommandTimeout = timeout;
                cmd.Parameters.AddWithValue("@t", table);
                using (SqlDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string type = reader.GetString(1);
                        if (reader.GetBoolean(3) || string.Equals(type, "timestamp", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        FingerprintColumn col = new FingerprintColumn();
                        col.Name = reader.GetString(0);
                        col.Type = type;
                        col.IsIdentity = reader.GetBoolean(2);
                        list.Add(col);
                    }
                }
            }
            return list;
        }

        // spec.Columns 为空取全部可读列；否则按名取子集，缺任何一列都算读取失败。
        static List<FingerprintColumn> Pick(List<FingerprintColumn> all, string[] wanted)
        {
            if (wanted == null)
            {
                return all;
            }
            List<FingerprintColumn> use = new List<FingerprintColumn>();
            for (int i = 0; i < wanted.Length; i++)
            {
                FingerprintColumn found = null;
                for (int j = 0; j < all.Count && found == null; j++)
                {
                    found = string.Equals(all[j].Name, wanted[i], StringComparison.OrdinalIgnoreCase) ? all[j] : null;
                }
                if (found == null)
                {
                    throw new InvalidOperationException("列不存在");
                }
                use.Add(found);
            }
            return use;
        }

        static string[] Names(List<FingerprintColumn> cols)
        {
            string[] names = new string[cols.Count];
            for (int i = 0; i < cols.Count; i++)
            {
                names[i] = cols[i].Name;
            }
            return names;
        }

        static string IdentityOf(List<FingerprintColumn> cols)
        {
            for (int i = 0; i < cols.Count; i++)
            {
                if (cols[i].IsIdentity)
                {
                    return cols[i].Name;
                }
            }
            return "";
        }

        static bool AllCopyable(List<FingerprintColumn> cols)
        {
            for (int i = 0; i < cols.Count; i++)
            {
                if (!SettingsFingerprintCodec.CopyableType(cols[i].Type))
                {
                    return false;
                }
            }
            return true;
        }

        static bool ScopesFilled(List<FingerprintScopeValue> scopes)
        {
            for (int i = 0; i < scopes.Count; i++)
            {
                if (scopes[i].Values.Count == 0)
                {
                    return false;
                }
            }
            return true;
        }

        // 主键列（按键序）；没有主键时用分块声明的自然键；键列不全在返回列里则不给键。
        static string[] ReadKey(SqlConnection conn, FingerprintPartSpec spec, string[] columns, int timeout)
        {
            List<string> key = new List<string>();
            using (SqlCommand cmd = new SqlCommand(PrimaryKeySql, conn))
            {
                cmd.CommandTimeout = timeout;
                cmd.Parameters.AddWithValue("@t", spec.Table);
                using (SqlDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        key.Add(reader.GetString(0));
                    }
                }
            }
            if (key.Count == 0 && spec.NaturalKey != null)
            {
                key.AddRange(spec.NaturalKey);
            }
            for (int i = 0; i < key.Count; i++)
            {
                if (!SettingsFingerprintCodec.ContainsIgnoreCase(columns, key[i]))
                {
                    return new string[0];
                }
            }
            return key.ToArray();
        }

        // 范围列用表里 sys.columns 的实际写法（与 columns、key 一致），表里找不到时保留声明值。
        internal static string CanonicalName(string[] columns, string name)
        {
            for (int i = 0; i < columns.Length; i++)
            {
                if (string.Equals(columns[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return columns[i];
                }
            }
            return name;
        }

        static List<FingerprintScopeValue> ResolveScopes(SqlConnection conn, FingerprintPartSpec spec, string[] names, int timeout)
        {
            List<FingerprintScopeValue> list = new List<FingerprintScopeValue>();
            if (spec.Scopes == null)
            {
                return list;
            }
            for (int i = 0; i < spec.Scopes.Length; i++)
            {
                FingerprintScope s = spec.Scopes[i];
                FingerprintScopeValue value = new FingerprintScopeValue();
                value.Column = CanonicalName(names, s.Column);
                if (s.Texts != null)
                {
                    for (int j = 0; j < s.Texts.Length; j++)
                    {
                        value.Values.Add(s.Texts[j]);
                    }
                }
                else
                {
                    value.Values.AddRange(QueryValues(conn, s.ValuesSql, timeout));
                }
                list.Add(value);
            }
            return list;
        }

        static List<object> QueryValues(SqlConnection conn, string sql, int timeout)
        {
            List<object> values = new List<object>();
            using (SqlCommand cmd = new SqlCommand(sql, conn))
            {
                cmd.CommandTimeout = timeout;
                using (SqlDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        values.Add(reader.GetValue(0));
                    }
                }
            }
            values.Sort(delegate(object a, object b) { return Convert.ToInt64(a).CompareTo(Convert.ToInt64(b)); });
            return values;
        }

        static List<string[]> Query(SqlConnection conn, string sql, int cols, int timeout)
        {
            List<string[]> rows = new List<string[]>();
            using (SqlCommand cmd = new SqlCommand(sql, conn))
            {
                cmd.CommandTimeout = timeout;
                using (SqlDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string[] row = new string[cols];
                        for (int i = 0; i < cols; i++)
                        {
                            row[i] = SettingsFingerprintCodec.FormatCell(reader.GetValue(i));
                        }
                        rows.Add(row);
                    }
                }
            }
            return rows;
        }
    }
}
