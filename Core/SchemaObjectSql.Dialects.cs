using System.Text.RegularExpressions;
using Navifox.Core.Models;

namespace Navifox.Core;

/// <summary>Varianti per dialetto (SQL Server, SQLite) di <see cref="SchemaObjectSql"/>; MySQL e PostgreSQL usano le versioni originali.</summary>
public static partial class SchemaObjectSql
{
    private static string QMs(string identifier) => $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";

    private static string Qualified(DatabaseKind kind, string schema, string name) => kind switch
    {
        DatabaseKind.MySql => QMy(name),
        DatabaseKind.SqlServer => $"{QMs(schema)}.{QMs(name)}",
        DatabaseKind.Sqlite => QPg(name),
        _ => $"{QPg(schema)}.{QPg(name)}",
    };

    public static string DropSql(DatabaseKind kind, string schema, SchemaObjectKind objectKind, DatabaseObjectInfo item) => kind switch
    {
        DatabaseKind.SqlServer => objectKind switch
        {
            SchemaObjectKind.Routine => $"DROP {RoutineType(item)} IF EXISTS {Qualified(kind, schema, item.ObjectName)}",
            SchemaObjectKind.Trigger => $"DROP TRIGGER IF EXISTS {Qualified(kind, schema, item.ObjectName)}",
            SchemaObjectKind.Sequence => $"DROP SEQUENCE IF EXISTS {Qualified(kind, schema, item.ObjectName)}",
            _ => $"DROP VIEW IF EXISTS {Qualified(kind, schema, item.ObjectName)}",
        },
        DatabaseKind.Sqlite => objectKind == SchemaObjectKind.Trigger
            ? $"DROP TRIGGER IF EXISTS {QPg(item.ObjectName)}"
            : $"DROP VIEW IF EXISTS {QPg(item.ObjectName)}",
        _ => DropSql(kind == DatabaseKind.MySql, schema, objectKind, item),
    };

    /// <summary>
    /// SQLite: la versione precedente si elimina e si ricrea in un'unica transazione.
    /// SQL Server: si usa ALTER, che conserva i permessi (vedi <see cref="BuildSqlServerSave"/>).
    /// </summary>
    public static SchemaObjectSavePlan BuildSave(DatabaseKind kind, string schema, SchemaObjectKind objectKind, DatabaseObjectInfo? original, string? originalDefinition, string definition)
    {
        if (kind is DatabaseKind.MySql or DatabaseKind.PostgreSql) return BuildSave(kind == DatabaseKind.MySql, schema, objectKind, original, originalDefinition, definition);
        if (objectKind == SchemaObjectKind.View) throw new ArgumentException("Per le viste usare BuildViewSave.");
        if (kind == DatabaseKind.SqlServer) return BuildSqlServerSave(schema, objectKind, original, originalDefinition, definition);
        var create = definition.Trim().TrimEnd(';').Trim();
        // SQLite: il corpo di un trigger termina con «END;» e il punto e virgola interno va conservato.
        if (kind == DatabaseKind.Sqlite && create.EndsWith("END", StringComparison.OrdinalIgnoreCase)) create += ";";
        if (original is null) return new SchemaObjectSavePlan([create]);
        return new SchemaObjectSavePlan([DropSql(kind, schema, objectKind, original), create], Atomic: true);
    }

