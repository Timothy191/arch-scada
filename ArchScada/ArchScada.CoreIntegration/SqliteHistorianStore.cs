using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ArchScada.CoreIntegration;

/// <summary>
/// SQLite-backed historian store implementing <see cref="IHistorianStore"/> against
/// the relational schema in <c>Database/coal_plant_schema.sql</c> (<c>telemetry_samples</c> and <c>alarm_journal</c>).
/// </summary>
public sealed class SqliteHistorianStore : IHistorianStore
{
    private readonly string _databasePath;
    private readonly string _sqliteBinary;
    private readonly SemaphoreSlim _dbLock = new(1, 1);

    public SqliteHistorianStore(string databasePath, string? sqliteBinary = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Database path must not be empty.", nameof(databasePath));
        }

        _databasePath = Path.GetFullPath(databasePath);
        _sqliteBinary = string.IsNullOrWhiteSpace(sqliteBinary) ? "sqlite3" : sqliteBinary;

        var dir = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    public string DatabasePath => _databasePath;

    public bool CheckHealth(out string? error)
    {
        try
        {
            var dir = Path.GetDirectoryName(_databasePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var output = RunSqliteSync("PRAGMA journal_mode = WAL; SELECT 1 AS ok;", jsonOutput: false);
            error = null;
            return output.ExitCode == 0;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public async Task InitializeSchemaAsync(string schemaSql, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaSql);
        await ExecuteNonQueryAsync(schemaSql, cancellationToken).ConfigureAwait(false);
    }

    public async Task ExecuteNonQueryAsync(string sql, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RunSqliteAsync(sql, jsonOutput: false, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SeedTagMetadataAsync(
        PlantAreaConfig area,
        EquipmentDefinition equipment,
        TagMetadata tag,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(equipment);
        ArgumentNullException.ThrowIfNull(tag);

        var sql = new StringBuilder();
        sql.AppendLine(
            $"INSERT OR IGNORE INTO plant_areas (area_id, name, description, sort_order) VALUES ({SqlText(area.AreaId)}, {SqlText(area.Name)}, {SqlText(area.Description)}, {area.SortOrder});");
        sql.AppendLine(
            $"INSERT OR IGNORE INTO equipment_assets (equipment_id, area_id, name, equipment_type, plc_device_id, interlock_summary) VALUES ({SqlText(equipment.EquipmentId)}, {SqlText(equipment.AreaId)}, {SqlText(equipment.Name)}, {SqlText(equipment.EquipmentType)}, {SqlTextOrNull(equipment.PlcDeviceId)}, {SqlTextOrNull(equipment.InterlockSummary)});");
        sql.AppendLine(
            $"INSERT OR IGNORE INTO telemetry_tags (tag_id, equipment_id, name, data_type, unit, register_address, min_limit, max_limit, low_alarm_limit, high_alarm_limit, high_high_alarm_limit, stale_timeout_seconds) VALUES ({SqlText(tag.TagId)}, {SqlText(tag.EquipmentId)}, {SqlText(tag.Name)}, {SqlText(tag.DataType)}, {SqlText(tag.Unit)}, {SqlTextOrNull(tag.RegisterAddress)}, {SqlDouble(tag.MinLimit)}, {SqlDouble(tag.MaxLimit)}, {SqlDoubleOrNull(tag.LowAlarmLimit)}, {SqlDoubleOrNull(tag.HighAlarmLimit)}, {SqlDoubleOrNull(tag.HighHighAlarmLimit)}, {tag.StaleTimeoutSeconds});");

        await ExecuteNonQueryAsync(sql.ToString(), cancellationToken).ConfigureAwait(false);
    }

    public Task AppendSampleAsync(TelemetrySample sample, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return AppendSamplesAsync([sample], cancellationToken);
    }

    public async Task AppendSamplesAsync(IEnumerable<TelemetrySample> samples, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(samples);

        var sql = new StringBuilder();
        sql.AppendLine("BEGIN IMMEDIATE;");
        var count = 0;

        foreach (var sample in samples)
        {
            if (sample is null)
            {
                continue;
            }

            var safeSample = double.IsFinite(sample.Value)
                ? sample
                : sample with { Value = 0.0, Quality = "Invalid" };

            sql.AppendLine(
                $"INSERT OR REPLACE INTO telemetry_samples (tag_id, timestamp_utc, sample_value, quality) VALUES ({SqlText(safeSample.TagId)}, {SqlTimestamp(safeSample.TimestampUtc)}, {SqlDouble(safeSample.Value)}, {SqlText(safeSample.Quality)});");
            count++;
        }

        if (count == 0)
        {
            return;
        }

        sql.AppendLine("COMMIT;");

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RunSqliteAsync(sql.ToString(), jsonOutput: false, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<TelemetrySample>> QuerySamplesAsync(
        string? tagId = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        var conditions = new List<string>();
        if (!string.IsNullOrWhiteSpace(tagId))
        {
            conditions.Add($"LOWER(tag_id) = LOWER({SqlText(tagId)})");
        }

        if (fromUtc.HasValue)
        {
            conditions.Add($"timestamp_utc >= {SqlTimestamp(fromUtc.Value)}");
        }

        if (toUtc.HasValue)
        {
            conditions.Add($"timestamp_utc <= {SqlTimestamp(toUtc.Value)}");
        }

        var sql = new StringBuilder("SELECT tag_id, timestamp_utc, sample_value, quality FROM telemetry_samples");
        if (conditions.Count > 0)
        {
            sql.Append(" WHERE ").Append(string.Join(" AND ", conditions));
        }

        sql.Append(" ORDER BY timestamp_utc ASC");
        if (limit.HasValue && limit.Value > 0)
        {
            sql.Append($" LIMIT {limit.Value}");
        }

        sql.Append(';');

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var json = await RunSqliteAsync(sql.ToString(), jsonOutput: true, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return Array.Empty<TelemetrySample>();
            }

            using var doc = JsonDocument.Parse(json);
            var results = new List<TelemetrySample>();
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                results.Add(new TelemetrySample
                {
                    TagId = row.GetProperty("tag_id").GetString() ?? string.Empty,
                    TimestampUtc = DateTimeOffset.Parse(
                        row.GetProperty("timestamp_utc").GetString()!,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind),
                    Value = row.GetProperty("sample_value").GetDouble(),
                    Quality = row.GetProperty("quality").GetString() ?? "Good"
                });
            }

            return results;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task AppendAlarmEventAsync(AlarmJournalEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var ackAt = entry.AcknowledgedAtUtc.HasValue ? SqlTimestamp(entry.AcknowledgedAtUtc.Value) : "NULL";
        var sql =
            $"INSERT OR REPLACE INTO alarm_journal (alarm_id, timestamp_utc, severity, area_id, equipment_id, tag_id, message, event_type, is_acknowledged, acknowledged_at_utc, acknowledged_by) " +
            $"VALUES ({SqlText(entry.AlarmId)}, {SqlTimestamp(entry.TimestampUtc)}, {SqlText(entry.Severity)}, {SqlText(entry.AreaId)}, {SqlText(entry.EquipmentId)}, {SqlTextOrNull(entry.TagId)}, {SqlText(entry.Message)}, {SqlText(entry.EventType)}, {(entry.IsAcknowledged ? 1 : 0)}, {ackAt}, {SqlTextOrNull(entry.AcknowledgedBy)});";

        await ExecuteNonQueryAsync(sql, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AlarmJournalEntry>> LoadAlarmEventsAsync(
        string? areaId = null,
        string? equipmentId = null,
        bool? unacknowledgedOnly = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        var conditions = new List<string>();
        if (!string.IsNullOrWhiteSpace(areaId))
        {
            conditions.Add($"LOWER(area_id) = LOWER({SqlText(areaId)})");
        }

        if (!string.IsNullOrWhiteSpace(equipmentId))
        {
            conditions.Add($"LOWER(equipment_id) = LOWER({SqlText(equipmentId)})");
        }

        if (unacknowledgedOnly == true)
        {
            conditions.Add("is_acknowledged = 0");
        }

        if (fromUtc.HasValue)
        {
            conditions.Add($"timestamp_utc >= {SqlTimestamp(fromUtc.Value)}");
        }

        if (toUtc.HasValue)
        {
            conditions.Add($"timestamp_utc <= {SqlTimestamp(toUtc.Value)}");
        }

        var sql = new StringBuilder(
            "SELECT alarm_id, timestamp_utc, severity, area_id, equipment_id, tag_id, message, event_type, is_acknowledged, acknowledged_at_utc, acknowledged_by FROM alarm_journal");
        if (conditions.Count > 0)
        {
            sql.Append(" WHERE ").Append(string.Join(" AND ", conditions));
        }

        sql.Append(" ORDER BY timestamp_utc ASC;");

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var json = await RunSqliteAsync(sql.ToString(), jsonOutput: true, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return Array.Empty<AlarmJournalEntry>();
            }

            using var doc = JsonDocument.Parse(json);
            var results = new List<AlarmJournalEntry>();
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                var ackAtProp = row.GetProperty("acknowledged_at_utc");
                DateTimeOffset? ackAt = ackAtProp.ValueKind == JsonValueKind.String
                    ? DateTimeOffset.Parse(ackAtProp.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                    : null;

                var tagIdProp = row.GetProperty("tag_id");
                var ackByProp = row.GetProperty("acknowledged_by");

                results.Add(new AlarmJournalEntry
                {
                    AlarmId = row.GetProperty("alarm_id").GetString() ?? string.Empty,
                    TimestampUtc = DateTimeOffset.Parse(
                        row.GetProperty("timestamp_utc").GetString()!,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind),
                    Severity = row.GetProperty("severity").GetString() ?? "Medium",
                    AreaId = row.GetProperty("area_id").GetString() ?? string.Empty,
                    EquipmentId = row.GetProperty("equipment_id").GetString() ?? string.Empty,
                    TagId = tagIdProp.ValueKind == JsonValueKind.String ? tagIdProp.GetString() : null,
                    Message = row.GetProperty("message").GetString() ?? string.Empty,
                    EventType = row.GetProperty("event_type").GetString() ?? "Raised",
                    IsAcknowledged = row.GetProperty("is_acknowledged").GetInt32() != 0,
                    AcknowledgedAtUtc = ackAt,
                    AcknowledgedBy = ackByProp.ValueKind == JsonValueKind.String ? ackByProp.GetString() : null
                });
            }

            return results;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    private async Task<string> RunSqliteAsync(string sql, bool jsonOutput, CancellationToken cancellationToken)
    {
        var fullSql = $"PRAGMA foreign_keys = ON;\n{sql}";
        var startInfo = new ProcessStartInfo
        {
            FileName = _sqliteBinary,
            Arguments = jsonOutput ? $"-json \"{_databasePath}\"" : $"\"{_databasePath}\"",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{_sqliteBinary}'.");

        await using (var sw = process.StandardInput)
        {
            await sw.WriteAsync(fullSql.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"SQLite command failed (exit {process.ExitCode}): {stderr.Trim()}");
        }

        return stdout;
    }

    private (int ExitCode, string Stdout, string Stderr) RunSqliteSync(string sql, bool jsonOutput)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _sqliteBinary,
            Arguments = jsonOutput ? $"-json \"{_databasePath}\"" : $"\"{_databasePath}\"",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{_sqliteBinary}'.");

        using (var sw = process.StandardInput)
        {
            sw.Write(sql);
        }

        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(5000);
        return (process.ExitCode, stdout, stderr);
    }

    private static string SqlText(string? value)
    {
        var sanitized = (value ?? string.Empty).Replace("\0", string.Empty, StringComparison.Ordinal);
        return $"'{sanitized.Replace("'", "''", StringComparison.Ordinal)}'";
    }

    private static string SqlTextOrNull(string? value) =>
        value is null ? "NULL" : SqlText(value);

    private static string SqlTimestamp(DateTimeOffset timestamp) =>
        SqlText(timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    private static string SqlDouble(double value) =>
        value.ToString("G17", CultureInfo.InvariantCulture);

    private static string SqlDoubleOrNull(double? value) =>
        value.HasValue ? SqlDouble(value.Value) : "NULL";
}
