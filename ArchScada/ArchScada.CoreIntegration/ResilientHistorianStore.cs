namespace ArchScada.CoreIntegration;

/// <summary>
/// Historian store that writes/reads against a primary <see cref="IHistorianStore"/> (e.g., SQLite/PostgreSQL)
/// and transparently fails over to <see cref="LocalHistorianStore"/> (JSONL) when the primary is unavailable.
/// </summary>
public sealed class ResilientHistorianStore : IHistorianStore
{
    private readonly IHistorianStore _primary;
    private readonly LocalHistorianStore _fallback;

    public ResilientHistorianStore(IHistorianStore primary, LocalHistorianStore fallback)
    {
        _primary = primary ?? throw new ArgumentNullException(nameof(primary));
        _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
    }

    public bool IsUsingFallback { get; private set; }
    public string? LastPrimaryError { get; private set; }

    public bool CheckHealth(out string? error)
    {
        if (_primary.CheckHealth(out var primaryError))
        {
            IsUsingFallback = false;
            LastPrimaryError = null;
            error = null;
            return true;
        }

        IsUsingFallback = true;
        LastPrimaryError = primaryError;
        return _fallback.CheckHealth(out error);
    }

    public async Task AppendSampleAsync(TelemetrySample sample, CancellationToken cancellationToken = default)
    {
        try
        {
            await _primary.AppendSampleAsync(sample, cancellationToken).ConfigureAwait(false);
            IsUsingFallback = false;
            LastPrimaryError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IsUsingFallback = true;
            LastPrimaryError = ex.Message;
            await _fallback.AppendSampleAsync(sample, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task AppendSamplesAsync(IEnumerable<TelemetrySample> samples, CancellationToken cancellationToken = default)
    {
        var materialized = samples as IReadOnlyList<TelemetrySample> ?? samples.ToList();
        try
        {
            await _primary.AppendSamplesAsync(materialized, cancellationToken).ConfigureAwait(false);
            IsUsingFallback = false;
            LastPrimaryError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IsUsingFallback = true;
            LastPrimaryError = ex.Message;
            await _fallback.AppendSamplesAsync(materialized, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<TelemetrySample>> QuerySamplesAsync(
        string? tagId = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var primarySamples = await _primary
                .QuerySamplesAsync(tagId, fromUtc, toUtc, limit, cancellationToken)
                .ConfigureAwait(false);
            IsUsingFallback = false;
            LastPrimaryError = null;
            return primarySamples;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IsUsingFallback = true;
            LastPrimaryError = ex.Message;
            return await _fallback
                .QuerySamplesAsync(tagId, fromUtc, toUtc, limit, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task AppendAlarmEventAsync(AlarmJournalEntry entry, CancellationToken cancellationToken = default)
    {
        try
        {
            await _primary.AppendAlarmEventAsync(entry, cancellationToken).ConfigureAwait(false);
            IsUsingFallback = false;
            LastPrimaryError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IsUsingFallback = true;
            LastPrimaryError = ex.Message;
            await _fallback.AppendAlarmEventAsync(entry, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<AlarmJournalEntry>> LoadAlarmEventsAsync(
        string? areaId = null,
        string? equipmentId = null,
        bool? unacknowledgedOnly = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var primaryAlarms = await _primary
                .LoadAlarmEventsAsync(areaId, equipmentId, unacknowledgedOnly, fromUtc, toUtc, cancellationToken)
                .ConfigureAwait(false);
            IsUsingFallback = false;
            LastPrimaryError = null;
            return primaryAlarms;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IsUsingFallback = true;
            LastPrimaryError = ex.Message;
            return await _fallback
                .LoadAlarmEventsAsync(areaId, equipmentId, unacknowledgedOnly, fromUtc, toUtc, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Replays buffered fallback samples and alarms into the primary store once it recovers,
    /// and clears the flushed records from the fallback store.
    /// </summary>
    public async Task<(int SamplesFlushed, int AlarmsFlushed)> FlushFallbackToPrimaryAsync(
        CancellationToken cancellationToken = default)
    {
        var bufferedSamples = await _fallback.QuerySamplesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var bufferedAlarms = await _fallback.LoadAlarmEventsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

        if (bufferedSamples.Count > 0)
        {
            await _primary.AppendSamplesAsync(bufferedSamples, cancellationToken).ConfigureAwait(false);
            await _fallback.PruneSamplesAsync(0, cancellationToken).ConfigureAwait(false);
        }

        if (bufferedAlarms.Count > 0)
        {
            foreach (var alarm in bufferedAlarms)
            {
                await _primary.AppendAlarmEventAsync(alarm, cancellationToken).ConfigureAwait(false);
            }

            await _fallback.ClearAlarmEventsAsync(cancellationToken).ConfigureAwait(false);
        }

        IsUsingFallback = false;
        LastPrimaryError = null;
        return (bufferedSamples.Count, bufferedAlarms.Count);
    }
}
