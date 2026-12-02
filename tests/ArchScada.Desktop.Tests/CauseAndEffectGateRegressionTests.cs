using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArchScada.Desktop.Models;
using ArchScada.Desktop.Services;
using Xunit;

namespace ArchScada.Desktop.Tests;

/// <summary>
/// The readiness gate previously certified the built-in fallback matrix, so it reported a healthy
/// cause-and-effect register even when the engineered matrix on disk was missing or unparseable.
/// </summary>
public sealed class CauseAndEffectGateRegressionTests : IDisposable
{
    private const string SingleRuleMatrix = """
    {"rules":[
      {"ruleId":"Rule-DISK-1","equipmentId":"M-700","commandType":"START_MOTOR",
       "requiredPermission":"CONTROL_MOTORS","safeState":"Stopped",
       "requiredInterlocks":["ILK-DISK-1"],"isApproved":true}]}
    """;

    private readonly string _tempDir;

    public CauseAndEffectGateRegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"archscada-ce-gate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private async Task<(StartupCheckState State, string Detail)> RunSafetyGateAsync(string? matrixPath)
    {
        using var bridge = new UnityBridgeService();
        var service = new DeploymentReadinessService(bridge, new DeploymentReadinessOptions
        {
            AuditDataDirectory = Path.Combine(_tempDir, "audit"),
            CauseAndEffectMatrixPath = matrixPath,
            HistorianStorageDirectory = Path.Combine(_tempDir, "historian"),
            ProbeTimeoutMs = 150
        });

        var spec = service.Checks.Single(check => check.Id == "sec");
        return await spec.ExecuteAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Gate_LoadsMatrixFromDisk_InsteadOfFactoryDefaults()
    {
        var path = Path.Combine(_tempDir, "CauseAndEffectMatrix.json");
        File.WriteAllText(path, SingleRuleMatrix);

        var result = await RunSafetyGateAsync(path);

        Assert.Equal(StartupCheckState.Passed, result.State);
        Assert.Contains("1)", result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Rule-101", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gate_Fails_WhenMatrixFileIsUnparseable()
    {
        var path = Path.Combine(_tempDir, "CauseAndEffectMatrix.json");
        File.WriteAllText(path, "{\"rules\": [ broken");

        var result = await RunSafetyGateAsync(path);

        Assert.Equal(StartupCheckState.Failed, result.State);
        Assert.Contains("could not be loaded", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gate_Fails_WhenMatrixHasNoInterlockRules()
    {
        var path = Path.Combine(_tempDir, "CauseAndEffectMatrix.json");
        File.WriteAllText(path, """
        {"rules":[
          {"ruleId":"Rule-NOILK","equipmentId":"M-701","commandType":"START_MOTOR",
           "requiredPermission":"CONTROL_MOTORS","safeState":"Stopped",
           "requiredInterlocks":[],"isApproved":true}]}
        """);

        var result = await RunSafetyGateAsync(path);

        Assert.Equal(StartupCheckState.Failed, result.State);
        Assert.Contains("no interlock rules", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gate_ResolvesTrackedMatrix_WhenNoPathIsConfigured()
    {
        var result = await RunSafetyGateAsync(matrixPath: null);

        Assert.Equal(StartupCheckState.Passed, result.State);
    }
}
