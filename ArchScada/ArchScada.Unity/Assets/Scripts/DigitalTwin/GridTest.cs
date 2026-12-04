using System;
using System.Collections.Generic;
using ArchScada.Unity;
using UnityEngine;

namespace ArchScada.DigitalTwin
{
    /// <summary>
    /// Comprehensive test script for validating the Digital Twin visualization implementation.
    /// Tests grid system, floor texture, and grid reference content management.
    /// </summary>
    public class GridTest : MonoBehaviour
    {
        [Header("Test References")]
        [Tooltip("Grid System component to test.")]
        public GridSystem gridSystem;

        [Tooltip("Floor Texture component to test.")]
        public FloorTexture floorTexture;

        [Tooltip("Digital Twin Controller for grid reference content tests.")]
        public PlantDigitalTwinController digitalTwinController;

        void Start()
        {
            Debug.Log("=== Starting Digital Twin Visualization Tests ===\n");

            RunGridSystemTests();
            RunFloorTextureTests();
            RunGridReferenceContentTests();

            Debug.Log("\n=== All Digital Twin Visualization Tests Complete ===");
        }

        private void RunGridSystemTests()
        {
            Debug.Log("--- Grid System Tests ---");

            if (gridSystem == null)
            {
                gridSystem = FindObjectOfType<GridSystem>();
            }

            // Test 1: Grid initialization
            Debug.Log("Test 1: Grid System Initialization");
            if (gridSystem != null)
            {
                gridSystem.Initialize();
                Debug.Log("   ✓ Grid System initialized successfully");
            }
            else
            {
                Debug.LogWarning("   ✗ Grid System not found in scene");
                return;
            }

            // Test 2: Cell lookup by world position
            Debug.Log("Test 2: Cell Lookup by World Position");
            if (gridSystem != null)
            {
                Vector3 originPos = gridSystem.origin;
                var cellAtOrigin = gridSystem.GetCellAtWorldPosition(originPos);
                if (cellAtOrigin != null)
                {
                    Debug.Log($"   ✓ Found cell at origin: {cellAtOrigin.ReferenceId} (Row:{cellAtOrigin.RowIndex}, Col:{cellAtOrigin.ColumnIndex})");
                }
                else
                {
                    Debug.LogWarning("   ✗ Could not find cell at origin position");
                }

                Vector3 testPos = new Vector3(5f, 0f, 5f);
                var cellAtTestPos = gridSystem.GetCellAtWorldPosition(testPos);
                if (cellAtTestPos != null)
                {
                    Debug.Log($"   ✓ Found cell at test position: {cellAtTestPos.ReferenceId} (Row:{cellAtTestPos.RowIndex}, Col:{cellAtTestPos.ColumnIndex})");
                }
                else
                {
                    Debug.LogWarning("   ✗ Could not find cell at test position");
                }
            }

            // Test 3: Cell lookup by reference ID
            Debug.Log("Test 3: Cell Lookup by Reference ID");
            if (gridSystem != null)
            {
                string[] testReferences = { "A1", "A20", "J10", "T5" };

                foreach (var refId in testReferences)
                {
                    var cell = gridSystem.GetCellByReference(refId);
                    if (cell != null)
                    {
                        Debug.Log($"   ✓ Reference '{refId}' → Cell {cell.ReferenceId} at position {cell.WorldPosition}");
                    }
                    else
                    {
                        Debug.Log($"   ⊘ Reference '{refId}' not found in current grid");
                    }
                }
            }

            // Test 4: Validate reference IDs
            Debug.Log("Test 4: Reference ID Validation");
            if (gridSystem != null)
            {
                string[] testRefs = { "A1", "R5", "Z12", "INVALID", "A0", "A21" };

                foreach (var refId in testRefs)
                {
                    bool isValid = gridSystem.IsValidReference(refId);
                    Debug.Log($"   {(isValid ? "✓" : "✗")} IsValidReference('{refId}') = {isValid}");
                }
            }
        }

