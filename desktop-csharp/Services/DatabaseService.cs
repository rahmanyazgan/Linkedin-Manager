using System.Globalization;
using System.IO;
using LinkedInManager.Models;
using Microsoft.Data.Sqlite;

namespace LinkedInManager.Services;

public class DatabaseService
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public string DbPath { get; }

    public DatabaseService(string dbPath)
    {
        DbPath = dbPath;
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory);
        _connectionString = $"Data Source={dbPath};Cache=Shared";
        EnsureSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY; PRAGMA cache_size = -16000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void EnsureSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA temp_store = MEMORY;
            PRAGMA cache_size = -16000;
            CREATE TABLE IF NOT EXISTS Connections (
                Key TEXT PRIMARY KEY,
                RowIndex INTEGER NOT NULL,
                FirstName TEXT NOT NULL DEFAULT '',
                LastName TEXT NOT NULL DEFAULT '',
                Url TEXT NOT NULL DEFAULT '',
                Company TEXT NOT NULL DEFAULT '',
                Position TEXT NOT NULL DEFAULT '',
                ConnectedOnRaw TEXT NOT NULL DEFAULT '',
                Status INTEGER NOT NULL DEFAULT 0,
                GroupName TEXT NOT NULL DEFAULT '',
                Note TEXT NOT NULL DEFAULT '',
                Location TEXT NOT NULL DEFAULT '',
                Headline TEXT NOT NULL DEFAULT '',
                RemovedAt TEXT NOT NULL DEFAULT '',
                MessageCount INTEGER NOT NULL DEFAULT 0,
                LastMessageDate TEXT NOT NULL DEFAULT '',
                EndorsementCount INTEGER NOT NULL DEFAULT 0,
                InvitationDirection TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX IF NOT EXISTS IX_Connections_Status ON Connections(Status);
            CREATE TABLE IF NOT EXISTS Invitations (
                Key TEXT PRIMARY KEY,
                Direction TEXT NOT NULL DEFAULT '',
                PersonName TEXT NOT NULL DEFAULT '',
                ProfileUrl TEXT NOT NULL DEFAULT '',
                SentAtRaw TEXT NOT NULL DEFAULT '',
                SentTicks INTEGER NOT NULL DEFAULT 0,
                Message TEXT NOT NULL DEFAULT '',
                Status INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS IX_Invitations_Direction ON Invitations(Direction);
        ";
        cmd.ExecuteNonQuery();

        EnsureInteractionColumns(conn);
    }

    private static void EnsureInteractionColumns(SqliteConnection conn)
    {
        var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA table_info(Connections);";
            using var reader = pragma.ExecuteReader();
            while (reader.Read())
                existingCols.Add(reader.GetString(1));
        }

        (string Name, string Definition)[] required =
        [
            ("MessageCount", "INTEGER NOT NULL DEFAULT 0"),
            ("LastMessageDate", "TEXT NOT NULL DEFAULT ''"),
            ("EndorsementCount", "INTEGER NOT NULL DEFAULT 0"),
            ("InvitationDirection", "TEXT NOT NULL DEFAULT ''")
        ];

        foreach (var (name, def) in required)
        {
            if (existingCols.Contains(name)) continue;
            using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE Connections ADD COLUMN {name} {def};";
            alter.ExecuteNonQuery();
        }
    }

    public int GetCount() => GetCountCore();

    public Task<int> GetCountAsync(CancellationToken ct = default) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return GetCountCore();
        }, ct);

    public int CleanupClosedAccounts() => RunWrite(CleanupClosedAccountsCore);

    public Task<int> CleanupClosedAccountsAsync(CancellationToken ct = default) =>
        RunWriteAsync(CleanupClosedAccountsCore, ct);

    public (int Added, int Existing) ImportFromCsv(string csvPath)
    {
        var csvItems = CsvService.LoadConnections(csvPath);
        return RunWrite(() => InsertItemsCore(csvItems, CancellationToken.None));
    }

    public async Task<(int Added, int Existing)> ImportFromCsvAsync(string csvPath, CancellationToken ct = default)
    {
        var csvItems = await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return CsvService.LoadConnections(csvPath);
        }, ct).ConfigureAwait(false);

        return await RunWriteAsync(() => InsertItemsCore(csvItems, ct), ct).ConfigureAwait(false);
    }

    public async Task BackupDatabaseAsync(string destinationPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string fullDest = Path.GetFullPath(destinationPath);
        string fullSrc = Path.GetFullPath(DbPath);
        if (string.Equals(fullDest, fullSrc, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Yedek hedefi mevcut veritabanı dosyası ile aynı olamaz.");

        await RunWriteAsync(() =>
        {
            string? destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);

            if (File.Exists(fullDest)) File.Delete(fullDest);
            if (File.Exists(fullDest + "-wal")) File.Delete(fullDest + "-wal");
            if (File.Exists(fullDest + "-shm")) File.Delete(fullDest + "-shm");

            using var source = OpenConnection();
            using var destination = new SqliteConnection($"Data Source={fullDest};Pooling=False");
            destination.Open();
            source.BackupDatabase(destination);
        }, ct).ConfigureAwait(false);
    }

    public async Task<(int Matched, int Messages, int Endorsements, int Invitations)> ImportInteractionsFromFolderAsync(
        string folderPath,
        CancellationToken ct = default)
    {
        var statsBySlug = await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return CsvService.ParseInteractionFolder(folderPath);
        }, ct).ConfigureAwait(false);

        if (statsBySlug.Count == 0)
            return (0, 0, 0, 0);

        return await RunWriteAsync(() => ApplyInteractionsCore(statsBySlug, ct), ct).ConfigureAwait(false);
    }

    public List<ConnectionItem> LoadAll() => LoadAllCore(CancellationToken.None);

    public Task<List<ConnectionItem>> LoadAllAsync(CancellationToken ct = default) =>
        Task.Run(() => LoadAllCore(ct), ct);

    public void UpdateItems(IEnumerable<ConnectionItem> items)
    {
        var snapshot = SnapshotUpdates(items);
        if (snapshot.Count == 0) return;
        RunWrite(() => UpdateRowsCore(snapshot, CancellationToken.None));
    }

    public Task UpdateItemsAsync(IEnumerable<ConnectionItem> items, CancellationToken ct = default)
    {
        var snapshot = SnapshotUpdates(items);
        return snapshot.Count == 0
            ? Task.CompletedTask
            : RunWriteAsync(() => UpdateRowsCore(snapshot, ct), ct);
    }

    public void DeleteItems(IEnumerable<ConnectionItem> items)
    {
        var keys = items.Select(x => x.Key).ToList();
        if (keys.Count == 0) return;
        RunWrite(() => DeleteKeysCore(keys, CancellationToken.None));
    }

    public Task DeleteItemsAsync(IEnumerable<ConnectionItem> items, CancellationToken ct = default)
    {
        var keys = items.Select(x => x.Key).ToList();
        return keys.Count == 0
            ? Task.CompletedTask
            : RunWriteAsync(() => DeleteKeysCore(keys, ct), ct);
    }

    public Task<(int Added, int Updated)> ImportInvitationsAsync(string filePath, CancellationToken ct = default) =>
        RunWriteAsync(() =>
        {
            var parsed = CsvService.ParseInvitationsFromFile(filePath);
            if (parsed.Count == 0) return (0, 0);

            int added = 0, updated = 0;
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var existingKeys = new HashSet<string>(StringComparer.Ordinal);
            using (var q = conn.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT Key FROM Invitations;";
                using var r = q.ExecuteReader();
                while (r.Read()) existingKeys.Add(r.GetString(0));
            }

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO Invitations (Key, Direction, PersonName, ProfileUrl, SentAtRaw, SentTicks, Message, Status)
                VALUES ($key, $dir, $name, $url, $sent, $ticks, $msg, 0)
                ON CONFLICT(Key) DO UPDATE SET
                    PersonName = excluded.PersonName,
                    ProfileUrl = excluded.ProfileUrl,
                    SentAtRaw = excluded.SentAtRaw,
                    SentTicks = excluded.SentTicks,
                    Message = excluded.Message;
            ";

            var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
            var pDir = cmd.Parameters.Add("$dir", SqliteType.Text);
            var pName = cmd.Parameters.Add("$name", SqliteType.Text);
            var pUrl = cmd.Parameters.Add("$url", SqliteType.Text);
            var pSent = cmd.Parameters.Add("$sent", SqliteType.Text);
            var pTicks = cmd.Parameters.Add("$ticks", SqliteType.Integer);
            var pMsg = cmd.Parameters.Add("$msg", SqliteType.Text);

            foreach (var inv in parsed)
            {
                ct.ThrowIfCancellationRequested();
                pKey.Value = inv.Key;
                pDir.Value = inv.Direction;
                pName.Value = inv.PersonName;
                pUrl.Value = inv.ProfileUrl;
                pSent.Value = inv.SentAtRaw;
                pTicks.Value = inv.SentTicks;
                pMsg.Value = inv.Message;
                cmd.ExecuteNonQuery();
                if (existingKeys.Contains(inv.Key)) updated++; else added++;
            }

            tx.Commit();
            return (added, updated);
        }, ct);

    public Task<List<InvitationItem>> LoadInvitationsAsync(CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var connectedSlugs = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<InvitationItem>();
            using var conn = OpenConnection();

            using (var cCmd = conn.CreateCommand())
            {
                cCmd.CommandText = "SELECT Url FROM Connections WHERE Status != 4 AND TRIM(Url) != '';";
                using var cr = cCmd.ExecuteReader();
                while (cr.Read())
                {
                    string slug = CsvService.NormalizeProfileSlug(cr.GetString(0));
                    if (!string.IsNullOrEmpty(slug)) connectedSlugs.Add(slug);
                }
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT Key, Direction, PersonName, ProfileUrl, SentAtRaw, SentTicks, Message, Status
                FROM Invitations
                ORDER BY SentTicks DESC;
            ";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                string url = reader.GetString(3);
                string slug = CsvService.NormalizeProfileSlug(url);
                list.Add(new InvitationItem
                {
                    Key = reader.GetString(0),
                    Direction = reader.GetString(1),
                    PersonName = reader.GetString(2),
                    ProfileUrl = url,
                    SentAtRaw = reader.GetString(4),
                    SentTicks = reader.GetInt64(5),
                    Message = reader.GetString(6),
                    Status = (InvitationStatus)reader.GetInt32(7),
                    IsConnected = !string.IsNullOrEmpty(slug) && connectedSlugs.Contains(slug)
                });
            }
            return list;
        }, ct);

    /// <summary>Upserts live-scraped pending sent invitations; outgoing pending rows no longer on LinkedIn become Closed.</summary>
    public Task<(int Added, int Closed)> SyncLiveSentInvitationsAsync(IReadOnlyCollection<InvitationItem> live, CancellationToken ct = default) =>
        RunWriteAsync(() =>
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            var pendingKeys = new HashSet<string>(StringComparer.Ordinal);
            var allKeys = new HashSet<string>(StringComparer.Ordinal);
            using (var q = conn.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT Key, Status FROM Invitations WHERE Direction = 'OUTGOING';";
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    allKeys.Add(r.GetString(0));
                    if (r.GetInt32(1) == (int)InvitationStatus.Pending) pendingKeys.Add(r.GetString(0));
                }
            }

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO Invitations (Key, Direction, PersonName, ProfileUrl, SentAtRaw, SentTicks, Message, Status)
                VALUES ($key, 'OUTGOING', $name, $url, $sent, $ticks, '', 0)
                ON CONFLICT(Key) DO UPDATE SET
                    PersonName = CASE WHEN excluded.PersonName != '' THEN excluded.PersonName ELSE PersonName END,
                    ProfileUrl = excluded.ProfileUrl,
                    SentAtRaw = CASE WHEN SentTicks = 0 THEN excluded.SentAtRaw ELSE SentAtRaw END,
                    SentTicks = CASE WHEN SentTicks = 0 THEN excluded.SentTicks ELSE SentTicks END,
                    Status = 0;
            ";
            var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
            var pName = cmd.Parameters.Add("$name", SqliteType.Text);
            var pUrl = cmd.Parameters.Add("$url", SqliteType.Text);
            var pSent = cmd.Parameters.Add("$sent", SqliteType.Text);
            var pTicks = cmd.Parameters.Add("$ticks", SqliteType.Integer);

            int added = 0;
            foreach (var inv in live)
            {
                ct.ThrowIfCancellationRequested();
                pKey.Value = inv.Key;
                pName.Value = inv.PersonName;
                pUrl.Value = inv.ProfileUrl;
                pSent.Value = inv.SentAtRaw;
                pTicks.Value = inv.SentTicks;
                cmd.ExecuteNonQuery();
                if (!allKeys.Contains(inv.Key)) added++;
                pendingKeys.Remove(inv.Key);
            }

            using var close = conn.CreateCommand();
            close.Transaction = tx;
            close.CommandText = "UPDATE Invitations SET Status = 2 WHERE Key = $key;";
            var pClose = close.Parameters.Add("$key", SqliteType.Text);
            foreach (var k in pendingKeys)
            {
                pClose.Value = k;
                close.ExecuteNonQuery();
            }

            tx.Commit();
            return (added, pendingKeys.Count);
        }, ct);

    public Task UpdateInvitationStatusAsync(IEnumerable<string> keys, InvitationStatus status, CancellationToken ct = default)
    {
        var keyList = keys.ToList();
        return RunWriteAsync(() =>
        {
            if (keyList.Count == 0) return;
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE Invitations SET Status = $st WHERE Key = $key;";
            var pSt = cmd.Parameters.Add("$st", SqliteType.Integer);
            var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
            pSt.Value = (int)status;
            foreach (var k in keyList)
            {
                ct.ThrowIfCancellationRequested();
                pKey.Value = k;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }, ct);
    }

    private T RunWrite<T>(Func<T> work)
    {
        _writeLock.Wait();
        try { return work(); }
        finally { _writeLock.Release(); }
    }

    private void RunWrite(Action work)
    {
        _writeLock.Wait();
        try { work(); }
        finally { _writeLock.Release(); }
    }

    private async Task<T> RunWriteAsync<T>(Func<T> work, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return work();
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task RunWriteAsync(Action work, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                work();
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private int GetCountCore()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Connections;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private int CleanupClosedAccountsCore()
    {
        using var conn = OpenConnection();
        using var check = conn.CreateCommand();
        check.CommandText = @"
            SELECT 1 FROM Connections
            WHERE (TRIM(Url) = '' AND TRIM(FirstName) = '' AND TRIM(LastName) = '')
               OR Status = 5
            LIMIT 1;
        ";
        if (check.ExecuteScalar() is null)
            return 0;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM Connections
            WHERE (TRIM(Url) = '' AND TRIM(FirstName) = '' AND TRIM(LastName) = '')
               OR Status = 5;
        ";
        return cmd.ExecuteNonQuery();
    }

    private (int Added, int Existing) InsertItemsCore(List<ConnectionItem> csvItems, CancellationToken ct)
    {
        int added = 0, existing = 0;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            INSERT OR IGNORE INTO Connections
            (Key, RowIndex, FirstName, LastName, Url, Company, Position, ConnectedOnRaw, Status, GroupName, Note, Location, Headline, RemovedAt)
            VALUES ($key, $idx, $fn, $ln, $url, $comp, $pos, $connOn, $status, $grp, $note, $loc, $head, $remAt);
        ";

        var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
        var pIdx = cmd.Parameters.Add("$idx", SqliteType.Integer);
        var pFn = cmd.Parameters.Add("$fn", SqliteType.Text);
        var pLn = cmd.Parameters.Add("$ln", SqliteType.Text);
        var pUrl = cmd.Parameters.Add("$url", SqliteType.Text);
        var pComp = cmd.Parameters.Add("$comp", SqliteType.Text);
        var pPos = cmd.Parameters.Add("$pos", SqliteType.Text);
        var pConnOn = cmd.Parameters.Add("$connOn", SqliteType.Text);
        var pStatus = cmd.Parameters.Add("$status", SqliteType.Integer);
        var pGrp = cmd.Parameters.Add("$grp", SqliteType.Text);
        var pNote = cmd.Parameters.Add("$note", SqliteType.Text);
        var pLoc = cmd.Parameters.Add("$loc", SqliteType.Text);
        var pHead = cmd.Parameters.Add("$head", SqliteType.Text);
        var pRemAt = cmd.Parameters.Add("$remAt", SqliteType.Text);

        foreach (var item in csvItems)
        {
            ct.ThrowIfCancellationRequested();
            pKey.Value = item.Key;
            pIdx.Value = item.Index;
            pFn.Value = item.FirstName;
            pLn.Value = item.LastName;
            pUrl.Value = item.Url;
            pComp.Value = item.Company;
            pPos.Value = item.Position;
            pConnOn.Value = item.ConnectedOnRaw;
            pStatus.Value = (int)item.Status;
            pGrp.Value = item.Group;
            pNote.Value = item.Note;
            pLoc.Value = item.Location;
            pHead.Value = item.Headline;
            pRemAt.Value = item.RemovedAt;

            if (cmd.ExecuteNonQuery() > 0) added++;
            else existing++;
        }

        tx.Commit();
        return (added, existing);
    }

    private (int Matched, int Messages, int Endorsements, int Invitations) ApplyInteractionsCore(
        Dictionary<string, InteractionStats> statsBySlug,
        CancellationToken ct)
    {
        using var conn = OpenConnection();
        var matches = new List<(string Key, InteractionStats Stats)>();

        using (var select = conn.CreateCommand())
        {
            select.CommandText = "SELECT Key, Url FROM Connections WHERE TRIM(Url) != '';";
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                string slug = CsvService.NormalizeProfileSlug(reader.GetString(1));
                if (!string.IsNullOrEmpty(slug) && statsBySlug.TryGetValue(slug, out var stats))
                    matches.Add((reader.GetString(0), stats));
            }
        }

        if (matches.Count == 0)
            return (0, 0, 0, 0);

        int messages = 0, endorsements = 0, invitations = 0;

        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            UPDATE Connections
            SET MessageCount = $mc,
                LastMessageDate = $lmd,
                EndorsementCount = $ec,
                InvitationDirection = $inv
            WHERE Key = $key;
        ";

        var pMc = cmd.Parameters.Add("$mc", SqliteType.Integer);
        var pLmd = cmd.Parameters.Add("$lmd", SqliteType.Text);
        var pEc = cmd.Parameters.Add("$ec", SqliteType.Integer);
        var pInv = cmd.Parameters.Add("$inv", SqliteType.Text);
        var pKey = cmd.Parameters.Add("$key", SqliteType.Text);

        foreach (var (key, stats) in matches)
        {
            ct.ThrowIfCancellationRequested();
            pMc.Value = stats.MessageCount;
            pLmd.Value = stats.LastMessageDate;
            pEc.Value = stats.EndorsementCount;
            pInv.Value = stats.InvitationDirection;
            pKey.Value = key;
            cmd.ExecuteNonQuery();

            if (stats.MessageCount > 0) messages++;
            if (stats.EndorsementCount > 0) endorsements++;
            if (!string.IsNullOrEmpty(stats.InvitationDirection)) invitations++;
        }

        tx.Commit();
        return (matches.Count, messages, endorsements, invitations);
    }

    private List<ConnectionItem> LoadAllCore(CancellationToken ct)
    {
        var list = new List<ConnectionItem>(32000);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT Key, RowIndex, FirstName, LastName, Url, Company, Position, ConnectedOnRaw,
                   Status, GroupName, Note, Location, Headline, RemovedAt,
                   MessageCount, LastMessageDate, EndorsementCount, InvitationDirection
            FROM Connections
            WHERE NOT (TRIM(Url) = '' AND TRIM(FirstName) = '' AND TRIM(LastName) = '')
              AND Status != 5
            ORDER BY RowIndex ASC;
        ";

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            int rawStatus = reader.GetInt32(8);
            string connectedOnRaw = reader.GetString(7);
            var item = new ConnectionItem
            {
                Index = reader.GetInt32(1),
                FirstName = reader.GetString(2),
                LastName = reader.GetString(3),
                Url = reader.GetString(4),
                Company = reader.GetString(5),
                Position = reader.GetString(6),
                ConnectedOnRaw = connectedOnRaw,
                Status = Enum.IsDefined((ConnectionStatus)rawStatus) ? (ConnectionStatus)rawStatus : ConnectionStatus.Unmarked,
                Group = reader.GetString(9),
                Note = reader.GetString(10),
                Location = reader.GetString(11),
                Headline = reader.GetString(12),
                RemovedAt = reader.GetString(13),
                MessageCount = reader.GetInt32(14),
                LastMessageDate = reader.GetString(15),
                EndorsementCount = reader.GetInt32(16),
                InvitationDirection = reader.GetString(17)
            };

            if (TryParseConnectedDate(connectedOnRaw, out var dt))
                item.ConnectedDate = dt;

            list.Add(item);
        }

        return list;
    }

    private static bool TryParseConnectedDate(string raw, out DateTime date)
    {
        if (raw.Length == 11 && raw[2] == ' ' && raw[6] == ' ' &&
            char.IsAsciiDigit(raw[0]) && char.IsAsciiDigit(raw[1]) &&
            char.IsAsciiDigit(raw[7]) && char.IsAsciiDigit(raw[8]) &&
            char.IsAsciiDigit(raw[9]) && char.IsAsciiDigit(raw[10]))
        {
            int day = (raw[0] - '0') * 10 + (raw[1] - '0');
            int year = (raw[7] - '0') * 1000 + (raw[8] - '0') * 100 + (raw[9] - '0') * 10 + (raw[10] - '0');
            int month = raw.AsSpan(3, 3) switch
            {
                "Jan" => 1, "Feb" => 2, "Mar" => 3, "Apr" => 4,
                "May" => 5, "Jun" => 6, "Jul" => 7, "Aug" => 8,
                "Sep" => 9, "Oct" => 10, "Nov" => 11, "Dec" => 12,
                _ => 0
            };
            if (month > 0 && day >= 1 && day <= 31 && year >= 1990 && year <= 2100 &&
                day <= DateTime.DaysInMonth(year, month))
            {
                date = new DateTime(year, month, day);
                return true;
            }
        }

        return DateTime.TryParseExact(raw, "dd MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ||
               DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static List<UpdateRow> SnapshotUpdates(IEnumerable<ConnectionItem> items) =>
        items.Select(x => new UpdateRow(x.Key, (int)x.Status, x.Group, x.Note, x.Location, x.Headline, x.RemovedAt)).ToList();

    private void UpdateRowsCore(List<UpdateRow> rows, CancellationToken ct)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            UPDATE Connections
            SET Status = $status,
                GroupName = $grp,
                Note = $note,
                Location = $loc,
                Headline = $head,
                RemovedAt = $remAt
            WHERE Key = $key;
        ";

        var pStatus = cmd.Parameters.Add("$status", SqliteType.Integer);
        var pGrp = cmd.Parameters.Add("$grp", SqliteType.Text);
        var pNote = cmd.Parameters.Add("$note", SqliteType.Text);
        var pLoc = cmd.Parameters.Add("$loc", SqliteType.Text);
        var pHead = cmd.Parameters.Add("$head", SqliteType.Text);
        var pRemAt = cmd.Parameters.Add("$remAt", SqliteType.Text);
        var pKey = cmd.Parameters.Add("$key", SqliteType.Text);

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            pStatus.Value = row.Status;
            pGrp.Value = row.Group;
            pNote.Value = row.Note;
            pLoc.Value = row.Location;
            pHead.Value = row.Headline;
            pRemAt.Value = row.RemovedAt;
            pKey.Value = row.Key;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private void DeleteKeysCore(List<string> keys, CancellationToken ct)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM Connections WHERE Key = $key;";
        var pKey = cmd.Parameters.Add("$key", SqliteType.Text);

        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            pKey.Value = key;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private readonly record struct UpdateRow(
        string Key,
        int Status,
        string Group,
        string Note,
        string Location,
        string Headline,
        string RemovedAt);
}
