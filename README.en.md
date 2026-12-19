<p align="center">
  <img src="docs/logo.png" alt="NaviFox" height="72">
</p>

<p align="center">
  <b>The desktop client for relational databases, in Italian and English.</b><br>
  MySQL · MariaDB · PostgreSQL · SQL Server · SQLite · Firebase Firestore · Firebase Realtime Database — from a single window.
</p>

<p align="center"><a href="README.md">Italiano</a> · <b>English</b></p>

<p align="center">
  <a href="https://code965.github.io/Navifox/en/"><b>Website</b></a> ·
  <a href="https://github.com/Code965/Navifox/releases/latest/download/Navifox-win-Setup.exe"><b>Download for Windows</b></a> ·
  <a href="https://github.com/Code965/Navifox/releases/latest"><b>Download for Linux</b></a>
</p>

<p align="center">
  <a href="LICENSE"><img alt="License GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-E8590C"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="Windows" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4">
  <img alt="Linux" src="https://img.shields.io/badge/Linux-Zorin%20%7C%20Ubuntu-E8590C">
</p>

---

Navifox is a desktop application to **explore, design, query and administer** relational databases.
It brings everyday tools together in a modern interface (light and dark theme, orange palette):
connection tree, editable data grid, SQL editor with autocompletion, table design,
ER model, data transfer and synchronization, backup, server monitor and an assistant powered by artificial intelligence (Claude, OpenAI, Gemini, the official CLIs with your subscription, or local models).

It is written in C# with [.NET 10](https://dotnet.microsoft.com/) and [Avalonia](https://avaloniaui.net/), with the interface available in Italian and English.

![ER model](docs/screenshots/modello-er.png)

## Supported databases

| Database | Compatible variants and services | Notes |
|---|---|---|
| **MySQL / MariaDB** | TiDB, Amazon Aurora MySQL | scheduled events, users and privileges |
| **PostgreSQL** | Supabase, Neon, Amazon Aurora PostgreSQL, CockroachDB, TimescaleDB | schemas, sequences, functions and procedures, users and roles |
| **SQL Server** | Azure SQL Database | SQL or Windows authentication, named instances (`server\INSTANCE`), scripts with `GO` |
| **SQLite** | `.db`, `.sqlite`, `.sqlite3` files | structure changes with safe table rebuild |
| **Firebase Firestore** | Google Cloud Firestore, Firebase Local Emulator Suite emulator | collections as tables, reduced SQL translated into Firestore queries, atomic batch saves |
| **Firebase Realtime Database** | instances in every region, Firebase Local Emulator Suite emulator | top-level nodes as tables, same reduced SQL as Firestore, saves as one atomic multi-path update |

Connections can go through an **SSH tunnel** (password or private key, with server fingerprint verification) and use **SSL/TLS**.

### Firebase Firestore

Firestore is a document database: NaviFox shows it as a database with **collections in place of tables**.

- **Connection**: project ID and service account JSON key (Firebase › Project settings › Service accounts › Generate new private key), stored encrypted like a password. Without a key, Google's default credentials are used (`gcloud auth application-default login`). Optional database (empty = `(default)`) and optional emulator (`localhost:8080`).
- **Grid**: the `__id` column is the document id; top-level fields are detected from the first 200 documents. Maps and arrays are shown and edited as JSON, timestamps as dates, geopoints as `lat, lng`. Grid saves are applied in **a single atomic batch** (up to 500 changes).
- **SQL editor** with a reduced SQL, translated into Firestore queries:
  ```sql
  SELECT * FROM `customers` WHERE `address.city` = 'Rome' AND age >= 18 ORDER BY age DESC LIMIT 50;
  SELECT COUNT(*) FROM orders WHERE status IN ('open', 'shipped');
  SELECT * FROM customers WHERE name LIKE 'Ros%';         -- LIKE only as a prefix
  SELECT * FROM products WHERE ARRAY_CONTAINS(tags, 'vip');
  INSERT INTO customers (__id, name, created, location) VALUES ('c1', 'Rossi', TIMESTAMP '2025-01-31T10:00:00Z', GEOPOINT(41.9, 12.5));
  UPDATE customers SET address.city = 'Naples' WHERE __id = 'c1';
  DELETE FROM customers WHERE active = FALSE;
  SHOW COLLECTIONS IN `customers/c1`;                     -- subcollections
  ```
  `BEGIN` … `COMMIT` collects changes into an atomic batch. No JOIN, GROUP BY or functions: Firestore does not support them. Compound filters may need an index, which Firestore reports with a link to create it.
