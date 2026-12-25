using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using LinkedInManager.Models;

namespace LinkedInManager.Services;

public sealed class InteractionStats
{
    public int MessageCount { get; set; }
    public string LastMessageDate { get; set; } = "";
    public int EndorsementCount { get; set; }
    public string InvitationDirection { get; set; } = "";
}

public static class CsvService
{
    private static readonly char[] SlugStopChars = ['?', '#', '/'];

    public static string NormalizeProfileSlug(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        string trimmed = url.Trim();
        int idx = trimmed.IndexOf("/in/", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return "";

        string slug = trimmed[(idx + 4)..];
        int cut = slug.IndexOfAny(SlugStopChars);
        if (cut >= 0) slug = slug[..cut];

        try { slug = Uri.UnescapeDataString(slug); }
        catch { }

        return slug.Trim().ToLowerInvariant();
    }

    public static Dictionary<string, InteractionStats> ParseInteractionFolder(string folderPath)
    {
        var map = new Dictionary<string, InteractionStats>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return map;

        string ownerSlug = DetectOwnerSlug(folderPath);

        ParseMessages(Path.Combine(folderPath, "messages.csv"), ownerSlug, map);
        ParseEndorsements(Path.Combine(folderPath, "Endorsement_Given_Info.csv"), "Endorsee Public Url", ownerSlug, map);
        ParseEndorsements(Path.Combine(folderPath, "Endorsement_Received_Info.csv"), "Endorser Public Url", ownerSlug, map);
        ParseInvitations(Path.Combine(folderPath, "Invitations.csv"), ownerSlug, map);

        return map;
    }

    public static List<ConnectionItem> LoadConnections(string csvPath)
    {
        var items = new List<ConnectionItem>();
        if (!File.Exists(csvPath)) return items;

        var lines = File.ReadAllLines(csvPath, Encoding.UTF8);
        int headerIndex = -1;
        for (int i = 0; i < Math.Min(lines.Length, 15); i++)
        {
            var trimmed = lines[i].TrimStart('\uFEFF', ' ');
            if (trimmed.StartsWith("First Name,", StringComparison.OrdinalIgnoreCase))
            {
                headerIndex = i;
                break;
            }
        }

        if (headerIndex < 0) return items;

        var headers = ParseCsvLine(lines[headerIndex]);
        int colFirst = FindCol(headers, "First Name");
        int colLast = FindCol(headers, "Last Name");
        int colUrl = FindCol(headers, "URL");
        int colCompany = FindCol(headers, "Company");
        int colPosition = FindCol(headers, "Position");
        int colConnected = FindCol(headers, "Connected On");

        int idx = 1;
        for (int i = headerIndex + 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var cols = ParseCsvLine(lines[i]);

            string firstName = GetCol(cols, colFirst);
            string lastName = GetCol(cols, colLast);
            string url = GetCol(cols, colUrl);

            if (string.IsNullOrWhiteSpace(url) &&
                string.IsNullOrWhiteSpace(firstName) &&
                string.IsNullOrWhiteSpace(lastName))
            {
                continue;
            }

            var item = new ConnectionItem
            {
                Index = idx++,
                FirstName = firstName,
                LastName = lastName,
                Url = url,
                Company = GetCol(cols, colCompany),
                Position = GetCol(cols, colPosition),
                ConnectedOnRaw = GetCol(cols, colConnected)
            };

            if (DateTime.TryParseExact(item.ConnectedOnRaw, "dd MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ||
                DateTime.TryParse(item.ConnectedOnRaw, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            {
                item.ConnectedDate = dt;
            }

            items.Add(item);
        }

        return items;
    }

    public static void ExportRemoveQueue(string exportPath, IEnumerable<ConnectionItem> items) =>
        File.WriteAllText(exportPath, BuildRemoveQueueCsv(items), new UTF8Encoding(true));

    public static Task ExportRemoveQueueAsync(string exportPath, IEnumerable<ConnectionItem> items, CancellationToken ct = default)
    {
        var snapshot = items.ToList();
        return Task.Run(async () =>
        {
            string csv = BuildRemoveQueueCsv(snapshot, ct);
            await File.WriteAllTextAsync(exportPath, csv, new UTF8Encoding(true), ct).ConfigureAwait(false);
        }, ct);
    }

    public static Task ExportAllConnectionsAsync(string exportPath, IEnumerable<ConnectionItem> items, CancellationToken ct = default)
    {
        var snapshot = items.ToList();
        return Task.Run(async () =>
        {
            string csv = BuildAllConnectionsCsv(snapshot, ct);
            await File.WriteAllTextAsync(exportPath, csv, new UTF8Encoding(true), ct).ConfigureAwait(false);
        }, ct);
    }

    private static string DetectOwnerSlug(string folderPath)
    {
        // Primary: Invitations.csv unambiguously identifies the account owner
        string invPath = Path.Combine(folderPath, "Invitations.csv");
        if (File.Exists(invPath))
        {
            var rows = ReadCsvRecords(invPath);
            if (rows.Count > 1)
            {
                int colDir = FindCol(rows[0], "Direction");
                int colInviter = FindCol(rows[0], "inviterProfileUrl");
                int colInvitee = FindCol(rows[0], "inviteeProfileUrl");
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);

                for (int i = 1; i < rows.Count; i++)
                {
                    string dir = GetCol(rows[i], colDir);
                    string candidate = dir.Equals("OUTGOING", StringComparison.OrdinalIgnoreCase)
                        ? NormalizeProfileSlug(GetCol(rows[i], colInviter))
                        : dir.Equals("INCOMING", StringComparison.OrdinalIgnoreCase)
                            ? NormalizeProfileSlug(GetCol(rows[i], colInvitee))
                            : "";
                    if (!string.IsNullOrEmpty(candidate))
                        counts[candidate] = counts.GetValueOrDefault(candidate) + 1;
                }

                if (counts.Count > 0)
                    return counts.OrderByDescending(kv => kv.Value).First().Key;
            }
        }

        // Fallback: single most-frequent slug appearing in >50% of messages
        string msgPath = Path.Combine(folderPath, "messages.csv");
        if (File.Exists(msgPath))
        {
            var rows = ReadCsvRecords(msgPath);
            if (rows.Count > 1)
            {
                int colSender = FindCol(rows[0], "SENDER PROFILE URL");
                int colRecips = FindCol(rows[0], "RECIPIENT PROFILE URLS");
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                int validRows = 0;

                for (int i = 1; i < rows.Count; i++)
                {
                    var participants = ExtractMessageSlugs(rows[i], colSender, colRecips);
                    if (participants.Count == 0) continue;
                    validRows++;
                    foreach (var slug in participants)
                        counts[slug] = counts.GetValueOrDefault(slug) + 1;
                }

                if (validRows > 0 && counts.Count > 0)
                {
                    var top = counts.OrderByDescending(kv => kv.Value).First();
                    if (top.Value * 2 > validRows)
                        return top.Key;
                }
            }
        }

        return "";
    }

    private static void ParseMessages(string path, string ownerSlug, Dictionary<string, InteractionStats> map)
    {
        var rows = ReadCsvRecords(path);
        if (rows.Count <= 1) return;

        int colSender = FindCol(rows[0], "SENDER PROFILE URL");
        int colRecips = FindCol(rows[0], "RECIPIENT PROFILE URLS");
        int colDate = FindCol(rows[0], "DATE");

        for (int i = 1; i < rows.Count; i++)
        {
            var participants = ExtractMessageSlugs(rows[i], colSender, colRecips);
            string dateStr = GetCol(rows[i], colDate);

            foreach (var slug in participants)
            {
                if (slug == ownerSlug) continue;
                var st = GetOrAdd(map, slug);
                st.MessageCount++;
                if (!string.IsNullOrEmpty(dateStr) &&
                    (string.IsNullOrEmpty(st.LastMessageDate) || CompareDates(dateStr, st.LastMessageDate) > 0))
                {
                    st.LastMessageDate = dateStr;
                }
            }
        }
    }

    private static HashSet<string> ExtractMessageSlugs(List<string> row, int colSender, int colRecips)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        string sender = NormalizeProfileSlug(GetCol(row, colSender));
        if (!string.IsNullOrEmpty(sender)) set.Add(sender);

        string recips = GetCol(row, colRecips);
        if (!string.IsNullOrEmpty(recips))
        {
            foreach (var part in recips.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string slug = NormalizeProfileSlug(part);
                if (!string.IsNullOrEmpty(slug)) set.Add(slug);
            }
        }
        return set;
    }

    private static void ParseEndorsements(string path, string urlColumn, string ownerSlug, Dictionary<string, InteractionStats> map)
    {
        var rows = ReadCsvRecords(path);
        if (rows.Count <= 1) return;

        int colUrl = FindCol(rows[0], urlColumn);
        if (colUrl < 0) return;

        for (int i = 1; i < rows.Count; i++)
        {
            string slug = NormalizeProfileSlug(GetCol(rows[i], colUrl));
            if (string.IsNullOrEmpty(slug) || slug == ownerSlug) continue;
            GetOrAdd(map, slug).EndorsementCount++;
        }
    }

    private static void ParseInvitations(string path, string ownerSlug, Dictionary<string, InteractionStats> map)
    {
        var rows = ReadCsvRecords(path);
        if (rows.Count <= 1) return;

        int colDir = FindCol(rows[0], "Direction");
        int colInviter = FindCol(rows[0], "inviterProfileUrl");
        int colInvitee = FindCol(rows[0], "inviteeProfileUrl");
        if (colDir < 0) return;

        for (int i = 1; i < rows.Count; i++)
        {
            string dir = GetCol(rows[i], colDir);
            if (dir.Equals("OUTGOING", StringComparison.OrdinalIgnoreCase))
            {
                string slug = NormalizeProfileSlug(GetCol(rows[i], colInvitee));
                if (!string.IsNullOrEmpty(slug) && slug != ownerSlug)
                    GetOrAdd(map, slug).InvitationDirection = "Ben Ekledim";
            }
            else if (dir.Equals("INCOMING", StringComparison.OrdinalIgnoreCase))
            {
                string slug = NormalizeProfileSlug(GetCol(rows[i], colInviter));
                if (!string.IsNullOrEmpty(slug) && slug != ownerSlug)
                    GetOrAdd(map, slug).InvitationDirection = "Beni Ekledi";
            }
        }
    }

    private static InteractionStats GetOrAdd(Dictionary<string, InteractionStats> map, string slug)
    {
        if (!map.TryGetValue(slug, out var st))
        {
            st = new InteractionStats();
            map[slug] = st;
        }
        return st;
    }

    private static int CompareDates(string a, string b)
    {
        string cleanA = a.EndsWith(" UTC", StringComparison.OrdinalIgnoreCase) ? a[..^4] : a;
        string cleanB = b.EndsWith(" UTC", StringComparison.OrdinalIgnoreCase) ? b[..^4] : b;
        if (DateTime.TryParse(cleanA, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var da) &&
            DateTime.TryParse(cleanB, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var db))
        {
            return da.CompareTo(db);
        }
        return string.CompareOrdinal(a, b);
    }

    private static string BuildRemoveQueueCsv(IEnumerable<ConnectionItem> items, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine("First Name,Last Name,URL,Connected On,Group,Note");
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if (item.Status != ConnectionStatus.Remove || string.IsNullOrWhiteSpace(item.Url))
                continue;

            sb.AppendLine(string.Join(",",
                Escape(item.FirstName),
                Escape(item.LastName),
                Escape(item.Url),
                Escape(item.ConnectedOnRaw),
                Escape(item.Group),
                Escape(item.Note)));
        }
        return sb.ToString();
    }

    private static string BuildAllConnectionsCsv(IEnumerable<ConnectionItem> items, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine("First Name,Last Name,URL,Location,Headline,Connected On,Status,Group,Note,Removed At,Messages,Endorsements,Invitation,Interaction");
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            sb.AppendLine(string.Join(",",
                Escape(item.FirstName),
                Escape(item.LastName),
                Escape(item.Url),
                Escape(item.Location),
                Escape(item.Headline),
                Escape(item.ConnectedOnRaw),
                Escape(item.StatusLabel),
                Escape(item.Group),
                Escape(item.Note),
                Escape(item.RemovedAt),
                item.MessageCount.ToString(CultureInfo.InvariantCulture),
                item.EndorsementCount.ToString(CultureInfo.InvariantCulture),
                Escape(item.InvitationDirection),
                Escape(item.InteractionSummary)));
        }
        return sb.ToString();
    }

