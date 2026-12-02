using System.Text.Json;
using ArchScada.ControlBoundary;
using Xunit;

namespace ArchScada.ControlBoundary.Tests;

/// <summary>
/// Negative on-disk tamper cases for the SHA-256 audit chain. The pre-existing suite proved
/// field-level hash sensitivity in memory, but never attacked the persisted JSONL, which is where
/// tampering actually happens.
/// </summary>
public sealed class AuditChainTamperRegressionTests : IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly string _tempDir;
    private readonly string _auditLogPath;

    public AuditChainTamperRegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"archscada-audit-tamper-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _auditLogPath = Path.Combine(_tempDir, "control-audit.jsonl");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static ControlAuditEntry Entry(string id, string result) => new()
    {
        AuditId = id,
        Timestamp = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
        User = "operator1",
        Command = "START_MOTOR",
        Equipment = "M-101",
        ValidationStatus = "PASSED",
        Result = result,
        Feedback = "RUNNING",
        CeRule = "CE-M101-START",
        Interlocks = new[] { "ILK-101" },
        CommunicationQuality = "Good",
        DurationSeconds = 0.5,
        Simulated = true
    };

    private async Task AppendChainAsync(int count)
    {
        var logger = new ControlAuditLogger(_auditLogPath);
        for (var i = 1; i <= count; i++)
        {
            await logger.AppendAsync(Entry($"audit-{i:000}", i % 2 == 0 ? "CONFIRMED" : "SIMULATED"));
        }
    }

    private List<string> ReadLogLines() =>
        File.ReadAllLines(_auditLogPath).Where(line => !string.IsNullOrWhiteSpace(line)).ToList();

    private void WriteLogLines(IEnumerable<string> lines) => File.WriteAllLines(_auditLogPath, lines);

    [Fact]
    public async Task CleanChain_VerifiesAndRecordsAnchor()
    {
        await AppendChainAsync(3);

        var verifier = new ControlAuditLogger(_auditLogPath);

        Assert.True(verifier.VerifyChainIntegrity(out var error));
        Assert.Null(error);
        Assert.Equal(3, ReadLogLines().Count);
        Assert.True(File.Exists(_auditLogPath + ".head"), "the chain anchor must be recorded on every append");
    }

    [Fact]
    public async Task VerifyChainIntegrity_DetectsEditedFieldInPersistedEntry()
    {
        await AppendChainAsync(3);
        var lines = ReadLogLines();

        var tampered = JsonSerializer.Deserialize<ControlAuditEntry>(lines[1], SerializerOptions)!;
        lines[1] = JsonSerializer.Serialize(tampered with { Result = "SUCCESS" }, SerializerOptions);
        WriteLogLines(lines);

        var verifier = new ControlAuditLogger(_auditLogPath);

        Assert.False(verifier.VerifyChainIntegrity(out var error));
        Assert.Contains("hash mismatch", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyChainIntegrity_DetectsDeletedMiddleEntry()
    {
        await AppendChainAsync(4);
        var lines = ReadLogLines();
        lines.RemoveAt(1);
        WriteLogLines(lines);

        var verifier = new ControlAuditLogger(_auditLogPath);

        Assert.False(verifier.VerifyChainIntegrity(out var error));
        Assert.Contains("hash chain", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyChainIntegrity_DetectsSilentTailTruncation()
    {
        // The attack a plain chain cannot see: the surviving lines still form a valid chain from
        // GENESIS, so removing entries off the end is undetectable without the anchored count.
        await AppendChainAsync(4);
        WriteLogLines(ReadLogLines().Take(2));

        var verifier = new ControlAuditLogger(_auditLogPath);

        Assert.False(verifier.VerifyChainIntegrity(out var error));
        Assert.Contains("removed from the tail", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyChainIntegrity_DetectsWholeFileDeletion()
    {
        await AppendChainAsync(3);
        File.Delete(_auditLogPath);

        var verifier = new ControlAuditLogger(_auditLogPath);

        Assert.False(verifier.VerifyChainIntegrity(out var error));
        Assert.Contains("deleted", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyChainIntegrity_RejectsRewrittenAnchorHead()
    {
        await AppendChainAsync(3);
        File.WriteAllText(_auditLogPath + ".head", $"3|{new string('0', 64)}");

        var verifier = new ControlAuditLogger(_auditLogPath);

        Assert.False(verifier.VerifyChainIntegrity(out var error));
        Assert.Contains("rewritten in place", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LegacyLogWithoutAnchor_StillVerifiesAfterUpgrade()
    {
        // Logs written before the anchor existed must not be reported as tampered on first open.
        await AppendChainAsync(2);
        File.Delete(_auditLogPath + ".head");

        var verifier = new ControlAuditLogger(_auditLogPath);

        Assert.True(verifier.VerifyChainIntegrity(out var error));
        Assert.Null(error);
    }

    [Fact]
    public void MissingLogWithoutAnchor_IsTreatedAsFreshDeployment()
    {
        var verifier = new ControlAuditLogger(_auditLogPath);

        Assert.True(verifier.VerifyChainIntegrity(out var error));
        Assert.Null(error);
        Assert.Null(verifier.TailCorruptionDetail);
    }

    [Fact]
    public async Task Constructor_TornFinalLine_DoesNotThrowAndReportsCorruption()
    {
        // A power loss mid-append leaves an unterminated record. Construction previously threw, which
        // took the whole HMI shell down and locked the operator out of an otherwise healthy plant.
        await AppendChainAsync(2);
        await File.AppendAllTextAsync(_auditLogPath, "{\"auditId\":\"audit-003\",\"user\":\"oper");

        var ctorFailure = Record.Exception(() => { _ = new ControlAuditLogger(_auditLogPath); });
        Assert.Null(ctorFailure);

        var verifier = new ControlAuditLogger(_auditLogPath);
        Assert.False(verifier.VerifyChainIntegrity(out _));
    }

    [Fact]
    public async Task ReadAll_TornFinalLine_SkipsDamagedRecordInsteadOfThrowing()
    {
        await AppendChainAsync(2);
        await File.AppendAllTextAsync(_auditLogPath, "{\"auditId\":\"audit-003\",\"user\":\"oper");

        var verifier = new ControlAuditLogger(_auditLogPath);
        var entries = verifier.ReadAll();

        Assert.Equal(2, entries.Count);
        Assert.Equal("audit-001", entries[0].AuditId);
        Assert.Equal("audit-002", entries[1].AuditId);
    }

    [Fact]
    public async Task Constructor_UnparseableCompleteLine_ReportsUnusableTail()
    {
        await AppendChainAsync(2);
        WriteLogLines(ReadLogLines().Take(1).Append("this is not json at all"));

        var verifier = new ControlAuditLogger(_auditLogPath);

        Assert.Contains("unusable", verifier.TailCorruptionDetail, StringComparison.OrdinalIgnoreCase);
        Assert.False(verifier.VerifyChainIntegrity(out _));
    }
}
