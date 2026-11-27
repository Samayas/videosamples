using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Function.AccessLogging.Writers
{
    // Background writer that batches queued W3C access log records and hands each batch to the AccessLogBlobAppender,
    // grouped by day. The request path never touches blob storage : it only enqueues records on a bounded channel.
    public class AccessLogBlobWriter : IHostedService, IDisposable
    {
        private const int ChannelCapacity = 10000;

        // A batch is flushed at the latest this many seconds after its first record.
        private const int FlushIntervalSeconds = 5;

        private const int MaxBatchRecords = 500;

        // 3.5 MB, leaving headroom under the 4 MB append block limit.
        private const int MaxBatchBytes = 3670016;

        // Bound for draining the queue during shutdown.
        private const int ShutdownFlushSeconds = 15;

        private readonly AccessLogBlobAppender accessLogBlobAppender;
        private readonly ILogger<AccessLogBlobWriter> logger;
        private readonly Channel<(DateTime DateUtc, string Record)> channel;
        private readonly CancellationTokenSource processingCancellationTokenSource;
        private long droppedRecords;
        private Task processingTask;

        public AccessLogBlobWriter(AccessLogBlobAppender accessLogBlobAppender, ILogger<AccessLogBlobWriter> logger)
        {
            this.accessLogBlobAppender = accessLogBlobAppender;
            this.logger = logger;
            // FullMode Wait combined with TryWrite only : a full channel makes TryWrite return false, which is the drop counter signal.
            this.channel = Channel.CreateBounded<(DateTime DateUtc, string Record)>(new BoundedChannelOptions(ChannelCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
            this.processingCancellationTokenSource = new CancellationTokenSource();
        }

        public void Dispose()
        {
            this.channel.Writer.TryComplete();
            this.processingCancellationTokenSource.Cancel();
            this.processingCancellationTokenSource.Dispose();
        }

        public virtual bool TryEnqueue(DateTime dateUtc, string record)
        {
            bool queued = this.channel.Writer.TryWrite((dateUtc, record));
            if (queued == false)
            {
                Interlocked.Increment(ref this.droppedRecords);
            }

            return queued;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            this.processingTask = Task.Run(() => this.ProcessQueueAsync(this.processingCancellationTokenSource.Token));

            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            try
            {
                this.processingCancellationTokenSource.Cancel();

                if (this.processingTask != null)
                {
                    try
                    {
                        await this.processingTask.ConfigureAwait(false);
                    }
                    catch
                    {
                        // The processing loop logs its own failures.
                    }
                }

                using CancellationTokenSource drainCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                drainCancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(ShutdownFlushSeconds));

                await this.DrainAsync(drainCancellationTokenSource.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                this.logger.LogError(exception, "Failed to flush the access log queue during shutdown.");
            }
        }

        private async Task DrainAsync(CancellationToken cancellationToken)
        {
            List<(DateTime DateUtc, string Record)> batch = new List<(DateTime DateUtc, string Record)>();

            while (this.channel.Reader.TryRead(out (DateTime DateUtc, string Record) record) == true)
            {
                batch.Add(record);
            }

            if (batch.Count > 0)
            {
                await this.FlushBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task ProcessQueueAsync(CancellationToken cancellationToken)
        {
            ChannelReader<(DateTime DateUtc, string Record)> reader = this.channel.Reader;

            while (cancellationToken.IsCancellationRequested == false)
            {
                IList<(DateTime DateUtc, string Record)> batch = await this.CollectBatchAsync(reader, cancellationToken).ConfigureAwait(false);

                if (batch.Count == 0)
                {
                    break;
                }

                // The flush is not bound to the processing token : a flush in progress completes, and StopAsync drains the rest.
                await this.FlushBatchAsync(batch, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private async Task<IList<(DateTime DateUtc, string Record)>> CollectBatchAsync(ChannelReader<(DateTime DateUtc, string Record)> reader, CancellationToken cancellationToken)
        {
            IList<(DateTime DateUtc, string Record)> batch = new List<(DateTime DateUtc, string Record)>();

            try
            {
                if (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false) == false)
                {
                    return batch;
                }

                DateTime batchDeadline = DateTime.UtcNow.AddSeconds(FlushIntervalSeconds);
                int batchBytes = 0;

                while ((batch.Count < MaxBatchRecords) && (batchBytes < MaxBatchBytes))
                {
                    while ((batch.Count < MaxBatchRecords) && (reader.TryRead(out (DateTime DateUtc, string Record) record) == true))
                    {
                        batch.Add(record);
                        batchBytes += Encoding.UTF8.GetByteCount(record.Record);
                    }

                    TimeSpan remaining = batchDeadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                    {
                        break;
                    }

                    // One wait with its own deadline, disposed as soon as it ends : the deadline cancel leaves through the catch below, which hands the batch to the caller.
                    using CancellationTokenSource deadlineCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    deadlineCancellationTokenSource.CancelAfter(remaining);

                    if (await reader.WaitToReadAsync(deadlineCancellationTokenSource.Token).ConfigureAwait(false) == false)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }

            return batch;
        }

        private async Task FlushBatchAsync(IList<(DateTime DateUtc, string Record)> batch, CancellationToken cancellationToken)
        {
            this.ReportDroppedRecords();

            IList<(DateTime DateUtc, string Record)> orderedBatch = batch.OrderBy(record => record.DateUtc).ToList();
            DateTime currentDate = DateTime.MinValue;
            StringBuilder blockContent = new StringBuilder();
            int recordCount = 0;

            foreach ((DateTime dateUtc, string record) in orderedBatch)
            {
                if ((dateUtc.Date != currentDate) && (blockContent.Length > 0))
                {
                    await this.FlushDayAsync(currentDate, blockContent.ToString(), recordCount, cancellationToken).ConfigureAwait(false);
                    blockContent.Clear();
                    recordCount = 0;
                }

                currentDate = dateUtc.Date;
                blockContent.Append(record).Append('\n');
                recordCount++;
            }

            if (blockContent.Length > 0)
            {
                await this.FlushDayAsync(currentDate, blockContent.ToString(), recordCount, cancellationToken).ConfigureAwait(false);
            }
        }

        // A failure is logged with the day and the record count, and never affects the other days of the batch.
        private async Task FlushDayAsync(DateTime recordDateUtc, string blockContent, int recordCount, CancellationToken cancellationToken)
        {
            try
            {
                await this.accessLogBlobAppender.AppendAsync(recordDateUtc, blockContent, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                this.logger.LogError(exception, "Failed to append {RecordCount} access log records of {RecordDate:yyyy-MM-dd}.", recordCount, recordDateUtc);
            }
        }

        private void ReportDroppedRecords()
        {
            long dropped = Interlocked.Exchange(ref this.droppedRecords, 0);
            if (dropped > 0)
            {
                this.logger.LogWarning("Dropped {DroppedRecords} access log records because the queue was full.", dropped);
            }
        }
    }
}
