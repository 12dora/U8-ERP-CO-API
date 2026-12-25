namespace U8Co
{
    // 库结构探测的只读 SQL（目录视图）。{0} 是库前缀：当前库为空串，系统库为 "UFSystem."（三段名）。
    // 不带参数：每条语句前面是装名单的表变量 @k（见 CompatProbeRun.KeyTable）。
    // 只看 dbo（schema_id 恒为 1）下的表、视图、存储过程和函数（U、V、P、FN、IF、TF）。
    internal static class CompatDbSql
    {
        internal const string DbName = "SELECT db_name() AS n";

        internal const string CurrentAccess = "SELECT HAS_PERMS_BY_NAME(db_name(), 'DATABASE', 'VIEW DEFINITION') AS p";

        internal const string SystemAccess = "SELECT HAS_DBACCESS('UFSystem') AS a,"
            + " HAS_PERMS_BY_NAME('UFSystem', 'DATABASE', 'VIEW DEFINITION') AS p";

        // 名单先装进表变量 @k（CompatProbeRun.KeyTable 按批拼出，只含标识符字符或数字），再与目录视图关联。
        // 不用 CHARINDEX 在长名单里逐行查找：U8 账套库有数万个对象、数十万列，那样一批就要数秒。
        internal const string Objects = "SELECT CAST(o.object_id AS varchar(12)) AS oid, o.name AS n, RTRIM(o.type) AS k"
            + " FROM {0}sys.objects o JOIN @k r ON r.v = UPPER(o.name) COLLATE DATABASE_DEFAULT"
            + " WHERE o.schema_id = 1 AND o.type IN ('U', 'V', 'P', 'FN', 'IF', 'TF')";

        // 按名字模式找。模式里只有 % 是通配符，下划线按原字符比。
        internal const string ObjectsLike = "SELECT CAST(o.object_id AS varchar(12)) AS oid, o.name AS n, RTRIM(o.type) AS k"
            + " FROM {0}sys.objects o JOIN @k r ON UPPER(o.name) COLLATE DATABASE_DEFAULT LIKE REPLACE(r.v, '_', '[_]')"
            + " WHERE o.schema_id = 1 AND o.type IN ('U', 'V', 'P', 'FN', 'IF', 'TF')";

        // 视图、过程、函数（src）直接引用的同库 dbo 对象，表也在内。没写架构名的引用没有对象号（referenced_id 为 NULL），按名字找，
        // 找不到的只有名字。别的库的对象不看。
        internal const string Deps = "SELECT CAST(d.referencing_id AS varchar(12)) AS src,"
            + " CAST(o.object_id AS varchar(12)) AS oid, o.name AS n, RTRIM(o.type) AS k"
            + " FROM @k r JOIN {0}sys.sql_expression_dependencies d ON d.referencing_id = r.v"
            + " JOIN {0}sys.objects o ON o.object_id = d.referenced_id WHERE o.schema_id = 1"
            + " UNION SELECT CAST(d.referencing_id AS varchar(12)), CAST(o.object_id AS varchar(12)),"
            + " ISNULL(o.name, d.referenced_entity_name), RTRIM(o.type)"
            + " FROM @k r JOIN {0}sys.sql_expression_dependencies d ON d.referencing_id = r.v"
            + " LEFT JOIN {0}sys.objects o ON o.name = d.referenced_entity_name AND o.schema_id = 1"
            + " WHERE d.referenced_id IS NULL AND d.referenced_database_name IS NULL AND d.referenced_server_name IS NULL"
            + " AND ISNULL(d.referenced_schema_name, '') IN ('', 'dbo')";

        // 类型(长度,精度,小数位) null|not null[ identity][ computed]。identity 只看表：视图列上的这个标志是建视图时推出来的，
        // 按原文重建视图也会变。
        internal const string Columns = "SELECT CAST(c.object_id AS varchar(12)) AS oid, c.name AS col,"
            + " t.name + '(' + CAST(c.max_length AS varchar(6)) + ',' + CAST(c.precision AS varchar(4)) + ','"
            + " + CAST(c.scale AS varchar(4)) + ')'"
            + " + CASE WHEN c.is_nullable = 1 THEN ' null' ELSE ' not null' END"
            + " + CASE WHEN c.is_identity = 1 AND b.object_id IS NOT NULL THEN ' identity' ELSE '' END"
            + " + CASE WHEN c.is_computed = 1 THEN ' computed' ELSE '' END AS d"
            + " FROM @k r JOIN {0}sys.columns c ON c.object_id = r.v JOIN {0}sys.types t ON t.user_type_id = c.user_type_id"
            + " LEFT JOIN {0}sys.tables b ON b.object_id = c.object_id";

        // 参数按序号排；函数的返回值是 parameter_id 0、名字为空。
        internal const string Params = "SELECT CAST(p.object_id AS varchar(12)) AS oid, p.name AS n,"
            + " t.name + '(' + CAST(p.max_length AS varchar(6)) + ',' + CAST(p.precision AS varchar(4)) + ','"
            + " + CAST(p.scale AS varchar(4)) + ')' + CASE WHEN p.is_output = 1 THEN ' output' ELSE '' END AS d"
            + " FROM @k r JOIN {0}sys.parameters p ON p.object_id = r.v JOIN {0}sys.types t ON t.user_type_id = p.user_type_id"
            + " ORDER BY p.object_id, p.parameter_id";

        // 加密的定义文本为 NULL（不返回 def 列）：enc 为 1，另给对象的修改时间 mod。是否加密看 syscomments.encrypted，
        // 不由文本为空推断：没有查看定义的权限时文本也是空的（OBJECTPROPERTY 只认当前库，查不了 UFSystem）。
        // SQL 豁免：片段只接在 Bodies、Triggers 里，m 是那里的 sys.sql_modules
        const string Encrypted = " CASE WHEN m.definition IS NULL AND EXISTS (SELECT 1 FROM {0}sys.syscomments c"
            + " WHERE c.id = m.object_id AND c.encrypted = 1) THEN '1' END AS enc,";

        internal const string Bodies = "SELECT CAST(m.object_id AS varchar(12)) AS oid, m.definition AS def," + Encrypted
            + " CASE WHEN m.definition IS NULL THEN CONVERT(varchar(23), o.modify_date, 121) END AS mod"
            + " FROM @k r JOIN {0}sys.sql_modules m ON m.object_id = r.v JOIN {0}sys.objects o ON o.object_id = m.object_id";

        // 表和视图上的 T-SQL 触发器：名字、是否启用、定义文本（同 Bodies）。没有触发器的也有一行（trg 为 NULL），
        // 没有行说明这个对象号已经不在了。
        internal const string Triggers = "SELECT CAST(p.object_id AS varchar(12)) AS oid, t.name AS trg,"
            + " CASE WHEN t.is_disabled = 1 THEN 'disabled' ELSE 'enabled' END AS s, m.definition AS def," + Encrypted
            + " CASE WHEN m.definition IS NULL THEN CONVERT(varchar(23), t.modify_date, 121) END AS mod"
            + " FROM @k r JOIN {0}sys.objects p ON p.object_id = r.v"
            + " LEFT JOIN {0}sys.triggers t ON t.parent_id = p.object_id AND t.type = 'TR'"
            + " LEFT JOIN {0}sys.sql_modules m ON m.object_id = t.object_id";

        // SET NOCOUNT ON：否则 ADO 先拿到 INSERT 的行数（已关闭的结果集），取不到后面的 SELECT。
        internal const string NameKeys = "SET NOCOUNT ON; DECLARE @k TABLE (v nvarchar(128) COLLATE DATABASE_DEFAULT PRIMARY KEY); INSERT @k (v) VALUES ";

        internal const string IdKeys = "SET NOCOUNT ON; DECLARE @k TABLE (v int PRIMARY KEY); INSERT @k (v) VALUES ";
    }
}
