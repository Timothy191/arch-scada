namespace Scada.Common.Plugins
{
    /// <summary>
    /// Standard plugin interface for Arch SCADA add-ons.
    /// </summary>
    public interface IPlugin
    {
        /// <summary>
        /// Unique plugin identifier.
        /// </summary>
        string Id { get; }

        /// <summary>
        /// Plugin human-readable name.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Plugin version.
        /// </summary>
        string Version { get; }

        /// <summary>
        /// Initializes the plugin with configuration.
        /// </summary>
        /// <param name="config">Plugin configuration.</param>
        void Initialize(string config);

        /// <summary>
        /// Called when the plugin is being unloaded.
        /// </summary>
        void Dispose();
    }
}
