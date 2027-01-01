using Navifox.Core.Models;

namespace Navifox.Core;

/// <summary>Tipi di dato, parole chiave e funzioni proposti dall'editor SQL e dal designer delle tabelle, per dialetto.</summary>
public static class SqlVocabulary
{
    private static readonly string[] MySqlTypes =
    [
        "int", "bigint", "smallint", "tinyint", "mediumint", "decimal", "float", "double", "bit", "bool",
        "varchar", "char", "text", "tinytext", "mediumtext", "longtext", "json",
        "date", "datetime", "timestamp", "time", "year",
        "blob", "tinyblob", "mediumblob", "longblob", "binary", "varbinary", "enum('a','b')", "set('a','b')",
        "geometry", "point", "linestring", "polygon",
    ];

    private static readonly string[] PostgresTypes =
    [
        "integer", "bigint", "smallint", "serial", "bigserial", "numeric", "real", "double precision", "boolean",
        "varchar", "char", "text", "uuid", "json", "jsonb", "bytea",
        "date", "timestamp", "timestamptz", "time", "timetz", "interval",
        "inet", "cidr", "macaddr", "money", "xml", "tsvector", "point", "integer[]", "text[]",
    ];

    private static readonly string[] SqlServerTypes =
    [
        "int", "bigint", "smallint", "tinyint", "bit", "decimal", "numeric", "money", "float", "real",
        "nvarchar", "varchar", "nchar", "char", "nvarchar(max)", "varchar(max)", "uniqueidentifier",
        "date", "datetime2", "datetime", "datetimeoffset", "time", "smalldatetime",
        "varbinary", "varbinary(max)", "binary", "xml", "geography", "geometry", "hierarchyid", "sql_variant",
    ];

    private static readonly string[] SqliteTypes =
    [
        "INTEGER", "TEXT", "REAL", "NUMERIC", "BLOB", "VARCHAR", "BOOLEAN", "DATE", "DATETIME", "DECIMAL", "JSON",
    ];

    public static IReadOnlyList<string> Types(DatabaseKind kind) => kind switch
    {
        DatabaseKind.MySql => MySqlTypes,
        DatabaseKind.SqlServer => SqlServerTypes,
        DatabaseKind.Sqlite => SqliteTypes,
        _ => PostgresTypes,
    };

    private static readonly string[] CommonKeywords =
    [
        "SELECT", "FROM", "WHERE", "AND", "OR", "NOT", "NULL", "IS", "IN", "LIKE", "BETWEEN", "EXISTS", "AS", "ON",
        "JOIN", "INNER JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL JOIN", "CROSS JOIN", "GROUP BY", "ORDER BY", "HAVING", "OFFSET",
        "DISTINCT", "UNION", "UNION ALL", "INSERT INTO", "VALUES", "UPDATE", "SET", "DELETE FROM", "CREATE TABLE", "ALTER TABLE",
        "DROP TABLE", "TRUNCATE TABLE", "CREATE INDEX", "CREATE VIEW", "PRIMARY KEY", "FOREIGN KEY", "REFERENCES", "DEFAULT",
        "CASE", "WHEN", "THEN", "ELSE", "END", "ASC", "DESC", "WITH", "BEGIN", "COMMIT", "ROLLBACK",
    ];

    private static readonly string[] OtherKeywords = ["ILIKE", "USING", "LIMIT", "RETURNING", "EXPLAIN", "SHOW", "DESCRIBE"];

