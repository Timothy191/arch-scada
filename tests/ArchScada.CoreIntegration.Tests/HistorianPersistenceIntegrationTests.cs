using ArchScada.CoreIntegration;

namespace ArchScada.CoreIntegration.Tests;

public sealed class HistorianPersistenceIntegrationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly string _fallbackDir;

    public HistorianPersistenceIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"archscada-historian-int-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "plant-historian.db");
        _fallbackDir = Path.Combine(_tempDir, "fallback");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static string LoadSchemaSql()
    {
        var current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            var candidate = Path.Combine(current, "Database", "coal_plant_schema.sql");
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }

            var parent = Directory.GetParent(current);
            if (parent is null || parent.FullName == current)
            {
                break;
            }

            current = parent.FullName;
        }

        throw new FileNotFoundException("Could not locate Database/coal_plant_schema.sql");
    }

    private static async Task SeedSampleTagAsync(SqliteHistorianStore store, string tagId = "CV101_TPH")
    {
        await store.SeedTagMetadataAsync(
            new PlantAreaConfig { AreaId = "AREA-CRUSH", Name = "Crushing", Description = "Crushing circuit", SortOrder = 1 },
            new EquipmentDefinition { EquipmentId = "CV-101", AreaId = "AREA-CRUSH", Name = "Conveyor 101", EquipmentType = "Conveyor" },
            new TagMetadata { TagId = tagId, EquipmentId = "CV-101", Name = "Conveyor 101 TPH", Unit = "t/h", MinLimit = 0, MaxLimit = 1000 });
    }

    [Fact]
    public async Task SqliteHistorianStore_PersistsQueriesAndSanitizesTelemetrySamples_AgainstCoalPlantSchema()
    {
        var store = new SqliteHistorianStore(_dbPath);
        Assert.True(store.CheckHealth(out var healthError), healthError);

        await store.InitializeSchemaAsync(LoadSchemaSql());
        await SeedSampleTagAsync(store, "CV101_TPH");

        var t0 = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        await store.AppendSamplesAsync(
        [
            new TelemetrySample { TagId = "CV101_TPH", Value = 412.5, TimestampUtc = t0, Quality = "Good" },
            new TelemetrySample { TagId = "CV101_TPH", Value = 435.0, TimestampUtc = t0.AddSeconds(10), Quality = "Good" },
            new TelemetrySample { TagId = "CV101_TPH", Value = double.NaN, TimestampUtc = t0.AddSeconds(20), Quality = "Good" }
        ]);

        var all = await store.QuerySamplesAsync(tagId: "CV101_TPH");
        Assert.Equal(3, all.Count);
        Assert.Equal(412.5, all[0].Value);
        Assert.Equal(435.0, all[1].Value);
        Assert.Equal(0.0, all[2].Value);
        Assert.Equal("Invalid", all[2].Quality);

        var filtered = await store.QuerySamplesAsync(
            tagId: "CV101_TPH",
            fromUtc: t0.AddSeconds(5),
            toUtc: t0.AddSeconds(15),
            limit: 1);
        Assert.Single(filtered);
        Assert.Equal(435.0, filtered[0].Value);

        // Foreign key enforcement: unknown tag_id must fail
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.AppendSampleAsync(new TelemetrySample
            {
                TagId = "UNKNOWN_TAG",
                Value = 1.0,
                TimestampUtc = t0
            }));
    }

    [Fact]
    public async Task SqliteHistorianStore_PersistsAlarmJournalAndControlAuditLogRows()
    {
        var store = new SqliteHistorianStore(_dbPath);
        await store.InitializeSchemaAsync(LoadSchemaSql());
        await SeedSampleTagAsync(store, "CV101_TPH");

        var t0 = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        await store.AppendAlarmEventAsync(new AlarmJournalEntry
        {
            AlarmId = "ALM-101",
            TimestampUtc = t0,
            Severity = "High",
            AreaId = "AREA-CRUSH",
            EquipmentId = "CV-101",
            TagId = "CV101_TPH",
            Message = "High conveyor load",
            EventType = "Raised",
            IsAcknowledged = false
        });

        var alarms = await store.LoadAlarmEventsAsync(areaId: "AREA-CRUSH", unacknowledgedOnly: true);
        Assert.Single(alarms);
        Assert.Equal("ALM-101", alarms[0].AlarmId);

        // Verify extended control_audit_log columns accept full hash-chained audit row
        await store.ExecuteNonQueryAsync(
            "INSERT INTO control_audit_log " +
            "(audit_id, timestamp_utc, operator_id, equipment_id, command_name, command_payload, validation_status, execution_status, feedback, ce_rule, interlocks, communication_quality, duration_seconds, is_simulated, secondary_approver_id, interlock_bypassed, bypass_reason, reason, previous_hash, entry_hash) " +
            "VALUES ('aud-1', '2026-12-01T09:00:00Z', 'operator1', 'CV-101', 'START_MOTOR', '{}', 'PASSED', 'CONFIRMED', 'RUNNING', 'CE-CV101-START', 'ILK-CV101-PULLCORD', 'Good', 0.25, 0, 'supervisor1', 0, NULL, NULL, 'GENESIS', 'abc123');");
    }

    [Fact]
    public async Task ResilientHistorianStore_FailsOverToLocalJsonlDuringOutage_AndFlushesOnRecovery()
    {
        var primary = new SqliteHistorianStore(_dbPath);
        await primary.InitializeSchemaAsync(LoadSchemaSql());
        await SeedSampleTagAsync(primary, "CV101_TPH");

        var toggleablePrimary = new ToggleableHistorianStore(primary);
        var fallback = new LocalHistorianStore(_fallbackDir);
        var resilient = new ResilientHistorianStore(toggleablePrimary, fallback);

        var t0 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        // 1. Live primary write
        await resilient.AppendSampleAsync(new TelemetrySample { TagId = "CV101_TPH", Value = 300.0, TimestampUtc = t0 });
        Assert.False(resilient.IsUsingFallback);

        // 2. Simulate primary outage -> writes and reads transparently use JSONL fallback
        toggleablePrimary.IsOffline = true;
        await resilient.AppendSampleAsync(new TelemetrySample { TagId = "CV101_TPH", Value = 310.0, TimestampUtc = t0.AddSeconds(10) });
        await resilient.AppendAlarmEventAsync(new AlarmJournalEntry
        {
            AlarmId = "ALM-FALLBACK",
            TimestampUtc = t0.AddSeconds(10),
            Severity = "Medium",
            AreaId = "AREA-CRUSH",
            EquipmentId = "CV-101",
            Message = "Buffered during outage",
            EventType = "Raised"
        });

        Assert.True(resilient.IsUsingFallback);
        var fallbackSamples = await resilient.QuerySamplesAsync(tagId: "CV101_TPH");
        Assert.Single(fallbackSamples);
        Assert.Equal(310.0, fallbackSamples[0].Value);

        // 3. Primary recovers -> flush buffered fallback records into live SQLite primary
        toggleablePrimary.IsOffline = false;
        var (samplesFlushed, alarmsFlushed) = await resilient.FlushFallbackToPrimaryAsync();

        Assert.Equal(1, samplesFlushed);
        Assert.Equal(1, alarmsFlushed);
        Assert.False(resilient.IsUsingFallback);

        var primarySamples = await primary.QuerySamplesAsync(tagId: "CV101_TPH");
        Assert.Equal(2, primarySamples.Count);
        Assert.Equal(300.0, primarySamples[0].Value);
        Assert.Equal(310.0, primarySamples[1].Value);

        var primaryAlarms = await primary.LoadAlarmEventsAsync();
        Assert.Single(primaryAlarms);
        Assert.Equal("ALM-FALLBACK", primaryAlarms[0].AlarmId);

        // Fallback store is now empty
        Assert.Empty(await fallback.QuerySamplesAsync());
        Assert.Empty(await fallback.LoadAlarmEventsAsync());
    }

    private sealed class ToggleableHistorianStore(IHistorianStore inner) : IHistorianStore
    {
        public bool IsOffline { get; set; }

        public bool CheckHealth(out string? error)
        {
            if (IsOffline)
            {
                error = "Simulated primary outage";
                return false;
            }

            return inner.CheckHealth(out error);
        }

        public Task AppendSampleAsync(TelemetrySample sample, CancellationToken cancellationToken = default)
        {
            EnsureOnline();
            return inner.AppendSampleAsync(sample, cancellationToken);
        }

        public Task AppendSamplesAsync(IEnumerable<TelemetrySample> samples, CancellationToken cancellationToken = default)
        {
            EnsureOnline();
            return inner.AppendSamplesAsync(samples, cancellationToken);
        }

        public Task<IReadOnlyList<TelemetrySample>> QuerySamplesAsync(
            string? tagId = null,
            DateTimeOffset? fromUtc = null,
            DateTimeOffset? toUtc = null,
            int? limit = null,
            CancellationToken cancellationToken = default)
        {
            EnsureOnline();
            return inner.QuerySamplesAsync(tagId, fromUtc, toUtc, limit, cancellationToken);
        }

        public Task AppendAlarmEventAsync(AlarmJournalEntry entry, CancellationToken cancellationToken = default)
        {
            EnsureOnline();
            return inner.AppendAlarmEventAsync(entry, cancellationToken);
        }

        public Task<IReadOnlyList<AlarmJournalEntry>> LoadAlarmEventsAsync(
            string? areaId = null,
            string? equipmentId = null,
            bool? unacknowledgedOnly = null,
            DateTimeOffset? fromUtc = null,
            DateTimeOffset? toUtc = null,
            CancellationToken cancellationToken = default)
        {
            EnsureOnline();
            return inner.LoadAlarmEventsAsync(areaId, equipmentId, unacknowledgedOnly, fromUtc, toUtc, cancellationToken);
        }

        private void EnsureOnline()
        {
            if (IsOffline)
            {
                throw new InvalidOperationException("Simulated primary historian outage.");
            }
        }
    }
}
