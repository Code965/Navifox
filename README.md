<p align="center">
  <img src="docs/logo.png" alt="NaviFox" height="72">
</p>

<p align="center">
  <b>Il client desktop per database relazionali, in italiano.</b><br>
  MySQL · MariaDB · PostgreSQL · SQL Server · SQLite · Firebase Firestore · Firebase Realtime Database — da un'unica finestra.
</p>

<p align="center"><b>Italiano</b> · <a href="README.en.md">English</a></p>

<p align="center">
  <a href="https://code965.github.io/Navifox/"><b>Sito web</b></a> ·
  <a href="https://github.com/Code965/Navifox/releases/latest/download/Navifox-win-Setup.exe"><b>Scarica per Windows</b></a> ·
  <a href="https://github.com/Code965/Navifox/releases/latest"><b>Scarica per Linux</b></a>
</p>

<p align="center">
  <a href="LICENSE"><img alt="Licenza GPL-3.0" src="https://img.shields.io/badge/licenza-GPL--3.0-E8590C"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="Windows" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4">
  <img alt="Linux" src="https://img.shields.io/badge/Linux-Zorin%20%7C%20Ubuntu-E8590C">
</p>

---

Navifox è un'applicazione desktop per **esplorare, progettare, interrogare e amministrare** database relazionali.
Unisce in un'interfaccia moderna (tema chiaro e scuro, palette arancione) gli strumenti di tutti i giorni:
albero delle connessioni, griglia dati modificabile, editor SQL con autocompletamento, progettazione delle tabelle,
modello ER, trasferimento e sincronizzazione dei dati, backup, monitor del server e un assistente basato sull'intelligenza artificiale (Claude, OpenAI, Gemini, i CLI ufficiali con il tuo abbonamento o modelli locali).

È scritto in C# con [.NET 10](https://dotnet.microsoft.com/) e [Avalonia](https://avaloniaui.net/), interamente in italiano.

![Modello ER](docs/screenshots/modello-er.png)

## Database supportati

| Database | Varianti e servizi compatibili | Note |
|---|---|---|
| **MySQL / MariaDB** | TiDB, Amazon Aurora MySQL | eventi pianificati, utenti e privilegi |
| **PostgreSQL** | Supabase, Neon, Amazon Aurora PostgreSQL, CockroachDB, TimescaleDB | schemi, sequenze, funzioni e procedure, utenti e ruoli |
| **SQL Server** | Azure SQL Database | autenticazione SQL o di Windows, istanze con nome (`server\ISTANZA`), script con `GO` |
| **SQLite** | file `.db`, `.sqlite`, `.sqlite3` | modifica della struttura con ricostruzione sicura della tabella |
| **Firebase Firestore** | Google Cloud Firestore, emulatore della Firebase Local Emulator Suite | collezioni come tabelle, SQL ridotto tradotto in query Firestore, salvataggi in batch atomici |
| **Firebase Realtime Database** | istanze in tutte le regioni, emulatore della Firebase Local Emulator Suite | nodi di primo livello come tabelle, stesso SQL ridotto di Firestore, salvataggi con un aggiornamento multi-percorso atomico |

