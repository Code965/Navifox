using Navifox.App.Services;
using CommunityToolkit.Mvvm.Input;
using Navifox.App.Controls;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

/// <summary>Tabelle copiate con Ctrl+C (dall'albero o dalla scheda Oggetti).</summary>
public sealed record TableClipboard(ConnectionProfile Profile, string Database, string Schema, IReadOnlyList<string> Tables)
{
    public string Label => Tables.Count == 1 ? $"«{Tables[0]}»" : $"{Tables.Count} tabelle";
}

/// <summary>
/// Copia/incolla di tabelle: stesso database → copia della tabella (struttura e dati);
/// altro database o connessione dello stesso dialetto → Trasferimento dati già impostato.
/// Tra dialetti diversi (MySQL ↔ PostgreSQL) l'incolla è bloccato.
/// </summary>
public partial class MainWindowViewModel
{
    private TableClipboard? _clipboard;

    public bool HasClipboard => _clipboard is not null;

    /// <summary>Tabelle selezionate nella scheda Oggetti (impostate dalla vista, per la copia multipla).</summary>
    public IReadOnlyList<ObjectRowViewModel> SelectedObjectRows { get; set; } = [];

    [RelayCommand]
    private void CopyTables(TreeNodeViewModel? node)
    {
        TableClipboard? clip = null;
        if (node is null && SelectedTab == ObjectsTab && ObjectsTab.Source is { Profile: { } p, Database: { } d, Schema: { } s })
        {
            var rows = SelectedObjectRows.Count > 0 ? SelectedObjectRows : ObjectsTab.SelectedObject is { } one ? [one] : [];
            var tables = rows.Where(r => !r.Kind.Contains("VIEW", StringComparison.OrdinalIgnoreCase)).Select(r => r.Name).ToArray();
            if (tables.Length > 0) clip = new TableClipboard(p, d, s, tables);
        }
        else if ((node ?? SelectedNode) is { Kind: TreeNodeKind.Table, Profile: { } tp, Database: { } td, Schema: { } ts, Category: not "Viste" } table)
            clip = new TableClipboard(tp, td, ts, [table.Name]);
        else if ((node ?? SelectedNode) is { Kind: TreeNodeKind.Category, Category: "Tabelle", Profile: { } cp, Database: { } cd, Schema: { } cs, Objects: { } objects })
            clip = new TableClipboard(cp, cd, cs, objects.Select(o => o.Name).ToArray());

        if (clip is null)
        {
            StatusMessage = "Seleziona una o più tabelle da copiare.";
            return;
        }
        _clipboard = clip;
        OnPropertyChanged(nameof(HasClipboard));
        StatusMessage = $"Copiato {clip.Label} dalla connessione «{clip.Profile.Name}» · database «{clip.Database}». Seleziona il database di destinazione e premi Ctrl+V.";
    }

    [RelayCommand]
    private async Task PasteTablesAsync(TreeNodeViewModel? node)
    {
        if (_clipboard is not { } clip)
        {
            StatusMessage = "Niente da incollare: copia prima una tabella (Ctrl+C).";
            return;
        }
        // Destinazione: il nodo indicato (menu o elenco Oggetti) oppure quello selezionato nell'albero, mai la scheda aperta.
        if (CurrentDatabaseContext(node ?? SelectedNode) is not { } target)
        {
            StatusMessage = "Seleziona il database di destinazione nell’albero e premi Ctrl+V.";
            return;
        }
        if (target.Profile.Kind != clip.Profile.Kind)
        {
            await _dialogs.ShowMessageAsync("Incolla non disponibile",
                $"Non è possibile incollare tabelle da {DialectVisuals.DialectName(clip.Profile)} ({clip.Profile.Name}) a {DialectVisuals.DialectName(target.Profile)} ({target.Profile.Name}).\n\n" +
                "Copia e incolla tra connessioni sono possibili solo tra database dello stesso tipo: MySQL ↔ MySQL oppure PostgreSQL ↔ PostgreSQL.", isError: true);
            return;
        }

        // Stesso database fisico anche da un'altra connessione verso lo stesso server: copia «_copy» lì, con la connessione di destinazione.
        // (Un trasferimento sullo stesso database eliminerebbe e ricreerebbe proprio le tabelle di origine.)
        var sameDatabase = clip.Profile.IsSameDatabase(clip.Database, clip.Schema, target.Profile, target.Database, target.Schema);
        if (sameDatabase && target.Profile.Id != clip.Profile.Id) clip = clip with { Profile = target.Profile, Database = target.Database, Schema = target.Schema };
        if (!sameDatabase)
        {
            // Trasferimento già impostato (origine, destinazione e tabelle), ma si parte sempre dal primo passo per rivederlo.
            await _dialogs.ShowDataTransferAsync(new DataTransferViewModel(_databaseAccess, Profiles.ToArray(), clip.Profile, clip.Database, _dialogs,
                target.Profile, target.Database, clip.Tables, sourceSchema: clip.Schema, targetSchema: target.Schema));
            await RefreshTablesOfAsync(target.Profile, target.Database, target.Schema);
            return;
        }
        await DuplicateTablesAsync(clip, withData: true);
    }

