using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace Navifox.Dialects.Firestore;

/// <summary>
/// «Connessione» Firestore per il resto di Navifox: non è ADO.NET (niente comandi né transazioni), porta l'archivio
/// e lo stato. Le operazioni passano dal provider Firestore.
/// </summary>
public sealed class FirestoreConnection(IFirestoreStore store, bool readOnly = false) : DbConnection
{
    private ConnectionState _state = ConnectionState.Open;

    public IFirestoreStore Store { get; } = store;
    /// <summary>Connessione in sola lettura: ogni scrittura viene rifiutata.</summary>
    public bool ReadOnly { get; } = readOnly;

    /// <summary>
    /// Scritture in attesa dopo BEGIN: COMMIT le invia in un unico batch atomico, ROLLBACK le scarta.
    /// Null fuori da una transazione (ogni istruzione è salvata subito).
    /// </summary>
    public List<FirestoreWrite>? Pending { get; set; }

    [AllowNull]
    public override string ConnectionString { get; set; } = string.Empty;
    public override string Database => Store.DatabaseId;
    public override string DataSource => Store.ProjectId;
    public override string ServerVersion => "Firestore";
    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName) { }
    public override void Close() { Pending = null; _state = ConnectionState.Closed; }
    public override void Open() => _state = ConnectionState.Open;
    public override Task OpenAsync(CancellationToken cancellationToken) { _state = ConnectionState.Open; return Task.CompletedTask; }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        throw new NotSupportedException("Firestore non supporta le transazioni manuali: ogni modifica viene salvata subito.");

    protected override DbCommand CreateDbCommand() =>
        throw new NotSupportedException("Firestore non usa comandi SQL nativi: le istruzioni passano dal traduttore di Navifox.");
}
