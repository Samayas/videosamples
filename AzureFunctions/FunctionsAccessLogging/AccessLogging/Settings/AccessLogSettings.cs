using System;

using Function.AccessLogging.Storage;

using Microsoft.Extensions.Configuration;

namespace Function.AccessLogging.Settings
{
    public sealed class AccessLogSettings
    {
        public const string ConnectionStringSetting = "Samayas:iisLoggingBlobConnectionString";
        public const string ContainerSetting = "Samayas:iisLoggingContainer";
        public const string SiteNameSetting = "Samayas:iisLoggingSiteName";

        public AccessLogSettings(string connectionString, string containerName, string siteName)
        {
            this.ConnectionString = connectionString;
            this.ContainerName = containerName;
            this.SiteName = siteName;
        }

        public string ConnectionString { get; }

        public string ContainerName { get; }

        public string SiteName { get; }

        public static AccessLogSettings FromConfiguration(IConfiguration configuration)
        {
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

            configuredSiteName = configuredSiteName.Trim().Replace("/", "-", StringComparison.Ordinal);
            string siteName = StorageNamingHelper.CheckAndRepairBlobNamingRules(configuredSiteName);

            return new AccessLogSettings(connectionString, containerName, siteName);
        }
    }
}
