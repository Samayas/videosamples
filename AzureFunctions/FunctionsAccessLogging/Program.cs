using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;

using Function.AccessLogging.Middleware;
using Function.AccessLogging.Settings;
using Function.AccessLogging.Writers;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Function
{
    [ExcludeFromCodeCoverage()]
    public static class Program
    {
        public static void Main(string[] args)
        {
            IHost host = new HostBuilder()
                // ASP.NET Core integration : enables GetHttpContext, used by the access log middleware for the caller connection IP fallback.
                .ConfigureFunctionsWebApplication((hostBuilderContext, worker) =>
                {
                    // Add Access Logging : only when all three access logging settings are present, and a malformed setting must never break host startup.
                    AccessLogSettings accessLogSettings = null;
                    try { accessLogSettings = AccessLogSettings.FromConfiguration(hostBuilderContext.Configuration); }
                    catch { accessLogSettings = null; }

                    if (accessLogSettings != null)
                    {
                        worker.Services.AddSingleton(accessLogSettings);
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

            host.Run();
        }
    }
}
