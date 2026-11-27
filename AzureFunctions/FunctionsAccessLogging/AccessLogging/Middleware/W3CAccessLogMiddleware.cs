using System;
using System.Diagnostics;
using System.Net;
using System.Threading.Tasks;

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
        private readonly ILogger<W3CAccessLogMiddleware> logger;

        public W3CAccessLogMiddleware(AccessLogBlobWriter accessLogBlobWriter, ILogger<W3CAccessLogMiddleware> logger)
        {
            this.accessLogBlobWriter = accessLogBlobWriter;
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
                stopwatch.Stop();
                this.QueueRecord(context, request, startedUtc, stopwatch.ElapsedMilliseconds, failed);
            }
        }
    
        private void QueueRecord(FunctionContext context, HttpRequestData request, DateTime startedUtc, long timeTakenMilliseconds, bool failed)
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
                string clientIP = W3CAccessLogLineBuilder.ResolveClientIP(request, this.ResolveRemoteAddress(context));
                string uriQuery = W3CAccessLogLineBuilder.ResolveUriQuery(request);
                string record = W3CAccessLogLineBuilder.BuildRecord(startedUtc, request.Method, request.Url.AbsolutePath, statusCode, timeTakenMilliseconds, userAgent, requestBodyBytes, clientIP, uriQuery, samayasId, referer);

                this.accessLogBlobWriter.TryEnqueue(startedUtc, record);
            }
            catch (Exception exception)
            {
                this.logger.LogError(exception, "Failed to queue the W3C access log record for invocation {InvocationId}.", context.InvocationId);
            }
        }

        private IPAddress ResolveRemoteAddress(FunctionContext context)
        {
            try
            {
                HttpContext httpContext = context.GetHttpContext();

                return httpContext?.Connection.RemoteIpAddress;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
   }
}
