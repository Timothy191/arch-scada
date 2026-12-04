using System;
using System.Collections.Generic;
using UnityEngine;

namespace ArchScada.DigitalTwin
{
    /// <summary>
    /// Structured grid system overlaid on the digital twin floor plane.
    /// Each grid cell has a unique alphanumeric reference identifier (e.g., A1, B2, R5, Z12).
    /// Implements IGridReferenceProvider for content management integration.
    /// </summary>
    public class GridSystem : MonoBehaviour, IGridReferenceProvider
    {
        [Header("Grid Configuration")]
        [SerializeField] private float cellSize = 5.0f;
        [SerializeField] private int rows = 0;
        [SerializeField] private int columns = 0;
        [SerializeField] private Vector3 origin = Vector3.zero;
        [SerializeField] private Color gridLineColor = new Color(0.5f, 0.5f, 0.5f, 0.7f);
        [SerializeField] private float lineThickness = 0.1f;
        [SerializeField] private bool showLabels = true;
        [SerializeField] private int labelFontSize = 12;

        private GameObject gridContainer;
        private GridCell[,] cellMatrix;
        private Dictionary<string, GridCell> cellLookup = new Dictionary<string, GridCell>(StringComparer.OrdinalIgnoreCase);
        private Material lineMaterial;
        private Bounds totalGridBounds;
        private Camera cachedCamera;

        public void Initialize()
        {
            RebuildGrid();
            CreateGridVisuals();
        }

        public GridCell GetCellAtWorldPosition(Vector3 worldPosition)
        {
            if (cellMatrix == null) return null;

            float dx = worldPosition.x - origin.x;
            float dz = worldPosition.z - origin.z;

            int col = Mathf.RoundToInt(dx / cellSize) + (columns - 1) / 2;
            int row = Mathf.RoundToInt(dz / cellSize) + (rows - 1) / 2;

            col = Mathf.Clamp(col, 0, columns - 1);
            row = Mathf.Clamp(row, 0, rows - 1);

            if (row >= 0 && row < rows && col >= 0 && col < columns)
            {
                return cellMatrix[row, col];
            }

            return null;
        }

        public GridCell GetCellByReference(string referenceId)
        {
            if (string.IsNullOrWhiteSpace(referenceId)) return null;
            if (cellLookup.TryGetValue(referenceId, out var cell)) return cell;
            return null;
        }

        public object GetCellContent(string referenceId)
        {
            var cell = GetCellByReference(referenceId);
            return cell?.AssociatedContent;
        }

        public void SetCellContent(string referenceId, object content)
        {
            var cell = GetCellByReference(referenceId);
            if (cell != null) cell.AssociatedContent = content;
        }

        public bool IsValidReference(string referenceId)
        {
            if (string.IsNullOrWhiteSpace(referenceId)) return false;
            if (referenceId.Length < 2) return false;

            char rowChar = char.ToUpper(referenceId[0]);
            if (rowChar < 'A' || rowChar >= 'A' + rows) return false;

            if (!int.TryParse(referenceId.Substring(1), out int colNum)) return false;

            int colNumZeroBased = colNum - 1;
            return colNumZeroBased >= 0 && colNumZeroBased < columns;
        }


        #region IGridReferenceProvider Implementation

        /// <summary>
        /// Gets content associated with a grid reference identifier.
        /// </summary>
        /// <param name="referenceId">The alphanumeric grid reference (e.g., "A1", "R5").</param>
        /// <returns>The associated content object, or null if not found.</returns>
        public object GetGridReferenceContent(string referenceId)
        {
            if (string.IsNullOrWhiteSpace(referenceId)) return null;

            if (cellLookup.TryGetValue(referenceId, out var cell))
            {
                return cell.AssociatedContent;
            }

            return null;
        }

        /// <summary>
        /// Associates content data with a grid reference identifier.
        /// </summary>
        /// <param name="referenceId">The alphanumeric grid reference.</param>
        /// <param name="content">The content object to associate.</param>
        public void SetGridReferenceContent(string referenceId, object content)
        {
            if (string.IsNullOrWhiteSpace(referenceId)) return;

            if (cellLookup.TryGetValue(referenceId, out var cell))
            {
                cell.AssociatedContent = content;
            }
        }

        /// <summary>
        /// Clears the content association for a grid reference identifier.
        /// </summary>
        /// <param name="referenceId">The alphanumeric grid reference to clear.</param>
        public void ClearGridReferenceContent(string referenceId)
        {
            if (string.IsNullOrWhiteSpace(referenceId)) return;

            if (cellLookup.TryGetValue(referenceId, out var cell))
            {
                cell.AssociatedContent = null;
            }
        }

        /// <summary>
        /// Gets all grid reference content entries.
        /// </summary>
        /// <returns>Dictionary of all grid reference to content mappings.</returns>
        public Dictionary<string, object> GetAllGridReferenceContent()
        {
            var result = new Dictionary<string, object>();
            foreach (var kvp in cellLookup)
            {
                if (kvp.Value.AssociatedContent != null)
                {
                    result[kvp.Key] = kvp.Value.AssociatedContent;
                }
            }
            return result;
        }

        #endregion
        public void UpdateGrid(float cellSize = -1, int rows = -1, int columns = -1, Vector3 origin = new Vector3())
        {
            if (cellSize > 0) this.cellSize = cellSize;
            if (rows >= 0) this.rows = rows;
            if (columns >= 0) this.columns = columns;
            this.origin = origin;
            RebuildGrid();
        }

        private void RebuildGrid()
        {
            rows = Mathf.Max(1, rows);
            columns = Mathf.Max(1, columns);

            cellMatrix = new GridCell[rows, columns];
            cellLookup.Clear();

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    char rowChar = (char)('A' + r);
                    int columnNumber = c + 1;
                    string referenceId = $"{rowChar}{columnNumber}";

                    float x = origin.x + (c - (columns - 1) / 2f) * cellSize;
                    float z = origin.z + (r - (rows - 1) / 2f) * cellSize;
                    Vector3 worldPos = new Vector3(x, origin.y, z);

                    var cell = new GridCell
                    {
                        ReferenceId = referenceId,
                        RowIndex = r,
                        ColumnIndex = c,
                        WorldPosition = worldPos,
                        AssociatedContent = null
                    };

                    cellMatrix[r, c] = cell;
                    cellLookup[referenceId] = cell;
                }
            }

            totalGridBounds = new Bounds(origin, new Vector3(columns * cellSize, 1f, rows * cellSize));
        }
    }

    public class GridCell
    {
        public string ReferenceId { get; set; }
        public int RowIndex { get; set; }
        public int ColumnIndex { get; set; }
        public Vector3 WorldPosition { get; set; }
        public object AssociatedContent { get; set; }
        public bool IsSelected { get; set; }

        public static string ReferenceFromIndices(int row, int column)
        {
            char rowChar = (char)('A' + row);
            int columnNumber = column + 1;
            return $"{rowChar}{columnNumber}";
        }

        public static bool TryParseReference(string referenceId, out int row, out int column)
        {
            row = -1;
            column = -1;

            if (string.IsNullOrWhiteSpace(referenceId) || referenceId.Length < 2) return false;

            char rowChar = char.ToUpper(referenceId[0]);
            if (rowChar < 'A') return false;

            row = rowChar - 'A';

            if (!int.TryParse(referenceId.Substring(1), out int colNum) || colNum < 1) return false;

            column = colNum - 1;
            return column >= 0;
        }
    }
}

