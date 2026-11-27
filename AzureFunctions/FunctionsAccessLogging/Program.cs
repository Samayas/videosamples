using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;

using Function.AccessLogging.Middleware;
using Function.AccessLogging.Settings;
using Function.AccessLogging.Writers;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Function
{
    [ExcludeFromCodeCoverage()]
    public static class Program
    {
        public static void Main(string[] args)
        {
            string accessLoggingDisabledMessage = null;

            IHost host = new HostBuilder()
                // ASP.NET Core integration : enables GetHttpContext, used by the access log middleware for the caller connection IP fallback.
                .ConfigureFunctionsWebApplication((hostBuilderContext, worker) =>
                {
                    // Add Access Logging : only when all the access logging settings are present and the configured storage answers,
                    // and a malformed setting must never break host startup.
                    AccessLogSettings accessLogSettings = null;
                    try
                    {
                        accessLogSettings = AccessLogSettings.FromConfiguration(hostBuilderContext.Configuration, out string accessLoggingFailureReason);
                        if (accessLoggingFailureReason != null)
                        {
                            accessLoggingDisabledMessage = string.Format("Access logging is disabled : the configured blob storage is not accessible ({0}). Fix the Samayas:iisLogging settings and restart the host to enable it.", accessLoggingFailureReason);
                        }
                    }
                    catch (Exception exception)
                    {
                        accessLogSettings = null;
                        accessLoggingDisabledMessage = string.Format("Access logging is disabled : the settings are not valid ({0}). Fix the Samayas:iisLogging settings and restart the host to enable it.", exception.Message);
                    }

                    if (accessLogSettings != null)
                    {
                        worker.Services.AddSingleton(accessLogSettings);
                        worker.Services.AddSingleton<AccessLogBlobAppender>();
                        worker.Services.AddSingleton<AccessLogBlobWriter>();
                        worker.Services.AddSingleton<W3CAccessLogMiddleware>();
                        // The hosted service reuses the singleton writer : the middleware and the background loop must share one queue.
                        worker.Services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<AccessLogBlobWriter>());
                        // In the framework the access log middleware sits innermost, after the exception middleware.
                        // Standalone it is simply the last registered middleware : a failed invocation still logs status 500 and rethrows.
                        worker.UseMiddleware<W3CAccessLogMiddleware>();
                    }
                })
                .ConfigureAppConfiguration(config => config
                    .SetBasePath(Directory.GetCurrentDirectory())
                    .AddJsonFile("local.settings.json", true, true)
                    .AddEnvironmentVariables())
                .Build();

            // Say why access logging is off instead of leaving the gap unexplained.
            // Note : under 'func start' the worker logging channel is not attached yet at this point, so this line is
            // visible in a deployed host (Application Insights) rather than in the local console.
            if (string.IsNullOrWhiteSpace(accessLoggingDisabledMessage) == false)
            {
                ILogger logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Program).FullName);
                logger.LogError(accessLoggingDisabledMessage);
            }

            host.Run();
        }
    }
}
