using System;
using System.Collections.Generic;

namespace ArchScada.DigitalTwin
{
    /// <summary>
    /// Interface for grid reference content management.
    /// Allows decoupling of grid system from specific implementation details.
    /// </summary>
    public interface IGridReferenceProvider
    {
        /// <summary>
        /// Gets content associated with a grid reference identifier.
        /// </summary>
        /// <param name="referenceId">The alphanumeric grid reference (e.g., "A1", "R5").</param>
        /// <returns>The associated content object, or null if not found.</returns>
        object GetGridReferenceContent(string referenceId);

        /// <summary>
        /// Associates content data with a grid reference identifier.
        /// </summary>
        /// <param name="referenceId">The alphanumeric grid reference.</param>
        /// <param name="content">The content object to associate.</param>
        void SetGridReferenceContent(string referenceId, object content);

        /// <summary>
        /// Clears the content association for a grid reference identifier.
        /// </summary>
        /// <param name="referenceId">The alphanumeric grid reference to clear.</param>
        void ClearGridReferenceContent(string referenceId);

        /// <summary>
        /// Gets all grid reference content entries.
        /// </summary>
        /// <returns>Dictionary of all grid reference to content mappings.</returns>
        Dictionary<string, object> GetAllGridReferenceContent();

        /// <summary>
        /// Validates whether a grid reference identifier is within grid bounds.
        /// </summary>
        /// <param name="referenceId">The grid reference identifier to validate.</param>
        /// <returns>True if the reference is valid.</returns>
        bool IsValidReference(string referenceId);
    }
}