- **Import/Export, dumps and backups** work as for the other databases; restoring replaces documents with the same id (`REPLACE INTO`).
- Table designer, users, server monitor and ER model are not shown for Firestore, which has no fixed schema.

### Firebase Realtime Database

Same model as Firestore: **top-level nodes** (e.g. `records`, `users`) are tables, their children are rows (`__id` = node key), fields are columns. A simple child (text, number) appears in the `__value` column.

- **Connection**: database URL (Firebase console › Realtime Database, above the data) and the same service account JSON key. When you load the key, NaviFox suggests the project's default URL; if the database is in another region it uses the address Firebase indicates.
- **Grid and SQL editor** as for Firestore. Nested lists are opened by path: ``SELECT * FROM `users/u1/favorites` ``. New keys are generated like `push()` keys.
- Grid saves and `BEGIN` … `COMMIT` become **a single multi-path update**, applied atomically.
- Without conditions, paging happens on the server (by key); filters and sorting on other fields read the node and are applied by NaviFox, so they are slower on very large nodes.

## Features

### Connections
- Folders and subfolders, free ordering with drag and drop, rename with F2.
- **Color** and **environment** (Development, Test, Production) for each connection: on production connections
  Navifox asks for confirmation before every change.
- Passwords encrypted with DPAPI on Windows and with a key kept in the desktop keyring on Linux; import and export of connections.
- Start page with recent connections and tables, **Ctrl+K command bar** to find any command, database or table.

### Data
- Editable grid with paging, filters, sorting from the header menu and explicit **transactions**.
- Row and column selection (also with Shift + arrows), copy as TSV, **INSERT** or **UPDATE**.
- **Form view**, text / hexadecimal / JSON / image field editor.
- **Down arrow on the last row of the last page** creates a new row and moves the cursor to the first editable field;
  a still-empty draft is reused.
- **Copy rows / Ctrl+Shift+C** (or Ctrl+C with whole rows selected) and **Paste rows / Ctrl+V** between tables:
  matching by name even with reordered columns, preservation of NULL, empty text and binary values, regeneration of automatic IDs
  and exclusion of computed fields. Unmatched columns, required fields and keys already present in the page are flagged.
  Rows are added to the grid and saved with **✓ / Ctrl+S**; tab-separated text from Excel is also supported.
- Foreign keys: pick the value from the linked table and open the referenced records.
- Field value editor **on the right or at the bottom**, as you prefer.
- Search in the table data and **search across the whole database**.
- Import (CSV, delimited text, Excel, JSON) and export (CSV, text, HTML, Excel, SQL, XML, JSON, Markdown), printing.
- In the Objects list you can select several tables with Ctrl/Shift or Ctrl+A and drop them with **Delete selected**, Del or the context menu.
  A single confirmation lists all the objects; dependencies from tables that are not selected are flagged before deletion.

**Import Wizard** imports into an existing table or creates a new table from CSV, delimited text, Excel `.xlsx` or JSON.
You can also start it without a table selected, or drag a file onto the table in the tree, in the Objects list
or in its data tab. Dragging onto the empty space of the list or onto the Tables category prepares a new table.
Dragging opens the wizard with the file and the destination already set: the import starts only with **Start**.

The steps let you choose encoding, delimiters, Excel sheet, header row, first and last data row,
date/time formats, decimal separator and binary encoding. For new tables you can review column names and types
suggested from the first 200 rows. Then come mapping, import mode, summary and results log.
Excel numeric cells and native dates keep their value; automatic IDs and computed columns are excluded from the mapping.

### SQL editor
- Highlighting, **autocompletion** of tables, columns and keywords with the typed letters highlighted, formatting, snippets.
- Run everything, the selection or the current statement; **EXPLAIN**; multiple results per script.
- Visual **Query Builder**, console, history log, **saved queries** in the library.
- **Charts** from results: bar, line, area, pie.
- **Safe mode**: confirmation for `UPDATE`/`DELETE` without `WHERE`, `DROP` and `TRUNCATE`.

With **Save / Ctrl+S** you choose the name of the query and find it right away in **Saved queries** under the current database.
Navifox creates the corresponding `.sql` file in the data folder, separated by connection and database; later saves
update the same query. **Save as** creates a copy, while **Export SQL file** lets you choose an external path.
Queries saved by previous versions are kept and converted to SQL files automatically.

