namespace ArchScada.ControlBoundary;

/// <summary>
/// Authoritative, server-side safety and authorization context for an operator and equipment.
/// When an <see cref="IControlSafetyContextProvider"/> is configured, <see cref="ControlBoundaryEngine"/>
/// enforces these values instead of trusting caller-supplied flags on <see cref="ControlCommandRequest"/>.
/// </summary>
public sealed record AuthoritativeSafetyContext
{
    public bool IsSessionActive { get; init; }
    public IReadOnlyCollection<string> OperatorPermissions { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, bool> InterlockStates { get; init; } =
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    public bool EquipmentFaulted { get; init; }
    public CommunicationQuality CommunicationQuality { get; init; } = CommunicationQuality.Bad;
    public TimeSpan? LastTelemetryAge { get; init; }
    public bool HardwareSafetyInterlockTripped { get; init; }
}

/// <summary>
/// Provides authoritative server-side operator session, permission, interlock, and telemetry health state.
/// </summary>
public interface IControlSafetyContextProvider
{
    Task<AuthoritativeSafetyContext> GetSafetyContextAsync(
        string operatorId,
        string equipmentId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Configuration options for <see cref="ControlBoundaryEngine"/> rate limiting, dual-control, and safety enforcement.
/// </summary>
public sealed record ControlBoundaryOptions
{
    public int MaxCommandsPerWindow { get; init; } = 10;
    public TimeSpan RateLimitWindow { get; init; } = TimeSpan.FromMinutes(1);
    public TimeSpan DualControlApprovalMaxAge { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan DualControlMaxFutureSkew { get; init; } = TimeSpan.FromSeconds(30);
    public bool RequireAuthoritativeSafetyProviderForRealControl { get; init; } = true;
    public Func<DateTimeOffset>? UtcNowProvider { get; init; }
}