    private static string Escape(string s)
    {
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return $"\"{s.Replace("\"", "\"\"")}\"";
        return s;
    }

    private static int FindCol(List<string> headers, string name) =>
        headers.FindIndex(h => h.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string GetCol(List<string> cols, int index) =>
        index >= 0 && index < cols.Count ? cols[index].Trim() : "";

    public static List<InvitationItem> ParseInvitationsFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new List<InvitationItem>();

        string text;
        if (filePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(filePath);
            var entry = archive.Entries.FirstOrDefault(e =>
                e.Name.Equals("Invitations.csv", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return new List<InvitationItem>();
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        else
        {
            text = File.ReadAllText(filePath, Encoding.UTF8);
        }

        var rows = ReadCsvRecordsFromText(text);
        if (rows.Count <= 1) return new List<InvitationItem>();

        var headers = rows[0];
        int colFrom = FindCol(headers, "From");
        int colTo = FindCol(headers, "To");
        int colSentAt = FindCol(headers, "Sent At");
        int colMsg = FindCol(headers, "Message");
        int colDir = FindCol(headers, "Direction");
        int colInviter = FindCol(headers, "inviterProfileUrl");
        int colInvitee = FindCol(headers, "inviteeProfileUrl");

        var byKey = new Dictionary<string, InvitationItem>(StringComparer.Ordinal);
        for (int i = 1; i < rows.Count; i++)
        {
            var r = rows[i];
            string dir = GetCol(r, colDir).ToUpperInvariant();
            if (dir != "OUTGOING" && dir != "INCOMING") continue;

            string person = dir == "OUTGOING" ? GetCol(r, colTo) : GetCol(r, colFrom);
            string url = dir == "OUTGOING" ? GetCol(r, colInvitee) : GetCol(r, colInviter);
            string sentAt = GetCol(r, colSentAt);
            string msg = GetCol(r, colMsg);

            if (string.IsNullOrWhiteSpace(person) && string.IsNullOrWhiteSpace(url)) continue;

            string slug = NormalizeProfileSlug(url);
            string key = $"{dir}:{(string.IsNullOrEmpty(slug) ? $"{person.ToLowerInvariant()}_{sentAt}" : slug)}";
            long ticks = TryParseInvitationTicks(sentAt);

            var item = new InvitationItem
            {
                Key = key,
                Direction = dir,
                PersonName = person,
                ProfileUrl = url,
                SentAtRaw = sentAt,
                SentTicks = ticks,
                Message = msg
            };

            if (!byKey.TryGetValue(key, out var existing) || ticks >= existing.SentTicks)
                byKey[key] = item;
        }

        return byKey.Values.OrderByDescending(x => x.SentTicks).ToList();
    }

    private static long TryParseInvitationTicks(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        string[] formats = ["M/d/yy, h:mm tt", "MM/dd/yy, hh:mm tt", "M/d/yyyy, h:mm tt", "yyyy-MM-dd HH:mm:ss"];
        if (DateTime.TryParseExact(raw.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ||
            DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            return dt.Ticks;
        return 0;
    }

    private static List<List<string>> ReadCsvRecords(string path)
    {
        if (!File.Exists(path)) return new List<List<string>>();
        return ReadCsvRecordsFromText(File.ReadAllText(path, Encoding.UTF8));
    }

    private static List<List<string>> ReadCsvRecordsFromText(string text)
    {
        var records = new List<List<string>>();
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];

        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else
            {
                if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    row.Add(field.ToString());
                    field.Clear();
                }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                        i++;
                    row.Add(field.ToString());
                    field.Clear();
                    if (row.Count > 1 || !string.IsNullOrWhiteSpace(row[0]))
                        records.Add(row);
                    row = new List<string>();
                }
                else
                {
                    field.Append(c);
                }
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            if (row.Count > 1 || !string.IsNullOrWhiteSpace(row[0]))
                records.Add(row);
        }

        return records;
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else
            {
                if (c == '"') inQuotes = true;
                else if (c == ',')
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                else current.Append(c);
            }
        }
        result.Add(current.ToString());
        return result;
    }
}
