namespace ArchScada.CoreIntegration;

/// <summary>
/// Abstraction for telemetry sample and alarm journal persistence across primary (SQL) and fallback (JSONL) stores.
/// </summary>
public interface IHistorianStore
{
    bool CheckHealth(out string? error);

    Task AppendSampleAsync(TelemetrySample sample, CancellationToken cancellationToken = default);

    Task AppendSamplesAsync(IEnumerable<TelemetrySample> samples, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TelemetrySample>> QuerySamplesAsync(
        string? tagId = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        int? limit = null,
        CancellationToken cancellationToken = default);

    Task AppendAlarmEventAsync(AlarmJournalEntry entry, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AlarmJournalEntry>> LoadAlarmEventsAsync(
        string? areaId = null,
        string? equipmentId = null,
        bool? unacknowledgedOnly = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken cancellationToken = default);
}