Le connessioni possono passare da un **tunnel SSH** (password o chiave privata, con verifica dell'impronta del server) e usare **SSL/TLS**.

### Firebase Firestore

Firestore è un database documentale: NaviFox lo mostra come un database con le **collezioni al posto delle tabelle**.

- **Connessione**: ID del progetto e chiave JSON del service account (Firebase › Impostazioni progetto › Account di servizio › Genera nuova chiave privata), salvata cifrata come una password. Senza chiave si usano le credenziali predefinite di Google (`gcloud auth application-default login`). Database facoltativo (vuoto = `(default)`) ed emulatore facoltativo (`localhost:8080`).
- **Griglia**: la colonna `__id` è l'id del documento; i campi di primo livello sono rilevati dai primi 200 documenti. Mappe e array si vedono e si modificano come JSON, i timestamp come date, i geopoint come `lat, lng`. I salvataggi della griglia sono applicati in un **unico batch atomico** (fino a 500 modifiche).
- **Editor SQL** con un SQL ridotto, tradotto in query Firestore:
  ```sql
  SELECT * FROM `clienti` WHERE `indirizzo.citta` = 'Roma' AND eta >= 18 ORDER BY eta DESC LIMIT 50;
  SELECT COUNT(*) FROM ordini WHERE stato IN ('aperto', 'spedito');
  SELECT * FROM clienti WHERE nome LIKE 'Ros%';          -- LIKE solo per prefisso
  SELECT * FROM prodotti WHERE ARRAY_CONTAINS(tag, 'vip');
  INSERT INTO clienti (__id, nome, creato, posizione) VALUES ('c1', 'Rossi', TIMESTAMP '2025-01-31T10:00:00Z', GEOPOINT(41.9, 12.5));
  UPDATE clienti SET indirizzo.citta = 'Napoli' WHERE __id = 'c1';
  DELETE FROM clienti WHERE attivo = FALSE;
  SHOW COLLECTIONS IN `clienti/c1`;                       -- sottocollezioni
  ```
  `BEGIN` … `COMMIT` raccoglie le modifiche in un batch atomico. Niente JOIN, GROUP BY o funzioni: Firestore non li supporta. I filtri composti possono richiedere un indice, che Firestore segnala con il link per crearlo.
- **Import/Export, dump e backup** funzionano come per gli altri database; il ripristino sostituisce i documenti con lo stesso id (`REPLACE INTO`).
- Progettazione tabelle, utenti, monitor del server e modello ER non compaiono per Firestore, che non ha uno schema fisso.

### Firebase Realtime Database

Stesso modello di Firestore: i **nodi di primo livello** (es. `vinili`, `utenti`) sono le tabelle, i loro figli le righe (`__id` = chiave del nodo), i campi le colonne. Un figlio semplice (testo, numero) compare nella colonna `__value`.

- **Connessione**: URL del database (console Firebase › Realtime Database, in cima ai dati) e la stessa chiave JSON del service account. Caricando la chiave NaviFox propone l'URL predefinito del progetto; se il database è in un'altra regione usa l'indirizzo indicato da Firebase.
- **Griglia ed editor SQL** come per Firestore. Le sottoliste si aprono con il percorso: ``SELECT * FROM `utenti/u1/preferiti` ``. Le chiavi nuove sono generate come quelle di `push()`.
- I salvataggi della griglia e `BEGIN` … `COMMIT` diventano **un solo aggiornamento multi-percorso**, applicato in modo atomico.
- Senza condizioni la paginazione avviene sul server (per chiave); filtri e ordinamenti sugli altri campi leggono il nodo e vengono applicati da NaviFox, quindi su nodi molto grandi sono più lenti.

## Funzionalità

### Connessioni
- Cartelle e sottocartelle, ordine libero con trascinamento, rinomina con F2.
- **Colore** e **ambiente** (Sviluppo, Test, Produzione) per ogni connessione: sulle connessioni di produzione
  Navifox chiede conferma prima di ogni modifica.
- Password cifrate con DPAPI su Windows e con una chiave custodita nel portachiavi del desktop su Linux; importazione ed esportazione delle connessioni.
- Pagina iniziale con connessioni e tabelle recenti, **barra comandi Ctrl+K** per trovare qualsiasi comando, database o tabella.

### Dati
- Griglia modificabile con paginazione, filtri, ordinamento dal menu dell'intestazione e **transazioni** esplicite.
- Selezione di righe e colonne (anche con Maiusc + frecce), copia come TSV, **INSERT** o **UPDATE**.
- **Vista modulo**, editor di campo testo / esadecimale / JSON / immagine.
- **Freccia giù sull'ultima riga dell'ultima pagina** crea una nuova riga e porta il cursore al primo campo modificabile;
  una bozza ancora vuota viene riutilizzata.
- **Copia righe / Ctrl+Maiusc+C** (oppure Ctrl+C con righe intere selezionate) e **Incolla righe / Ctrl+V** tra tabelle:
  abbinamento per nome anche con colonne riordinate, conservazione di NULL, testo vuoto e binari, rigenerazione degli ID automatici
  ed esclusione dei campi calcolati. Colonne non corrispondenti, campi obbligatori e chiavi già presenti nella pagina vengono segnalati.
  Le righe sono aggiunte alla griglia e si salvano con **✓ / Ctrl+S**; è supportato anche il testo separato da tabulazioni da Excel.
- Chiavi esterne: scelta del valore dalla tabella collegata e apertura dei record riferiti.
- Editor del valore del campo **a destra o in basso**, a scelta.
- Ricerca nei dati della tabella e **ricerca in tutto il database**.
- Import (CSV, testo delimitato, Excel, JSON) ed export (CSV, testo, HTML, Excel, SQL, XML, JSON, Markdown), stampa.
- Nell'elenco Oggetti puoi selezionare più tabelle con Ctrl/Maiusc o Ctrl+A ed eliminarle con **Elimina selezionate**, Canc o il menu contestuale.
  Una sola conferma elenca tutti gli oggetti; le dipendenze da tabelle non selezionate vengono segnalate prima dell'eliminazione.

**Import Wizard** importa in una tabella esistente oppure crea una nuova tabella da CSV, testo delimitato, Excel `.xlsx` o JSON.
Puoi avviarlo anche senza una tabella selezionata, oppure trascinare un file sulla tabella nell'albero, nell'elenco Oggetti
o nella sua scheda dati. Trascinando sullo spazio libero dell'elenco o sulla categoria Tabelle si prepara una nuova tabella.
Il trascinamento apre il wizard con il file e la destinazione già impostati: l'importazione parte soltanto con **Avvia**.

I passaggi permettono di scegliere codifica, delimitatori, foglio Excel, riga delle intestazioni, prima e ultima riga dati,
formati di data/ora, separatore decimale e codifica binaria. Per le nuove tabelle puoi rivedere nomi e tipi delle colonne
suggeriti dalle prime 200 righe. Seguono mappatura, modalità di importazione, riepilogo e registro degli esiti.
Le celle numeriche e le date native di Excel conservano il proprio valore; gli ID automatici e le colonne calcolate sono esclusi dalla mappatura.

### Editor SQL
- Evidenziazione, **autocompletamento** di tabelle, colonne e parole chiave con le lettere digitate evidenziate, formattazione, snippet.
- Esecuzione di tutto, della selezione o dell'istruzione corrente; **EXPLAIN**; più risultati per script.
- **Query Builder** visuale, console, registro cronologia, **query salvate** nella libreria.
- **Grafici** dai risultati: barre, linee, area, torta.
- **Modalità sicura**: conferma per `UPDATE`/`DELETE` senza `WHERE`, `DROP` e `TRUNCATE`.

Con **Salva / Ctrl+S** scegli il nome della query e la ritrovi subito in **Query salvate** sotto il database corrente.
Navifox crea il relativo file `.sql` nella cartella dati, separato per connessione e database; i salvataggi successivi
aggiornano la stessa query. **Salva con nome** crea una copia, mentre **Esporta file SQL** permette di scegliere un percorso esterno.
Le query salvate dalle versioni precedenti vengono mantenute e convertite in file SQL automaticamente.

### Registro attività

**Strumenti › Registro attività / Ctrl+L** conserva le istruzioni eseguite da Navifox, comprese quelle generate dalla griglia,
dalle importazioni e da Data Transfer. Ogni attività ha un numero progressivo, sessione, gruppo di operazione, connessione,
database, SQL completo, parametri ed esito. Il registro è locale (`%APPDATA%\Navifox\activities.db`) e non viene svuotato automaticamente.
La cronologia precedente viene importata una sola volta, mantenendo il file originale.

Nei trasferimenti vengono archiviati origine, destinazione, opzioni, passaggi, tutti gli INSERT con i valori effettivi,
vincoli, COMMIT e ROLLBACK. Sono conservati anche i blocchi SQL esportati su file, distinguendoli dai comandi eseguiti sul server.
Puoi cercare per SQL, connessione, database, sessione o operazione, filtrare trasferimenti ed esiti da verificare,
consultare i dettagli, caricare le attività precedenti ed esportare il registro completo dei filtri in JSON.

**Esporta script operazione** prepara, nell'ordine originale, lo SQL del gruppo per la connessione e il database selezionati.
**Script completo del database** raccoglie invece tutte le operazioni archiviate per quella destinazione, anche di sessioni diverse;
le esportazioni su file restano commentate perché non hanno modificato il database sorgente.
I comandi falliti, incerti, parametrici e quelli dello storico precedente restano commentati, con le informazioni necessarie
per rivederli. Lo script va controllato prima di eseguirlo: per ricostruire un database serve anche una base iniziale compatibile
e vanno rispettate le transazioni. Il registro copre le operazioni fatte tramite Navifox e non sostituisce un backup del server.

Il comando viene registrato prima dell'esecuzione: se il registro non è scrivibile, l'operazione viene fermata e segnalata.
Le istruzioni senza esito dopo una chiusura anomala vengono indicate come **Da verificare**, senza presumere che non abbiano modificato dati.

### Assistente con l'intelligenza artificiale
L'assistente conosce la struttura del database collegato e lavora dove serve, sempre proponendo: le modifiche
si rivedono prima di applicarle e niente viene eseguito senza conferma (mai sulle connessioni in sola lettura).

![Query dal commento e chat dell'assistente](docs/screenshots/assistente-ia.png)

- **Editor SQL**: scrivi la richiesta in un commento (`-- clienti di Milano con più di 3 ordini`) e premi **Ctrl+I**:
  la query proposta compare sopra l'editor, **Tab** la inserisce sotto il commento, **Esc** la scarta.
  Dal tasto destro nell'editor, *Intelligenza artificiale*: spiega la query, **correggi l'ultimo errore** (anche da «Proponi correzione» nei Messaggi),
  **converti in un altro dialetto** (MySQL, PostgreSQL, SQL Server, SQLite), **spiega il piano di esecuzione**
  con gli indici consigliati.
- **Monitor del server**: «Perché è lenta?» sul processo selezionato e sulle query lente, «Chi blocca chi?» sui blocchi
  (spiega soltanto, non termina sessioni).
- **Struttura**: dal menu della tabella, *Intelligenza artificiale › Revisione della tabella* e *Proponi i commenti*;
  dal menu del database o dello schema, *Spiega questo database*. Nel designer di una nuova tabella,
  **«Proponi con l'IA»** compila campi, chiave primaria e chiavi esterne a partire da una descrizione.
- **Dati**: **«Filtra con l'IA»** nel pannello filtro della griglia (la condizione diventa un criterio modificabile),
  **«Suggerisci con l'IA»** nel generatore di dati di prova, **«Rileva con l'IA»** per i campi personali da mascherare
  nei trasferimenti, **«Associa con l'IA»** per abbinare le colonne nell'importazione.

Al modello vanno solo schema, SQL e intestazioni dei file: **mai i dati delle righe**.

Funziona con il fornitore che preferisci (Strumenti › Opzioni › Assistente SQL): **Claude** (Anthropic), **OpenAI**,
**Google Gemini**, **Mistral**, **Groq**, **OpenRouter**, **DeepSeek**, **xAI**, qualsiasi servizio compatibile con l'API OpenAI
e i **modelli in locale** con [Ollama](https://ollama.com/) o [LM Studio](https://lmstudio.ai/), senza chiave e senza inviare nulla fuori dal computer.
Con i CLI ufficiali **Claude Code**, **Codex CLI** o **Gemini CLI** installati usi il tuo abbonamento, senza chiave API.
Il pulsante «Carica modelli» legge l'elenco dei modelli direttamente dal fornitore.

La **terza icona in basso a destra**, con il chatbot, apre una chat laterale: fornitore e modello si scelgono dal pulsante
sotto il messaggio (es. «Claude Code · default»), poi scrivi le domande e continui la conversazione. **Invio** invia il messaggio, **Maiusc+Invio** va a capo.
Puoi interrompere la risposta, copiarla o iniziare una nuova chat. La conversazione resta in memoria durante
la sessione; apertura e larghezza del pannello vengono ricordate anche al riavvio.

La chat invia i messaggi al fornitore selezionato. La spunta **«Includi schema e query correnti»** condivide anche
il dialetto, la struttura del database e il testo dell'editor; è disattivata inizialmente. I risultati delle griglie
non vengono inclusi automaticamente. I comandi dell'assistente SQL nell'editor condividono la query e la struttura.
Le chiavi sono salvate cifrate sul computer, una per fornitore.

#### Usare i CLI con il proprio account

Nel selettore dell'assistente sono disponibili anche **Codex CLI (account ChatGPT)**,
**Gemini CLI (account Google)** e **Claude Code (CLI ufficiale)**. NaviFox avvia il programma ufficiale
installato sul PC e usa il suo accesso, senza leggere, copiare o salvare i token del CLI.
Le modalità API rimangono disponibili separatamente.

1. Installa il CLI seguendo la guida ufficiale: [Codex](https://developers.openai.com/codex/cli/),
   [Gemini CLI](https://geminicli.com/docs/get-started/installation/),
   [Claude Code](https://code.claude.com/docs/en/setup).
2. Accedi dal terminale: `codex login` per ChatGPT; `gemini` e **Login with Google** per Google;
   `claude auth login` per Claude Code. L'accesso resta gestito dal fornitore.
3. Nella chat scegli la corrispondente voce CLI. Il modello `default` usa la scelta predefinita del CLI;
   puoi scrivere un modello supportato dal tuo account. Per Codex, **Carica modelli** legge anche il catalogo dell'account.
4. Se il programma non è nel PATH, indica il percorso in **Configura CLI…**. Su Windows sono supportati
   gli eseguibili nativi e gli shim npm ufficiali `.cmd` (richiedono Node.js).

Si applicano sempre disponibilità, limiti, condizioni e modalità di fatturazione dell'account collegato al CLI.
Per il trasporto Codex di NaviFox è richiesto l'accesso ChatGPT, senza ripiego automatico su chiavi API.
Gemini CLI e Claude Code mantengono le proprie modalità di autenticazione e fatturazione: controllale nel CLI prima dell'uso.
Non viene creato un proxy delle credenziali dell'abbonamento e i binari non sono inclusi né modificati da NaviFox.
Le [regole Claude Code](https://code.claude.com/docs/en/legal-and-compliance) distinguono l'uso del binario ufficiale
con l'account dell'utente dall'intermediazione di credenziali in applicazioni terze.

La chat invia prompt e cronologia su stdin e mantiene la scelta facoltativa di condividere schema e query.
Il CLI viene avviato in una cartella temporanea dedicata, senza passargli password o profili delle connessioni.
Gli strumenti di esecuzione e modifica sono limitati per la modalità chat; il CLI applica anche le proprie
impostazioni e regole amministrative. Codex usa sessioni effimere e Claude Code disattiva la persistenza della sessione;
per gli altri dati e log si applicano le regole del CLI, oltre a quelle del fornitore.

### Struttura del database
- **Progetta tabella**: campi, indici, chiavi esterne, trigger, opzioni, commenti, con anteprima delle istruzioni SQL.
- Editor di viste, funzioni, procedure, trigger, eventi (MySQL) e sequenze (PostgreSQL).
- **Modello ER**: diagramma automatico, nuove relazioni trascinando da una colonna a un'altra tabella,
  eliminazione delle relazioni, nuova tabella dal diagramma, **script SQL completo del modello**, esportazione PNG.

![Progetta tabella](docs/screenshots/progetta-tabella.png)

### Strumenti
- **Trasferimento dati** tra database e connessioni dello stesso tipo, con registro di tutte le istruzioni e avanzamento in percentuale.
- **Genera dati di prova** dal menu della tabella, dalla barra della griglia o da Strumenti: regole modificabili per colonna,
  anteprima delle prime 10 righe e dello SQL, seme riproducibile, nomi e codici italiani, valori delle chiavi esterne già presenti.
  Le colonne automatiche e calcolate sono escluse; gli inserimenti avvengono in transazione e gli errori annullano l'intero lotto.
- Nel **Trasferimento dati**, l'opzione **Maschera i dati personali riconosciuti** sostituisce i campi individuati per nome e tipo
  nella copia o nel file SQL, lasciando invariata l'origine. Prima dell'avvio mostra i campi interessati; chiavi primarie,
  colonne delle relazioni e campi non riconosciuti restano invariati. Non garantisce l'anonimizzazione completa:
  controlla il risultato prima di distribuirlo. I sostituti sono coerenti nella stessa copia e cambiano tra trasferimenti.
- **Sincronizzazione** di struttura e dati con anteprima delle differenze.
- **Backup** (dump SQL) e ripristino, **automazione** di query, dump ed esportazioni pianificate.
- **Server Monitor**: processi, variabili, stato, storico delle query al secondo e **query più lente**.
- **Utenti e privilegi** per MySQL/MariaDB e PostgreSQL.
- Preferiti, gruppi di tabelle, aree di lavoro e ripristino della sessione, notifiche, menu e scorciatoie per le schede.

![Grafico nel tema scuro](docs/screenshots/grafico-tema-scuro.png)

## Installazione

### Linux (Zorin OS, Ubuntu, Linux Mint)

Per un PC Intel/AMD a 64 bit scarica `Navifox-VERSIONE-linux-x64.deb` dalle
[Release](https://github.com/Code965/Navifox/releases/latest), aprilo con un doppio clic e scegli **Installa**.
NaviFox comparirà nel menu applicazioni. Dal terminale puoi usare `sudo apt install ./Navifox-VERSIONE-linux-x64.deb`.
Il runtime .NET è incluso e le dipendenze vengono gestite dal sistema.

Il pacchetto è destinato a Zorin OS 17/18 e Ubuntu 22.04/24.04. Sono verificate entrambe le basi Ubuntu.
Le password richiedono il portachiavi della sessione sbloccato (GNOME Keyring/Secret Service) e `libsecret-tools`.
I dati si trovano in `~/.local/share/Navifox` oppure `$XDG_DATA_HOME/Navifox`.
Le credenziali cifrate su Windows devono essere reinserite sul nuovo sistema Linux.

È disponibile anche una **AppImage**: rendila eseguibile e avviala. Se FUSE non è disponibile puoi usare
`./NOMEFILE.AppImage --appimage-extract-and-run`. Per i dettagli vedi [LEGGIMI-LINUX](packaging/linux/LEGGIMI-LINUX.txt).
Le AppImage usano gli aggiornamenti automatici Linux; per il `.deb` l'app segnala la nuova versione e propone il download del pacchetto.

### Windows

Scarica `Navifox-win-Setup.exe` dalle [Release](https://github.com/Code965/Navifox/releases) ed eseguilo.
Non serve installare .NET: l'applicazione lo include. Gli aggiornamenti si scaricano e si installano dall'app
(**Aiuto › Verifica aggiornamenti**, oppure automaticamente all'avvio).

Requisiti: Windows 10 o 11 a 64 bit.

> Gli eseguibili non sono ancora firmati digitalmente: al primo avvio Windows SmartScreen può mostrare
> «editore sconosciuto» (**Ulteriori informazioni › Esegui comunque**).

I dati dell'applicazione (connessioni, impostazioni, query salvate, backup) si trovano in `%APPDATA%\Navifox`.

**Lingua:** l'interfaccia è in italiano e in inglese (*Preferenze › Lingua · Language*; in automatico segue la lingua del sistema).

**Segnalazione errori:** dopo un errore imprevisto Navifox mostra un rapporto anonimo (senza nomi utente, cartelle,
password, indirizzi o valori) e, solo se scegli «Segnala su GitHub», apre la segnalazione già compilata. Si disattiva in Preferenze.

## Compilare dai sorgenti

Serve l'SDK [.NET 10](https://dotnet.microsoft.com/download). Puoi installarne una copia locale nella cartella `.dotnet`
(esclusa da git) con `dotnet-install.ps1`.

```powershell
dotnet build Navifox.sln
dotnet run --project App/Navifox.App.csproj
dotnet test Tests/Navifox.Tests.csproj
dotnet test AppTests/Navifox.AppTests.csproj
```

I test di integrazione con server reali si attivano con la variabile d'ambiente `NAVIFOX_IT=1` e usano database temporanei.

### Pubblicare una nuova versione

Le release sono automatiche ([GitHub Actions](.github/workflows/release.yml)). Basta creare e inviare un tag:
il messaggio del tag diventa la nota di rilascio (Markdown) che gli utenti vedono nella finestra di aggiornamento.

```powershell
git tag -a v1.4.0 -m "- Novità uno`n- Novità due"
git push origin v1.4.0
```

GitHub compila ed esegue i test su Windows e Linux, verifica il portachiavi Linux e i driver PostgreSQL/MySQL,
crea installer Windows, `.deb` e AppImage, installa e avvia i pacchetti su Ubuntu 22.04 e 24.04.
La release viene resa pubblica dopo il completamento dei controlli, con canali di aggiornamento separati e hash SHA256.
Da *Actions › Release › Run workflow* si può fare una build di prova che non pubblica nulla.

#### Firma digitale dell'installer

La pipeline firma `Navifox.exe` e il Setup da sola appena nei *Settings › Secrets and variables › Actions* del repository c'è:

- **un certificato di firma del codice** (.pfx): `SIGNING_CERT_PFX` (il file in Base64:
  `[Convert]::ToBase64String([IO.File]::ReadAllBytes("firma.pfx"))`) e `SIGNING_CERT_PASSWORD`;
- oppure **Azure Trusted Signing**: `AZURE_SIGNING_ENDPOINT`, `AZURE_SIGNING_ACCOUNT`, `AZURE_SIGNING_PROFILE`,
  `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`.

Senza questi segreti le release restano non firmate (Windows mostra «editore sconosciuto»).
In locale: `.\release.ps1 1.4.0 -SignParams '/f firma.pfx /p password /fd sha256 /tr http://timestamp.digicert.com /td sha256'`.

Per una build locale (senza pubblicare) resta disponibile lo script [Velopack](https://velopack.io/):

```powershell
.\release.ps1 1.4.0 -UpdateSource "https://github.com/Code965/Navifox" -Notes "Novità della versione"
```

Su Linux, con .NET 10, Velopack 1.2.161 e gli strumenti di packaging installati:
`bash release-linux.sh VERSIONE /percorso/release-notes.md`.

### Struttura del progetto

| Cartella | Contenuto |
|---|---|
| `Core` | modelli, generazione SQL (Progetta tabella, oggetti di schema), divisione degli script, analisi di sicurezza delle query |
| `Dialects` | un provider per ogni database (MySQL, PostgreSQL, SQL Server, SQLite, Firestore, Realtime Database), tunnel SSH, archivio cifrato delle connessioni |
| `App` | interfaccia Avalonia (MVVM), servizi, assistente SQL, aggiornamenti |
| `Tests` | test xUnit |

## Contribuire

Segnalazioni e proposte sono benvenute nelle [Issue](https://github.com/Code965/Navifox/issues).
Per le modifiche al codice apri una pull request: compila senza errori e fai passare `dotnet test`.

## Licenza

Navifox è software libero distribuito con licenza **GNU General Public License v3.0**: puoi usarlo, studiarlo,
modificarlo e ridistribuirlo, a condizione che le versioni modificate distribuite restino sotto la stessa licenza.
Testo completo in [`LICENSE`](LICENSE); le librerie usate e le loro licenze sono elencate in
[`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).

MySQL, MariaDB, PostgreSQL, SQL Server, SQLite, Firebase, Firestore e gli altri nomi citati sono marchi dei rispettivi proprietari;
Navifox non è affiliato né approvato da loro.