### Activity log

**Tools › Activity log / Ctrl+L** keeps the statements executed by Navifox, including those generated by the grid,
by imports and by Data Transfer. Each activity has a sequence number, session, operation group, connection,
database, full SQL, parameters and outcome. The log is local (`%APPDATA%\Navifox\activities.db`) and is not cleared automatically.
The previous history is imported only once, keeping the original file.

For transfers, source, destination, options, steps, all INSERTs with their actual values,
constraints, COMMIT and ROLLBACK are stored. SQL blocks exported to file are also kept, distinguished from the commands executed on the server.
You can search by SQL, connection, database, session or operation, filter transfers and outcomes to verify,
view the details, load earlier activities and export the complete log for the filters as JSON.

**Export operation script** prepares, in the original order, the SQL of the group for the selected connection and database.
**Full database script** instead collects all the operations stored for that destination, even from different sessions;
exports to file stay commented out because they did not modify the source database.
Failed, uncertain and parameterized commands, and those from the previous history, stay commented out, with the information needed
to review them. The script must be checked before running it: rebuilding a database also requires a compatible starting base
and transactions must be respected. The log covers operations performed through Navifox and does not replace a server backup.

The command is logged before it runs: if the log cannot be written, the operation is stopped and reported.
Statements without an outcome after an abnormal shutdown are marked as **To verify**, without assuming they did not modify data.

### Artificial intelligence assistant
The assistant knows the structure of the connected database and works where it is needed, always as a proposal: changes
are reviewed before being applied and nothing is executed without confirmation (never on read-only connections).

![Query from a comment and assistant chat](docs/screenshots/assistente-ia.png)

- **SQL editor**: write the request in a comment (`-- customers in Milan with more than 3 orders`) and press **Ctrl+I**:
  the suggested query appears above the editor, **Tab** inserts it below the comment, **Esc** discards it.
  From the right-click menu in the editor, *Artificial intelligence*: explain the query, **fix the last error** (also from "Suggest a fix" in Messages),
  **convert to another dialect** (MySQL, PostgreSQL, SQL Server, SQLite), **explain the execution plan**
  with recommended indexes.
- **Server monitor**: "Why is it slow?" on the selected process and on slow queries, "Who is blocking whom?" on locks
  (it only explains, it does not kill sessions).
- **Structure**: from the table menu, *Artificial intelligence › Table review* and *Suggest comments*;
  from the database or schema menu, *Explain this database*. In the designer of a new table,
  **"Design with AI"** fills in fields, primary key and foreign keys starting from a description.
- **Data**: **"Filter with AI"** in the grid filter panel (the condition becomes an editable criterion),
  **"Suggest with AI"** in the test data generator, **"Detect with AI"** for personal fields to mask
  in transfers, **"Map with AI"** to match columns during import.

Only schema, SQL and file headers are sent to the model: **never the row data**.

