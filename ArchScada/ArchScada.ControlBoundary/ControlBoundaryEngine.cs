using System.Diagnostics;

namespace ArchScada.ControlBoundary;

/// <summary>
/// Enforces the Arch SCADA Control Safety Boundary:
/// - Read-only / simulated by default unless real control is explicitly authorized and C&amp;E verified.
/// - Validates operator permissions, session, explicit confirmation, parameter range, interlocks,
///   communication quality, and Cause-and-Effect matrix registration.
/// - Strictly prohibits automatic shutdowns and automatic restarts.
/// - Audits every control attempt to an append-only JSONL log.
/// </summary>
public sealed class ControlBoundaryEngine : IControlBoundaryEngine
{
    private static readonly TimeSpan MaxTelemetryAgeForControl = TimeSpan.FromSeconds(5);

    private readonly ControlAuditLogger _auditLogger;
    private readonly SimulatedControlAdapter _simulatedAdapter;
    private readonly RealControlAdapter _realAdapter;
    private readonly ControlAuthorizationState _authorizationState;
    private readonly IControlSafetyContextProvider? _safetyContextProvider;
    private readonly ControlBoundaryOptions _options;
    private readonly List<CauseAndEffectRule> _causeAndEffectRules = new();
    private readonly object _rulesLock = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _operatorCommandWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _rateLimitLock = new();

    public ControlBoundaryEngine(
        ControlAuditLogger auditLogger,
        SimulatedControlAdapter? simulatedAdapter = null,
        RealControlAdapter? realAdapter = null,
        ControlAuthorizationState? authorizationState = null,
        IEnumerable<CauseAndEffectRule>? initialRules = null,
        IControlSafetyContextProvider? safetyContextProvider = null,
        ControlBoundaryOptions? options = null)
    {
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _authorizationState = authorizationState ?? new ControlAuthorizationState();
        _simulatedAdapter = simulatedAdapter ?? new SimulatedControlAdapter();
        _realAdapter = realAdapter ?? new RealControlAdapter(() => _authorizationState);
        _safetyContextProvider = safetyContextProvider;
        _options = options ?? new ControlBoundaryOptions();

        if (initialRules is not null)
        {
            RegisterCauseAndEffectMatrix(initialRules, markVerified: _authorizationState.CauseAndEffectVerified);
        }
    }

    public ControlAuthorizationState AuthorizationState => _authorizationState;

    public void RegisterCauseAndEffectRule(CauseAndEffectRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        lock (_rulesLock)
        {
            _causeAndEffectRules.RemoveAll(r =>
                string.Equals(r.EquipmentId, rule.EquipmentId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.CommandType, rule.CommandType, StringComparison.OrdinalIgnoreCase));
            _causeAndEffectRules.Add(rule);
        }
    }

    public void RegisterCauseAndEffectMatrix(IEnumerable<CauseAndEffectRule> rules, bool markVerified = true)
    {
        ArgumentNullException.ThrowIfNull(rules);

        lock (_rulesLock)
        {
            foreach (var rule in rules)
            {
                if (rule is null)
                {
                    continue;
                }

                _causeAndEffectRules.RemoveAll(r =>
                    string.Equals(r.EquipmentId, rule.EquipmentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.CommandType, rule.CommandType, StringComparison.OrdinalIgnoreCase));
                _causeAndEffectRules.Add(rule);
            }
        }

        if (markVerified)
        {
            _authorizationState.CauseAndEffectVerified = true;
        }
    }

