using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Function.AccessLogging.Settings;

using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

namespace Function.AccessLogging.Writers
{
    // Storage half of the access logging : appends blocks of W3C records to the daily append blob ({siteName}/u_exYYMMDD.log)
    // of the configured container. It never logs : a failure throws to the caller, which is the batching writer.
    public class AccessLogBlobAppender
    {
        // 4 MB, the Azure append blob hard limit for a single block.
        private const int MaxAppendBlockBytes = 4194304;

        // Every storage call gets its own timeout, independent of any invocation cancellation.
        private const int StorageCallTimeoutSeconds = 5;

        private const string BlobNamePrefix = "/u_ex";
        private const string BlobNameDateFormat = "yyMMdd";
        private const string BlobNameExtension = ".log";

        private readonly AccessLogSettings accessLogSettings;
        private BlobContainerClient containerClient;
        private AppendBlobClient activeBlob;
        private string activeBlobName;
        private string appendedBlobName;

        public AccessLogBlobAppender(AccessLogSettings accessLogSettings)
        {
            this.accessLogSettings = accessLogSettings;
        }

        public virtual async Task AppendAsync(DateTime recordDateUtc, string blockContent, CancellationToken cancellationToken)
        {
            byte[] blockBytes = Encoding.UTF8.GetBytes(blockContent);
            AppendBlobClient blobClient = this.GetAppendBlobClient(recordDateUtc);

            // A blob this appender has not appended to yet receives the W3C header in front of the first chunk,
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
            catch (RequestFailedException exception) when (AccessLogBlobAppender.IsAppendPositionConflict(exception))
            {
                // Another instance has already initialized the blob : append without the header.
                chunkStream.Position = 0;
                await this.AppendStreamAsync(blobClient, chunkStream, null, cancellationToken).ConfigureAwait(false);

                return true;
            }
            catch (RequestFailedException exception) when (AccessLogBlobAppender.IsNotFound(exception))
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

        private async Task<bool> IsFreshBlobAsync(AppendBlobClient blobClient, bool newBlobForAppender, CancellationToken cancellationToken)
        {
            if (newBlobForAppender == false)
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
            catch (RequestFailedException exception) when (AccessLogBlobAppender.IsNotFound(exception))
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

        private string GetBlobName(DateTime recordDateUtc)
        {
            return this.accessLogSettings.SiteName + BlobNamePrefix + recordDateUtc.ToString(BlobNameDateFormat, CultureInfo.InvariantCulture) + BlobNameExtension;
        }

        private static bool IsAppendPositionConflict(RequestFailedException exception)
        {
            return (exception.Status == 412) && (exception.ErrorCode == BlobErrorCode.AppendPositionConditionNotMet.ToString());
        }

        private static bool IsNotFound(RequestFailedException exception)
        {
            return exception.Status == 404;
        }
    }
}
