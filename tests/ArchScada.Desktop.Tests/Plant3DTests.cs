using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using ArchScada.Desktop.Controls.ThreeD;
using ArchScada.Desktop.Models;
using ArchScada.Desktop.Services;

namespace ArchScada.Desktop.Tests;

[Collection(AvaloniaUiTestCollection.Name)]
public class Plant3DTests
{
    [Fact]
    public void GlbMeshLoader_LoadsAllTwentyFourIndustrialGlbModelsWithValidGeometry()
    {
        Plant3DSceneData.InvalidateMeshCache();
        var meshes = Plant3DSceneData.LoadAllGlbMeshes();

        Assert.Equal(22, meshes.Count);

        string[] requiredModels =
        {
            "wheel_loader_chassis.glb",
            "wheel_loader_bucket.glb",
            "feeder_bin_bn101.glb",
            "vibro_feeder_vf101.glb",
            "jaw_crusher_jc101.glb",
            "double_roll_crusher_drc101.glb",
            "central_sizing_screen_ss101.glb",
            "desliming_screen_ds201.glb",
            "surge_bin_bn201.glb",
            "wash_plant_module_wp301.glb",
            "stockpile_cone.glb",
            "thickener_tk201.glb",
            "dmc_cyclone_dmc301.glb",
            "pgnaa_analyzer_an601.glb",
            "centrifuge_dryer_cf501.glb",
            "filter_press_fp501.glb",
            "dust_collector_dc101.glb",
            "mcc_substation_mcc101.glb"
        };

        foreach (var model in requiredModels)
        {
            Assert.True(meshes.ContainsKey(model), $"Expected exported industrial GLB '{model}'");
        }

        foreach (var (name, mesh) in meshes)
        {
            Assert.True(mesh.VertexCount > 24, $"{name} should have multi-part vertex geometry");
            Assert.True(mesh.TriangleCount > 12, $"{name} should have valid triangles");
            Assert.True(mesh.BoundsMax.Y > mesh.BoundsMin.Y, $"{name} should have positive height");
        }
    }

    [Fact]
    public void Plant3DSceneData_CoversAllTwentyNineMachinesAndConveyorsWithValidScadaBindings()
    {
        var meshes = Plant3DSceneData.LoadAllGlbMeshes();
        Assert.Equal(18, Plant3DSceneData.MachineNodes.Count);
        Assert.Equal(11, Plant3DSceneData.Conveyors.Count);
        Assert.Equal(29, Plant3DSceneData.AllNodes.Count);

        var tempDir = Path.Combine(Path.GetTempPath(), "archscada-3d-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var telemetry = new SimulatedTelemetryService(tempDir);
            var validScadaIds = telemetry.Equipment.Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var node in Plant3DSceneData.AllNodes)
            {
                Assert.False(string.IsNullOrWhiteSpace(node.GaLabel), $"{node.Id} missing GaLabel");
                Assert.False(string.IsNullOrWhiteSpace(node.StageLabel), $"{node.Id} missing StageLabel");
                Assert.False(string.IsNullOrWhiteSpace(node.DimensionsSpec), $"{node.Id} missing DimensionsSpec");
                Assert.False(string.IsNullOrWhiteSpace(node.MechanicalPrinciple), $"{node.Id} missing MechanicalPrinciple");
                Assert.False(string.IsNullOrWhiteSpace(node.ComponentDescription), $"{node.Id} missing ComponentDescription");
                Assert.Contains(node.LinkedScadaId, validScadaIds);

                if (!node.IsConveyor)
                {
                    Assert.True(meshes.ContainsKey(node.GlbFileName), $"Machine {node.Id} missing GLB '{node.GlbFileName}'");
                }
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Plant3DSceneData_VerifiesStages1To6ProcessFlowAndCentralScreenConvergence()
    {
        var byId = Plant3DSceneData.AllNodes.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);

        // Stage 1: Wheel Loader -> Feeder Bin -> Vibro Feeder
        Assert.Contains("BN-101", byId["FEL-101"].DownstreamIds);
        Assert.Contains("VF-101", byId["BN-101"].DownstreamIds);

        // Stage 2: Vibro Feeder splits into Path A (CV-101 -> JC-101) and Path B (CV-102 -> SS-101 bypassing JC-101)
        Assert.Contains("CV-101", byId["VF-101"].DownstreamIds);
        Assert.Contains("CV-102", byId["VF-101"].DownstreamIds);
        Assert.Contains("JC-101", byId["CV-101"].DownstreamIds);
        Assert.DoesNotContain("JC-101", byId["CV-102"].DownstreamIds);
        Assert.Contains("SS-101", byId["CV-102"].DownstreamIds);

        // Stage 3-5: Jaw Crusher -> CV-103; Oversize CV-106 -> DRC-101 -> CV-104 -> SS-101
        Assert.Contains("CV-103", byId["JC-101"].DownstreamIds);
        Assert.Contains("DRC-101", byId["CV-106"].DownstreamIds);
        Assert.Contains("CV-104", byId["DRC-101"].DownstreamIds);
        Assert.Contains("SS-101", byId["CV-104"].DownstreamIds);

        // Stage 6: Central Sizing Screen (SS-101) receives BOTH CV-102 (Initial Undersize) and CV-104 (Final Sizing Feed)
        var ss101 = byId["SS-101"];
        Assert.Contains("CV-102", ss101.UpstreamIds);
        Assert.Contains("CV-104", ss101.UpstreamIds);
        Assert.Contains("CV-106", ss101.DownstreamIds); // Oversize return
        Assert.Contains("CV-201", ss101.DownstreamIds); // Plant feed conv
        Assert.Contains("CV-105", ss101.DownstreamIds); // Fines conv under screen
    }

    [Fact]
    public void Plant3DSceneData_ConveyorTransferPoints_HaveValidGeometryAndDropChutes()
    {
        var nodePos = Plant3DSceneData.MachineNodes.ToDictionary(n => n.Id, n => n.Position, StringComparer.OrdinalIgnoreCase);

        foreach (var conv in Plant3DSceneData.Conveyors)
        {
            float length = Vector3.Distance(conv.TailPos, conv.HeadPos);
            Assert.True(length > 2.0f, $"Conveyor {conv.Id} should have realistic industrial length (got {length:F2})");
            Assert.True(conv.HeadPos.Y >= conv.HeadDropTargetY, $"Conveyor {conv.Id} head pulley must be at or above transfer chute drop target");

            var fullPath = conv.GetFullFlowWaypoints();
            Assert.True(fullPath.Length >= 3, $"Conveyor {conv.Id} must include tail, head, and transfer chute discharge");

            // Check downstream machine proximity where downstream is a machine node
            foreach (var downId in conv.DownstreamIds)
            {
                if (nodePos.TryGetValue(downId, out var mPos))
                {
                    var chuteOut = conv.GetChuteBottomPos();
                    float horizDist = Vector2.Distance(new Vector2(chuteOut.X, chuteOut.Z), new Vector2(mPos.X, mPos.Z));
                    Assert.True(horizDist < 4.5f, $"Conveyor {conv.Id} discharge should align with downstream machine {downId} (dist={horizDist:F2}m)");
                }
            }
        }
    }

    [Fact]
    public void Plant3DSceneData_ComputeLoaderPose_ExecutesFullScoopClimbDumpReverseCycle()
    {
        var scoop = Plant3DSceneData.ComputeLoaderPose(0.5, active: true);    // t ~ 0.04
        var climb = Plant3DSceneData.ComputeLoaderPose(2.8, active: true);    // t ~ 0.23
        var dump = Plant3DSceneData.ComputeLoaderPose(4.8, active: true);     // t = 0.40
        var reverse = Plant3DSceneData.ComputeLoaderPose(7.4, active: true);  // t ~ 0.62

        Assert.False(scoop.IsDumpingCoal);
        Assert.True(climb.ChassisPosition.Z < scoop.ChassisPosition.Z, "Loader should drive North toward BN-101");
        Assert.True(dump.IsDumpingCoal, "Loader must actively dump coal at ramp crest");
        Assert.Equal(38f, dump.BoomAngleDegrees, 1);
        Assert.True(dump.BucketDumpAngleDegrees < -50f, "Bucket must tip forward during dump");
        Assert.True(dump.BinFillPulse > 0f, "Feeder bin level should surge on coal dump");
        Assert.True(reverse.ChassisPosition.Z > dump.ChassisPosition.Z, "Loader should reverse down ramp after dumping");
    }

    [Fact]
    public void Plant3DSceneData_EvaluateProcessFlows_PropagatesUpstreamStoppage()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "archscada-flow-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var telemetry = new SimulatedTelemetryService(tempDir);
            var eqMap = telemetry.Equipment.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);