    /// <summary>Incolla nello stesso database: crea «nome_copy» (struttura con indici e dati).</summary>
    private async Task DuplicateTablesAsync(TableClipboard clip, bool withData)
    {
        if (await SqlGuard.BlockIfReadOnlyAsync(_dialogs, clip.Profile, "La copia delle tabelle crea nuove tabelle nel database.")) return;
        var existing = (await _databaseAccess.ListTablesAsync(clip.Profile, clip.Database, clip.Schema, CancellationToken.None))
            .Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plan = new List<(string Source, string Copy)>();
        foreach (var table in clip.Tables)
        {
            var name = $"{table}_copy";
            for (var i = 2; existing.Contains(name); i++) name = $"{table}_copy{i}";
            existing.Add(name);
            plan.Add((table, name));
        }
        var list = string.Join("\n", plan.Select(p => $"  • {p.Source} → {p.Copy}"));
        var where = $"Connessione: «{clip.Profile.Name}» ({clip.Profile.Endpoint})\nDatabase: «{clip.Database}»" +
                    (clip.Profile.Kind.HasSchemas() ? $"\nSchema: «{clip.Schema}»" : string.Empty);
        if (!await _dialogs.ConfirmAsync("Duplica tabelle", $"Creare una copia ({(withData ? "struttura e dati" : "solo struttura")}) di queste tabelle?\n\n{where}\n\n{list}", "Crea copia")) return;

        var errors = new List<string>();
        long copiedRows = 0;
        foreach (var (source, copy) in plan)
        {
            StatusMessage = $"Copia di {source} in corso…";
            try { copiedRows += await CopyTableAsync(_databaseAccess, clip.Profile, clip.Database, clip.Schema, source, copy, withData); }
            catch (Exception exception) { errors.Add($"{source}: {exception.Message}"); }
        }
        await RefreshTablesOfAsync(clip.Profile, clip.Database, clip.Schema);
        if (errors.Count > 0) await _dialogs.ShowMessageAsync("Copia non completata", string.Join("\n", errors), isError: true);
        else StatusMessage = (plan.Count == 1 ? $"Creata la tabella «{plan[0].Copy}»" : $"Create {plan.Count} copie di tabelle") +
                             (withData ? $" · {copiedRows:N0} righe copiate." : " (solo struttura).");
    }