It works with the provider you prefer (Tools › Options › SQL Assistant): **Claude** (Anthropic), **OpenAI**,
**Google Gemini**, **Mistral**, **Groq**, **OpenRouter**, **DeepSeek**, **xAI**, any service compatible with the OpenAI API
and **local models** with [Ollama](https://ollama.com/) or [LM Studio](https://lmstudio.ai/), with no key and without sending anything off the computer.
With the official **Claude Code**, **Codex CLI** or **Gemini CLI** installed you use your subscription, with no API key.
The "Load models" button reads the list of models directly from the provider.

The **third icon at the bottom right**, with the chatbot, opens a side chat: provider and model are chosen from the button
below the message (e.g. "Claude Code · default"), then you write your questions and continue the conversation. **Enter** sends the message, **Shift+Enter** starts a new line.
You can stop the response, copy it or start a new chat. The conversation stays in memory during
the session; whether the panel is open and its width are remembered across restarts too.

The chat sends messages to the selected provider. The **"Include current schema and query"** checkbox also shares
the dialect, the database structure and the editor text; it is off initially. Grid results
are not included automatically. The SQL assistant commands in the editor share the query and the structure.
Keys are stored encrypted on the computer, one per provider.

#### Using the CLIs with your own account

The assistant selector also offers **Codex CLI (ChatGPT account)**,
**Gemini CLI (Google account)** and **Claude Code (official CLI)**. NaviFox launches the official program
installed on the PC and uses its sign-in, without reading, copying or storing the CLI tokens.
The API modes remain available separately.

1. Install the CLI by following the official guide: [Codex](https://developers.openai.com/codex/cli/),
   [Gemini CLI](https://geminicli.com/docs/get-started/installation/),
   [Claude Code](https://code.claude.com/docs/en/setup).
2. Sign in from the terminal: `codex login` for ChatGPT; `gemini` and **Login with Google** for Google;
   `claude auth login` for Claude Code. Sign-in remains managed by the provider.
3. In the chat, choose the corresponding CLI entry. The `default` model uses the CLI's default choice;
   you can type a model supported by your account. For Codex, **Load models** also reads the account's catalog.
4. If the program is not in the PATH, set its path in **Configure CLI…**. On Windows, native executables
   and the official npm `.cmd` shims (which require Node.js) are supported.

The availability, limits, terms and billing of the account linked to the CLI always apply.
NaviFox's Codex transport requires ChatGPT sign-in, with no automatic fallback to API keys.
Gemini CLI and Claude Code keep their own authentication and billing modes: check them in the CLI before use.
No proxy of the subscription credentials is created and the binaries are neither bundled nor modified by NaviFox.
The [Claude Code rules](https://code.claude.com/docs/en/legal-and-compliance) distinguish using the official binary
with the user's own account from brokering credentials in third-party applications.

The chat sends the prompt and history over stdin and keeps the optional choice of sharing schema and query.
The CLI is started in a dedicated temporary folder, without passing it passwords or connection profiles.
Execution and editing tools are restricted for chat mode; the CLI also applies its own
settings and administrative rules. Codex uses ephemeral sessions and Claude Code disables session persistence;
for other data and logs the CLI's rules apply, in addition to the provider's.

### Database structure
- **Design table**: fields, indexes, foreign keys, triggers, options, comments, with a preview of the SQL statements.
- Editors for views, functions, procedures, triggers, events (MySQL) and sequences (PostgreSQL).
- **ER model**: automatic diagram, new relationships by dragging from a column to another table,
  deletion of relationships, new table from the diagram, **full SQL script of the model**, PNG export.

![Design table](docs/screenshots/progetta-tabella.png)

### Tools
- **Data transfer** between databases and connections of the same type, with a log of all statements and progress as a percentage.
- **Generate test data** from the table menu, the grid toolbar or Tools: editable rules per column,
  preview of the first 10 rows and of the SQL, reproducible seed, Italian names and codes, existing foreign key values.
  Automatic and computed columns are excluded; inserts run in a transaction and errors roll back the whole batch.
- In **Data transfer**, the **Mask recognized personal data** option replaces the fields identified by name and type
  in the copy or in the SQL file, leaving the source unchanged. Before starting it shows the affected fields; primary keys,
  relationship columns and unrecognized fields stay unchanged. It does not guarantee full anonymization:
  check the result before distributing it. Replacements are consistent within the same copy and change between transfers.
- **Synchronization** of structure and data with a preview of the differences.
- **Backup** (SQL dump) and restore, **automation** of scheduled queries, dumps and exports.
- **Server Monitor**: processes, variables, status, queries-per-second history and **slowest queries**.
- **Users and privileges** for MySQL/MariaDB and PostgreSQL.
- Favorites, table groups, workspaces and session restore, notifications, tab menus and shortcuts.

![Chart in the dark theme](docs/screenshots/grafico-tema-scuro.png)

## Installation

### Linux (Zorin OS, Ubuntu, Linux Mint)

For a 64-bit Intel/AMD PC, download `Navifox-VERSION-linux-x64.deb` from the
[Releases](https://github.com/Code965/Navifox/releases/latest), open it with a double click and choose **Install**.
NaviFox will appear in the applications menu. From the terminal you can use `sudo apt install ./Navifox-VERSION-linux-x64.deb`.
The .NET runtime is included and dependencies are handled by the system.

The package targets Zorin OS 17/18 and Ubuntu 22.04/24.04. Both Ubuntu bases are tested.
Passwords require the session keyring to be unlocked (GNOME Keyring/Secret Service) and `libsecret-tools`.
Data is stored in `~/.local/share/Navifox` or `$XDG_DATA_HOME/Navifox`.
Credentials encrypted on Windows must be re-entered on the new Linux system.

An **AppImage** is also available: make it executable and run it. If FUSE is not available you can use
`./FILENAME.AppImage --appimage-extract-and-run`. For details see [LEGGIMI-LINUX](packaging/linux/LEGGIMI-LINUX.txt).
AppImages use Linux automatic updates; for the `.deb` the app notifies you of the new version and offers to download the package.

### Windows

Download `Navifox-win-Setup.exe` from the [Releases](https://github.com/Code965/Navifox/releases) and run it.
There is no need to install .NET: the application includes it. Updates are downloaded and installed from the app
(**Help › Check for updates**, or automatically at startup).

Requirements: 64-bit Windows 10 or 11.

> The executables are not digitally signed yet: on first launch Windows SmartScreen may show
> "unknown publisher" (**More info › Run anyway**).

Application data (connections, settings, saved queries, backups) is stored in `%APPDATA%\Navifox`.

**Language:** the interface is available in Italian and English (*Preferences › Lingua · Language*; by default it follows the system language).

**Error reporting:** after an unexpected error Navifox shows an anonymous report (without user names, folders,
passwords, addresses or values) and, only if you choose "Report on GitHub", opens the issue already filled in. It can be turned off in Preferences.

## Building from source

You need the [.NET 10](https://dotnet.microsoft.com/download) SDK. You can install a local copy in the `.dotnet` folder
(excluded from git) with `dotnet-install.ps1`.

```powershell
dotnet build Navifox.sln
dotnet run --project App/Navifox.App.csproj
dotnet test Tests/Navifox.Tests.csproj
dotnet test AppTests/Navifox.AppTests.csproj
```

Integration tests against real servers are enabled with the `NAVIFOX_IT=1` environment variable and use temporary databases.

### Publishing a new version

Releases are automatic ([GitHub Actions](.github/workflows/release.yml)). Just create and push a tag:
the tag message becomes the release note (Markdown) that users see in the update window.

```powershell
git tag -a v1.4.0 -m "- New feature one`n- New feature two"
git push origin v1.4.0
```

GitHub builds and runs the tests on Windows and Linux, checks the Linux keyring and the PostgreSQL/MySQL drivers,
creates the Windows installer, `.deb` and AppImage, and installs and launches the packages on Ubuntu 22.04 and 24.04.
The release is made public after the checks complete, with separate update channels and SHA256 hashes.
From *Actions › Release › Run workflow* you can run a test build that publishes nothing.

#### Digital signing of the installer

The pipeline signs `Navifox.exe` and the Setup on its own as soon as the repository's *Settings › Secrets and variables › Actions* contain:

- **a code signing certificate** (.pfx): `SIGNING_CERT_PFX` (the file in Base64:
  `[Convert]::ToBase64String([IO.File]::ReadAllBytes("signing.pfx"))`) and `SIGNING_CERT_PASSWORD`;
- or **Azure Trusted Signing**: `AZURE_SIGNING_ENDPOINT`, `AZURE_SIGNING_ACCOUNT`, `AZURE_SIGNING_PROFILE`,
  `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`.

Without these secrets releases remain unsigned (Windows shows "unknown publisher").
Locally: `.\release.ps1 1.4.0 -SignParams '/f signing.pfx /p password /fd sha256 /tr http://timestamp.digicert.com /td sha256'`.

For a local build (without publishing) the [Velopack](https://velopack.io/) script is still available:

```powershell
.\release.ps1 1.4.0 -UpdateSource "https://github.com/Code965/Navifox" -Notes "What's new in this version"
```

On Linux, with .NET 10, Velopack 1.2.161 and the packaging tools installed:
`bash release-linux.sh VERSION /path/release-notes.md`.

### Project structure

| Folder | Contents |
|---|---|
| `Core` | models, SQL generation (Design table, schema objects), script splitting, query safety analysis |
| `Dialects` | one provider per database (MySQL, PostgreSQL, SQL Server, SQLite, Firestore, Realtime Database), SSH tunnel, encrypted connection store |
| `App` | Avalonia interface (MVVM), services, SQL assistant, updates |
| `Tests` | xUnit tests |

## Contributing

Bug reports and suggestions are welcome in the [Issues](https://github.com/Code965/Navifox/issues).
For code changes, open a pull request: make sure it builds without errors and that `dotnet test` passes.

## License

Navifox is free software distributed under the **GNU General Public License v3.0**: you can use, study,
modify and redistribute it, provided that distributed modified versions remain under the same license.
Full text in [`LICENSE`](LICENSE); the libraries used and their licenses are listed in
[`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).

MySQL, MariaDB, PostgreSQL, SQL Server, SQLite, Firebase, Firestore and the other names mentioned are trademarks of their respective owners;
Navifox is not affiliated with or endorsed by them.
