using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ArchScada.Desktop.Controls.ThreeD;
using Xunit;

namespace ArchScada.Desktop.Tests
{
    public class UsdSnapshotTests
    {
        [Fact]
        public void GlbManifest_ModelCountMatchesExportedTier()
        {
            string repoRoot = ResolveRepoRoot();

            // Read model names from authoritative manifest
            var manifestPath = Path.Combine(repoRoot, "ArchScada", "Assets", "3D", "assets.manifest.json");
            var manifestJson = File.ReadAllText(manifestPath);
            var manifestDoc = System.Text.Json.JsonDocument.Parse(manifestJson);
            var expectedModels = manifestDoc.RootElement
                .GetProperty("models")
                .EnumerateArray()
                .Select(m => m.GetString()!)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            var expectedCount = expectedModels.Count;

            // Verify Exported/ tier count matches
            var exportedDir = Path.Combine(repoRoot, "ArchScada", "Assets", "3D", "Exported");
            var exportedFiles = Directory.GetFiles(exportedDir, "*.glb")
                .Select(Path.GetFileName)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            Assert.Equal(expectedCount, exportedFiles.Count);
            for (int i = 0; i < expectedCount; i++)
            {
                Assert.Equal(expectedModels[i], exportedFiles[i]);
            }

            // Verify ExportedWeb/ tier matches
            var webDir = Path.Combine(repoRoot, "ArchScada", "Assets", "3D", "ExportedWeb");
            var webFiles = Directory.GetFiles(webDir, "*.glb")
                .Select(Path.GetFileName)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            Assert.Equal(expectedCount, webFiles.Count);
            for (int i = 0; i < expectedCount; i++)
            {
                Assert.Equal(expectedModels[i], webFiles[i]);
            }
        }

        [Fact]
        public void UsdValidation_ReportsConsistentPipeline()
        {
            Assert.True(UsdValidation.Validate(),
                "USD validation failed: scene data, assets manifest, or GLB tiers drifted from the 108-node / 22-model baseline.");
        }

        private static string ResolveRepoRoot()
        {
            string? overrideRoot = Environment.GetEnvironmentVariable("ARCHSCADA_REPO_ROOT");
            if (!string.IsNullOrWhiteSpace(overrideRoot) && File.Exists(Path.Combine(overrideRoot, "Plant.sln")))
            {
                return Path.GetFullPath(overrideRoot);
            }

            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Plant.sln")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate Plant.sln above the test output directory.");
        }
    }
}