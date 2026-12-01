using ArchScada.ControlBoundary;

namespace ArchScada.ControlBoundary.Tests;

public sealed class ControlBoundaryHardeningTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _auditLogPath;

    public ControlBoundaryHardeningTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"archscada-cb-harden-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _auditLogPath = Path.Combine(_tempDir, "hardening-audit.jsonl");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static CauseAndEffectRule CreateMotorStartRule(bool requiresDualControl = false, string? secondaryPerm = null) => new()
    {
        RuleId = "CE-M101-START",
        EquipmentId = "M-101",
        CommandType = "START_MOTOR",
        RequiredPermission = "CONTROL_MOTORS",
        SafeState = "Stopped",
        RequiredInterlocks = ["ILK-101", "ILK-102"],
        IsApproved = true,
        RequiresDualControl = requiresDualControl,
        SecondaryRequiredPermission = secondaryPerm
    };

    private static ControlCommandRequest CreateSpoofedRequest() => new()
    {
        OperatorId = "operator1",
        OperatorPermissions = ["CONTROL_MOTORS", "SUPERVISOR_OVERRIDE"],
        RequiredPermission = "CONTROL_MOTORS",
        IsSessionActive = true,
        CommandType = "START_MOTOR",
        EquipmentId = "M-101",
        OperatorConfirmed = true,
        InterlocksSatisfied = true,
        InterlockIds = ["ILK-101", "ILK-102"],
        EquipmentFaulted = false,
        CommunicationQuality = CommunicationQuality.Good,
        LastTelemetryAge = TimeSpan.FromSeconds(1)
    };

    [Fact]
    public async Task AuthoritativeSafetyProvider_OverridesSpoofedCallerFlags()
    {
        var logger = new ControlAuditLogger(_auditLogPath);
        var provider = new DictionarySafetyContextProvider(new Dictionary<string, AuthoritativeSafetyContext>(StringComparer.OrdinalIgnoreCase)
        {
            ["operator1"] = new AuthoritativeSafetyContext
            {
                IsSessionActive = false, // Spoofed true on request
                OperatorPermissions = ["CONTROL_MOTORS"],
                InterlockStates = new Dictionary<string, bool> { ["ILK-101"] = true, ["ILK-102"] = true },
                EquipmentFaulted = false,
                CommunicationQuality = CommunicationQuality.Good,
                LastTelemetryAge = TimeSpan.FromSeconds(1)
            }
        });

        var engine = new ControlBoundaryEngine(
            logger,
            initialRules: [CreateMotorStartRule()],
            safetyContextProvider: provider);

        var result = await engine.ExecuteCommandAsync(CreateSpoofedRequest());

        Assert.False(result.Accepted);
        Assert.Equal(ControlExecutionStatus.Rejected, result.Status);
        Assert.Contains("session", result.FailureReason, StringComparison.OrdinalIgnoreCase);

        var audits = logger.ReadAll();
        Assert.Single(audits);
        Assert.Equal("REJECTED", audits[0].ValidationStatus);
    }

    [Fact]
    public async Task AuthoritativeSafetyProvider_BlocksSpoofedInterlocksFaultAndStaleTelemetry()
    {
        var logger = new ControlAuditLogger(_auditLogPath);
        var currentContext = new AuthoritativeSafetyContext
        {
            IsSessionActive = true,
            OperatorPermissions = ["CONTROL_MOTORS"],
            InterlockStates = new Dictionary<string, bool> { ["ILK-101"] = true, ["ILK-102"] = false },
            EquipmentFaulted = false,
            CommunicationQuality = CommunicationQuality.Good,
            LastTelemetryAge = TimeSpan.FromSeconds(1)
        };

        var provider = new DelegateSafetyContextProvider((_, _) => currentContext);
        var engine = new ControlBoundaryEngine(
            logger,
            initialRules: [CreateMotorStartRule()],
            safetyContextProvider: provider);

        // 1. Interlock ILK-102 is false server-side even though caller claims InterlocksSatisfied=true
        var r1 = await engine.ExecuteCommandAsync(CreateSpoofedRequest());
        Assert.Equal(ControlExecutionStatus.Blocked, r1.Status);
        Assert.Contains("interlocks", r1.FailureReason, StringComparison.OrdinalIgnoreCase);

        // 2. Equipment is faulted server-side
        currentContext = currentContext with
        {
            InterlockStates = new Dictionary<string, bool> { ["ILK-101"] = true, ["ILK-102"] = true },
            EquipmentFaulted = true
        };
        var r2 = await engine.ExecuteCommandAsync(CreateSpoofedRequest());
        Assert.Equal(ControlExecutionStatus.Blocked, r2.Status);
        Assert.Contains("faulted", r2.FailureReason, StringComparison.OrdinalIgnoreCase);

        // 3. Telemetry is stale server-side (>5s)
        currentContext = currentContext with
        {
            EquipmentFaulted = false,
            LastTelemetryAge = TimeSpan.FromSeconds(12)
        };
        var r3 = await engine.ExecuteCommandAsync(CreateSpoofedRequest());
        Assert.Equal(ControlExecutionStatus.Blocked, r3.Status);
        Assert.Contains("Communication quality", r3.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RealControl_FailsClosed_WhenAuthoritativeSafetyProviderIsMissing()
    {
        var logger = new ControlAuditLogger(_auditLogPath);
        var authState = new ControlAuthorizationState
        {
            IsRealControlAuthorized = true,
            CauseAndEffectVerified = true,
            AuthorizedBy = "PlantManager"
        };
        var realWriterCalled = false;
        var realAdapter = new RealControlAdapter(() => authState, (_, _, _) =>
        {
            realWriterCalled = true;
            return Task.FromResult("RUNNING");
        });

        var engine = new ControlBoundaryEngine(
            logger,
            realAdapter: realAdapter,
            authorizationState: authState,
            initialRules: [CreateMotorStartRule()],
            safetyContextProvider: null);

        var result = await engine.ExecuteCommandAsync(CreateSpoofedRequest());

        Assert.False(result.Accepted);
        Assert.Equal(ControlExecutionStatus.Blocked, result.Status);
        Assert.False(realWriterCalled);
        Assert.Contains("authoritative safety context provider", result.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SimulatedFallback_BlocksWhenRequiredInterlockIdsAreMissing()
    {
        var logger = new ControlAuditLogger(_auditLogPath);
        var engine = new ControlBoundaryEngine(logger, initialRules: [CreateMotorStartRule()]);

        var incompleteInterlocks = CreateSpoofedRequest() with { InterlockIds = ["ILK-101"] };
        var result = await engine.ExecuteCommandAsync(incompleteInterlocks);

        Assert.False(result.Accepted);
        Assert.Equal(ControlExecutionStatus.Blocked, result.Status);
    }

    [Fact]
    public async Task RateLimiter_EnforcesPerOperatorWindowAndRecoversAfterWindowElapses()
    {
        var logger = new ControlAuditLogger(_auditLogPath);
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var options = new ControlBoundaryOptions
        {
            MaxCommandsPerWindow = 2,
            RateLimitWindow = TimeSpan.FromMinutes(1),
            UtcNowProvider = () => now
        };

        var engine = new ControlBoundaryEngine(
            logger,
            initialRules: [CreateMotorStartRule()],
            options: options);

        var op1 = CreateSpoofedRequest() with { OperatorId = "operator1" };
        var op2 = CreateSpoofedRequest() with { OperatorId = "operator2" };

        Assert.True((await engine.ExecuteCommandAsync(op1)).Accepted);
        Assert.True((await engine.ExecuteCommandAsync(op1)).Accepted);

        // 3rd command for operator1 within 1 minute is rejected
        var rateLimited = await engine.ExecuteCommandAsync(op1);
        Assert.False(rateLimited.Accepted);
        Assert.Equal(ControlExecutionStatus.Rejected, rateLimited.Status);
        Assert.Contains("Rate limit exceeded", rateLimited.FailureReason);

        // operator2 has an independent window
        Assert.True((await engine.ExecuteCommandAsync(op2)).Accepted);

        // Advance clock past window -> operator1 recovers
        now = now.AddSeconds(61);
        Assert.True((await engine.ExecuteCommandAsync(op1)).Accepted);
    }

    [Fact]
    public async Task DualControl_RejectsMissingSelfUnconfirmedExpiredAndUnauthorizedApprovals()
    {
        var logger = new ControlAuditLogger(_auditLogPath);
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var provider = new DictionarySafetyContextProvider(new Dictionary<string, AuthoritativeSafetyContext>(StringComparer.OrdinalIgnoreCase)
        {
            ["operator1"] = new AuthoritativeSafetyContext
            {
                IsSessionActive = true,
                OperatorPermissions = ["CONTROL_MOTORS"],
                InterlockStates = new Dictionary<string, bool> { ["ILK-101"] = true, ["ILK-102"] = true },
                CommunicationQuality = CommunicationQuality.Good,
                LastTelemetryAge = TimeSpan.FromSeconds(1)
            },
            ["supervisor1"] = new AuthoritativeSafetyContext
            {
                IsSessionActive = true,
                OperatorPermissions = ["SUPERVISOR_CONTROL"],
                CommunicationQuality = CommunicationQuality.Good,
                LastTelemetryAge = TimeSpan.FromSeconds(1)
            },
            ["unprivileged"] = new AuthoritativeSafetyContext
            {
                IsSessionActive = true,
                OperatorPermissions = ["READ_ONLY"],
                CommunicationQuality = CommunicationQuality.Good,
                LastTelemetryAge = TimeSpan.FromSeconds(1)
            }
        });

        var engine = new ControlBoundaryEngine(
            logger,
            initialRules: [CreateMotorStartRule(requiresDualControl: true, secondaryPerm: "SUPERVISOR_CONTROL")],
            safetyContextProvider: provider,
            options: new ControlBoundaryOptions { UtcNowProvider = () => now });

        // 1. Missing approval
        var rMissing = await engine.ExecuteCommandAsync(CreateSpoofedRequest());
        Assert.Equal(ControlExecutionStatus.Rejected, rMissing.Status);

        // 2. Self-approval
        var rSelf = await engine.ExecuteCommandAsync(CreateSpoofedRequest() with
        {
            DualControlApproval = new DualControlApproval
            {
                ApproverOperatorId = "operator1",
                ApproverConfirmed = true,
                ApprovedAt = now
            }
        });
        Assert.Equal(ControlExecutionStatus.Rejected, rSelf.Status);
        Assert.Contains("self-approval", rSelf.FailureReason, StringComparison.OrdinalIgnoreCase);

        // 3. Stale approval (> 5 min)
        var rStale = await engine.ExecuteCommandAsync(CreateSpoofedRequest() with
        {
            DualControlApproval = new DualControlApproval
            {
                ApproverOperatorId = "supervisor1",
                ApproverConfirmed = true,
                ApprovedAt = now.AddMinutes(-10)
            }
        });
        Assert.Equal(ControlExecutionStatus.Rejected, rStale.Status);
        Assert.Contains("expired", rStale.FailureReason, StringComparison.OrdinalIgnoreCase);

        // 4. Unauthorized approver
        var rUnauth = await engine.ExecuteCommandAsync(CreateSpoofedRequest() with
        {
            DualControlApproval = new DualControlApproval
            {
                ApproverOperatorId = "unprivileged",
                ApproverConfirmed = true,
                ApprovedAt = now
            }
        });
        Assert.Equal(ControlExecutionStatus.Rejected, rUnauth.Status);
        Assert.Contains("SUPERVISOR_CONTROL", rUnauth.FailureReason);

        // 5. Valid dual-control approval succeeds and records secondary approver
        var rValid = await engine.ExecuteCommandAsync(CreateSpoofedRequest() with
        {
            DualControlApproval = new DualControlApproval
            {
                ApproverOperatorId = "supervisor1",
                ApproverConfirmed = true,
                ApprovedAt = now
            }
        });
        Assert.True(rValid.Accepted);

        var audits = logger.ReadAll();
        var lastAudit = audits[^1];
        Assert.Equal("supervisor1", lastAudit.SecondaryApproverId);
        Assert.Equal("PASSED", lastAudit.ValidationStatus);
    }

    [Fact]
    public async Task InterlockBypass_AllowsSoftwareInterlockWithDualControl_NeverBypassesHardwareSafetyInterlock()
    {
        var logger = new ControlAuditLogger(_auditLogPath);
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var hardwareTripped = false;

        var provider = new DelegateSafetyContextProvider((opId, _) =>
        {
            if (string.Equals(opId, "supervisor1", StringComparison.OrdinalIgnoreCase))
            {
                return new AuthoritativeSafetyContext
                {
                    IsSessionActive = true,
                    OperatorPermissions = ["CONTROL_MOTORS"],
                    CommunicationQuality = CommunicationQuality.Good,
                    LastTelemetryAge = TimeSpan.FromSeconds(1)
                };
            }

            return new AuthoritativeSafetyContext
            {
                IsSessionActive = true,
                OperatorPermissions = ["CONTROL_MOTORS"],
                InterlockStates = new Dictionary<string, bool> { ["ILK-101"] = true, ["ILK-102"] = false },
                HardwareSafetyInterlockTripped = hardwareTripped,
                CommunicationQuality = CommunicationQuality.Good,
                LastTelemetryAge = TimeSpan.FromSeconds(1)
            };
        });

        var engine = new ControlBoundaryEngine(
            logger,
            initialRules: [CreateMotorStartRule()],
            safetyContextProvider: provider,
            options: new ControlBoundaryOptions { UtcNowProvider = () => now });

        var bypassRequest = CreateSpoofedRequest() with
        {
            InterlockBypassRequested = true,
            InterlockBypassReason = "Commissioning validation of ILK-102",
            DualControlApproval = new DualControlApproval
            {
                ApproverOperatorId = "supervisor1",
                ApproverConfirmed = true,
                ApprovedAt = now
            }
        };

        // Software interlock ILK-102 bypassed with dual control
        var simResult = await engine.ExecuteCommandAsync(bypassRequest);
        Assert.True(simResult.Accepted);

        var audits = logger.ReadAll();
        Assert.Single(audits);
        Assert.True(audits[0].InterlockBypassed);
        Assert.Equal("Commissioning validation of ILK-102", audits[0].BypassReason);
        Assert.Equal("supervisor1", audits[0].SecondaryApproverId);

        // Hardware Level 1 safety interlock CANNOT be bypassed even with dual control
        hardwareTripped = true;
        var hwResult = await engine.ExecuteCommandAsync(bypassRequest);
        Assert.False(hwResult.Accepted);
        Assert.Equal(ControlExecutionStatus.Blocked, hwResult.Status);
        Assert.Contains("Hardware/safety-PLC interlock", hwResult.FailureReason);
    }

    [Fact]
    public async Task AuditHashChain_CoversAllPersistedFields_AndDetectsTampering()
    {
        var logger = new ControlAuditLogger(_auditLogPath);
        var entry = await logger.AppendAsync(new ControlAuditEntry
        {
            AuditId = "audit-001",
            Timestamp = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
            User = "operator1",
            Command = "SET_SPEED",
            Equipment = "M-101",
            Parameters = new Dictionary<string, object?> { ["speed"] = 55.5, ["ramp"] = "linear" },
            ValidationStatus = "PASSED",
            Result = "CONFIRMED",
            Feedback = "RUNNING",
            CeRule = "CE-M101-SPEED",
            Interlocks = ["ILK-101", "ILK-102"],
            CommunicationQuality = "Good",
            DurationSeconds = 0.42,
            Simulated = false,
            SecondaryApproverId = "supervisor1",
            InterlockBypassed = true,
            BypassReason = "Validation",
            Reason = null
        });

        Assert.True(logger.VerifyChainIntegrity(out var err));
        Assert.Null(err);

        // Verify tampering with any previously uncovered field changes ComputeHash
        var baseline = entry.Hash;
        Assert.NotEqual(baseline, ControlAuditLogger.ComputeHash(entry with { Feedback = "STOPPED" }));
        Assert.NotEqual(baseline, ControlAuditLogger.ComputeHash(entry with { CommunicationQuality = "Degraded" }));
        Assert.NotEqual(baseline, ControlAuditLogger.ComputeHash(entry with { DurationSeconds = 9.99 }));
        Assert.NotEqual(baseline, ControlAuditLogger.ComputeHash(entry with { ValidationStatus = "REJECTED" }));
        Assert.NotEqual(baseline, ControlAuditLogger.ComputeHash(entry with { SecondaryApproverId = "other" }));
        Assert.NotEqual(baseline, ControlAuditLogger.ComputeHash(entry with { InterlockBypassed = false }));
        Assert.NotEqual(baseline, ControlAuditLogger.ComputeHash(entry with { BypassReason = "Tampered" }));
        Assert.NotEqual(baseline, ControlAuditLogger.ComputeHash(entry with { Interlocks = ["ILK-101"] }));
        Assert.NotEqual(baseline, ControlAuditLogger.ComputeHash(entry with
        {
            Parameters = new Dictionary<string, object?> { ["speed"] = 99.9, ["ramp"] = "linear" }
        }));

        // Verify chain continuation across logger restart
        var restartedLogger = new ControlAuditLogger(_auditLogPath);
        var second = await restartedLogger.AppendAsync(new ControlAuditEntry
        {
            AuditId = "audit-002",
            Timestamp = new DateTimeOffset(2026, 12, 1, 10, 1, 0, TimeSpan.Zero),
            User = "operator1",
            Command = "STOP_MOTOR",
            Equipment = "M-101",
            ValidationStatus = "PASSED",
            Result = "CONFIRMED",
            CommunicationQuality = "Good",
            Simulated = false
        });

        Assert.Equal(entry.Hash, second.PreviousHash);
        Assert.True(restartedLogger.VerifyChainIntegrity(out var err2));
        Assert.Null(err2);
    }

    private sealed class DictionarySafetyContextProvider(
        IReadOnlyDictionary<string, AuthoritativeSafetyContext> contexts) : IControlSafetyContextProvider
    {
        public Task<AuthoritativeSafetyContext> GetSafetyContextAsync(
            string operatorId,
            string equipmentId,
            CancellationToken cancellationToken = default)
        {
            if (contexts.TryGetValue(operatorId, out var ctx))
            {
                return Task.FromResult(ctx);
            }

            return Task.FromResult(new AuthoritativeSafetyContext { IsSessionActive = false });
        }
    }

    private sealed class DelegateSafetyContextProvider(
        Func<string, string, AuthoritativeSafetyContext> resolver) : IControlSafetyContextProvider
    {
        public Task<AuthoritativeSafetyContext> GetSafetyContextAsync(
            string operatorId,
            string equipmentId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(resolver(operatorId, equipmentId));
    }
}
