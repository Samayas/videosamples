using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

using Function.AccessLogging.Settings;

using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Function.AccessLogging.Writers
{
    public class AccessLogBlobWriter : IHostedService, IDisposable
    {
        private const int ChannelCapacity = 10000;
        private const int FlushIntervalSeconds = 5;
        private const int MaxBatchRecords = 500;
        private const int MaxBatchBytes = 3670016;
        private const int MaxAppendBlockBytes = 4194304;
        private const int StorageCallTimeoutSeconds = 5;
        private const int ShutdownFlushSeconds = 15;
        private readonly AccessLogSettings accessLogSettings;
        private readonly ILogger<AccessLogBlobWriter> logger;
        private readonly Channel<(DateTime DateUtc, string Record)> channel;
        private readonly CancellationTokenSource processingCancellationTokenSource;
        private long droppedRecords;
        private BlobContainerClient containerClient;
        private AppendBlobClient activeBlob;
        private string activeBlobName;
        private string appendedBlobName;
        private Task processingTask;

        public AccessLogBlobWriter(AccessLogSettings accessLogSettings, ILogger<AccessLogBlobWriter> logger)
        {
            this.accessLogSettings = accessLogSettings;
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

        internal async Task FlushNowAsync()
        {
            await this.DrainAsync(CancellationToken.None).ConfigureAwait(false);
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

                    Task<bool> waitTask = reader.WaitToReadAsync(cancellationToken).AsTask();
                    Task delayTask = Task.Delay(remaining, cancellationToken);
                    Task completedTask = await Task.WhenAny(waitTask, delayTask).ConfigureAwait(false);
                    if (completedTask == delayTask)
                    {
                        break;
                    }

                    if (await waitTask.ConfigureAwait(false) == false)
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
            try
            {
                this.ReportDroppedRecords();

                List<(DateTime DateUtc, string Record)> orderedBatch = batch.OrderBy(record => record.DateUtc).ToList();
                DateTime currentDate = DateTime.MinValue;
                StringBuilder blockContent = new StringBuilder();

                foreach ((DateTime dateUtc, string record) in orderedBatch)
                {
                    if (dateUtc.Date != currentDate)
                    {
                        if (blockContent.Length > 0)
                        {
                            await this.AppendBlockAsync(currentDate, blockContent.ToString(), cancellationToken).ConfigureAwait(false);
                            blockContent.Clear();
                        }

                        currentDate = dateUtc.Date;
                    }

                    blockContent.AppendLine(record);
                }

                if (blockContent.Length > 0)
                {
                    await this.AppendBlockAsync(currentDate, blockContent.ToString(), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                this.logger.LogError(exception, "Failed to append {RecordCount} access log records.", batch.Count);
            }
        }

        private async Task AppendBlockAsync(DateTime recordDateUtc, string blockContent, CancellationToken cancellationToken)
        {
            byte[] blockBytes = Encoding.UTF8.GetBytes(blockContent);
            AppendBlobClient blobClient = this.GetAppendBlobClient(recordDateUtc);

            // A blob this writer has not appended to yet receives the W3C header in front of the first chunk,
            // but only when the blob is empty : an existing blob already carries a header from another instance or day.
            bool headerCandidate = await this.IsFreshBlobAsync(blobClient, this.appendedBlobName != blobClient.Name, cancellationToken).ConfigureAwait(false);
            if (headerCandidate == true)
            {
                byte[] headerBytes = Encoding.UTF8.GetBytes(W3CAccessLogLineBuilder.BlobHeader + "\n");
                byte[] combinedBytes = new byte[headerBytes.Length + blockBytes.Length];
                Array.Copy(headerBytes, 0, combinedBytes, 0, headerBytes.Length);
                Array.Copy(blockBytes, 0, combinedBytes, headerBytes.Length, blockBytes.Length);
                blockBytes = combinedBytes;
            }

            for (int offset = 0; offset < blockBytes.Length; offset += MaxAppendBlockBytes)
            {
                int chunkLength = Math.Min(MaxAppendBlockBytes, blockBytes.Length - offset);
                byte[] chunkBytes = new byte[chunkLength];
                Array.Copy(blockBytes, offset, chunkBytes, 0, chunkLength);

                using MemoryStream chunkStream = new MemoryStream(chunkBytes, writable: false);
                bool appended = await this.AppendChunkAsync(blobClient, chunkStream, (headerCandidate) && (offset == 0), cancellationToken).ConfigureAwait(false);

                if (appended == true)
                {
                    this.appendedBlobName = blobClient.Name;
                }
            }
        }

        private async Task<bool> AppendChunkAsync(AppendBlobClient blobClient, MemoryStream chunkStream, bool attemptHeader, CancellationToken cancellationToken)
        {
            AppendBlobRequestConditions headerConditions = attemptHeader ? new AppendBlobRequestConditions { IfAppendPositionEqual = 0 } : null;

            try
            {
                await this.AppendStreamAsync(blobClient, chunkStream, headerConditions, cancellationToken).ConfigureAwait(false);

                return true;
            }
            catch (RequestFailedException exception) when (AccessLogBlobWriter.IsAppendPositionConflict(exception))
            {
                // Another instance has already initialized the blob : append without the header.
                chunkStream.Position = 0;
                await this.AppendStreamAsync(blobClient, chunkStream, null, cancellationToken).ConfigureAwait(false);

                return true;
            }
            catch (RequestFailedException exception) when (AccessLogBlobWriter.IsNotFound(exception))
            {
                // The container or blob disappeared (fresh account, or a cleanup deleted the daily blob) : recreate and retry once.
                chunkStream.Position = 0;
                await this.RecreateBlobAsync(blobClient, cancellationToken).ConfigureAwait(false);
                await this.AppendStreamAsync(blobClient, chunkStream, attemptHeader ? headerConditions : null, cancellationToken).ConfigureAwait(false);

                return true;
            }
        }

        private async Task AppendStreamAsync(AppendBlobClient blobClient, MemoryStream chunkStream, AppendBlobRequestConditions conditions, CancellationToken cancellationToken)
        {
            using CancellationTokenSource timeoutCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(StorageCallTimeoutSeconds));

            await blobClient.AppendBlockAsync(chunkStream, new AppendBlobAppendBlockOptions { Conditions = conditions }, timeoutCancellationTokenSource.Token).ConfigureAwait(false);
        }

        private async Task RecreateBlobAsync(AppendBlobClient blobClient, CancellationToken cancellationToken)
        {
            using CancellationTokenSource timeoutCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(StorageCallTimeoutSeconds));

            await blobClient.GetParentBlobContainerClient().CreateIfNotExistsAsync(cancellationToken: timeoutCancellationTokenSource.Token).ConfigureAwait(false);
            await blobClient.CreateIfNotExistsAsync(cancellationToken: timeoutCancellationTokenSource.Token).ConfigureAwait(false);
        }
        private async Task<bool> IsFreshBlobAsync(AppendBlobClient blobClient, bool newBlobForWriter, CancellationToken cancellationToken)
        {
            if (newBlobForWriter == false)
            {
                return false;
            }

            try
            {
                using CancellationTokenSource timeoutCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(StorageCallTimeoutSeconds));

                Response<BlobProperties> propertiesResponse = await blobClient.GetPropertiesAsync(cancellationToken: timeoutCancellationTokenSource.Token).ConfigureAwait(false);

                return propertiesResponse.Value.ContentLength == 0;
            }
            catch (RequestFailedException exception) when (AccessLogBlobWriter.IsNotFound(exception))
            {
                return true;
            }
        }

        private AppendBlobClient GetAppendBlobClient(DateTime recordDateUtc)
        {
            string blobName = this.GetBlobName(recordDateUtc);
            if (this.activeBlobName != blobName)
            {
                BlobContainerClient containerClient = this.GetBlobContainerClient();
                this.activeBlob = containerClient.GetAppendBlobClient(blobName);
                this.activeBlobName = blobName;
            }

            return this.activeBlob;
        }

        private BlobContainerClient GetBlobContainerClient()
        {
            if (this.containerClient == null)
            {
                BlobServiceClient blobServiceClient = new BlobServiceClient(this.accessLogSettings.ConnectionString, new BlobClientOptions(BlobClientOptions.ServiceVersion.V2021_10_04));
                this.containerClient = blobServiceClient.GetBlobContainerClient(this.accessLogSettings.ContainerName);
            }

            return this.containerClient;
        }

        private string GetBlobName(DateTime recordDateUtc)        {
            return this.accessLogSettings.SiteName + "/u_ex" + recordDateUtc.ToString("yyMMdd", CultureInfo.InvariantCulture) + ".log";
        }

        private static bool IsAppendPositionConflict(RequestFailedException exception)
        {
            return (exception.Status == 412) && (exception.ErrorCode == BlobErrorCode.AppendPositionConditionNotMet.ToString());
        }

        private static bool IsNotFound(RequestFailedException exception)
        {
            return exception.Status == 404;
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