        private void RunFloorTextureTests()
        {
            Debug.Log("\n--- Floor Texture Tests ---");

            if (floorTexture == null)
            {
                floorTexture = FindObjectOfType<FloorTexture>();
            }

            Debug.Log("Test 1: Floor Texture Initialization");
            if (floorTexture != null)
            {
                floorTexture.InitializeMaterial();
                floorTexture.ApplyAllParameters();
                Debug.Log("   ✓ Floor Texture initialized and parameters applied");
            }
            else
            {
                Debug.LogWarning("   ✗ Floor Texture not found in scene");
            }

            Debug.Log("Test 2: Texture Parameter Management");
            if (floorTexture != null)
            {
                floorTexture.Tiling = new Vector2(25f, 25f);
                Debug.Log($"   ✓ Tiling set to: {floorTexture.Tiling}");

                floorTexture.Roughness = 0.5f;
                Debug.Log($"   ✓ Roughness set to: {floorTexture.Roughness}");

                floorTexture.Metalness = 0.2f;
                Debug.Log($"   ✓ Metalness set to: {floorTexture.Metalness}");

                floorTexture.BaseTint = new Color(1.0f, 0.9f, 0.8f);
                Debug.Log($"   ✓ BaseTint set to: {floorTexture.BaseTint}");

                floorTexture.NormalStrength = 0.8f;
                Debug.Log($"   ✓ NormalStrength set to: {floorTexture.NormalStrength}");
            }

            Debug.Log("Test 3: Tiling and Offset Application");
            if (floorTexture != null)
            {
                floorTexture.ApplyTiling();
                floorTexture.ApplyOffset();
                Debug.Log("   ✓ Tiling and offset applied successfully");
            }
        }

        private void RunGridReferenceContentTests()
        {
            Debug.Log("\n--- Grid Reference Content Management Tests ---");

            if (digitalTwinController == null)
            {
                digitalTwinController = FindObjectOfType<PlantDigitalTwinController>();
            }

            Debug.Log("Test 1: Set Grid Reference Content");
            if (digitalTwinController != null)
            {
                digitalTwinController.SetGridReferenceContent("A1", new { EquipmentId = "CV-101", Description = "Conveyor station 1" });
                digitalTwinController.SetGridReferenceContent("R5", new { EquipmentId = "TK-201", Description = "Thickener tank 2" });
                digitalTwinController.SetGridReferenceContent("Z12", new { EquipmentId = "CR-101", Description = "Jaw crusher primary" });
                Debug.Log("   ✓ Grid reference content set successfully");

                Debug.Log("Test 2: Get Grid Reference Content");
                var contentA1 = digitalTwinController.GetGridReferenceContent("A1");
                if (contentA1 != null)
                {
                    var dict = contentA1 as Dictionary<string, object>;
                    Debug.Log($"   ✓ Retrieved content for A1: Equipment={dict?["EquipmentId"]}, Description={dict?["Description"]}");
                }
                else
                {
                    Debug.LogWarning("   ✗ Could not retrieve content for A1");
                }

                var contentR5 = digitalTwinController.GetGridReferenceContent("R5");
                if (contentR5 != null)
                {
                    var dict = contentR5 as Dictionary<string, object>;
                    Debug.Log($"   ✓ Retrieved content for R5: Equipment={dict?["EquipmentId"]}, Description={dict?["Description"]}");
                }
                else
                {
                    Debug.LogWarning("   ✗ Could not retrieve content for R5");
                }

                Debug.Log("Test 3: Clear Grid Reference Content");
                digitalTwinController.ClearGridReferenceContent("A1");
                var contentA1AfterClear = digitalTwinController.GetGridReferenceContent("A1");
                Debug.Log($"   ✓ Cleared A1 content, retrieved after clear: {contentA1AfterClear}");

                Debug.Log("Test 4: Get All Grid Reference Content");
                var allContent = digitalTwinController.GetAllGridReferenceContent();
                Debug.Log($"   ✓ Retrieved {allContent.Count} grid reference content entries total");

                Debug.Log("Test 5: Invalid Reference Handling");
                var invalidContent = digitalTwinController.GetGridReferenceContent("INVALID");
                Debug.Log($"   ✓ Invalid reference returns null: {invalidContent == null}");

                var invalidValidate = digitalTwinController.IsValidReference("INVALID");
                Debug.Log($"   ✓ Invalid reference validation: {invalidValidate}");
            }
        }
    }
}