    /// <summary>
    /// Crea la copia di una tabella nello stesso database e restituisce le righe copiate. Se i dati non si possono copiare
    /// la tabella appena creata viene eliminata: non deve restare una copia con la sola struttura.
    /// </summary>
    public static async Task<long> CopyTableAsync(Navifox.App.Services.IDatabaseAccessService access, ConnectionProfile profile, string database, string schema, string source, string copy, bool withData)
    {
        var provider = access.Provider(profile);
        var design = await access.GetTableDesignAsync(profile, database, schema, source, CancellationToken.None);
        string Name(string table) => profile.Kind is DatabaseKind.MySql or DatabaseKind.Sqlite
            ? provider.QuoteIdentifier(table)
            : $"{provider.QuoteIdentifier(schema)}.{provider.QuoteIdentifier(table)}";

        var create = profile.Kind switch
        {
            DatabaseKind.MySql => $"CREATE TABLE {Name(copy)} LIKE {Name(source)};",
            DatabaseKind.PostgreSql => $"CREATE TABLE {Name(copy)} (LIKE {Name(source)} INCLUDING ALL);",
            _ => CopyStructureSql(profile.Kind, schema, design, source, copy),
        };
        var created = await access.ExecuteBatchAsync(profile, database, create, 0, CancellationToken.None);
        if (created.FirstOrDefault(r => r.Error is not null) is { } notCreated)
        {
            // La tabella può esistere già in parte (indice o vincolo non riuscito); se è fallita la prima istruzione non è nostra.
            if (created[0].Error is null) await access.ExecuteBatchAsync(profile, database, $"DROP TABLE {Name(copy)}", 0, CancellationToken.None);
            throw notCreated.Error!;
        }
        if (!withData) return 0;

        // Colonne calcolate e rowversion le scrive il server: elencarle nell'INSERT lo farebbe fallire.
        var columns = string.Join(", ", design.Columns
            .Where(c => !c.IsVirtual && !(profile.Kind == DatabaseKind.SqlServer && c.Type.ToLowerInvariant() is "timestamp" or "rowversion"))
            .Select(c => provider.QuoteIdentifier(c.Name)));
        var insert = $"INSERT INTO {Name(copy)} ({columns}){(profile.Kind == DatabaseKind.PostgreSql ? " OVERRIDING SYSTEM VALUE" : string.Empty)} SELECT {columns} FROM {Name(source)}";
        var data = profile.Kind switch
        {
            DatabaseKind.PostgreSql => $"{insert};\n{ResyncSequencesSql(Name(copy))}",
            DatabaseKind.SqlServer when design.Columns.Any(c => c.AutoIncrement) =>
                $"SET IDENTITY_INSERT {Name(copy)} ON\nGO\n{insert}\nGO\nSET IDENTITY_INSERT {Name(copy)} OFF",
            _ => insert,
        };
        var results = await access.ExecuteBatchAsync(profile, database, data, 0, CancellationToken.None);
        if (results.FirstOrDefault(r => r.Error is not null) is { } failed)
        {
            await access.ExecuteBatchAsync(profile, database, $"DROP TABLE {Name(copy)}", 0, CancellationToken.None);
            throw failed.Error!;
        }
        // Senza statistiche aggiornate l'elenco degli oggetti mostrerebbe 0 righe per la copia. Un errore qui non conta.
        if (profile.Kind is DatabaseKind.MySql or DatabaseKind.PostgreSql)
            await access.ExecuteBatchAsync(profile, database, $"ANALYZE {(profile.Kind == DatabaseKind.MySql ? "TABLE " : string.Empty)}{Name(copy)}", 0, CancellationToken.None);
        return results.Where(r => r.Sql.TrimStart().StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)).Sum(r => Math.Max(0, (long)(r.Result?.RecordsAffected ?? 0)));
    }

    /// <summary>SQL Server e SQLite: la copia si crea dalla struttura letta con «Progetta tabella» (indici, chiavi e vincoli con nomi nuovi).</summary>
    private static string CopyStructureSql(DatabaseKind kind, string schema, Navifox.Core.Models.TableDesign design, string source, string copy)
    {
        string Renamed(string name) => name.Contains(source, StringComparison.OrdinalIgnoreCase)
            ? System.Text.RegularExpressions.Regex.Replace(name, System.Text.RegularExpressions.Regex.Escape(source), copy, System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            : $"{name}_{copy}";
        var target = design with
        {
            OriginalName = null,
            Name = copy,
            PrimaryKeyName = design.PrimaryKeyName is null ? null : Renamed(design.PrimaryKeyName),
            Columns = design.Columns.Select(c => c with { OriginalName = null }).ToArray(),
            Indexes = design.Indexes.Select(i => i with { OriginalName = null, Name = Renamed(i.Name) }).ToArray(),
            ForeignKeys = design.ForeignKeys.Select(k => k with { OriginalName = null, Name = Renamed(k.Name) }).ToArray(),
            Triggers = [],
        };
        var statements = Navifox.Core.TableDesignSql.Build(kind, schema, null, target);
        // Separatori: «GO» per SQL Server, «;» per SQLite.
        return kind == DatabaseKind.SqlServer
            ? string.Join("\nGO\n", statements)
            : string.Join(";\n", statements) + ";";
    }

    /// <summary>
    /// PostgreSQL: dopo la copia dei dati riallinea i contatori di identità/serial della nuova tabella al valore massimo,
    /// altrimenti il primo INSERT ripartirebbe da 1 violando la chiave primaria.
    /// </summary>
    private static string ResyncSequencesSql(string qualifiedTable)
    {
        var literal = "'" + qualifiedTable.Replace("'", "''") + "'";
        return "DO $nf$ DECLARE r record; BEGIN " +
               $"FOR r IN SELECT a.attname, pg_get_serial_sequence({literal}, a.attname) AS seq FROM pg_attribute a " +
               $"WHERE a.attrelid = CAST({literal} AS regclass) AND a.attnum > 0 AND NOT a.attisdropped LOOP " +
               "IF r.seq IS NOT NULL THEN " +
               $"EXECUTE format('SELECT setval(%L, COALESCE((SELECT MAX(%I) FROM %s), 0) + 1, false)', r.seq, r.attname, {literal}); " +
               "END IF; END LOOP; END $nf$;";
    }

    /// <summary>Ricarica la categoria «Tabelle» del database indicato, se già aperta nell'albero.</summary>
    private async Task RefreshTablesOfAsync(ConnectionProfile profile, string database, string schema)
    {
        if (!_connectionNodes.TryGetValue(profile.Id, out var connection)) return;
        var category = connection.SelfAndDescendants().FirstOrDefault(n => n.Kind == TreeNodeKind.Category && n.Category == "Tabelle" && n.Database == database && n.Schema == schema);
        if (category is null) return;
        if (category.IsLoaded) await RefreshNodeAsync(category);
        if (ObjectsTab.Source == category) ShowCategoryObjects(category, bringToFront: false);
    }
}
