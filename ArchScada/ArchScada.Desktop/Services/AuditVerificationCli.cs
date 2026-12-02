using System.IO;
using ArchScada.ControlBoundary;

namespace ArchScada.Desktop.Services;

/// <summary>
/// Headless verification of a live or archived control audit log, exposed as
/// <c>ArchScada.Desktop --verify-audit &lt;path&gt;</c>. The backup scripts call this because only the
/// C# side can reproduce ControlAuditLogger.ComputeHash; a shell re-implementation would drift from
/// the canonicalization rules and quietly stop proving anything.
/// </summary>
public static class AuditVerificationCli
{
    public const string Usage = "Usage: ArchScada.Desktop --verify-audit <path/to/control_audit.jsonl>";

    public static int Run(string? path, TextWriter output, TextWriter error)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            error.WriteLine(Usage);
            return 2;
        }

        if (!File.Exists(path))
        {
            error.WriteLine($"[FAIL] Audit log not found: {path}");
            return 1;
        }

        var logger = new ControlAuditLogger(path);
        if (!logger.VerifyChainIntegrity(out var chainError))
        {
            error.WriteLine($"[FAIL] {chainError}");
            return 1;
        }

        output.WriteLine($"[PASS] Audit chain re-derived from GENESIS: {path} ({logger.ReadAll().Count} entries)");
        return 0;
    }
}
