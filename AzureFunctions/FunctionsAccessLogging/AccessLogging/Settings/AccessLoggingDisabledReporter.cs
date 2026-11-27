using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Function.AccessLogging.Settings
{
    // A disabled access log is a silent gap in the audit trail : this says why it is off.
    // The settings are read while the host is still being configured, before the worker logging channel is attached,
    // so the reason has to be written from a hosted service, once the host is running.
    public class AccessLoggingDisabledReporter : IHostedService
    {
        private readonly string disabledMessage;
        private readonly ILogger<AccessLoggingDisabledReporter> logger;

        public AccessLoggingDisabledReporter(string disabledMessage, ILogger<AccessLoggingDisabledReporter> logger)
        {
            this.disabledMessage = disabledMessage;
            this.logger = logger;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            this.logger.LogError(this.disabledMessage);

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
