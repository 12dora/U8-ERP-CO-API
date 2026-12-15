using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 分块的复制范围：按某列取值限定的行集（静态文本值，或由一条只读 SQL 解析出的整数值）。
    internal sealed class FingerprintScope
    {
        public string Column;
        public string[] Texts;
        public string ValuesSql;
    }

    // 已解析的复制范围（列 + 实际取值），随明细返回，供测试通道按范围替换。
    internal sealed class FingerprintScopeValue
    {
        public string Column;
        public List<object> Values = new List<object>();
    }

    // 单个指纹分块的静态定义（唯一属主：分块标识、简洁中文标题、读取对象与复制方式）。
    // 表分块（Table 非空）读该表的全部可读列；结构分块（Table 为空）读 Sql 返回的列定义，不可复制。
    internal sealed class FingerprintPartSpec
    {
        public string Id;
        public string Label;
        public string Table;
        public string[] Columns;
        public string Sql;
        public string Where;
        public FingerprintScope[] Scopes;
        public string[] Order;
        public string[] NaturalKey;
        public string Replace;
        public bool Copyable;
    }

    // 单个指纹分块的读取结果。读取失败时 Error 为简短中文原因，其余读取字段为空。
    internal sealed class FingerprintPartData
    {
        public string Id;
        public string Label;
        public string Table = "";
        public string[] Columns;
        public string[] Key = new string[0];
        public string Identity = "";
        public string Replace = "";
        public bool Copyable;
        public List<FingerprintScopeValue> Scopes = new List<FingerprintScopeValue>();
        public List<string[]> Rows;
        public string Hash;
        public string Error;
        public int ErrorNumber;
    }

    // U8 设置指纹的分块清单（读取在 SettingsFingerprintRead，规范化与 SQL 拼装在 SettingsFingerprintCodec）。
    internal static class SettingsFingerprintParts
    {
        public const string ReplaceScope = "scope";
        public const string ReplaceKey = "key";
        public const string ReplaceTable = "table";

        // 桥实际读取的销售 / 应收 / 应付 / 公共精度系统选项（从代码收集的唯一清单）。
        const string AccOptionsWhere =
            "([cSysID]=N'SA' AND [cName] IN (N'bSalePrice',N'bMustSO_ptxs',N'dSaleStartDate',N'dStartDate',"
            + "N'bCredit',N'cCrCheckFunction',N'bCrCheckWhen',N'bUseBanlaceTable'))"
            + " OR ([cSysID]=N'AR' AND [cName] IN (N'bFillbackDigest',N'bYPzKMHB',N'bSPzKMHB',N'iGatherVertStyle',"
            + "N'iHxRule',N'bAPAutoCancelWithHxRule',N'bAR2Cancel',N'dARStartDate',N'BadAgeAnalyseDate',N'PersonAuthCtrl'))"
            + " OR ([cSysID]=N'AP' AND [cName] IN (N'bFillbackDigest',N'bYPzKMHB',N'bSPzKMHB',N'iDealVertStyle',"
            + "N'iHxRule',N'bAPAutoCancelWithHxRule',N'bAP2Cancel',N'dAPStartDate',N'PersonAuthCtrl'))"
            + " OR ([cSysID]=N'AA' AND [cName] IN (N'iStrsQuanDecDgt',N'iNumDecDgt'))";

        static readonly string[] SalesCards = new string[] { "01", "03", "07", "13", "16", "17", "SA31" };

        static readonly string[] FieldExchKeys = new string[]
        {
            "26to17", "copyblue01", "refcontract", "referconsignment", "reffhd06", "refreturnapp", "refsalesdelivery",
            "SA31refsaleout", "oppto16", "oppto17", "mpto17", "imto17", "purtosalevouch"
        };

        static readonly string[] SchemaColumns = new string[]
        {
            "view_name", "column_id", "column_name", "data_type", "max_length", "precision", "scale", "is_nullable"
        };

        static readonly FingerprintPartSpec[] AllSpecs = BuildSpecs();

        public static FingerprintPartSpec[] Specs()
        {
            return AllSpecs;
        }

        public static FingerprintPartSpec Find(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }
            for (int i = 0; i < AllSpecs.Length; i++)
            {
                if (string.Equals(AllSpecs[i].Id, id, StringComparison.Ordinal))
                {
                    return AllSpecs[i];
                }
            }
            return null;
        }

        static FingerprintPartSpec[] BuildSpecs()
        {
            List<FingerprintPartSpec> list = new List<FingerprintPartSpec>();
            list.AddRange(SchemaSpecs());
            list.AddRange(TemplateSpecs());
            list.AddRange(ConfigSpecs());
            list.AddRange(OptionSpecs());
            return list.ToArray();
        }

        static FingerprintPartSpec[] SchemaSpecs()
        {
            return new FingerprintPartSpec[]
            {
                Schema("sales-ref-views", "销售参照视图列", "view_name",
                    "SELECT v.[name], c.[column_id], c.[name], tp.[name], c.[max_length], c.[precision], c.[scale], c.[is_nullable] "
                    + "FROM sys.views v JOIN sys.columns c ON c.[object_id]=v.[object_id] "
                    + "JOIN sys.types tp ON tp.[user_type_id]=c.[user_type_id] "
                    + "WHERE LOWER(v.[name]) IN (N'sale_refsovouch_t',N'sale_refsovouch_b',N'sales_fhd_t',N'sales_fhd_w',"
                    + "N'sale_quotosomain_t',N'sale_quotosomain_b') ORDER BY LOWER(v.[name]), c.[column_id]"),
                Schema("sales-extradefine-cols", "销售扩展自定义列", "table_name",
                    "SELECT t.[name], c.[column_id], c.[name], tp.[name], c.[max_length], c.[precision], c.[scale], c.[is_nullable] "
                    + "FROM sys.tables t JOIN sys.columns c ON c.[object_id]=t.[object_id] "
                    + "JOIN sys.types tp ON tp.[user_type_id]=c.[user_type_id] "
                    + "WHERE LOWER(t.[name]) IN (N'so_somain_extradefine',N'so_sodetails_extradefine',"
                    + "N'dispatchlist_extradefine',N'dispatchlists_extradefine',"
                    + "N'salebillvouch_extradefine',N'salebillvouchs_extradefine') ORDER BY LOWER(t.[name]), c.[column_id]")
            };
        }

        static FingerprintPartSpec[] TemplateSpecs()
        {
            string cardsSql = "SELECT DISTINCT [DEF_ID] FROM [vouchers] WHERE [CardNumber] IN ("
                + SettingsFingerprintCodec.InList(SalesCards) + ")";
            return new FingerprintPartSpec[]
            {
                Keyed(Table("sales-voucher-templates", "销售单据默认模板", "voucheritems_base", ReplaceScope,
                    new string[] { "VT_ID", "CardSection", "FieldName" }), null,
                    new FingerprintScope[] { new FingerprintScope { Column = "VT_ID", ValuesSql = cardsSql } }),
                Keyed(Table("sales-voucher-template-texts", "销售单据模板公式与标题", "voucheritems_lang", ReplaceScope,
                    new string[] { "vt_id", "cardsection", "fieldname" }), null,
                    new FingerprintScope[]
                    {
                        new FingerprintScope { Column = "vt_id", ValuesSql = cardsSql },
                        new FingerprintScope { Column = "localeid", Texts = new string[] { "zh-cn" } }
                    }),
                // 单据卡片的默认模板指向（DEF_ID）：生产切换默认模板时，通道的指向要一起跟着变。
                Keyed(Table("sales-voucher-defaults", "销售单据默认模板指向", "vouchers", ReplaceScope,
                    new string[] { "CardNumber" }), new string[] { "CardNumber" }, TextScope("CardNumber", SalesCards))
            };
        }

        static FingerprintPartSpec[] ConfigSpecs()
        {
            return new FingerprintPartSpec[]
            {
                Keyed(Table("sa-voucher-field-config", "销售字段缺省与参照配置", "sa_voucherfieldconfig", ReplaceScope,
                    new string[] { "cardnumber", "cardsection", "fieldname" }), null, TextScope("cardnumber", SalesCards)),
                Keyed(Table("sa-refer-fill-config", "销售参照回填配置", "SA_ReferFillConfig", ReplaceScope,
                    new string[] { "cardnumber", "cardsection", "fieldname", "refername", "sourcefieldname", "destfieldname" }),
                    null, TextScope("cardnumber", SalesCards)),
                Keyed(Table("sa-voucher-cell-check", "销售单元格联动校验", "SA_VoucherCellCheck", ReplaceScope,
                    new string[] { "cardnum", "fldcardsection", "fieldname", "checkpoint", "checkindex", "desfldname" }),
                    null, TextScope("cardnum", SalesCards)),
                Keyed(Table("sa-field-exch", "销售生单字段对照", "SA_FieldExch", ReplaceScope,
                    new string[] { "ckey", "sourcesection", "sourcefld", "targetsection", "targetfld" }),
                    null, TextScope("ckey", FieldExchKeys))
            };
        }

        static FingerprintPartSpec[] OptionSpecs()
        {
            FingerprintPartSpec options = Keyed(Table("acc-options", "账套系统选项", "AccInformation", ReplaceKey,
                new string[] { "cSysID", "cName" }), new string[] { "cSysID", "cName" }, null);
            options.Where = AccOptionsWhere;
            FingerprintPartSpec agreement = Keyed(Table("aa-agreement", "收付款协议", "AA_Agreement", ReplaceTable,
                new string[] { "cCode" }), new string[] { "cCode" }, null);
            // 开户银行只取编码与停用标志（不外传账号等信息），因此只入指纹，不可复制。
            FingerprintPartSpec bank = Keyed(Table("bank", "本单位开户银行", "Bank", "",
                new string[] { "cBCode" }), new string[] { "cBCode" }, null);
            bank.Columns = new string[] { "cBCode", "bBFlag" };
            bank.Copyable = false;
            return new FingerprintPartSpec[] { options, agreement, bank };
        }

        static FingerprintScope[] TextScope(string column, string[] values)
        {
            return new FingerprintScope[] { new FingerprintScope { Column = column, Texts = values } };
        }

        static FingerprintPartSpec Schema(string id, string label, string firstColumn, string sql)
        {
            FingerprintPartSpec spec = new FingerprintPartSpec();
            spec.Id = id;
            spec.Label = label;
            spec.Table = "";
            spec.Columns = (string[])SchemaColumns.Clone();
            spec.Columns[0] = firstColumn;
            spec.Sql = sql;
            spec.Replace = "";
            spec.Copyable = false;
            return spec;
        }

        static FingerprintPartSpec Table(string id, string label, string table, string replace, string[] order)
        {
            FingerprintPartSpec spec = new FingerprintPartSpec();
            spec.Id = id;
            spec.Label = label;
            spec.Table = table;
            spec.Order = order;
            spec.Replace = replace;
            spec.Copyable = replace.Length > 0;
            return spec;
        }

        // 没有主键时的自然键与复制范围（均可为 null）。
        static FingerprintPartSpec Keyed(FingerprintPartSpec spec, string[] naturalKey, FingerprintScope[] scopes)
        {
            spec.NaturalKey = naturalKey;
            spec.Scopes = scopes;
            return spec;
        }
    }

    // 指纹规范化与 SQL 拼装的纯函数（--selftest 直接覆盖，不连库）。
    internal static class SettingsFingerprintCodec
    {
        static readonly HashSet<string> CopyTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bigint", "int", "smallint", "tinyint", "bit", "decimal", "numeric", "money", "smallmoney", "float", "real",
            "char", "varchar", "nchar", "nvarchar", "text", "ntext", "date", "datetime", "datetime2", "smalldatetime",
            "uniqueidentifier"
        };

        // 标识符加方括号（] 加倍），所有指纹 SQL 的列名、表名一律经此引用，避免保留字（如 checkpoint）出错。
        public static string Q(string name)
        {
            return "[" + (name ?? "").Replace("]", "]]") + "]";
        }

        public static string InList(string[] values)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }
                sb.Append("N'").Append(values[i].Replace("'", "''")).Append('\'');
            }
            return sb.ToString();
        }

        public static string QList(IList<string> names)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < names.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }
                sb.Append(Q(names[i]));
            }
            return sb.ToString();
        }

        // 表分块的 WHERE 正文：显式 Where，或各复制范围按 AND 组合。
        public static string WhereOf(FingerprintPartSpec spec)
        {
            if (!string.IsNullOrEmpty(spec.Where))
            {
                return spec.Where;
            }
            if (spec.Scopes == null || spec.Scopes.Length == 0)
            {
                return "";
            }
            List<string> parts = new List<string>();
            for (int i = 0; i < spec.Scopes.Length; i++)
            {
                FingerprintScope s = spec.Scopes[i];
                string inner = s.Texts != null ? InList(s.Texts) : s.ValuesSql;
                parts.Add(Q(s.Column) + " IN (" + inner + ")");
            }
            return string.Join(" AND ", parts.ToArray());
        }

        // 表分块的有序只读 SELECT：排序列 + 主键（或自然键）兜底，保证哈希稳定。
        public static string SelectSql(FingerprintPartSpec spec, IList<string> columns, IList<string> key)
        {
            List<string> order = new List<string>(spec.Order ?? new string[0]);
            for (int i = 0; i < key.Count; i++)
            {
                if (!ContainsIgnoreCase(order, key[i]))
                {
                    order.Add(key[i]);
                }
            }
            string sql = "SELECT " + QList(columns) + " FROM " + Q(spec.Table);
            string where = WhereOf(spec);
            if (where.Length > 0)
            {
                sql += " WHERE " + where;
            }
            return order.Count == 0 ? sql : sql + " ORDER BY " + QList(order);
        }

        public static bool ContainsIgnoreCase(IList<string> list, string value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        // 该列类型能否原样用文本字面量写回（二进制、XML 等不能）。
        public static bool CopyableType(string typeName)
        {
            return typeName != null && CopyTypes.Contains(typeName);
        }

        static readonly Dictionary<int, string> Reasons = new Dictionary<int, string>
        {
            { 207, "表、视图或列不存在" }, { 208, "表、视图或列不存在" }, { 4104, "表、视图或列不存在" },
            { 229, "没有读取权限" }, { 230, "没有读取权限" }, { 262, "没有读取权限" }, { 297, "没有读取权限" }, { 300, "没有读取权限" },
            { -2, "读取超时" }, { 1205, "读取被死锁中止，可重试" }
        };

        // 读取失败的简短中文原因（只按错误号归类，不带服务器原文）。
        public static string ReasonOf(int sqlNumber)
        {
            string text;
            return Reasons.TryGetValue(sqlNumber, out text) ? text : "读取失败";
        }

        // 规范化单元格值：NULL 为 null，bool 为 "1"/"0"，时间一律 ISO 8601 带 T（与会话语言无关），浮点用往返格式，其余按不变区域转文本。
        internal static string FormatCell(object value)
        {
            if (value == null || value is DBNull)
            {
                return null;
            }
            string text = value as string;
            if (text != null)
            {
                return text;
            }
            string special = FormatSpecial(value);
            if (special != null)
            {
                return special;
            }
            IFormattable fmt = value as IFormattable;
            return fmt != null ? fmt.ToString(null, CultureInfo.InvariantCulture) : Convert.ToString(value);
        }

        static string FormatSpecial(object value)
        {
            if (value is bool)
            {
                return (bool)value ? "1" : "0";
            }
            if (value is DateTime)
            {
                DateTime dt = (DateTime)value;
                return dt.ToString(dt.Millisecond == 0 ? "yyyy-MM-dd'T'HH:mm:ss" : "yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture);
            }
            if (value is double)
            {
                return ((double)value).ToString("R", CultureInfo.InvariantCulture);
            }
            if (value is float)
            {
                return ((float)value).ToString("R", CultureInfo.InvariantCulture);
            }
            byte[] bytes = value as byte[];
            return bytes != null ? "0x" + BitConverter.ToString(bytes).Replace("-", "") : null;
        }

        // 规范行转储的 SHA-256（区分 null 与空串、对列序与行序敏感）。
        internal static string ComputeHash(string[] columns, List<string[]> rows)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("C:").Append(string.Join("|", columns ?? new string[0])).Append('\n');
            if (rows != null)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    AppendRow(sb, rows[i]);
                }
            }
            return Crypto.Hex(Crypto.Sha256(Encoding.UTF8.GetBytes(sb.ToString())));
        }

        static void AppendRow(StringBuilder sb, string[] row)
        {
            sb.Append("R:");
            for (int j = 0; j < row.Length; j++)
            {
                if (row[j] == null)
                {
                    sb.Append("N;");
                }
                else
                {
                    sb.Append('V').Append(row[j].Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(row[j]).Append(';');
                }
            }
            sb.Append('\n');
        }
    }
}
