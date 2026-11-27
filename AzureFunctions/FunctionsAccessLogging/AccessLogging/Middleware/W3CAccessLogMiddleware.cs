using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

using Function.AccessLogging.Settings;
using Function.AccessLogging.Writers;

using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.Logging;

namespace Function.AccessLogging.Middleware
{
    public class W3CAccessLogMiddleware : IFunctionsWorkerMiddleware
    {
        private readonly AccessLogBlobWriter accessLogBlobWriter;
        private readonly AccessLogSettings accessLogSettings;
        private readonly ILogger<W3CAccessLogMiddleware> logger;

        public W3CAccessLogMiddleware(AccessLogBlobWriter accessLogBlobWriter, AccessLogSettings accessLogSettings, ILogger<W3CAccessLogMiddleware> logger)
        {
            this.accessLogBlobWriter = accessLogBlobWriter;
            this.accessLogSettings = accessLogSettings;
            this.logger = logger;
        }

        public virtual async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
        {
            HttpRequestData request = await context.GetHttpRequestDataAsync().ConfigureAwait(false);
            if (request == null)
            {
                await next(context).ConfigureAwait(false);

                return;
            }

            DateTime startedUtc = DateTime.UtcNow;
            Stopwatch stopwatch = Stopwatch.StartNew();
            bool failed = false;

            HttpContext httpContext = this.ResolveHttpContext(context);
            Stream originalResponseBody = null;
            ResponseBodyCountingStream responseBodyCounter = null;

            if (httpContext != null)
            {
                originalResponseBody = httpContext.Response.Body;
                responseBodyCounter = new ResponseBodyCountingStream(originalResponseBody);
                httpContext.Response.Body = responseBodyCounter;
            }

            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                if (httpContext != null)
                {
                    httpContext.Response.Body = originalResponseBody;
                }

                stopwatch.Stop();
                this.QueueRecord(context, request, startedUtc, stopwatch.ElapsedMilliseconds, failed, responseBodyCounter?.BytesWritten);
            }
        }

        private void QueueRecord(FunctionContext context, HttpRequestData request, DateTime startedUtc, long timeTakenMilliseconds, bool failed, long? responseBodyBytes)
        {
            try
            {
                HttpResponseData response = context.GetHttpResponseData();
                int? statusCode = null;

                if (failed == true)
                {
                    statusCode = 500;
                }
                else if (response != null)
                {
                    statusCode = (int)response.StatusCode;
                }

                string userAgent = W3CAccessLogLineBuilder.ResolveHeaderValue(request, W3CAccessLogLineBuilder.HeaderUserAgent);
                string referer = W3CAccessLogLineBuilder.ResolveHeaderValue(request, W3CAccessLogLineBuilder.HeaderReferer);
                string samayasId = W3CAccessLogLineBuilder.ResolveSamayasId(request);
                string requestBodyBytes = W3CAccessLogLineBuilder.ResolveRequestBodyBytes(request);
                string clientIP = W3CAccessLogLineBuilder.ResolveClientIP(request, W3CAccessLogLineBuilder.ResolveRemoteAddress(context));
                string uriQuery = W3CAccessLogLineBuilder.ExcludeQueryParameters(W3CAccessLogLineBuilder.ResolveUriQuery(request), this.accessLogSettings.ExcludedParameters);
                string record = W3CAccessLogLineBuilder.BuildRecord(startedUtc, request.Method, request.Url.AbsolutePath, statusCode, timeTakenMilliseconds, userAgent, requestBodyBytes, responseBodyBytes, clientIP, uriQuery, samayasId, referer);

                this.accessLogBlobWriter.TryEnqueue(startedUtc, record);
            }
            catch (Exception exception)
            {
                this.logger.LogError(exception, "Failed to queue the W3C access log record for invocation {InvocationId}.", context.InvocationId);
            }
        }

        private HttpContext ResolveHttpContext(FunctionContext context)
        {
            try
            {
                return context.GetHttpContext();
            }
            catch (InvalidOperationException)
            {
                // Without ASP.NET Core integration the HTTP context feature is absent : there is no response body to count.
                return null;
            }
        }
    }
}
