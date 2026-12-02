using System;
using System.Collections.Generic;
using System.Linq;
using ArchScada.Desktop.Models;
using ArchScada.Desktop.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ArchScada.Desktop.Tests;

/// <summary>
/// RBAC and ISA-18.2 annunciation regressions. Both services had a fail-open: an empty configured
/// credential set kept the identity the parameterless constructor had auto-adopted, and a severity
/// escalation on an acknowledged alarm never re-annunciated.
/// </summary>
public sealed class OperatorAuthAndAlarmRegressionTests
{
    private static IConfiguration ConfigWithUsers(params (string Username, string Pin, string Role)[] users)
    {
        var data = new Dictionary<string, string?>
        {
            ["OperatorCredentials:SeedDefaults"] = "false"
        };

        for (var i = 0; i < users.Length; i++)
        {
            data[$"OperatorCredentials:Users:{i}:Username"] = users[i].Username;
            data[$"OperatorCredentials:Users:{i}:Pin"] = users[i].Pin;
            data[$"OperatorCredentials:Users:{i}:DisplayName"] = $"Test {users[i].Username}";
            data[$"OperatorCredentials:Users:{i}:Role"] = users[i].Role;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(data).Build();
    }

    [Fact]
    public void EmptyCredentialSet_DoesNotLeaveAnAuthenticatedOperatorIdentity()
    {
        var auth = new OperatorAuthService(ConfigWithUsers());

        Assert.False(auth.IsAuthenticated);
        Assert.Equal(OperatorRole.Viewer, auth.CurrentRole);
        Assert.False(auth.CanAcknowledgeAlarms);
        Assert.False(auth.CanChangeOptimizationMode);
        Assert.False(auth.CanShelveAlarms);
    }

    [Fact]
    public void EmptyCredentialSet_InvalidatesTheFactorySeededPins()
    {
        var auth = new OperatorAuthService(ConfigWithUsers());

        Assert.False(auth.Login("operator1", "1234"));
        Assert.False(auth.Login("engineer1", "9999"));
        Assert.False(auth.IsAuthenticated);
    }

    [Fact]
    public void ConfiguredCredentialSet_StillEstablishesItsRole()
    {
        var auth = new OperatorAuthService(ConfigWithUsers(("shift_lead", "4321", "ShiftSupervisor")));

        Assert.True(auth.IsAuthenticated);
        Assert.Equal("shift_lead", auth.CurrentOperatorId);
        Assert.Equal(OperatorRole.ShiftSupervisor, auth.CurrentRole);
        Assert.True(auth.CanShelveAlarms);
    }

    [Fact]
    public void Logout_ClearsOperatorPrivileges()
    {
        var auth = new OperatorAuthService();
        Assert.True(auth.IsAuthenticated);

        auth.Logout();

        Assert.False(auth.IsAuthenticated);
        Assert.Equal(OperatorRole.Viewer, auth.CurrentRole);
        Assert.False(auth.CanAcknowledgeAlarms);
        Assert.False(auth.CanShelveAlarms);
    }

    [Fact]
    public void Login_WrongPin_IsRejectedAndKeepsReadonlyRole()
    {
        var auth = new OperatorAuthService(ConfigWithUsers(("operator1", "1234", "Operator")));
        auth.Logout();

        Assert.False(auth.Login("operator1", "0000"));
        Assert.False(auth.IsAuthenticated);
        Assert.False(auth.CanAcknowledgeAlarms);
    }

    private static Isa182AlarmEngine BuildEngine()
    {
        var engine = new Isa182AlarmEngine(seedDefaultRules: false);
        engine.RegisterRule(new AlarmLimitRule(
            "T-ESC", "EQ-1", "Regression Area",
            highHigh: 90.0, high: 80.0, low: null, lowLow: null,
            deadband: 0.5, onDelayTicks: 1));
        return engine;
    }

    private static TelemetryTag Tag(double value) => new()
    {
        TagId = "T-ESC",
        Name = "Regression Temperature",
        Unit = "degC",
        Value = value
    };

    private const string AlarmId = "ALM-T-ESC";

    [Fact]
    public void SeverityEscalation_ReannunciatesAnAcknowledgedAlarm()
    {
        var engine = BuildEngine();
        var alarms = new List<AlarmItem>();

        engine.Evaluate(new[] { Tag(85.0) }, alarms);
        Assert.Equal(AlarmSeverity.High, Assert.Single(alarms).Severity);
        engine.SilenceHorn();
        engine.AcknowledgeAlarm(AlarmId, alarms);

        Assert.Equal(IsaAlarmState.AcknowledgedActive, engine.GetState(AlarmId));

        // Crossing HH on the same tag is a new condition under ISA-18.2 and must demand a fresh
        // acknowledgement rather than inheriting the one granted at the HI limit.
        engine.Evaluate(new[] { Tag(95.0) }, alarms);

        var alarm = Assert.Single(alarms);
        Assert.Equal(AlarmSeverity.Critical, alarm.Severity);
        Assert.False(alarm.IsAcknowledged);
        Assert.Equal(IsaAlarmState.UnacknowledgedActive, engine.GetState(AlarmId));
        Assert.True(engine.IsHornActive, "an escalation must re-announce audibly");
    }

    [Fact]
    public void SteadyViolation_DoesNotReAnnunciateAnAcknowledgedAlarm()
    {
        var engine = BuildEngine();
        var alarms = new List<AlarmItem>();

        engine.Evaluate(new[] { Tag(85.0) }, alarms);
        engine.AcknowledgeAlarm(AlarmId, alarms);
        engine.Evaluate(new[] { Tag(86.0) }, alarms);

        var alarm = Assert.Single(alarms);
        Assert.Equal(AlarmSeverity.High, alarm.Severity);
        Assert.True(alarm.IsAcknowledged);
        Assert.Equal(IsaAlarmState.AcknowledgedActive, engine.GetState(AlarmId));
        Assert.False(engine.IsHornActive);
    }

    [Fact]
    public void DeEscalation_KeepsTheStandingAcknowledgement()
    {
        var engine = BuildEngine();
        var alarms = new List<AlarmItem>();

        engine.Evaluate(new[] { Tag(95.0) }, alarms);
        engine.AcknowledgeAlarm(AlarmId, alarms);
        engine.Evaluate(new[] { Tag(85.0) }, alarms);

        var alarm = Assert.Single(alarms);
        Assert.True(alarm.IsAcknowledged);
        Assert.Equal(IsaAlarmState.AcknowledgedActive, engine.GetState(AlarmId));
    }

    [Fact]
    public void UnacknowledgedAlarm_StillCreatesExactlyOneEntryPerTag()
    {
        var engine = BuildEngine();
        var alarms = new List<AlarmItem>();

        for (var tick = 0; tick < 5; tick++)
        {
            engine.Evaluate(new[] { Tag(95.0) }, alarms);
        }

        Assert.Single(alarms);
        Assert.Equal(AlarmSeverity.Critical, alarms[0].Severity);
    }
}