    public async Task<ControlCommandResult> ExecuteCommandAsync(
        ControlCommandRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var stopwatch = Stopwatch.StartNew();
        var utcNow = (_options.UtcNowProvider ?? (() => DateTimeOffset.UtcNow))();

        // 1. Enforce prohibition on automatic shutdowns and automatic restarts.
        if (IsAutomaticShutdownOrRestart(request))
        {
            return await RejectAndAuditAsync(
                request,
                rule: null,
                ControlExecutionStatus.Rejected,
                "Automatic shutdowns and automatic restarts are prohibited; explicit manual operator command is required.",
                stopwatch.Elapsed,
                cancellationToken).ConfigureAwait(false);
        }

        // 1b. Validate required equipment and command identifiers.
        if (string.IsNullOrWhiteSpace(request.EquipmentId) || string.IsNullOrWhiteSpace(request.CommandType))
        {
            return await RejectAndAuditAsync(
                request,
                rule: null,
                ControlExecutionStatus.Rejected,
                "EquipmentId and CommandType are required.",
                stopwatch.Elapsed,
                cancellationToken).ConfigureAwait(false);
        }

        // 2. Validate operator identity and per-operator sliding-window rate limit.
        if (string.IsNullOrWhiteSpace(request.OperatorId))
        {
            return await RejectAndAuditAsync(
                request,
                rule: null,
                ControlExecutionStatus.Rejected,
                "Operator identity is required.",
                stopwatch.Elapsed,
                cancellationToken).ConfigureAwait(false);
        }

        if (!TryConsumeRateLimit(request.OperatorId, utcNow))
        {
            return await RejectAndAuditAsync(
                request,
                rule: null,
                ControlExecutionStatus.Rejected,
                $"Rate limit exceeded for operator '{request.OperatorId}': maximum {_options.MaxCommandsPerWindow} commands per {_options.RateLimitWindow.TotalSeconds:0.#}s.",
                stopwatch.Elapsed,
                cancellationToken).ConfigureAwait(false);
        }

        // 2b. Resolve authoritative safety context if configured; fail closed for real control if missing.
        AuthoritativeSafetyContext? authoritative = null;
        if (_safetyContextProvider is not null)
        {
            authoritative = await _safetyContextProvider
                .GetSafetyContextAsync(request.OperatorId, request.EquipmentId, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (_authorizationState.IsRealControlAuthorized && _options.RequireAuthoritativeSafetyProviderForRealControl)
        {
            return await RejectAndAuditAsync(
                request,
                rule: null,
                ControlExecutionStatus.Blocked,
                "Real control requires an authoritative safety context provider; caller-supplied safety flags are not trusted.",
                stopwatch.Elapsed,
                cancellationToken).ConfigureAwait(false);
        }

        var effectiveSessionActive = authoritative?.IsSessionActive ?? request.IsSessionActive;
        var effectivePermissions = authoritative?.OperatorPermissions ?? request.OperatorPermissions;
        var effectiveEquipmentFaulted = authoritative?.EquipmentFaulted ?? request.EquipmentFaulted;
        var effectiveCommQuality = authoritative?.CommunicationQuality ?? request.CommunicationQuality;
        var effectiveTelemetryAge = authoritative is not null ? authoritative.LastTelemetryAge : request.LastTelemetryAge;
        var effectiveInterlockIds = authoritative is not null
            ? authoritative.InterlockStates.Where(kv => kv.Value).Select(kv => kv.Key).ToArray()
            : request.InterlockIds;

        if (!effectiveSessionActive)
        {
            return await RejectAndAuditAsync(
                request,
                rule: null,
                ControlExecutionStatus.Rejected,
                "Operator session is expired or inactive.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds).ConfigureAwait(false);
        }

        // 3. Validate explicit operator confirmation flag.
        if (!request.OperatorConfirmed)
        {
            return await RejectAndAuditAsync(
                request,
                rule: null,
                ControlExecutionStatus.Rejected,
                "Explicit operator confirmation is required before executing control commands.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds).ConfigureAwait(false);
        }

        // 4. Validate Cause-and-Effect matrix registration.
        var rule = FindApprovedRule(request.EquipmentId, request.CommandType);
        if (rule is null)
        {
            return await RejectAndAuditAsync(
                request,
                rule: null,
                ControlExecutionStatus.Blocked,
                $"No approved Cause-and-Effect rule registered for equipment '{request.EquipmentId}' and command '{request.CommandType}'.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds).ConfigureAwait(false);
        }

        // 5. Validate operator permission (both request-level and C&E rule-level).
        if (!HasRequiredPermissions(request.RequiredPermission, effectivePermissions, rule, out var missingPermission))
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Rejected,
                $"Operator '{request.OperatorId}' lacks required permission '{missingPermission}'.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds).ConfigureAwait(false);
        }

        // 6. Validate parameter range against Cause-and-Effect bounds.
        if (!IsParameterWithinRange(request, rule, out var rangeError))
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Rejected,
                rangeError!,
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds).ConfigureAwait(false);
        }

        // 6b. Validate dual-control approval when required by rule or interlock bypass.
        string? secondaryApproverId = null;
        var interlockBypassed = false;
        string? bypassReason = null;

        if (rule.RequiresDualControl || request.InterlockBypassRequested)
        {
            var dualControlError = await ValidateDualControlAsync(
                request,
                rule,
                utcNow,
                cancellationToken).ConfigureAwait(false);

            if (dualControlError is not null)
            {
                return await RejectAndAuditAsync(
                    request,
                    rule,
                    ControlExecutionStatus.Rejected,
                    dualControlError,
                    stopwatch.Elapsed,
                    cancellationToken,
                    effectiveCommQuality: effectiveCommQuality,
                    effectiveInterlocks: effectiveInterlockIds).ConfigureAwait(false);
            }

            secondaryApproverId = request.DualControlApproval!.ApproverOperatorId.Trim();
            if (request.InterlockBypassRequested)
            {
                interlockBypassed = true;
                bypassReason = !string.IsNullOrWhiteSpace(request.InterlockBypassReason)
                    ? request.InterlockBypassReason.Trim()
                    : request.DualControlApproval!.Reason!.Trim();
            }
        }

        // 7. Validate interlock status, equipment fault state, and communication quality.
        if (authoritative?.HardwareSafetyInterlockTripped == true)
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Blocked,
                "Hardware/safety-PLC interlock is tripped and cannot be bypassed.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId).ConfigureAwait(false);
        }

        if (!interlockBypassed && !AreInterlocksSatisfied(request, rule, authoritative))
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Blocked,
                "Safety or process interlocks are not satisfied.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId).ConfigureAwait(false);
        }

        if (effectiveEquipmentFaulted &&
            !string.Equals(request.CommandType, "RESET_FAULT", StringComparison.OrdinalIgnoreCase))
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Blocked,
                $"Equipment '{request.EquipmentId}' is faulted and requires fault clearance before control.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId,
                interlockBypassed: interlockBypassed,
                bypassReason: bypassReason).ConfigureAwait(false);
        }

        // An unknown telemetry age is treated as stale: without a fresh sample the boundary cannot
        // know the plant state, so it must block rather than assume the last reading still holds.
        var telemetryAgeInvalid = !effectiveTelemetryAge.HasValue
            || effectiveTelemetryAge.Value < TimeSpan.Zero
            || effectiveTelemetryAge.Value > MaxTelemetryAgeForControl;

        if (effectiveCommQuality != CommunicationQuality.Good || telemetryAgeInvalid)
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Blocked,
                "Communication quality is not Good; control commands are blocked.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId,
                interlockBypassed: interlockBypassed,
                bypassReason: bypassReason).ConfigureAwait(false);
        }

        // 8. Select adapter: Simulated by default; Real only when explicitly authorized and C&E verified.
        if (!_authorizationState.IsRealControlAuthorized)
        {
            var simResult = await _simulatedAdapter.ExecuteAsync(request, rule, cancellationToken).ConfigureAwait(false);
            var audit = await WriteAuditAsync(
                request,
                rule,
                validationStatus: "PASSED",
                resultCode: "SIMULATED",
                feedback: simResult.EquipmentFeedbackState,
                simulated: true,
                reason: null,
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId,
                interlockBypassed: interlockBypassed,
                bypassReason: bypassReason).ConfigureAwait(false);

            return simResult with { AuditId = audit.AuditId };
        }

        if (!_authorizationState.CauseAndEffectVerified)
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Blocked,
                "Real control is blocked: Cause-and-Effect matrix is not verified.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId,
                interlockBypassed: interlockBypassed,
                bypassReason: bypassReason).ConfigureAwait(false);
        }

        if (_authorizationState.AuthorizedEquipmentIds.Count > 0 &&
            !_authorizationState.AuthorizedEquipmentIds.Any(id =>
                string.Equals(id, request.EquipmentId, StringComparison.OrdinalIgnoreCase)))
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Blocked,
                $"Equipment '{request.EquipmentId}' is outside the authorized control scope.",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId,
                interlockBypassed: interlockBypassed,
                bypassReason: bypassReason).ConfigureAwait(false);
        }

        try
        {
            var realResult = await _realAdapter.ExecuteAsync(request, rule, cancellationToken).ConfigureAwait(false);
            var audit = await WriteAuditAsync(
                request,
                rule,
                validationStatus: "PASSED",
                resultCode: MapStatusToAuditResult(realResult.Status),
                feedback: realResult.EquipmentFeedbackState,
                simulated: false,
                reason: realResult.FailureReason,
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId,
                interlockBypassed: interlockBypassed,
                bypassReason: bypassReason).ConfigureAwait(false);

            return realResult with { AuditId = audit.AuditId };
        }
        catch (TimeoutException ex)
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Timeout,
                $"Command timed out without PLC confirmation: {ex.Message}",
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId,
                interlockBypassed: interlockBypassed,
                bypassReason: bypassReason).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await RejectAndAuditAsync(
                request,
                rule,
                ControlExecutionStatus.Blocked,
                ex.Message,
                stopwatch.Elapsed,
                cancellationToken,
                effectiveCommQuality: effectiveCommQuality,
                effectiveInterlocks: effectiveInterlockIds,
                secondaryApproverId: secondaryApproverId,
                interlockBypassed: interlockBypassed,
                bypassReason: bypassReason).ConfigureAwait(false);
        }
    }

    private CauseAndEffectRule? FindApprovedRule(string equipmentId, string commandType)
    {
        lock (_rulesLock)
        {
            return _causeAndEffectRules.FirstOrDefault(r =>
                r.IsApproved &&
                string.Equals(r.EquipmentId, equipmentId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.CommandType, commandType, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static bool IsAutomaticShutdownOrRestart(ControlCommandRequest request)
    {
        if (request.IsAutomaticTrigger)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(request.TriggerSource) &&
            request.TriggerSource.Contains("auto", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(request.CommandType))
        {
            return false;
        }

        return request.CommandType.Contains("AUTO_SHUTDOWN", StringComparison.OrdinalIgnoreCase) ||
               request.CommandType.Contains("AUTOMATIC_SHUTDOWN", StringComparison.OrdinalIgnoreCase) ||
               request.CommandType.Contains("AUTO_RESTART", StringComparison.OrdinalIgnoreCase) ||
               request.CommandType.Contains("AUTOMATIC_RESTART", StringComparison.OrdinalIgnoreCase);
    }

    private bool TryConsumeRateLimit(string operatorId, DateTimeOffset utcNow)
    {
        if (_options.MaxCommandsPerWindow <= 0 || _options.RateLimitWindow <= TimeSpan.Zero)
        {
            return true;
        }

        var key = operatorId.Trim();
        var cutoff = utcNow - _options.RateLimitWindow;

        lock (_rateLimitLock)
        {
            if (!_operatorCommandWindows.TryGetValue(key, out var queue))
            {
                queue = new Queue<DateTimeOffset>();
                _operatorCommandWindows[key] = queue;
            }

            while (queue.Count > 0 && queue.Peek() <= cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count >= _options.MaxCommandsPerWindow)
            {
                return false;
            }

            queue.Enqueue(utcNow);
            return true;
        }
    }

    private async Task<string?> ValidateDualControlAsync(
        ControlCommandRequest request,
        CauseAndEffectRule rule,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken)
    {
        var approval = request.DualControlApproval;
        if (approval is null)
        {
            return "Dual-control approval is required for this operation.";
        }

        if (!approval.ApproverConfirmed)
        {
            return "Dual-control approver confirmation is required.";
        }

        if (string.IsNullOrWhiteSpace(approval.ApproverOperatorId))
        {
            return "Dual-control approver identity is required.";
        }

        var primaryId = request.OperatorId.Trim();
        var approverId = approval.ApproverOperatorId.Trim();
        if (string.Equals(primaryId, approverId, StringComparison.OrdinalIgnoreCase))
        {
            return "Dual-control requires a distinct secondary operator; self-approval is prohibited.";
        }

        if (approval.ApprovedAt < utcNow - _options.DualControlApprovalMaxAge)
        {
            return "Dual-control approval has expired.";
        }

        if (approval.ApprovedAt > utcNow + _options.DualControlMaxFutureSkew)
        {
            return "Dual-control approval timestamp is invalid (in the future).";
        }

        if (request.InterlockBypassRequested &&
            string.IsNullOrWhiteSpace(request.InterlockBypassReason) &&
            string.IsNullOrWhiteSpace(approval.Reason))
        {
            return "Interlock bypass requires a documented reason.";
        }

        var requiredApproverPerm = !string.IsNullOrWhiteSpace(rule.SecondaryRequiredPermission)
            ? rule.SecondaryRequiredPermission
            : rule.RequiredPermission;

        if (_safetyContextProvider is not null)
        {
            var approverContext = await _safetyContextProvider
                .GetSafetyContextAsync(approverId, request.EquipmentId, cancellationToken)
                .ConfigureAwait(false);

            if (!approverContext.IsSessionActive)
            {
                return $"Dual-control approver '{approverId}' session is expired or inactive.";
            }

            if (!string.IsNullOrWhiteSpace(requiredApproverPerm) &&
                !approverContext.OperatorPermissions.Any(p =>
                    string.Equals(p, requiredApproverPerm, StringComparison.OrdinalIgnoreCase)))
            {
                return $"Dual-control approver '{approverId}' lacks required permission '{requiredApproverPerm}'.";
            }
        }
        else if (!string.IsNullOrWhiteSpace(requiredApproverPerm) &&
                 !approval.ApproverPermissions.Any(p =>
                     string.Equals(p, requiredApproverPerm, StringComparison.OrdinalIgnoreCase)))
        {
            return $"Dual-control approver '{approverId}' lacks required permission '{requiredApproverPerm}'.";
        }

        return null;
    }

    private static bool AreInterlocksSatisfied(
        ControlCommandRequest request,
        CauseAndEffectRule rule,
        AuthoritativeSafetyContext? authoritative)
    {
        if (authoritative is not null)
        {
            if (rule.RequiredInterlocks.Count == 0)
            {
                return authoritative.InterlockStates.Count == 0 ||
                       authoritative.InterlockStates.Values.All(v => v);
            }

            return rule.RequiredInterlocks.All(reqId =>
                authoritative.InterlockStates.TryGetValue(reqId, out var satisfied) && satisfied);
        }

        if (!request.InterlocksSatisfied)
        {
            return false;
        }

        if (rule.RequiredInterlocks.Count > 0)
        {
            return rule.RequiredInterlocks.All(reqId =>
                request.InterlockIds.Any(id => string.Equals(id, reqId, StringComparison.OrdinalIgnoreCase)));
        }

        return true;
    }

    private static bool HasRequiredPermissions(
        string requestRequiredPermission,
        IReadOnlyCollection<string> operatorPermissions,
        CauseAndEffectRule rule,
        out string missingPermission)
    {
        if (!string.IsNullOrWhiteSpace(requestRequiredPermission) &&
            !operatorPermissions.Any(p =>
                string.Equals(p, requestRequiredPermission, StringComparison.OrdinalIgnoreCase)))
        {
            missingPermission = requestRequiredPermission;
            return false;
        }

        if (!string.IsNullOrWhiteSpace(rule.RequiredPermission) &&
            !operatorPermissions.Any(p =>
                string.Equals(p, rule.RequiredPermission, StringComparison.OrdinalIgnoreCase)))
        {
            missingPermission = rule.RequiredPermission;
            return false;
        }

        missingPermission = string.Empty;
        return true;
    }

    private static bool IsParameterWithinRange(
        ControlCommandRequest request,
        CauseAndEffectRule rule,
        out string? error)
    {
        if (!rule.MinParameter.HasValue && !rule.MaxParameter.HasValue)
        {
            error = null;
            return true;
        }

        if (!request.NumericParameter.HasValue)
        {
            error = $"Numeric parameter is required for command '{request.CommandType}' on '{request.EquipmentId}'.";
            return false;
        }

        var value = request.NumericParameter.Value;
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            error = "Numeric parameter must be a finite number.";
            return false;
        }

        if (rule.MinParameter.HasValue && value < rule.MinParameter.Value)
        {
            error = $"Parameter {value} is below minimum allowed {rule.MinParameter.Value}.";
            return false;
        }

        if (rule.MaxParameter.HasValue && value > rule.MaxParameter.Value)
        {
            error = $"Parameter {value} exceeds maximum allowed {rule.MaxParameter.Value}.";
            return false;
        }

        error = null;
        return true;
    }

    private async Task<ControlCommandResult> RejectAndAuditAsync(
        ControlCommandRequest request,
        CauseAndEffectRule? rule,
        ControlExecutionStatus status,
        string reason,
        TimeSpan duration,
        CancellationToken cancellationToken,
        CommunicationQuality? effectiveCommQuality = null,
        IReadOnlyCollection<string>? effectiveInterlocks = null,
        string? secondaryApproverId = null,
        bool interlockBypassed = false,
        string? bypassReason = null)
    {
        var resultCode = MapStatusToAuditResult(status);
        var audit = await WriteAuditAsync(
            request,
            rule,
            validationStatus: resultCode,
            resultCode: resultCode,
            feedback: null,
            simulated: !_authorizationState.IsRealControlAuthorized,
            reason: reason,
            duration,
            cancellationToken,
            effectiveCommQuality: effectiveCommQuality,
            effectiveInterlocks: effectiveInterlocks,
            secondaryApproverId: secondaryApproverId,
            interlockBypassed: interlockBypassed,
            bypassReason: bypassReason).ConfigureAwait(false);

        return new ControlCommandResult
        {
            Accepted = false,
            ExecutedOnDevice = false,
            IsSimulated = !_authorizationState.IsRealControlAuthorized,
            Status = status,
            Message = reason,
            FailureReason = reason,
            MatchedCauseAndEffectRuleId = rule?.RuleId,
            AuditId = audit.AuditId,
            CompletedAt = DateTimeOffset.UtcNow
        };
    }

    private Task<ControlAuditEntry> WriteAuditAsync(
        ControlCommandRequest request,
        CauseAndEffectRule? rule,
        string validationStatus,
        string resultCode,
        string? feedback,
        bool simulated,
        string? reason,
        TimeSpan duration,
        CancellationToken cancellationToken,
        CommunicationQuality? effectiveCommQuality = null,
        IReadOnlyCollection<string>? effectiveInterlocks = null,
        string? secondaryApproverId = null,
        bool interlockBypassed = false,
        string? bypassReason = null)
    {
        var entry = new ControlAuditEntry
        {
            AuditId = Guid.NewGuid().ToString("D"),
            Timestamp = DateTimeOffset.UtcNow,
            User = request.OperatorId,
            Command = request.CommandType,
            Equipment = request.EquipmentId,
            Parameters = request.Parameters,
            ValidationStatus = validationStatus,
            Result = resultCode,
            Feedback = feedback,
            CeRule = rule?.RuleId,
            Interlocks = effectiveInterlocks ?? request.InterlockIds,
            CommunicationQuality = (effectiveCommQuality ?? request.CommunicationQuality).ToString(),
            DurationSeconds = duration.TotalSeconds,
            Simulated = simulated,
            SecondaryApproverId = secondaryApproverId,
            InterlockBypassed = interlockBypassed,
            BypassReason = bypassReason,
            Reason = reason
        };

        return _auditLogger.AppendAsync(entry, cancellationToken);
    }

    private static string MapStatusToAuditResult(ControlExecutionStatus status) => status switch
    {
        ControlExecutionStatus.Simulated => "SIMULATED",
        ControlExecutionStatus.Success => "SUCCESS",
        ControlExecutionStatus.Confirmed => "CONFIRMED",
        ControlExecutionStatus.Timeout => "TIMEOUT",
        ControlExecutionStatus.Unconfirmed => "UNCONFIRMED",
        ControlExecutionStatus.Blocked => "BLOCKED",
        ControlExecutionStatus.Rejected => "REJECTED",
        _ => "UNCONFIRMED"
    };
}
