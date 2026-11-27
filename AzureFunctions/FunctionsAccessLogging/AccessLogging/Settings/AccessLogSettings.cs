using System;
using System.Collections.Generic;

using Function.AccessLogging.Storage;

using Microsoft.Extensions.Configuration;

namespace Function.AccessLogging.Settings
{
    // Immutable snapshot of the access logging settings, read once from the flat Samayas configuration keys.
    // The optional exclude parameters setting lists the query parameter names, separated by a semicolon, that are left out of the logged query.
    public sealed class AccessLogSettings
    {
        public const string ConnectionStringSetting = "Samayas:iisLoggingBlobConnectionString";
        public const string ContainerSetting = "Samayas:iisLoggingContainer";
        public const string SiteNameSetting = "Samayas:iisLoggingSiteName";
        public const string ExcludeParametersSetting = "Samayas:iisLoggingExcludeParameters";

        private const string SiteNameSeparator = "/";
        private const string SiteNameReplacement = "-";

        public AccessLogSettings(string connectionString, string containerName, string siteName) : this(connectionString, containerName, siteName, new List<string>())
        {
        }

        public AccessLogSettings(string connectionString, string containerName, string siteName, IEnumerable<string> excludedParameters)
        {
            this.ConnectionString = connectionString;
            this.ContainerName = containerName;
            this.SiteName = siteName;
            this.ExcludedParameters = new List<string>(excludedParameters);
        }

        public string ConnectionString { get; }

        public string ContainerName { get; }

        public string SiteName { get; }

        public IReadOnlyList<string> ExcludedParameters { get; }

        public static AccessLogSettings FromConfiguration(IConfiguration configuration, out string failureReason)
        {
            failureReason = null;

            string connectionString = configuration[AccessLogSettings.ConnectionStringSetting];
            if (string.IsNullOrWhiteSpace(connectionString) == true)
            {
                return null;
            }

            string configuredContainer = configuration[AccessLogSettings.ContainerSetting];
            if (string.IsNullOrWhiteSpace(configuredContainer) == true)
            {
                return null;
            }

            string containerName = StorageNamingHelper.CheckAndRepairContainerNamingRules(configuredContainer);

            string configuredSiteName = configuration[AccessLogSettings.SiteNameSetting];
            if (string.IsNullOrWhiteSpace(configuredSiteName) == true)
            {
                return null;
            }

            configuredSiteName = configuredSiteName.Trim().Replace(AccessLogSettings.SiteNameSeparator, AccessLogSettings.SiteNameReplacement, StringComparison.Ordinal);
            string siteName = StorageNamingHelper.CheckAndRepairBlobNamingRules(configuredSiteName);

            IList<string> excludedParameters = new List<string>();
            string configuredExcludeParameters = configuration[AccessLogSettings.ExcludeParametersSetting];
            if (string.IsNullOrWhiteSpace(configuredExcludeParameters) == false)
            {
                excludedParameters = new List<string>(configuredExcludeParameters.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }

            AccessLogSettings accessLogSettings = new AccessLogSettings(connectionString, containerName, siteName, excludedParameters);

            // Registering the feature on an unreachable storage would fail every batch : the feature stays off instead.
            if (AccessLogStorageVerifier.Verify(accessLogSettings, out failureReason) == false)
            {
                return null;
            }

            return accessLogSettings;
        }
    }
}
