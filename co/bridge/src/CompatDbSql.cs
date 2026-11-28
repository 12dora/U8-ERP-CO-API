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

        // 类型(长度,精度,小数位) null|not null[ identity][ computed]，按对象号、列号排（第几列由桥按到达顺序数）。
        internal const string Columns = "SELECT CAST(c.object_id AS varchar(12)) AS oid, c.name AS col,"
            + " t.name + '(' + CAST(c.max_length AS varchar(6)) + ',' + CAST(c.precision AS varchar(4)) + ','"
            + " + CAST(c.scale AS varchar(4)) + ')'"
            + " + CASE WHEN c.is_nullable = 1 THEN ' null' ELSE ' not null' END"
            + " + CASE WHEN c.is_identity = 1 THEN ' identity' ELSE '' END"
            + " + CASE WHEN c.is_computed = 1 THEN ' computed' ELSE '' END AS d"
            + " FROM @k r JOIN {0}sys.columns c ON c.object_id = r.v JOIN {0}sys.types t ON t.user_type_id = c.user_type_id"
            + " ORDER BY c.object_id, c.column_id";

        // 参数按序号排；函数的返回值是 parameter_id 0、名字为空。
        internal const string Params = "SELECT CAST(p.object_id AS varchar(12)) AS oid, p.name AS n,"
            + " t.name + '(' + CAST(p.max_length AS varchar(6)) + ',' + CAST(p.precision AS varchar(4)) + ','"
            + " + CAST(p.scale AS varchar(4)) + ')' + CASE WHEN p.is_output = 1 THEN ' output' ELSE '' END AS d"
            + " FROM @k r JOIN {0}sys.parameters p ON p.object_id = r.v JOIN {0}sys.types t ON t.user_type_id = p.user_type_id"
            + " ORDER BY p.object_id, p.parameter_id";

        // 定义文本为 NULL（加密）的行不返回 def 列。
        internal const string Bodies = "SELECT CAST(m.object_id AS varchar(12)) AS oid, m.definition AS def"
            + " FROM @k r JOIN {0}sys.sql_modules m ON m.object_id = r.v";

        // SET NOCOUNT ON：否则 ADO 先拿到 INSERT 的行数（已关闭的结果集），取不到后面的 SELECT。
        internal const string NameKeys = "SET NOCOUNT ON; DECLARE @k TABLE (v nvarchar(128) COLLATE DATABASE_DEFAULT PRIMARY KEY); INSERT @k (v) VALUES ";

        internal const string IdKeys = "SET NOCOUNT ON; DECLARE @k TABLE (v int PRIMARY KEY); INSERT @k (v) VALUES ";
    }
}
