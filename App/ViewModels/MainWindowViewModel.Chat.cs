using Navifox.App.Services;
using Navifox.Core;
using Navifox.Core.Models;

namespace Navifox.App.ViewModels;

public partial class MainWindowViewModel
{
    private async Task OpenChatOptionsAsync()
    {
        if (!await _dialogs.ShowOptionsAsync(new OptionsViewModel { FocusAssistant = true })) return;
        ApplySettings();
        StatusMessage = "Opzioni salvate.";
    }

    private async Task<string?> BuildChatContextAsync(CancellationToken cancellationToken)
    {
        ConnectionProfile? profile;
        string? database, schema, sql = null;
        if (SelectedTab is QueryTabViewModel query)
        {
            profile = query.SelectedProfile;
            database = query.SelectedDatabase;
            schema = profile is null || database is null ? null : profile.Kind.DefaultSchema(database);
            sql = string.IsNullOrWhiteSpace(query.SelectedSql) ? query.SqlText : query.SelectedSql;
        }
        else if (SelectedTab is TableTabViewModel table)
        {
            profile = table.TabConnection;
            database = table.Database;
            schema = table.Schema;
        }
        else
        {
            profile = SelectedNode?.Profile;
            database = SelectedNode?.Database;
            schema = SelectedNode?.Schema;
        }
        if (profile is null) return null;
        var context = $"Dialetto: {profile.Kind}.\n";
        if (!string.IsNullOrWhiteSpace(database))
        {
            schema = string.IsNullOrWhiteSpace(schema) ? profile.Kind.DefaultSchema(database) : schema;
            var model = await _databaseAccess.GetSchemaModelAsync(profile, database, schema, cancellationToken);
            context += $"Database: {database}. Schema: {schema}.\n{SqlAssistant.DescribeSchema(model)}\n";
        }
        if (!string.IsNullOrWhiteSpace(sql))
            context += "Query nell'editor:\n```sql\n" + (sql.Length <= 30_000 ? sql : sql[..30_000] + "\n-- (query troncata)") + "\n```";
        return context;
    }
}
