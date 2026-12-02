using System;
using System.IO;
using System.Threading.Tasks;
using ArchScada.ControlBoundary;
using ArchScada.Desktop.Services;
using Xunit;

namespace ArchScada.Desktop.Tests;

/// <summary>
/// --verify-audit is the only re-derivation path an operator can run against an archived audit log,
/// and it is what deploy/scripts/verify-backup.sh calls through ARCHSCADA_AUDIT_VERIFIER. Shell can
/// prove linkage and anchor agreement but cannot reproduce the entry hash, so an edited field inside a
/// still-linked chain is invisible there; these tests pin the cases the CLI exists to catch.
/// </summary>
public sealed class AuditVerificationCliTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _auditPath;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public AuditVerificationCliTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"archscada-audit-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _auditPath = Path.Combine(_tempDir, "control_audit.jsonl");
    }

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private async Task WriteChainAsync(int entries)
    {
        var logger = new ControlAuditLogger(_auditPath);
        for (var i = 0; i < entries; i++)
        {
            await logger.AppendAsync(new ControlAuditEntry
            {
                AuditId = $"audit-{i}",
                User = "operator",
                Command = "START",
                Equipment = "CHPP-MILL-01",
                Result = "SUCCESS",
                ValidationStatus = "AUTHORIZED",
                DurationSeconds = 1.25,
            });
        }
    }

    [Fact]
    public void Run_MissingPath_ReturnsUsageExitCode()
    {
        Assert.Equal(2, AuditVerificationCli.Run(null, _output, _error));
        Assert.Contains("--verify-audit", _error.ToString());
    }

    [Fact]
    public void Run_AbsentFile_FailsInsteadOfReportingClean()
    {
        var exit = AuditVerificationCli.Run(Path.Combine(_tempDir, "nope.jsonl"), _output, _error);

        Assert.Equal(1, exit);
        Assert.Contains("not found", _error.ToString());
    }

    [Fact]
    public async Task Run_IntactChain_PassesWithEntryCount()
    {
        await WriteChainAsync(3);

        Assert.Equal(0, AuditVerificationCli.Run(_auditPath, _output, _error));
        Assert.Contains("[PASS]", _output.ToString());
        Assert.Contains("3 entries", _output.ToString());
    }

    [Fact]
    public async Task Run_EditedFieldWithinIntactLinkage_Fails()
    {
        await WriteChainAsync(3);
        var lines = await File.ReadAllLinesAsync(_auditPath);
        lines[1] = lines[1].Replace("\"user\":\"operator\"", "\"user\":\"someone-else\"");
        await File.WriteAllLinesAsync(_auditPath, lines);

        Assert.Equal(1, AuditVerificationCli.Run(_auditPath, _output, _error));
        Assert.Contains("hash mismatch", _error.ToString());
    }

    [Fact]
    public async Task Run_DeletedTail_FailsViaAnchor()
    {
        await WriteChainAsync(4);
        var lines = await File.ReadAllLinesAsync(_auditPath);
        await File.WriteAllLinesAsync(_auditPath, lines[..3]);

        Assert.Equal(1, AuditVerificationCli.Run(_auditPath, _output, _error));
        Assert.Contains("tail", _error.ToString());
    }
}
