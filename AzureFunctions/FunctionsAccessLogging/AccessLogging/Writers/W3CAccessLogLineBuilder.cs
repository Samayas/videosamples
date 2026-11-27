using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;

using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;

namespace Function.AccessLogging.Writers
{
    public static class W3CAccessLogLineBuilder
    {
        public const string FieldsDirective = "#Fields: date time cs-method cs-uri-stem sc-status time-taken cs(User-Agent) request-body-bytes response-body-bytes originalIP cs-uri-query samayasID cs(Referer)";
        public const string BlobHeader = "#Version: 1.0\n" + FieldsDirective;
        public const string CookieSamayasId = "samayasID";
        public const string HeaderUserAgent = "User-Agent";
        public const string HeaderReferer = "Referer";
        public const string HeaderContentLength = "Content-Length";
        public const string HeaderXForwardedFor = "X-Forwarded-For";
        public const string StatusFailed = "500";
        public const string EmptyFieldValue = "-";
        public static string BuildRecord(DateTime timestampUtc, string method, string uriStem, int? statusCode, long timeTakenMilliseconds, string userAgent, string requestBodyBytes, long? responseBodyBytes, string clientIP, string uriQuery, string samayasId, string referer)
        {
            string statusValue = statusCode.HasValue ? statusCode.Value.ToString(CultureInfo.InvariantCulture) : W3CAccessLogLineBuilder.EmptyFieldValue;
            string responseBodyBytesValue = responseBodyBytes.HasValue ? responseBodyBytes.Value.ToString(CultureInfo.InvariantCulture) : W3CAccessLogLineBuilder.EmptyFieldValue;

            string dataLine = timestampUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " +
                timestampUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(method) + " " +
                W3CAccessLogLineBuilder.FormatUriFieldValue(uriStem) + " " +
                statusValue + " " +
                timeTakenMilliseconds.ToString(CultureInfo.InvariantCulture) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(userAgent) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(requestBodyBytes) + " " +
                responseBodyBytesValue + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(clientIP) + " " +
                W3CAccessLogLineBuilder.FormatUriFieldValue(uriQuery) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(samayasId) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(referer);

            return dataLine;
        }

        public static string FormatFieldValue(string value)
        {
            if (string.IsNullOrEmpty(value) == true)
            {
                return W3CAccessLogLineBuilder.EmptyFieldValue;
            }

            return Uri.EscapeDataString(value).Replace("%2F", "/", StringComparison.Ordinal);
        }

        public static string ResolveHeaderValue(HttpRequestData request, string headerName)
        {
            if (request.Headers.TryGetValues(headerName, out IEnumerable<string> values) == true)
            {
                string joinedValue = string.Join(" ", values);
                if (string.IsNullOrEmpty(joinedValue) == false)
                {
                    return joinedValue;
                }
            }

            return W3CAccessLogLineBuilder.EmptyFieldValue;
        }

        public static IPAddress ResolveRemoteAddress(FunctionContext context)
        {
            try
            {
                return context.GetHttpContext()?.Connection.RemoteIpAddress;
            }
            catch (InvalidOperationException)
            {
                // Without ASP.NET Core integration the HTTP context feature is absent : there is no connection to read.
                return null;
            }
        }

        public static string ResolveClientIP(HttpRequestData request, IPAddress remoteAddress)
        {

            if (request.Headers.TryGetValues(W3CAccessLogLineBuilder.HeaderXForwardedFor, out IEnumerable<string> forwardedValues) == true)
            {
                string firstValue = forwardedValues.FirstOrDefault();
                string address = firstValue?.Split(',')[0].Trim();
                if (string.IsNullOrEmpty(address) == false)
                {
                    if (IPAddress.TryParse(address, out IPAddress forwardedAddress) == true)
                    {
                        return forwardedAddress.ToString();
                    }

                    if (IPEndPoint.TryParse(address, out IPEndPoint forwardedEndPoint) == true)
                    {
                        return forwardedEndPoint.Address.ToString();
                    }
                }
            }

            if (remoteAddress != null)
            {
                return remoteAddress.ToString();
            }

            return W3CAccessLogLineBuilder.EmptyFieldValue;
        }

        public static string ResolveRequestBodyBytes(HttpRequestData request)
        {
            if (request.Headers.TryGetValues(W3CAccessLogLineBuilder.HeaderContentLength, out IEnumerable<string> lengthValues) == false)
            {
                return W3CAccessLogLineBuilder.EmptyFieldValue;
            }

            string[] headerValues = lengthValues.Take(2).ToArray();
            if ((headerValues.Length == 1) && (long.TryParse(headerValues[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long length) == true))
            {
                return length.ToString(CultureInfo.InvariantCulture);
            }

            return W3CAccessLogLineBuilder.EmptyFieldValue;
        }

        public static string ResolveSamayasId(HttpRequestData request)
        {
            IHttpCookie samayasIdCookie = request.Cookies.FirstOrDefault(cookie => string.Equals(cookie.Name, W3CAccessLogLineBuilder.CookieSamayasId, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(samayasIdCookie?.Value) == true)
            {
                return W3CAccessLogLineBuilder.EmptyFieldValue;
            }

            return samayasIdCookie.Value;
        }

        public static string ResolveUriQuery(HttpRequestData request)
        {

            string query = request.Url.Query;
            if (query.StartsWith('?') == true)
            {
                query = query[1..];
            }

            return query;
        }

        public static string ExcludeQueryParameters(string uriQuery, IEnumerable<string> excludedParameters)
        {
            if ((uriQuery.Length == 0) || (excludedParameters.Any() == false))
            {
                return uriQuery;
            }

            IEnumerable<string> keptParameters = uriQuery.Split('&').Where(queryParameter => W3CAccessLogLineBuilder.IsExcludedQueryParameter(queryParameter, excludedParameters) == false);

            return string.Join("&", keptParameters);
        }

        private static string FormatUriFieldValue(string value)
        {
            if (string.IsNullOrEmpty(value) == true)
            {
                return W3CAccessLogLineBuilder.EmptyFieldValue;
            }

            // The URI fields are unescaped first : a caller that percent-encoded a path arrives already escaped, and re-escaping it would log %252F.
            return W3CAccessLogLineBuilder.FormatFieldValue(Uri.UnescapeDataString(value));
        }

        private static bool IsExcludedQueryParameter(string queryParameter, IEnumerable<string> excludedParameters)
        {
            string name = queryParameter.Split('=')[0];

            return excludedParameters.Contains(name, StringComparer.OrdinalIgnoreCase);
        }
    }
}
