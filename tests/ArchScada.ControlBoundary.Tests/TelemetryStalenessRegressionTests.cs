using ArchScada.ControlBoundary;
using Xunit;

namespace ArchScada.ControlBoundary.Tests;

/// <summary>
/// The boundary must not assume the last telemetry sample still describes the plant. An absent age
/// previously fell through the staleness check as "fresh", which is a fail-open on the one field the
/// operator panel can leave unset.
/// </summary>
public sealed class TelemetryStalenessRegressionTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ControlAuditLogger _logger;

    public TelemetryStalenessRegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"archscada-staleness-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _logger = new ControlAuditLogger(Path.Combine(_tempDir, "control-audit.jsonl"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static CauseAndEffectRule MotorStartRule() => new()
    {
        RuleId = "Rule-101",
        EquipmentId = "M-101",
        CommandType = "START_MOTOR",
        RequiredPermission = "CONTROL_MOTORS",
        SafeState = "Stopped",
        RequiredInterlocks = new[] { "I-101" },
        IsApproved = true
    };

    private static ControlCommandRequest StartRequest(TimeSpan? telemetryAge) => new()
    {
        OperatorId = "operator1",
        OperatorPermissions = new[] { "CONTROL_MOTORS" },
        RequiredPermission = "CONTROL_MOTORS",
        IsSessionActive = true,
        CommandType = "START_MOTOR",
        EquipmentId = "M-101",
        OperatorConfirmed = true,
        InterlocksSatisfied = true,
        InterlockIds = new[] { "I-101" },
        CommunicationQuality = CommunicationQuality.Good,
        LastTelemetryAge = telemetryAge
    };

    private ControlBoundaryEngine BuildEngine() => new(_logger, initialRules: new[] { MotorStartRule() });

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    [InlineData(4999)]
    public async Task FreshTelemetry_IsAccepted(int ageMilliseconds)
    {
        var engine = BuildEngine();

        var result = await engine.ExecuteCommandAsync(StartRequest(TimeSpan.FromMilliseconds(ageMilliseconds)));

        Assert.True(result.Accepted);
        Assert.Equal(ControlExecutionStatus.Simulated, result.Status);
    }

    [Fact]
    public async Task MissingTelemetryAge_IsBlockedFailClosed()
    {
        var engine = BuildEngine();

        var result = await engine.ExecuteCommandAsync(StartRequest(telemetryAge: null));

        Assert.False(result.Accepted);
        Assert.False(result.ExecutedOnDevice);
        Assert.Equal(ControlExecutionStatus.Blocked, result.Status);
        Assert.Contains("Communication quality", result.FailureReason, StringComparison.OrdinalIgnoreCase);

        var audit = Assert.Single(_logger.ReadAll());
        Assert.Equal("BLOCKED", audit.Result);
    }

    [Fact]
    public async Task StaleTelemetryBeyondFiveSeconds_IsBlocked()
    {
        var engine = BuildEngine();

        var result = await engine.ExecuteCommandAsync(StartRequest(TimeSpan.FromSeconds(6)));

        Assert.False(result.Accepted);
        Assert.Equal(ControlExecutionStatus.Blocked, result.Status);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-5000)]
    public async Task NegativeTelemetryAge_IsBlocked(int ageMilliseconds)
    {
        // A clock skew or reset can drive the computed age negative. It is not evidence of freshness.
        var engine = BuildEngine();

        var result = await engine.ExecuteCommandAsync(StartRequest(TimeSpan.FromMilliseconds(ageMilliseconds)));

        Assert.False(result.Accepted);
        Assert.Equal(ControlExecutionStatus.Blocked, result.Status);
    }

    [Fact]
    public async Task AuthoritativeContextOverridesStaleRequestAge_AndBlocks()
    {
        // With a safety-context provider wired, the authoritative age wins; a stale authoritative age
        // must block even when the request claims a fresh sample.
        var engine = new ControlBoundaryEngine(
            _logger,
            initialRules: new[] { MotorStartRule() },
            safetyContextProvider: new StaticSafetyContextProvider(new AuthoritativeSafetyContext
            {
                IsSessionActive = true,
                OperatorPermissions = new[] { "CONTROL_MOTORS" },
                InterlockStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["I-101"] = true },
                EquipmentFaulted = false,
                CommunicationQuality = CommunicationQuality.Good,
                LastTelemetryAge = TimeSpan.FromSeconds(30)
            }));

        var result = await engine.ExecuteCommandAsync(StartRequest(TimeSpan.FromMilliseconds(200)));

        Assert.False(result.Accepted);
        Assert.Equal(ControlExecutionStatus.Blocked, result.Status);
    }

    private sealed class StaticSafetyContextProvider(AuthoritativeSafetyContext context) : IControlSafetyContextProvider
    {
        public Task<AuthoritativeSafetyContext> GetSafetyContextAsync(
            string operatorId,
            string equipmentId,
            CancellationToken cancellationToken = default) => Task.FromResult(context);
    }
}