    private static readonly string[] SqlServerKeywords =
    [
        "DECLARE", "EXEC", "EXECUTE", "RETURN", "RETURNS", "IF", "WHILE", "BREAK", "CONTINUE", "PRINT", "GO", "USE", "TOP", "OUTPUT", "READONLY",
        "SET NOCOUNT ON", "SET XACT_ABORT ON", "BEGIN TRY", "END TRY", "BEGIN CATCH", "END CATCH", "THROW", "RAISERROR",
        "BEGIN TRANSACTION", "COMMIT TRANSACTION", "ROLLBACK TRANSACTION", "SAVE TRANSACTION",
        "CREATE PROCEDURE", "ALTER PROCEDURE", "CREATE OR ALTER PROCEDURE", "DROP PROCEDURE", "CREATE FUNCTION", "ALTER FUNCTION", "CREATE TRIGGER",
        "MERGE", "USING", "MATCHED", "CROSS APPLY", "OUTER APPLY", "OVER", "PARTITION BY", "PIVOT", "UNPIVOT", "EXCEPT", "INTERSECT",
        "FETCH NEXT", "ROWS ONLY", "CURSOR", "OPEN", "CLOSE", "DEALLOCATE", "FOR JSON PATH", "FOR XML PATH", "WITH (NOLOCK)", "WITH RECOMPILE",
        "OPTION (RECOMPILE)", "IDENTITY(1,1)", "WAITFOR DELAY", "GOTO", "COLLATE",
    ];

    private static readonly string[] CommonFunctions =
    [
        "COUNT(*)", "COUNT", "SUM", "AVG", "MIN", "MAX", "COALESCE", "NULLIF", "CAST", "CONCAT", "LOWER", "UPPER", "TRIM",
        "SUBSTRING", "REPLACE", "ROUND", "CURRENT_TIMESTAMP", "STRING_AGG",
    ];

    private static readonly string[] OtherFunctions = ["LENGTH", "NOW()", "CURRENT_DATE", "DATE", "EXTRACT", "GROUP_CONCAT"];

    private static readonly string[] SqlServerFunctions =
    [
        "GETDATE()", "GETUTCDATE()", "SYSDATETIME()", "SYSUTCDATETIME()", "DATEADD", "DATEDIFF", "DATEPART", "DATENAME", "DATEFROMPARTS", "EOMONTH",
        "YEAR", "MONTH", "DAY", "ISNULL", "IIF", "CHOOSE", "CONVERT", "TRY_CAST", "TRY_CONVERT", "FORMAT", "LEN", "DATALENGTH", "LEFT", "RIGHT", "LTRIM", "RTRIM",
        "CHARINDEX", "PATINDEX", "STUFF", "CONCAT_WS", "STRING_SPLIT", "REPLICATE", "REVERSE", "ABS", "CEILING", "FLOOR", "POWER", "RAND()",
        "NEWID()", "NEWSEQUENTIALID()", "SCOPE_IDENTITY()", "ROW_NUMBER()", "RANK()", "DENSE_RANK()", "NTILE", "LAG", "LEAD", "FIRST_VALUE", "LAST_VALUE",
        "ERROR_MESSAGE()", "ERROR_NUMBER()", "ERROR_LINE()", "ERROR_SEVERITY()", "ERROR_STATE()", "ERROR_PROCEDURE()", "XACT_STATE()",
        "OBJECT_ID", "OBJECT_NAME", "DB_NAME()", "SUSER_SNAME()", "JSON_VALUE", "JSON_QUERY", "OPENJSON", "ISJSON", "HASHBYTES",
    ];

    /// <summary>Variabili di sistema di SQL Server.</summary>
    public static IReadOnlyList<string> SqlServerGlobals { get; } =
        ["@@ROWCOUNT", "@@ERROR", "@@TRANCOUNT", "@@IDENTITY", "@@FETCH_STATUS", "@@SERVERNAME", "@@VERSION", "@@SPID", "@@PROCID", "@@NESTLEVEL"];

    private static readonly string[] SqlServerAllKeywords = [.. CommonKeywords, .. SqlServerKeywords];
    private static readonly string[] OtherAllKeywords = [.. CommonKeywords, .. OtherKeywords];
    private static readonly string[] SqlServerAllFunctions = [.. CommonFunctions, .. SqlServerFunctions];
    private static readonly string[] OtherAllFunctions = [.. CommonFunctions, .. OtherFunctions];

    public static IReadOnlyList<string> Keywords(DatabaseKind? kind) => kind == DatabaseKind.SqlServer ? SqlServerAllKeywords : OtherAllKeywords;
    public static IReadOnlyList<string> Functions(DatabaseKind? kind) => kind == DatabaseKind.SqlServer ? SqlServerAllFunctions : OtherAllFunctions;
}
