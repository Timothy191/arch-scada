using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ArchScada.ControlBoundary;

/// <summary>
/// Append-only JSONL audit log writer with SHA-256 hash chaining.
/// </summary>
public sealed class ControlAuditLogger
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly string _logFilePath;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private string _lastHash = "GENESIS";
    private long _entryCount;

    public string LogFilePath => _logFilePath;

    /// <summary>
    /// Sibling file recording the current chain head and entry count. An append-only SHA-256 chain
    /// on its own cannot prove nothing was removed from the end: a truncated log is still a valid
    /// prefix from GENESIS. This anchor makes silent truncation and whole-file deletion detectable by
    /// an operator or the readiness gate. It is not a substitute for a keyed HMAC or an off-host
    /// anchor: a writer with permission to the directory can rewrite both files.
    /// </summary>
    private string AnchorFilePath => _logFilePath + ".head";

    /// <summary>
    /// Set when the log could not be walked to a chain-consistent tail at construction time.
    /// The logger still starts so an operator is not locked out of the HMI, but the chain is
    /// reported unverified by <see cref="VerifyChainIntegrity"/> until the damage is reviewed.
    /// </summary>
    public string? TailCorruptionDetail { get; private set; }

    public ControlAuditLogger(string logFilePath)
    {
        if (string.IsNullOrWhiteSpace(logFilePath))
        {
            throw new ArgumentException("Audit log file path must not be empty.", nameof(logFilePath));
        }

        _logFilePath = logFilePath;
        var directory = Path.GetDirectoryName(_logFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _lastHash = LoadLastHashIfExists();
    }

    public async Task<ControlAuditEntry> AppendAsync(
        ControlAuditEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previousHash = _lastHash;
            var entryWithPrev = entry with { PreviousHash = previousHash };
            var hash = ComputeHash(entryWithPrev);
            var finalizedEntry = entryWithPrev with { Hash = hash };

            var jsonLine = JsonSerializer.Serialize(finalizedEntry, SerializerOptions);

            await using var stream = new FileStream(
                _logFilePath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            await writer.WriteLineAsync(jsonLine.AsMemory(), cancellationToken).ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);

            _lastHash = hash;
            _entryCount++;
            await WriteAnchorAsync(cancellationToken).ConfigureAwait(false);
            return finalizedEntry;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public IReadOnlyList<ControlAuditEntry> ReadAll()
    {
        if (!File.Exists(_logFilePath))
        {
            return Array.Empty<ControlAuditEntry>();
        }

        var entries = new List<ControlAuditEntry>();
        using var stream = new FileStream(_logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ControlAuditEntry? entry;
            try
            {
                entry = JsonSerializer.Deserialize<ControlAuditEntry>(line, SerializerOptions);
            }
            catch (JsonException)
            {
                // A damaged record must not hide every later one; the chain check reports it.
                entry = null;
            }

            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>
    /// Verifies the SHA-256 hash chain integrity of the audit log file.
    /// Returns true if the log file does not yet exist or all entries form an intact chain from GENESIS.
    /// </summary>
    public bool VerifyChainIntegrity() => VerifyChainIntegrity(out _);

    /// <summary>
    /// Verifies the SHA-256 hash chain integrity of the audit log file and outputs any failure detail.
    /// </summary>
    public bool VerifyChainIntegrity(out string? error)
    {
        if (!File.Exists(_logFilePath))
        {
            var absentAnchor = ReadAnchor();
            if (absentAnchor is { Count: > 0 })
            {
                error = $"Audit log is absent but the chain anchor records {absentAnchor.Value.Count} " +
                        "entire entries: the audit file was deleted.";
                return false;
            }

            error = TailCorruptionDetail;
            return error is null;
        }

        string expectedPreviousHash = "GENESIS";
        int lineNumber = 0;
        long verifiedCount = 0;

        using var stream = new FileStream(_logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ControlAuditEntry? entry;
            try
            {
                entry = JsonSerializer.Deserialize<ControlAuditEntry>(line, SerializerOptions);
            }
            catch (JsonException ex)
            {
                error = $"Corrupt audit JSON at line {lineNumber}: {ex.Message}";
                return false;
            }

            if (entry is null)
            {
                error = $"Null audit entry at line {lineNumber}.";
                return false;
            }

            if (!string.Equals(entry.PreviousHash, expectedPreviousHash, StringComparison.Ordinal))
            {
                error = $"Broken audit hash chain at line {lineNumber}: expected '{expectedPreviousHash}', found '{entry.PreviousHash}'.";
                return false;
            }

            var expectedHash = ComputeHash(entry);
            if (!string.Equals(entry.Hash, expectedHash, StringComparison.Ordinal))
            {
                error = $"Audit entry hash mismatch at line {lineNumber} (auditId={entry.AuditId}).";
                return false;
            }

            expectedPreviousHash = entry.Hash;
            verifiedCount++;
        }

        var anchor = ReadAnchor();
        if (anchor is { } recorded && verifiedCount < recorded.Count)
        {
            error = $"Audit log holds {verifiedCount} entries but the chain anchor recorded {recorded.Count}: " +
                    "entries were removed from the tail.";
            return false;
        }

        if (anchor is { } head && head.Count == verifiedCount && verifiedCount > 0 &&
            !string.Equals(head.HeadHash, expectedPreviousHash, StringComparison.Ordinal))
        {
            error = "Audit chain head does not match the recorded anchor; entries were rewritten in place.";
            return false;
        }

        error = TailCorruptionDetail;
        return error is null;
    }

    private string LoadLastHashIfExists()
    {
        if (!File.Exists(_logFilePath))
        {
            return "GENESIS";
        }

        var lines = new List<string>();
        try
        {
            using var stream = new FileStream(_logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    lines.Add(line);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TailCorruptionDetail = $"Audit log unreadable at startup: {ex.Message}";
            return "GENESIS";
        }

        // Walk backwards to the last entry that both parses and reproduces its own hash, so a
        // half-written record from a power loss cannot brick the HMI nor silently rewind the
        // chain to GENESIS and orphan every earlier entry.
        _entryCount = lines.Count;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            ControlAuditEntry? entry;
            try
            {
                entry = JsonSerializer.Deserialize<ControlAuditEntry>(lines[i], SerializerOptions);
            }
            catch (JsonException)
            {
                entry = null;
            }

            if (entry is null)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(entry.Hash) &&
                string.Equals(entry.Hash, ComputeHash(entry), StringComparison.Ordinal))
            {
                if (i < lines.Count - 1)
                {
                    TailCorruptionDetail =
                        $"Audit tail at line {lines.Count} was unusable; chain resumed from line {i + 1}.";
                }

                return entry.Hash;
            }
        }

        if (lines.Count > 0)
        {
            TailCorruptionDetail =
                $"Audit log has {lines.Count} line(s) but none reproduced a valid hash; continuing from GENESIS.";
        }

        return "GENESIS";
    }

    private async Task WriteAnchorAsync(CancellationToken cancellationToken)
    {
        try
        {
            var tempPath = AnchorFilePath + ".tmp";
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            await using (var sw = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                await sw.WriteAsync($"{_entryCount}|{_lastHash}".AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, AnchorFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The audit record itself is already durable; losing the anchor must not swallow it.
            TailCorruptionDetail ??= $"Audit chain anchor could not be written: {ex.Message}";
        }
    }

    private (long Count, string HeadHash)? ReadAnchor()
    {
        try
        {
            if (!File.Exists(AnchorFilePath))
            {
                return null;
            }

            var raw = File.ReadAllText(AnchorFilePath, Encoding.UTF8);
            var separator = raw.IndexOf('|');
            if (separator <= 0 || !long.TryParse(raw[..separator], System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var count))
            {
                return null;
            }

            return (count, raw[(separator + 1)..].Trim());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string ComputeHash(ControlAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var canonicalParams = CanonicalizeParameters(entry.Parameters);
        var canonicalInterlocks = entry.Interlocks is null || entry.Interlocks.Count == 0
            ? string.Empty
            : string.Join(",", entry.Interlocks.Select(i => i ?? string.Empty));
        var duration = entry.DurationSeconds.ToString("G17", System.Globalization.CultureInfo.InvariantCulture);

        var payload = string.Join("|",
            entry.PreviousHash ?? string.Empty,
            entry.AuditId ?? string.Empty,
            entry.Timestamp.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            entry.User ?? string.Empty,
            entry.Command ?? string.Empty,
            entry.Equipment ?? string.Empty,
            canonicalParams,
            entry.ValidationStatus ?? string.Empty,
            entry.Result ?? string.Empty,
            entry.Feedback ?? string.Empty,
            entry.CeRule ?? string.Empty,
            canonicalInterlocks,
            entry.CommunicationQuality ?? string.Empty,
            duration,
            entry.Simulated.ToString(),
            entry.SecondaryApproverId ?? string.Empty,
            entry.InterlockBypassed.ToString(),
            entry.BypassReason ?? string.Empty,
            entry.Reason ?? string.Empty);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string CanonicalizeParameters(IReadOnlyDictionary<string, object?>? parameters)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return "{}";
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            foreach (var key in parameters.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                writer.WritePropertyName(key);
                var element = JsonSerializer.SerializeToElement(parameters[key], SerializerOptions);
                WriteCanonicalElement(writer, element);
            }
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteCanonicalElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(prop.Name);
                    WriteCanonicalElement(writer, prop.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonicalElement(writer, item);
                }
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}
