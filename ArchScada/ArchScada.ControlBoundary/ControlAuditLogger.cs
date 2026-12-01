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

    public string LogFilePath => _logFilePath;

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

            var entry = JsonSerializer.Deserialize<ControlAuditEntry>(line, SerializerOptions);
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
            error = null;
            return true;
        }

        string expectedPreviousHash = "GENESIS";
        int lineNumber = 0;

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
        }

        error = null;
        return true;
    }

    private string LoadLastHashIfExists()
    {
        if (!File.Exists(_logFilePath))
        {
            return "GENESIS";
        }

        string? lastNonEmptyLine = null;
        using var stream = new FileStream(_logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                lastNonEmptyLine = line;
            }
        }

        if (lastNonEmptyLine is null)
        {
            return "GENESIS";
        }

        var lastEntry = JsonSerializer.Deserialize<ControlAuditEntry>(lastNonEmptyLine, SerializerOptions);
        return string.IsNullOrWhiteSpace(lastEntry?.Hash) ? "GENESIS" : lastEntry.Hash;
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