    private const string MsName = @"(?:\[(?:[^\]]|\]\])+\]|""(?:[^""]|"""")+""|[\p{L}_#][\w$#@]*)";

    private static readonly Regex MsHeader = new(
        @"^(?<lead>(?:\s|--[^\n]*(?:\n|$)|/\*.*?\*/)*)(?<verb>CREATE\s+OR\s+ALTER|CREATE|ALTER)(?<type>\s+(?:PROCEDURE|PROC|FUNCTION|TRIGGER)\s+)(?<full>(?:(?<schema>" + MsName + @")\s*\.\s*)?(?<name>" + MsName + "))",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static string UnquoteMs(string name) => name.Length > 1 && name[0] == '[' ? name[1..^1].Replace("]]", "]", StringComparison.Ordinal)
        : name.Length > 1 && name[0] == '"' ? name[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal) : name;

    /// <summary>Tipo di modulo: ALTER non può trasformare una procedura in funzione né una funzione scalare in tabellare.</summary>
    private static string ModuleType(string definition)
    {
        if (MsHeader.Match(definition) is not { Success: true } header) return string.Empty;
        var type = header.Groups["type"].Value.Trim().ToUpperInvariant();
        if (type != "FUNCTION") return type[..4];
        var code = TSqlAnalyzer.Mask(definition);
        return Regex.IsMatch(code, @"\bRETURNS\s+TABLE\b", RegexOptions.IgnoreCase) ? "INLINE"
            : Regex.IsMatch(code, @"\bRETURNS\s+@\w+\s+TABLE\b", RegexOptions.IgnoreCase) ? "TABLE" : "SCALAR";
    }

    /// <summary>
    /// Un oggetto esistente si modifica con ALTER: eliminarlo e ricrearlo cancellerebbe i permessi (GRANT) assegnati.
    /// Con un nome diverso una procedura o funzione viene creata accanto alla precedente; un trigger rinominato invece la sostituisce,
    /// altrimenti scatterebbero entrambi. Sono ammessi anche gli script di SSMS con più batch separati da GO.
    /// </summary>
    private static SchemaObjectSavePlan BuildSqlServerSave(string schema, SchemaObjectKind objectKind, DatabaseObjectInfo? original, string? originalDefinition, string definition)
    {
        var statements = SqlScriptSplitter.Split(definition, DatabaseKind.SqlServer).Select(s => s.Trim().TrimEnd(';').Trim()).Where(s => s.Length > 0).ToList();
        var index = statements.FindIndex(s => MsHeader.IsMatch(s));
        var atomic = statements.Count > 1;
        if (original is null || index < 0) return new SchemaObjectSavePlan(statements, atomic);

        var create = statements[index];
        var header = MsHeader.Match(create);
        var name = UnquoteMs(header.Groups["name"].Value);
        var definedSchema = header.Groups["schema"].Success ? UnquoteMs(header.Groups["schema"].Value) : schema;
        // Dopo sp_rename la definizione memorizzata riporta ancora il vecchio nome: se non è stato toccato, l'oggetto è sempre quello.
        var stale = originalDefinition is not null && MsHeader.Match(originalDefinition) is { Success: true } before
            && Same(UnquoteMs(before.Groups["name"].Value), name) && !Same(name, original.ObjectName);
        var sameObject = Same(definedSchema, schema) && (Same(name, original.ObjectName) || stale);
        var drop = DropSql(DatabaseKind.SqlServer, schema, objectKind, original);

        SchemaObjectSavePlan Plan(string module, bool dropFirst) =>
            new([.. statements.Take(index), .. dropFirst ? new[] { drop } : [], module, .. statements.Skip(index + 1)], atomic || dropFirst);
        string WithHeader(string verb, string target) => header.Groups["lead"].Value + verb + header.Groups["type"].Value + target + create[header.Length..];

        if (!sameObject) return Plan(create, dropFirst: objectKind == SchemaObjectKind.Trigger);
        var target = stale || !header.Groups["schema"].Success ? Qualified(DatabaseKind.SqlServer, schema, original.ObjectName) : header.Groups["full"].Value;
        var recreate = Plan(WithHeader("CREATE", target), dropFirst: true);
        var changedType = originalDefinition is not null && ModuleType(originalDefinition) is { Length: > 0 } type && type != ModuleType(create);
        if (changedType) return recreate;
        // Un trigger spostato su un'altra tabella non si può modificare con ALTER (e non ha permessi propri da perdere).
        return Plan(WithHeader("ALTER", target), dropFirst: false) with { Fallback = objectKind == SchemaObjectKind.Trigger ? recreate : null };
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static SchemaObjectSavePlan BuildViewSave(DatabaseKind kind, string schema, string? originalName, string name, string select)
    {
        if (kind is DatabaseKind.MySql or DatabaseKind.PostgreSql) return BuildViewSave(kind == DatabaseKind.MySql, schema, originalName, name, select);
        var body = select.Trim().TrimEnd(';').Trim();
        var target = Qualified(kind, schema, name);
        var create = $"CREATE VIEW {target} AS\n{body}";
        if (originalName is null) return new SchemaObjectSavePlan([create]);
        var recreate = new SchemaObjectSavePlan([$"DROP VIEW {Qualified(kind, schema, originalName)}", create], Atomic: true);
        // SQL Server: CREATE OR ALTER mantiene i permessi della vista.
        return kind == DatabaseKind.SqlServer && originalName == name
            ? new SchemaObjectSavePlan([$"CREATE OR ALTER VIEW {target} AS\n{body}"], Fallback: recreate)
            : recreate;
    }

    public static string Template(DatabaseKind kind, string schema, SchemaObjectKind objectKind, string? table = null, string routineType = "FUNCTION")
    {
        if (kind is DatabaseKind.MySql or DatabaseKind.PostgreSql) return Template(kind == DatabaseKind.MySql, schema, objectKind, table, routineType);
        var target = table ?? "nome_tabella";
        return (kind, objectKind, routineType) switch
        {
            (DatabaseKind.SqlServer, SchemaObjectKind.Routine, "PROCEDURE") => $"""
                CREATE PROCEDURE {QMs(schema)}.[nuova_procedura]
                  @id INT
                AS
                BEGIN
                  SET NOCOUNT ON;
                  SELECT @id AS id;
                END
                """,
            (DatabaseKind.SqlServer, SchemaObjectKind.Routine, _) => $"""
                CREATE FUNCTION {QMs(schema)}.[nuova_funzione] (@valore INT)
                RETURNS INT
                AS
                BEGIN
                  RETURN @valore * 2;
                END
                """,
            (DatabaseKind.SqlServer, SchemaObjectKind.Trigger, _) => $"""
                CREATE TRIGGER {QMs(schema)}.[tr_{target}_ai] ON {Qualified(kind, schema, target)}
                AFTER INSERT
                AS
                BEGIN
                  SET NOCOUNT ON;
                  -- es. UPDATE t SET creato = SYSDATETIME() FROM {Qualified(kind, schema, target)} t JOIN inserted i ON i.id = t.id;
                END
                """,
            (DatabaseKind.Sqlite, SchemaObjectKind.Trigger, _) => $"""
                CREATE TRIGGER "tr_{target}_ai" AFTER INSERT ON {QPg(target)}
                FOR EACH ROW
                BEGIN
                  -- es. UPDATE {QPg(target)} SET creato = CURRENT_TIMESTAMP WHERE rowid = NEW.rowid;
                  SELECT 1;
                END;
                """,
            _ => "SELECT *\nFROM " + Qualified(kind, schema, target),
        };
    }

    public static string RunTemplate(DatabaseKind kind, string schema, DatabaseObjectInfo routine, IReadOnlyList<string> parameters)
    {
        if (kind != DatabaseKind.SqlServer) return RunTemplate(kind == DatabaseKind.MySql, schema, routine, parameters);
        var name = Qualified(kind, schema, routine.ObjectName);
        if (RoutineType(routine) == "PROCEDURE") return RunProcedure(name, parameters);
        var args = string.Join(", ", parameters.Select(p => $"/* {p} */ NULL"));
        return routine.Kind.Contains("TABLE", StringComparison.OrdinalIgnoreCase) ? $"SELECT * FROM {name}({args});" : $"SELECT {name}({args});";
    }

    /// <summary>EXEC con un parametro per riga e il tipo accanto; i parametri OUTPUT e quelli tabellari passano da una variabile.</summary>
    private static string RunProcedure(string name, IReadOnlyList<string> parameters)
    {
        if (parameters.Count == 0) return $"EXEC {name};";
        var declares = new List<string>();
        var arguments = new List<string>();
        var outputs = new List<string>();
        foreach (var parameter in parameters)
        {
            var space = parameter.IndexOf(' ');
            var variable = space < 0 ? parameter : parameter[..space];
            var type = space < 0 ? string.Empty : parameter[(space + 1)..].Trim();
            if (type.EndsWith(" OUTPUT", StringComparison.OrdinalIgnoreCase))
            {
                declares.Add($"DECLARE {variable} {type[..^7]} = NULL;");
                arguments.Add($"{variable} = {variable} OUTPUT");
                outputs.Add($"{variable} AS {QMs(variable.TrimStart('@'))}");
            }
            else if (type.EndsWith(" READONLY", StringComparison.OrdinalIgnoreCase))
            {
                declares.Add($"DECLARE {variable} {type[..^9]}; -- INSERT INTO {variable} …");
                arguments.Add($"{variable} = {variable}");
            }
            else arguments.Add($"{variable} = NULL{(type.Length == 0 ? string.Empty : $" /* {type} */")}");
        }
        return string.Concat(declares.Select(d => d + "\n")) + $"EXEC {name}\n  {string.Join(",\n  ", arguments)};"
            + (outputs.Count == 0 ? string.Empty : $"\nSELECT {string.Join(", ", outputs)};");
    }
}
