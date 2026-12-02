using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArchScada.ControlBoundary;
using ArchScada.Desktop.Models;
using ArchScada.Desktop.Services;
using Xunit;

namespace ArchScada.Desktop.Tests;

/// <summary>
/// The splash readiness gate is the only thing standing between a tampered audit trail and an
/// operator trusting the HMI. It previously skipped verification entirely when the audit file was
/// absent, which is exactly what a deletion looks like from the gate's point of view.
/// </summary>
public sealed class AuditChainGateRegressionTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _auditDir;
    private readonly string _auditPath;

    public AuditChainGateRegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"archscada-audit-gate-{Guid.NewGuid():N}");
        _auditDir = Path.Combine(_tempDir, "audit");
        _auditPath = Path.Combine(_auditDir, "control_audit.jsonl");
        Directory.CreateDirectory(_auditDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private async Task<(StartupCheckState State, string Detail)> RunSafetyGateAsync(string? matrixPath = null)
    {
        using var bridge = new UnityBridgeService();
        var service = new DeploymentReadinessService(bridge, new DeploymentReadinessOptions
        {
            AuditDataDirectory = _auditDir,
            CauseAndEffectMatrixPath = matrixPath,
            HistorianStorageDirectory = Path.Combine(_tempDir, "historian"),
            ProbeTimeoutMs = 150
        });

        var spec = service.Checks.Single(check => check.Id == "sec");
        return await spec.ExecuteAsync(CancellationToken.None);
    }

    private async Task AppendAuditAsync(int count)
    {
        var logger = new ControlAuditLogger(_auditPath);
        for (var i = 1; i <= count; i++)
        {
            await logger.AppendAsync(new ControlAuditEntry
            {
                AuditId = $"gate-audit-{i:000}",
                User = "operator1",
                Command = "START_MOTOR",
                Equipment = "M-101",
                ValidationStatus = "PASSED",
                Result = "SIMULATED",
                CommunicationQuality = "Good",
                Simulated = true
            });
        }
    }

    [Fact]
    public async Task Gate_Passes_OnFreshDeployment_AndIntactChain()
    {
        var fresh = await RunSafetyGateAsync();
        Assert.Equal(StartupCheckState.Passed, fresh.State);

        await AppendAuditAsync(3);

        var intact = await RunSafetyGateAsync();
        Assert.Equal(StartupCheckState.Passed, intact.State);
    }

    [Fact]
    public async Task Gate_Fails_WhenAuditLogIsDeleted()
    {
        await AppendAuditAsync(3);
        File.Delete(_auditPath);

        var result = await RunSafetyGateAsync();

        Assert.Equal(StartupCheckState.Failed, result.State);
        Assert.Contains("deleted", result.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Gate_Fails_WhenAuditTailIsTruncated()
    {
        await AppendAuditAsync(4);
        var lines = File.ReadAllLines(_auditPath).Take(2);
        File.WriteAllLines(_auditPath, lines);

        var result = await RunSafetyGateAsync();

        Assert.Equal(StartupCheckState.Failed, result.State);
        Assert.Contains("removed from the tail", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gate_Fails_WhenAuditEntryIsEditedInPlace()
    {
        await AppendAuditAsync(3);
        var lines = File.ReadAllLines(_auditPath).ToList();
        lines[2] = lines[2].Replace("\"simulated\":true", "\"simulated\":false");
        File.WriteAllLines(_auditPath, lines);

        var result = await RunSafetyGateAsync();

        Assert.Equal(StartupCheckState.Failed, result.State);
    }
}
