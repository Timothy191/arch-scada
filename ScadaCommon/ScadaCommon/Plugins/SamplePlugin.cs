using System;

namespace Scada.Common.Plugins
{
    /// <summary>
    /// Sample plugin demonstrating the simplified plugin pattern.
    /// </summary>
    public class SamplePlugin : IPlugin
    {
        /// <summary>
        /// Unique plugin identifier.
        /// </summary>
        public string Id => "SamplePlugin";

        /// <summary>
        /// Plugin human-readable name.
        /// </summary>
        public string Name => "Sample Plugin";

        /// <summary>
        /// Plugin version.
        /// </summary>
        public string Version => "1.0.0";

        /// <summary>
        /// Initializes the plugin with configuration.
        /// </summary>
        /// <param name="config">Plugin configuration.</param>
        public void Initialize(string config)
        {
            // Plugin initialization logic
        }

        /// <summary>
        /// Called when the plugin is being unloaded.
        /// </summary>
        public void Dispose()
        {
            // Cleanup logic
        }
    }
}