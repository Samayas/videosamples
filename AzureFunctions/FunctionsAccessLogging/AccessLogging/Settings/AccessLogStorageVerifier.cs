using System;
using System.Globalization;
using System.Threading;

using Azure;
using Azure.Storage.Blobs;

namespace Function.AccessLogging.Settings
{
    // Startup check that the configured access log storage answers to the configured credentials.
    // It asks whether the container exists, which is a read only call : the container is not created here, the appender creates it at the first flush.
    // A container that does not exist yet is not a failure. A connection string that cannot be parsed, rejected credentials,
    // or an account that does not answer are : the feature stays off for the life of the host.
    public static class AccessLogStorageVerifier
    {
        // The check gets its own timeout, like every storage call of the writer.
        private const int StorageCallTimeoutSeconds = 5;

        private const string ConnectionStringInvalidReason = "the connection string is not valid ({0})";
        private const string StorageAnswerReason = "the storage account answered {0} {1}";
        private const string StorageTimeoutReason = "the storage account did not answer within {0} seconds";
        private const string FailureReason = "{0} : {1}";

        public static bool Verify(AccessLogSettings accessLogSettings, out string failureReason)
        {
            failureReason = null;
            BlobContainerClient containerClient = null;

            try
            {
                BlobServiceClient blobServiceClient = new BlobServiceClient(accessLogSettings.ConnectionString, new BlobClientOptions(BlobClientOptions.ServiceVersion.V2021_10_04));
                containerClient = blobServiceClient.GetBlobContainerClient(accessLogSettings.ContainerName);
            }
            catch (Exception exception)
            {
                // A parsing error can repeat the connection string, which carries the account key : only the type of the error is reported.
                failureReason = string.Format(CultureInfo.CurrentCulture, ConnectionStringInvalidReason, exception.GetBaseException().GetType().Name);

                return false;
            }

            try
            {
                using CancellationTokenSource timeoutCancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(StorageCallTimeoutSeconds));

                // A container that does not exist is not a failure : the appender creates it at the first flush.
                containerClient.ExistsAsync(timeoutCancellationTokenSource.Token).GetAwaiter().GetResult();
            }
            catch (RequestFailedException exception)
            {
                failureReason = string.Format(CultureInfo.CurrentCulture, StorageAnswerReason, exception.Status, exception.ErrorCode ?? string.Empty);
            }
            catch (OperationCanceledException)
            {
                failureReason = string.Format(CultureInfo.CurrentCulture, StorageTimeoutReason, StorageCallTimeoutSeconds);
            }
            catch (Exception exception)
            {
                failureReason = string.Format(CultureInfo.CurrentCulture, FailureReason, exception.GetType().Name, exception.Message);
            }

            if (failureReason == null)
            {
                return true;
            }

            return false;
        }
    }
}
