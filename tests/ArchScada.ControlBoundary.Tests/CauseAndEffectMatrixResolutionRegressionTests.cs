using ArchScada.ControlBoundary;
using Xunit;

namespace ArchScada.ControlBoundary.Tests;

/// <summary>
/// The C&E matrix is the interlock definition the boundary enforces. These lock the resolution
/// order and the failure reporting, so a missing or damaged matrix can never be mistaken for a
/// verified one.
/// </summary>
public sealed class CauseAndEffectMatrixResolutionRegressionTests : IDisposable
{
    private readonly string _tempDir;

    public CauseAndEffectMatrixResolutionRegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"archscada-ce-resolve-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void ResolveMatrixPath_HonoursExplicitCustomPath()
    {
        var path = Path.Combine(_tempDir, "CauseAndEffectMatrix.json");
        File.WriteAllText(path, """{"rules":[]}""");

        Assert.Equal(Path.GetFullPath(path), CauseAndEffectMatrixLoader.ResolveMatrixPath(path));
    }

    [Fact]
    public void ResolveMatrixPath_PrefersTrackedConfigDirectory()
    {
        var resolved = CauseAndEffectMatrixLoader.ResolveMatrixPath();

        Assert.NotNull(resolved);
        Assert.Equal(CauseAndEffectMatrixLoader.DefaultMatrixFileName, Path.GetFileName(resolved));
        Assert.Equal("Config", new DirectoryInfo(resolved!).Parent?.Name);
    }

    [Fact]
    public void TryLoadMatrix_CorruptFile_ReportsFailureInsteadOfClaimingSuccess()
    {
        var path = Path.Combine(_tempDir, "CauseAndEffectMatrix.json");
        File.WriteAllText(path, "{ this is not valid json");

        var ok = CauseAndEffectMatrixLoader.TryLoadMatrix(path, out var rules, out var error);

        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal(CauseAndEffectMatrixLoader.GetDefaultMatrix().Count, rules.Count);
    }

    [Fact]
    public void TryLoadMatrix_TrackedMatrix_LoadsFromDisk()
    {
        var path = CauseAndEffectMatrixLoader.ResolveMatrixPath();
        Assert.NotNull(path);

        var ok = CauseAndEffectMatrixLoader.TryLoadMatrix(path, out var rules, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.NotEmpty(rules);
        Assert.All(rules, rule => Assert.False(string.IsNullOrWhiteSpace(rule.RuleId)));
    }

    [Fact]
    public void TryLoadMatrix_RuleWithInvertedParameterRange_IsRejected()
    {
        var path = Path.Combine(_tempDir, "inverted.json");
        File.WriteAllText(path, """
        {"rules":[{
          "ruleId":"Rule-BAD","equipmentId":"M-9","commandType":"SET_SPEED",
          "requiredPermission":"CONTROL_MOTORS","minParameter":90.0,"maxParameter":10.0,
          "safeState":"Stopped","requiredInterlocks":[],"isApproved":true}]}
        """);

        var ok = CauseAndEffectMatrixLoader.TryLoadMatrix(path, out _, out var error);

        Assert.False(ok);
        Assert.Contains("MinParameter", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TryLoadMatrix_PartiallyRejectedMatrix_FailsLoudly()
    {
        // One damaged rule must not silently delete that interlock while every other rule loads.
        var path = Path.Combine(_tempDir, "partial.json");
        File.WriteAllText(path, """
        {"rules":[
          {"ruleId":"Rule-OK","equipmentId":"M-1","commandType":"START_MOTOR",
           "requiredPermission":"CONTROL_MOTORS","safeState":"Stopped",
           "requiredInterlocks":["I-1"],"isApproved":true},
          {"ruleId":"Rule-BROKEN","equipmentId":"","commandType":"START_MOTOR",
           "requiredPermission":"CONTROL_MOTORS","safeState":"Stopped",
           "requiredInterlocks":[],"isApproved":true}]}
        """);

        var ok = CauseAndEffectMatrixLoader.TryLoadMatrix(path, out var rules, out var error);

        Assert.False(ok);
        Assert.Contains("rejected 1 rule", error, StringComparison.Ordinal);
        Assert.Contains("Rule-BROKEN", error, StringComparison.Ordinal);
        Assert.Equal(CauseAndEffectMatrixLoader.GetDefaultMatrix().Count, rules.Count);
    }

    [Fact]
    public void LoadFromJson_LegacySignature_StillReturnsValidEntries()
    {
        var json = """
        {"rules":[
          {"ruleId":"Rule-OK","equipmentId":"M-1","commandType":"START_MOTOR",
           "requiredPermission":"CONTROL_MOTORS","safeState":"Stopped",
           "requiredInterlocks":["I-1"],"isApproved":true}]}
        """;

        var rules = CauseAndEffectMatrixLoader.LoadFromJson(json);

        Assert.Single(rules);
        Assert.Equal("Rule-OK", rules[0].RuleId);
    }
}