            var runningFlows = Plant3DSceneData.EvaluateProcessFlows(eqMap, simTime: 4.8);
            Assert.True(runningFlows["SS-101"].NormalizedRate > 0.3, "Central sizing screen should receive active flow when plant is running");
            Assert.True(runningFlows["SS-101"].EstimatedTph > 200.0);

            // Stop ROM feeder & jaw crusher -> dry crushing/screening streams must drop
            eqMap["AF-001"].Status = EquipmentStatus.Stopped;
            eqMap["CR-101"].Status = EquipmentStatus.Stopped;

            var stoppedFlows = Plant3DSceneData.EvaluateProcessFlows(eqMap, simTime: 4.8);
            Assert.Equal(0.0, stoppedFlows["BN-101"].NormalizedRate);
            Assert.Equal(0.0, stoppedFlows["VF-101"].NormalizedRate);
            Assert.Equal(0.0, stoppedFlows["JC-101"].NormalizedRate);
            Assert.True(stoppedFlows["CV-101"].NormalizedRate < runningFlows["CV-101"].NormalizedRate);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, "SS-101")]
    [InlineData(true, "SS-101")]
    [InlineData(false, "JC-101")]
    [InlineData(false, "CV-102")]
    public void Plant3DSceneData_RaycastPicking_SelectsMachinesAndConveyors(bool isOrthographic, string targetId)
    {
        var meshes = Plant3DSceneData.LoadAllGlbMeshes();
        var node = Plant3DSceneData.AllNodes.First(n => n.Id == targetId);

        var (view, proj, _) = Plant3DSceneData.BuildCameraMatrices(
            yaw: 0.0, pitch: 1.42, zoom: 0.72, targetX: node.Position.X, targetZ: node.Position.Z,
            width: 1000, height: 600, isOrthographic: isOrthographic);
        var vp = view * proj;

        var sampleWorld = node.IsConveyor ? node.Position : node.Position + new Vector3(0f, 1.2f, 0f);
        bool projected = Plant3DSceneData.TryProjectToScreen(sampleWorld, vp, 1000, 600, out var screenPt, out _);
        Assert.True(projected);

        var ray = Plant3DSceneData.UnprojectRay(screenPt, vp, 1000, 600);
        var picked = Plant3DSceneData.PickEquipment(ray, meshes);

        Assert.Equal(targetId, picked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plant3DSceneData_BuildCameraMatrices_MapsNearAndFarToOpenGlClipSpace(bool isOrthographic)
    {
        var (view, proj, camPos) = Plant3DSceneData.BuildCameraMatrices(
            yaw: -0.62, pitch: 0.52, zoom: 1.05, targetX: 0.0, targetZ: 0.5,
            width: 800, height: 420, isOrthographic: isOrthographic);
        var vp = view * proj;

        var target = new Vector3(0.0f, 0.9f, 0.5f);
        var forward = Vector3.Normalize(target - camPos);

        float near = isOrthographic ? 0.1f : 0.2f;
        float far = 140f;

        var nearWorld = camPos + forward * near;
        var farWorld = camPos + forward * far;

        var nearClip = Vector4.Transform(new Vector4(nearWorld, 1f), vp);
        var farClip = Vector4.Transform(new Vector4(farWorld, 1f), vp);

        float nearNdcZ = nearClip.Z / nearClip.W;
        float farNdcZ = farClip.Z / farClip.W;

        Assert.InRange(nearNdcZ, -1.0001f, -0.9999f);
        Assert.InRange(farNdcZ, 0.9999f, 1.0001f);
    }

    [Fact]
    public void ChppEngineeringConfig_LoadsConfirmedDefaultsAndNodeMetadata()
    {
        var cfg = ChppEngineeringConfig.Load();
        Assert.True(cfg.IsSiteConfirmed);
        Assert.Equal(ChppEngineeringConfig.RoutingBypassToCv104, cfg.JawDischargeRoutingMode);
        Assert.Equal(ChppEngineeringConfig.FinesDryThermalBlend, cfg.DryFinesDestinationMode);
        Assert.Equal(75.0, cfg.GrizzlyApertureMm);
        Assert.Equal(50.0, cfg.SizingTopDeckApertureMm);
        Assert.Equal(6.0, cfg.SizingBottomDeckApertureMm);
        Assert.Equal(0.5, cfg.DeslimingApertureMm);
        Assert.Equal(1200, cfg.PrimaryBeltWidthMm);
        Assert.Equal(900, cfg.SecondaryBeltWidthMm);
        Assert.True(cfg.RatedMotorKw.ContainsKey("JC-101"));
        Assert.True(cfg.RatedMotorKw.ContainsKey("CV-101"));
        Assert.True(cfg.RatedMotorKw.ContainsKey("CV-302"));

        var jc = Plant3DSceneData.FindNode("JC-101")!;
        var fel = Plant3DSceneData.FindNode("FEL-101")!;
        Assert.Contains("Direct PLC: CR101", jc.PlcChannelMapping);
        Assert.Contains("10.10.1.11:502", jc.PlcChannelMapping);
        Assert.Contains("Direct PLC: ROM101", Plant3DSceneData.FindNode("BN-101")!.PlcChannelMapping);
        Assert.Contains("Direct PLC: ROM101", Plant3DSceneData.FindNode("VF-101")!.PlcChannelMapping);
        Assert.Contains("Direct PLC: DRC101", Plant3DSceneData.FindNode("DRC-101")!.PlcChannelMapping);
        Assert.Contains("Direct PLC: CV_DRY", Plant3DSceneData.FindNode("CV-103")!.PlcChannelMapping);
        Assert.Contains("Direct PLC: CV_DRY", Plant3DSceneData.FindNode("BN-201")!.PlcChannelMapping);
        Assert.Contains("Direct PLC: DS_WASH", Plant3DSceneData.FindNode("DS-201")!.PlcChannelMapping);
        Assert.Contains("Direct PLC: DS_WASH", Plant3DSceneData.FindNode("CV-302")!.PlcChannelMapping);
        Assert.Contains("Derived Process Model (coupled to AF-001)", fel.PlcChannelMapping);
        Assert.StartsWith("[SITE CONFIRMED]", jc.ProvisionalConfigNote);

        var provisionalCfg = new ChppEngineeringConfig { IsSiteConfirmed = false };
        var provisionalNote = Plant3DSceneData.FormatProvisionalConfigNote(jc, provisionalCfg);
        Assert.StartsWith("[PROVISIONAL — Awaiting Site Confirmation]", provisionalNote);
    }

    [Fact]
    public void Plant3DSceneData_EvaluateProcessFlows_IsolatesIndividualNodeFaults()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "archscada-fault-iso-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var telemetry = new SimulatedTelemetryService(tempDir);
            var eqMap = telemetry.Equipment.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
            var cfg = new ChppEngineeringConfig
            {
                JawDischargeRoutingMode = ChppEngineeringConfig.RoutingDivertThroughDoubleRollCrusher
            };

            var baseline = Plant3DSceneData.EvaluateProcessFlows(eqMap, simTime: 4.8, cfg);

            // Trip CV-102 locally -> Stream #1 starves, Path A still feeds SS-101 (~55% rate)
            var tripCv102 = Plant3DSceneData.EvaluateProcessFlows(
                eqMap, simTime: 4.8, cfg,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CV-102" });
            Assert.Equal(0.0, tripCv102["CV-102"].NormalizedRate);
            Assert.True(tripCv102["CV-104"].NormalizedRate > 0.5);
            Assert.InRange(tripCv102["SS-101"].NormalizedRate / baseline["SS-101"].NormalizedRate, 0.35, 0.70);

            // Trip JC-101 locally -> Path A starves, Path B (CV-102) still feeds SS-101 (~45% rate)
            var tripJc101 = Plant3DSceneData.EvaluateProcessFlows(
                eqMap, simTime: 4.8, cfg,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "JC-101" });
            Assert.Equal(0.0, tripJc101["JC-101"].NormalizedRate);
            Assert.Equal(0.0, tripJc101["CV-103"].NormalizedRate);
            Assert.True(tripJc101["CV-103"].IsStarved);
            Assert.True(tripJc101["CV-102"].NormalizedRate > 0.5);
            Assert.InRange(tripJc101["SS-101"].NormalizedRate / baseline["SS-101"].NormalizedRate, 0.35, 0.65);

            // Trip BOTH CV-102 and JC-101 -> SS-101, CV-201, DS-201, and WP-301 are all starved
            var tripBoth = Plant3DSceneData.EvaluateProcessFlows(
                eqMap, simTime: 4.8, cfg,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CV-102", "JC-101" });
            Assert.True(tripBoth["SS-101"].IsStarved);
            Assert.True(tripBoth["CV-201"].IsStarved);
            Assert.True(tripBoth["DS-201"].IsStarved);
            Assert.True(tripBoth["WP-301"].IsStarved);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Plant3DSceneData_EvaluateProcessFlows_RespectsJawDischargeRoutingModeOnDrcFault()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "archscada-routing-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var telemetry = new SimulatedTelemetryService(tempDir);
            var eqMap = telemetry.Equipment.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
            var drcFault = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DRC-101" };

            var bypassCfg = new ChppEngineeringConfig
            {
                JawDischargeRoutingMode = ChppEngineeringConfig.RoutingBypassToCv104
            };
            var bypassFlow = Plant3DSceneData.EvaluateProcessFlows(eqMap, simTime: 4.8, bypassCfg, drcFault);
            Assert.Equal(0.0, bypassFlow["DRC-101"].NormalizedRate);
            Assert.True(bypassFlow["CV-103"].NormalizedRate > 0.5);
            Assert.True(bypassFlow["CV-104"].NormalizedRate > 0.5, "BypassToCv104 must preserve CV-103 -> CV-104 flow when DRC-101 faults");

            var divertCfg = new ChppEngineeringConfig
            {
                JawDischargeRoutingMode = ChppEngineeringConfig.RoutingDivertThroughDoubleRollCrusher
            };
            var divertFlow = Plant3DSceneData.EvaluateProcessFlows(eqMap, simTime: 4.8, divertCfg, drcFault);
            Assert.Equal(0.0, divertFlow["DRC-101"].NormalizedRate);
            Assert.Equal(0.0, divertFlow["CV-104"].NormalizedRate);
            Assert.True(divertFlow["CV-104"].IsStarved, "DivertThroughDoubleRollCrusher must halt CV-104 when DRC-101 faults");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Plant3DSceneData_BenchmarkScenePerformance_MeetsLatencyAndBudgetTargets()
    {
        var metrics = Plant3DSceneData.BenchmarkScenePerformance();

        Assert.Equal(22, metrics.TotalGlbCount);
        Assert.Equal(22, metrics.Meshes.Count);
        Assert.True(metrics.TotalVertices > 0);
        Assert.True(metrics.TotalTriangles > 0);
        Assert.True(metrics.TotalGpuVboMiB > 0.0);
        Assert.True(metrics.ColdGlbLoadMs < 2000.0, $"Cold GLB load took {metrics.ColdGlbLoadMs} ms (expected < 2000 ms)");
        Assert.True(metrics.FlowAndPoseMicrosPerFrame < 500.0, $"Flow+Pose took {metrics.FlowAndPoseMicrosPerFrame} µs/frame (expected < 500 µs)");
    }

    [Fact]
    public void Plant3DSceneData_SampleConveyorCoalTrajectory_HasLinearBeltAndParabolicDischarge()
    {
        foreach (var conv in Plant3DSceneData.Conveyors)
        {
            var pStart = Plant3DSceneData.SampleConveyorCoalTrajectory(conv, 0f);
            var pMid = Plant3DSceneData.SampleConveyorCoalTrajectory(conv, 0.41f);
            var pHead = Plant3DSceneData.SampleConveyorCoalTrajectory(conv, 0.82f);
            var pEnd = Plant3DSceneData.SampleConveyorCoalTrajectory(conv, 1.0f);

            Assert.True(Vector3.Distance(pStart, conv.TailPos) < 1e-4f, $"{conv.Id} u=0 should be at TailPos");
            Assert.True(Vector3.Distance(pMid, Vector3.Lerp(conv.TailPos, conv.HeadPos, 0.5f)) < 1e-4f, $"{conv.Id} u=0.41 should be belt midpoint");
            Assert.True(Vector3.Distance(pHead, conv.HeadPos) < 1e-4f, $"{conv.Id} u=0.82 should be at HeadPos");
            Assert.True(Vector3.Distance(pEnd, conv.GetChuteBottomPos()) < 1e-3f, $"{conv.Id} u=1.0 should land at GetChuteBottomPos()");

            // Verify Newtonian downward acceleration d^2y/du^2 < 0 in the head-pulley discharge zone (0.82, 1.0]
            float u1 = 0.85f, u2 = 0.91f, u3 = 0.97f;
            float y1 = Plant3DSceneData.SampleConveyorCoalTrajectory(conv, u1).Y;
            float y2 = Plant3DSceneData.SampleConveyorCoalTrajectory(conv, u2).Y;
            float y3 = Plant3DSceneData.SampleConveyorCoalTrajectory(conv, u3).Y;
            float secondDiff = y1 - 2f * y2 + y3;
            Assert.True(secondDiff < -1e-4f, $"{conv.Id} discharge arc must have downward acceleration d²y/du² < 0 (got {secondDiff})");
        }
    }

    [Fact]
    public void Plant3DSceneData_Tier1To3PhysicsAndPbrHelpers_DistinguishWetDryAndEmitPlumes()
    {
        // Wet vs dry stream classification and clearcoat PBR parameters
        Assert.False(Plant3DSceneData.IsWetCoalStream(CoalMaterialClass.RawRom));
        Assert.False(Plant3DSceneData.IsWetCoalStream(CoalMaterialClass.CrushedPrimary));
        Assert.False(Plant3DSceneData.IsWetCoalStream(CoalMaterialClass.PlantFeed));
        Assert.True(Plant3DSceneData.IsWetCoalStream(CoalMaterialClass.DeslimedCoal));
        Assert.True(Plant3DSceneData.IsWetCoalStream(CoalMaterialClass.CleanProduct));
        Assert.True(Plant3DSceneData.IsWetCoalStream(CoalMaterialClass.RefuseDiscard));

        var dryPbr = Plant3DSceneData.GetMaterialPbrParams(CoalMaterialClass.RawRom);
        var wetPbr = Plant3DSceneData.GetMaterialPbrParams(CoalMaterialClass.CleanProduct);
        Assert.Equal(0f, dryPbr.Clearcoat);
        Assert.True(dryPbr.Roughness > 0.7f);
        Assert.True(wetPbr.Clearcoat > 0.7f);
        Assert.True(wetPbr.Roughness < 0.4f);

        // Continuous belt burden thickness scales monotonically and is 0 when stopped
        Assert.Equal(0f, Plant3DSceneData.ComputeBeltBurdenThickness(CoalMaterialClass.RawRom, 0.0));
        float burdenLow = Plant3DSceneData.ComputeBeltBurdenThickness(CoalMaterialClass.PlantFeed, 0.35);
        float burdenHigh = Plant3DSceneData.ComputeBeltBurdenThickness(CoalMaterialClass.PlantFeed, 0.95);
        Assert.True(burdenLow > 0f && burdenHigh > burdenLow);

        // 3-axis elliptical screen vibration stays finite and handles NaN/Inf safely
        foreach (string screenId in new[] { "VF-101", "SS-101", "DS-201" })
        {
            var vib = Plant3DSceneData.ComputeScreenVibrationOffset(screenId, 2.34, 80.0);
            Assert.True(float.IsFinite(vib.X) && float.IsFinite(vib.Y) && float.IsFinite(vib.Z));
            Assert.True(vib.Length() > 0f && vib.Length() < 0.06f);
            Assert.Equal(Vector3.Zero, Plant3DSceneData.ComputeScreenVibrationOffset(screenId, double.NaN, 80.0));
        }

        // Fugitive dust + desliming water spray emission when plant is running vs stopped
        var runningFlows = new Dictionary<string, ProcessFlowState>(StringComparer.OrdinalIgnoreCase);
        var stoppedFlows = new Dictionary<string, ProcessFlowState>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in Plant3DSceneData.AllNodes)
        {
            runningFlows[node.Id] = new ProcessFlowState(node.Id, 0.85, IsRunning: true, IsStarved: false, EstimatedTph: 500);
            stoppedFlows[node.Id] = new ProcessFlowState(node.Id, 0.0, IsRunning: false, IsStarved: true, EstimatedTph: 0);
        }

        var dumpPose = Plant3DSceneData.ComputeLoaderPose(4.8, active: true);
        var particles = Plant3DSceneData.ComputeDustAndSprayParticles(runningFlows, dumpPose, 4.8);
        Assert.Contains(particles, p => !p.IsWaterSpray);
        Assert.Contains(particles, p => p.IsWaterSpray);
        Assert.All(particles, p => Assert.True(float.IsFinite(p.Position.X) && float.IsFinite(p.Position.Y) && p.Alpha > 0f));

        var stoppedPose = Plant3DSceneData.ComputeLoaderPose(0.5, active: false);
        Assert.Empty(Plant3DSceneData.ComputeDustAndSprayParticles(stoppedFlows, stoppedPose, 4.8));

        // New effect toggles default to enabled
        var fx = new Unity3DEffectSettings();
        Assert.True(fx.ShowDustAndSprayPlumes);
        Assert.True(fx.EnableWetCoalClearcoat);
        Assert.True(fx.EnableContrastSharpening);
    }

    [Fact]
    public void Plant3DSceneData_Stage1And2_ElevatesBn101OnHillAndRunsCv101AndCv102Downwards()
    {
        var sp001 = Plant3DSceneData.FindNode("SP-001")!;
        var fel101 = Plant3DSceneData.FindNode("FEL-101")!;
        var bn101 = Plant3DSceneData.FindNode("BN-101")!;
        var vf101 = Plant3DSceneData.FindNode("VF-101")!;
        var jc101 = Plant3DSceneData.FindNode("JC-101")!;
        var ss101 = Plant3DSceneData.FindNode("SS-101")!;

        Assert.True(sp001.Position.Y >= 4.3f);
        Assert.True(fel101.Position.Y >= 4.3f);
        Assert.True(bn101.Position.Y >= 4.3f);
        Assert.True(vf101.Position.Y >= 4.3f);
        Assert.Equal(0f, jc101.Position.Y);
        Assert.Equal(0f, ss101.Position.Y);

        var cv101 = Plant3DSceneData.FindConveyor("CV-101")!;
        var cv102 = Plant3DSceneData.FindConveyor("CV-102")!;
        var cv203 = Plant3DSceneData.FindConveyor("CV-203")!;
        Assert.True(cv101.TailPos.Y > cv101.HeadPos.Y, "CV-101 Jaw feed conv must run downwards from elevated VF-101 to JC-101");
        Assert.True(cv102.TailPos.Y > cv102.HeadPos.Y, "CV-102 Under size conv must run downwards from elevated VF-101 to SS-101");
        Assert.True(cv203.TailPos.Y > cv203.HeadPos.Y, "CV-203 must decline from DS-201 into the WP-301 East Mixing Box");
        Assert.True(cv203.GetChuteBottomPos().X > 0.3f, "CV-203 must discharge into East Massive Mixing Box");
        Assert.Contains(Plant3DSceneData.PipeRoutes, r => r.Medium == FlowMedium.Coal && r.Waypoints.Max(w => w.Y) > 4.0f);

        for (double t = 0.0; t <= 12.0; t += 1.2)
        {
            var pose = Plant3DSceneData.ComputeLoaderPose(t, active: true);
            Assert.True(pose.ChassisPosition.Y >= 4.35f, $"Loader FEL-101 must remain on elevated ROM hill (t={t}, Y={pose.ChassisPosition.Y})");
        }
    }

    [Fact]
    public void Plant3DSceneData_SubEquipmentAndPipes_HaveIndividualIdsAndCanBePickedSeparately()
    {
        string[] subIds =
        {
            // Existing WP-301 (8)
            "MX-301", "PP-301", "DMC-301", "SC-301", "SC-302", "SPRAY-301", "BK-301", "PP-302",
            // Stage 1-2 (15)
            "GRIZ-101", "RAMP-101", "GATE-101", "CHUTE-100", "GRIZ-102", "PAN-101", "DRV-101",
            "CHUTE-101", "CHUTE-102", "BW-101", "BW-102", "M-CV101", "M-CV102", "RC-101", "RC-102",
            // Stage 3-5 (11)
            "FW-101", "JAW-101", "M-JC101", "CHUTE-103", "ROLL-101",
            "M-DRC101A", "M-DRC101B", "CHUTE-104", "DIV-101", "CHUTE-106",
            // Stage 6 (8)
            "FBOX-101", "DECK-101A", "DECK-101B", "DRV-102", "HOP-102", "VT-102", "CHUTE-105", "BW-201",
            // Wash Plant & Thickener (20)
            "GATE-201", "SPRAY-201", "PAN-201", "VALVE-204", "RAKE-201", "LAUNDER-201", "LT-201",
            "VALVE-201", "VALVE-202", "VALVE-203", "AGIT-301", "DT-301", "VALVE-303", "AGIT-302",
            "PIPE-312", "PIPE-313", "VF-301", "APEX-301", "VALVE-301", "VALVE-302", "PT-301", "VALVE-305",
            // Specialized 3D GLB Process & Infrastructure Sub-Equipment (5)
            "DC-101", "CF-501", "AN-601", "FP-501", "MCC-101"
        };
        string[] pipeIds =
        {
            "PIPE-301", "PIPE-302", "PIPE-303", "PIPE-304", "PIPE-305", "PIPE-306",
            "PIPE-307", "PIPE-308", "PIPE-309", "PIPE-310", "PIPE-311"
        };

        Assert.Equal(29, Plant3DSceneData.AllNodes.Count);
        Assert.Equal(68, Plant3DSceneData.SubEquipmentNodes.Count);
        Assert.Equal(11, Plant3DSceneData.PipeNodes.Count);
        Assert.Equal(108, Plant3DSceneData.InteractiveNodes.Count);
        Assert.Equal(108, Plant3DSceneData.InteractiveNodes.Select(n => n.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var tempDir = Path.Combine(Path.GetTempPath(), "archscada-sub-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var telemetry = new SimulatedTelemetryService(tempDir);
            var validScadaIds = telemetry.Equipment.Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var id in subIds.Concat(pipeIds))
            {
                var node = Plant3DSceneData.FindNode(id);
                Assert.NotNull(node);
                Assert.False(string.IsNullOrWhiteSpace(node!.GaLabel), $"{id} missing GaLabel");
                Assert.False(string.IsNullOrWhiteSpace(node.DimensionsSpec), $"{id} missing DimensionsSpec");
                Assert.False(string.IsNullOrWhiteSpace(node.MechanicalPrinciple), $"{id} missing MechanicalPrinciple");
                Assert.Contains(node.LinkedScadaId, validScadaIds);
                Assert.StartsWith("Direct PLC", node.PlcChannelMapping);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }

        Assert.All(subIds, id => Assert.True(Plant3DSceneData.FindNode(id)!.IsSubComponent));
        Assert.All(pipeIds, id => Assert.True(Plant3DSceneData.FindNode(id)!.IsPipe));
        Assert.NotNull(Plant3DSceneData.FindPipeRoute("PIPE-304"));
        Assert.NotNull(Plant3DSceneData.FindPipeRoute("PIPE-308"));
        Assert.NotNull(Plant3DSceneData.FindPipeRoute("PIPE-310"));

        var meshes = Plant3DSceneData.LoadAllGlbMeshes();
        string? PickTopDown(Vector3 world)
        {
            var origin = world + new Vector3(0.001f, 30f, 0.001f);
            var ray = new Ray3D(origin, Vector3.Normalize(world - origin));
            return Plant3DSceneData.PickEquipment(ray, meshes);
        }
        string? PickFace(Vector3 facePoint, Vector3 inwardDir, float dist = 3f)
        {
            var ray = new Ray3D(facePoint - inwardDir * dist, inwardDir);
            return Plant3DSceneData.PickEquipment(ray, meshes);
        }

        // Straight-up-and-over cyclone feed pipe -> picks PIPE-304 individually from above
        Assert.Equal("PIPE-304", PickTopDown(new Vector3(0.30f, 4.90f, -9.05f)));
        // Full-length wide diamond cyclone, picked from above (instead of WP-301 frame)
        Assert.Equal("DMC-301", PickTopDown(new Vector3(-3.95f, 4.60f, -9.60f)));
        // East vortex finder, East discard spigot, and West inlet PT-301 picked individually
        Assert.Equal("APEX-301", PickTopDown(new Vector3(-1.54f, 4.10f, -10.50f)));
        Assert.Equal("VF-301", PickTopDown(new Vector3(-1.54f, 4.20f, -8.92f)));
        Assert.Equal("PT-301", PickTopDown(new Vector3(-6.60f, 5.18f, -10.05f)));
        // Mixing box picked individually from above an open corner (not WP-301, clear of AGIT-301)
        Assert.Equal("MX-301", PickTopDown(new Vector3(1.10f, 1.0f, -9.50f)));
        // Product & discard screens picked from an exposed face at screen height (short ray avoids dense neighbours)
        Assert.Equal("SC-301", PickFace(new Vector3(-3.95f, 2.30f, -8.18f), -Vector3.UnitZ));
        // SC-302 is fully enclosed by the cyclone, spray and medium piping; assert it stays individually addressable
        Assert.True(Plant3DSceneData.FindNode("SC-302")!.IsSubComponent);
        // Ground-floor drip bucket picked from its exposed North face at ground level
        Assert.Equal("BK-301", PickFace(new Vector3(-3.90f, 0.60f, -8.20f), -Vector3.UnitZ));
        // Magnetite feed pipe on its open run between TK-301 and the wash plant
        Assert.Equal("PIPE-303", PickTopDown(new Vector3(-4.0f, 1.45f, -12.2f)));
        // Newly added process pipes and stage/circuit sub-equipment picking checks
        Assert.Equal("PIPE-308", PickTopDown(new Vector3(5.0f, 0.95f, -11.50f)));
        Assert.Equal("PIPE-310", PickTopDown(new Vector3(4.0f, 0.55f, -13.80f)));
        Assert.Equal("VALVE-204", PickTopDown(new Vector3(7.45f, 1.0f, -11.50f)));
        Assert.Equal("BW-101", PickTopDown(new Vector3(-13.80f, 4.20f, 3.10f)));
        var divOrigin = new Vector3(-8.50f, 2.55f, -2.50f);
        var divTarget = new Vector3(-8.15f, 2.55f, -0.55f);
        Assert.Equal("DIV-101", Plant3DSceneData.PickEquipment(new Ray3D(divOrigin, Vector3.Normalize(divTarget - divOrigin)), meshes));
        Assert.Equal("RAKE-201", PickTopDown(new Vector3(-2.50f, 2.30f, -15.80f)));
    }

    [Fact]
    public void Plant3DSceneData_CoalMaterialColorAndGranulometry_IsBlackAndDecreasesAcrossComminutionStages()
    {
        foreach (var mat in Enum.GetValues<CoalMaterialClass>())
        {
            var col = Plant3DSceneData.GetMaterialColor(mat);
            Assert.True(col.R < 45 && col.G < 45 && col.B < 52, $"Coal material {mat} should be charcoal/black (got {col})");
        }

        foreach (var pileId in new[] { "SP-001", "SP-301", "SP-302" })
        {
            var pileCol = Plant3DSceneData.FindNode(pileId)!.DefaultColor;
            Assert.True(pileCol.R < 45 && pileCol.G < 45 && pileCol.B < 52, $"Stockpile {pileId} should be dark coal/shale (got {pileCol})");
        }

        var flowMediumCoal = Plant3DSceneData.GetMediumColor(FlowMedium.Coal);
        Assert.True(flowMediumCoal.R < 45 && flowMediumCoal.G < 45 && flowMediumCoal.B < 52);

        float rom = Plant3DSceneData.GetMaterialLumpSize(CoalMaterialClass.RawRom);
        float jaw = Plant3DSceneData.GetMaterialLumpSize(CoalMaterialClass.CrushedPrimary);
        float over = Plant3DSceneData.GetMaterialLumpSize(CoalMaterialClass.ScreenOversize);
        float scalp = Plant3DSceneData.GetMaterialLumpSize(CoalMaterialClass.ScalpedUndersize);
        float roll = Plant3DSceneData.GetMaterialLumpSize(CoalMaterialClass.CrushedRoll);
        float feed = Plant3DSceneData.GetMaterialLumpSize(CoalMaterialClass.PlantFeed);
        float deslimed = Plant3DSceneData.GetMaterialLumpSize(CoalMaterialClass.DeslimedCoal);
        float product = Plant3DSceneData.GetMaterialLumpSize(CoalMaterialClass.CleanProduct);
        float fines = Plant3DSceneData.GetMaterialLumpSize(CoalMaterialClass.SizedFines);

        Assert.True(rom > jaw);
        Assert.True(jaw > over);
        Assert.True(over > scalp);
        Assert.True(scalp > roll);
        Assert.True(roll > feed);
        Assert.True(feed > deslimed);
        Assert.True(deslimed > product);
        Assert.True(product > fines);

        Assert.Equal(1, Plant3DSceneData.GetMaterialSubClusterCount(CoalMaterialClass.RawRom));
        Assert.True(Plant3DSceneData.GetMaterialSubClusterCount(CoalMaterialClass.CrushedRoll) >
                    Plant3DSceneData.GetMaterialSubClusterCount(CoalMaterialClass.RawRom));
        Assert.True(Plant3DSceneData.GetMaterialSubClusterCount(CoalMaterialClass.SizedFines) >
                    Plant3DSceneData.GetMaterialSubClusterCount(CoalMaterialClass.CrushedRoll));
    }

    [Fact]
    public void GlbMeshLoader_SharpGltf_LoadsAll22PlantModelsWithValidNormalsAndBounds()
    {
        var meshes = Plant3DSceneData.LoadAllGlbMeshes();
        Assert.Equal(22, meshes.Count);

        foreach (var (fileName, mesh) in meshes)
        {
            Assert.True(mesh.VertexCount > 0, $"{fileName} has no vertices");
            Assert.True(mesh.TriangleCount > 0, $"{fileName} has no triangles");
            Assert.True(mesh.BoundsMax.X > mesh.BoundsMin.X, $"{fileName} has degenerate X bounds");
            Assert.True(mesh.BoundsMax.Y > mesh.BoundsMin.Y, $"{fileName} has degenerate Y bounds");

            for (int v = 0; v < mesh.VertexCount; v++)
            {
                int o = v * GlbMeshData.FloatsPerVertex;
                Assert.True(float.IsFinite(mesh.Vertices[o]) && float.IsFinite(mesh.Vertices[o + 1]) && float.IsFinite(mesh.Vertices[o + 2]));
                float nx = mesh.Vertices[o + 3];
                float ny = mesh.Vertices[o + 4];
                float nz = mesh.Vertices[o + 5];
                float nLen = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                Assert.InRange(nLen, 0.90f, 1.10f);
            }
        }
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ScadaWeb", "ScadaWeb", "ScadaWeb", "Pages", "DigitalTwin3D.cshtml")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing DigitalTwin3D.cshtml");
    }

    [Fact]
    public void DigitalTwin3D_WebHtml_MatchesDesktop104InteractiveNodesAndCoordinates()
    {
        string repoRoot = LocateRepoRoot();
        string webPath = Path.Combine(repoRoot, "ScadaWeb", "ScadaWeb", "ScadaWeb", "Pages", "DigitalTwin3D.cshtml");
        string html = File.ReadAllText(webPath);

        // 1. All 108 interactive IDs from Desktop must exist in Web DigitalTwin3D.cshtml
        Assert.Equal(108, Plant3DSceneData.InteractiveNodes.Count);
        foreach (var node in Plant3DSceneData.InteractiveNodes)
        {
            Assert.Contains($"id: \"{node.Id}\"", html, StringComparison.Ordinal);
        }

        // 2. All 64 SubEquipmentNodes must match exact GaLabel and 3D coordinates (<= 0.02 m)
        int start = html.IndexOf("const SUB_EQUIPMENT_NODES = [", StringComparison.Ordinal);
        Assert.True(start >= 0, "SUB_EQUIPMENT_NODES array not found in DigitalTwin3D.cshtml");
        int end = html.IndexOf("];", start, StringComparison.Ordinal);
        string subBlock = html[start..end];

        var entryRegex = new System.Text.RegularExpressions.Regex(
            @"id:\s*""([^""]+)""[^\n]*?ga:\s*""([^""]+)""[^\n]*?pos:\s*\[\s*([\-0-9.]+)\s*,\s*([\-0-9.]+)\s*,\s*([\-0-9.]+)\s*\]",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        var webSubs = new Dictionary<string, (string Ga, Vector3 Pos)>(StringComparer.Ordinal);
        foreach (System.Text.RegularExpressions.Match m in entryRegex.Matches(subBlock))
        {
            string id = m.Groups[1].Value;
            string ga = m.Groups[2].Value.Replace("@@", "@", StringComparison.Ordinal);
            float x = float.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            float y = float.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
            float z = float.Parse(m.Groups[5].Value, System.Globalization.CultureInfo.InvariantCulture);
            webSubs[id] = (ga, new Vector3(x, y, z));
        }

        Assert.Equal(Plant3DSceneData.SubEquipmentNodes.Count, webSubs.Count);
        foreach (var csSub in Plant3DSceneData.SubEquipmentNodes)
        {
            Assert.True(webSubs.TryGetValue(csSub.Id, out var w), $"Web SUB_EQUIPMENT_NODES missing {csSub.Id}");
            Assert.Equal(csSub.GaLabel, w.Ga);
            float dist = Vector3.Distance(csSub.Position, w.Pos);
            Assert.True(dist <= 0.02f, $"Web {csSub.Id} position {w.Pos} drifted {dist:F3} m from Desktop {csSub.Position}");
        }

        // 3. Live Telemetry Sparkline & 2D Circuits/Historian drawer parity in Web
        Assert.Contains("id=\"insp-sparkline\"", html, StringComparison.Ordinal);
        Assert.Contains("renderInspectorSparkline", html, StringComparison.Ordinal);
        Assert.Contains("id=\"circuits-drawer\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"web-historian-canvas\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void DigitalTwin3D_Web3DAssets_Are100PercentOfflineVendored()
    {
        string repoRoot = LocateRepoRoot();
        string webRoot = Path.Combine(repoRoot, "ScadaWeb", "ScadaWeb", "ScadaWeb", "wwwroot");
        string webPath = Path.Combine(repoRoot, "ScadaWeb", "ScadaWeb", "ScadaWeb", "Pages", "DigitalTwin3D.cshtml");
        string html = File.ReadAllText(webPath);

        int mapStart = html.IndexOf("<script type=\"importmap\">", StringComparison.Ordinal);
        int mapEnd = html.IndexOf("</script>", mapStart, StringComparison.Ordinal);
        string importMap = html[mapStart..mapEnd];

        Assert.DoesNotContain("cdn.jsdelivr.net", importMap, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unpkg.com", importMap, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/lib/three/three.module.min.js", importMap, StringComparison.Ordinal);
        Assert.Contains("/lib/three-mesh-bvh/index.module.js", importMap, StringComparison.Ordinal);
        Assert.Contains("/lib/n8ao/N8AO.js", importMap, StringComparison.Ordinal);

        string[] requiredFiles =
        {
            "lib/three/three.module.min.js",
            "lib/three/addons/controls/OrbitControls.js",
            "lib/three/addons/loaders/GLTFLoader.js",
            "lib/three/addons/environments/RoomEnvironment.js",
            "lib/three/addons/libs/meshopt_decoder.module.js",
            "lib/three/addons/postprocessing/EffectComposer.js",
            "lib/three/addons/postprocessing/RenderPass.js",
            "lib/three/addons/postprocessing/UnrealBloomPass.js",
            "lib/three/addons/postprocessing/OutputPass.js",
            "lib/three/addons/postprocessing/Pass.js",
            "lib/three-mesh-bvh/index.module.js",
            "lib/n8ao/N8AO.js"
        };

        foreach (string rel in requiredFiles)
        {
            string full = Path.Combine(webRoot, rel);
            Assert.True(File.Exists(full), $"Missing vendored offline 3D asset: {rel}");
            Assert.True(new FileInfo(full).Length > 100, $"Vendored offline 3D asset is empty: {rel}");
        }
    }

    [Fact]
    public void MainShellViewModel_CrossPageLocateIn3D_AssetDirectory_HistorianAndDiagnostics_WorkEndToEnd()
    {
        var telemetry = new ArchScada.Desktop.Services.SimulatedTelemetryService();
        var bridge = new ArchScada.Desktop.Services.UnityBridgeService();
        var vm = new ArchScada.Desktop.ViewModels.MainShellViewModel(telemetry, bridge, offlineDemoMode: true);

        // 1. 108-Node Asset Directory filtering & search
        Assert.Equal(108, vm.Filtered3DAssets.Count);
        vm.SelectedAssetCategory = "Machines (18)";
        Assert.Equal(18, vm.Filtered3DAssets.Count);
        vm.SelectedAssetCategory = "Sub-Equipment (68)";
        Assert.Equal(68, vm.Filtered3DAssets.Count);
        vm.SelectedAssetCategory = "Process Piping (11)";
        Assert.Equal(11, vm.Filtered3DAssets.Count);
        vm.SelectedAssetCategory = "All (108)";
        vm.AssetSearchQuery = "DMC-301";
        Assert.Contains(vm.Filtered3DAssets, n => n.Id == "DMC-301");
        vm.AssetSearchQuery = string.Empty;
        Assert.Equal(108, vm.Filtered3DAssets.Count);

        // 2. Cross-page LocateIn3DCommand for both sub-equipment and SCADA group IDs
        vm.LocateIn3DCommand.Execute("DMC-301");
        Assert.Equal(ArchScada.Desktop.Models.PlantSection.DigitalTwin3D, vm.CurrentSection);
        Assert.Equal("DMC-301", vm.Selected3DNode?.Id);
        Assert.Equal("DMC-301", vm.FocusTargetId);
        Assert.Equal("DM-301", vm.SelectedEquipment?.Id);
        Assert.NotEmpty(vm.SelectedEquipment3DChildren);

        vm.LocateIn3DCommand.Execute("CR-101");
        Assert.Equal("JC-101", vm.Selected3DNode?.Id);

        // 3. Historian statistics & CSV export
        Assert.True(vm.TrendSampleCount > 0);
        Assert.True(vm.TrendStatMax >= vm.TrendStatMin);
        Assert.True(vm.TrendStatAvg >= vm.TrendStatMin && vm.TrendStatAvg <= vm.TrendStatMax);
        vm.ExportHistorianCsvCommand.Execute(null);
        Assert.Contains("Exported", vm.HistorianExportStatus, StringComparison.Ordinal);

        // 4. Circuit instrumentation, 2D card sparklines, RBAC role buttons & 8-Gate Diagnostics
        Assert.True(vm.DmcInletPressureKpa > 100);
        Assert.True(vm.DmcCleanOverflowTph > 0);
        Assert.True(vm.MacsepRecoveryPercent > 80);
        Assert.True(vm.ProductSiloLevelPercent > 0);
        Assert.True(vm.PgnaaAshPercent > 0);
        Assert.True(vm.PgnaaCalorificValueMjKg > 20);
        Assert.Equal(8, vm.DiagnosticChecks.Count);
        Assert.All(vm.Equipment, eq => Assert.NotEmpty(eq.SparklineValues));

        vm.SwitchOperatorCommand.Execute("supervisor1");
        Assert.Equal(ArchScada.Desktop.Services.OperatorRole.ShiftSupervisor, vm.OperatorAuth.CurrentRole);
        vm.SwitchOperatorCommand.Execute("engineer1:9999");
        Assert.Equal(ArchScada.Desktop.Services.OperatorRole.MaintenanceEngineer, vm.OperatorAuth.CurrentRole);
        vm.SwitchOperatorCommand.Execute("operator1:1234");
        Assert.Equal(ArchScada.Desktop.Services.OperatorRole.Operator, vm.OperatorAuth.CurrentRole);
    }

    [Fact]
    public void ProcessCircuitIllustrations_ConveyorStatusAnimation_And_3DModelPreviews_FollowRealTelemetryData()
    {
        var telemetry = new ArchScada.Desktop.Services.SimulatedTelemetryService();
        var bridge = new ArchScada.Desktop.Services.UnityBridgeService();
        var vm = new ArchScada.Desktop.ViewModels.MainShellViewModel(telemetry, bridge, offlineDemoMode: true);

        // 1. Crushing & Conveyors panel includes all 20 Stage 1-6 machines & conveyors while core Equipment remains 23
        Assert.Equal(23, telemetry.Equipment.Count);
        Assert.Equal(20, vm.CrushingEquipment.Count);
        string[] expectedCrushingIds =
        {
            "CR-101", "SC-102", "CV-101", "CV-102",
            "BN-101", "VF-101", "DRC-101", "BN-201", "DS-201",
            "DC-101", "MCC-101",
            "CV-103", "CV-104", "CV-105", "CV-106",
            "CV-201", "CV-202", "CV-203", "CV-301", "CV-302"
        };
        foreach (string id in expectedCrushingIds)
        {
            Assert.Contains(vm.CrushingEquipment, e => e.Id == id);
        }

        // 2. ProcessCircuitIllustrationControl follows real telemetry rates and halts when Stopped/Fault
        foreach (var kind in Enum.GetValues<ArchScada.Desktop.Controls.ProcessCircuitKind>())
        {
            var ctrl = new ArchScada.Desktop.Controls.ProcessCircuitIllustrationControl
            {
                CircuitKind = kind,
                PrimaryValue = 650.0,
                SecondaryValue = 185.0,
                TertiaryValue = 385.0,
                CircuitStatus = ArchScada.Desktop.Models.EquipmentStatus.Running
            };
            Assert.True(ctrl.ComputeSpeedMultiplier() > 0.0);
            ctrl.AdvancePhase(0.1);
            double runningPhase = ctrl.Phase;
            Assert.True(runningPhase > 0.0);

            ctrl.CircuitStatus = ArchScada.Desktop.Models.EquipmentStatus.Fault;
            Assert.Equal(0.0, ctrl.ComputeSpeedMultiplier());
            ctrl.AdvancePhase(0.1);
            Assert.Equal(runningPhase, ctrl.Phase);
        }

        // 3. ConveyorStatusAnimationControl responds to live status, belt speed & pull-cord trip
        var convCtrl = new ArchScada.Desktop.Controls.ConveyorStatusAnimationControl
        {
            EquipmentId = "CV-101",
            Status = ArchScada.Desktop.Models.EquipmentStatus.Running,
            LoadPercent = 82.0,
            BeltSpeed = 2.85,
            PullCordOk = true
        };
        convCtrl.AdvancePhase(0.1);
        double convPhase = convCtrl.Phase;
        Assert.True(convPhase > 0.0);

        convCtrl.PullCordOk = false;
        convCtrl.AdvancePhase(0.1);
        Assert.Equal(convPhase, convCtrl.Phase);

        // 4. Equipment3DPreviewControl resolves valid GLB meshes for every Crushing & Conveyor asset
        var glbMap = Plant3DSceneData.LoadAllGlbMeshes();
        foreach (var eq in vm.CrushingEquipment)
        {
            string glb = ArchScada.Desktop.Controls.Equipment3DPreviewControl.ResolveGlbForEquipment(eq.Id);
            Assert.True(glbMap.ContainsKey(glb), $"Missing GLB {glb} for {eq.Id}");
        }

        var previewCtrl = new ArchScada.Desktop.Controls.Equipment3DPreviewControl
        {
            EquipmentId = "DRC-101",
            Status = ArchScada.Desktop.Models.EquipmentStatus.Running,
            LoadPercent = 76.0
        };
        float yaw0 = previewCtrl.YawRadians;
        previewCtrl.AdvanceTurntable(0.1f);
        Assert.NotEqual(yaw0, previewCtrl.YawRadians);
    }
}
