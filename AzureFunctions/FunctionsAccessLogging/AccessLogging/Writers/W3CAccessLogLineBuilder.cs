using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;

using Microsoft.Azure.Functions.Worker.Http;

namespace Function.AccessLogging.Writers
{
    public static class W3CAccessLogLineBuilder
    {
        public const string FieldsDirective = "#Fields: date time cs-method cs-uri-stem sc-status time-taken cs(User-Agent) request-body-bytes originalIP cs-uri-query samayasID cs(Referer)";
        public const string BlobHeader = "#Version: 1.0\n" + FieldsDirective;
        public const string CookieSamayasId = "samayasID";
        public const string HeaderUserAgent = "User-Agent";
        public const string HeaderReferer = "Referer";
        public const string HeaderContentLength = "Content-Length";
        public const string HeaderXForwardedFor = "X-Forwarded-For";
        public const string StatusFailed = "500";
        public const string EmptyFieldValue = "-";
        public static string BuildRecord(DateTime timestampUtc, string method, string uriStem, int? statusCode, long timeTakenMilliseconds, string userAgent, string requestBodyBytes, string clientIP, string uriQuery, string samayasId, string referer)
        {
            string statusValue = statusCode.HasValue ? statusCode.Value.ToString(CultureInfo.InvariantCulture) : W3CAccessLogLineBuilder.EmptyFieldValue;

            string dataLine = timestampUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " +
                timestampUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(method) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(uriStem) + " " +
                statusValue + " " +
                timeTakenMilliseconds.ToString(CultureInfo.InvariantCulture) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(userAgent) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(requestBodyBytes) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(clientIP) + " " +
                W3CAccessLogLineBuilder.FormatFieldValue(uriQuery) + " " +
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
    }
}
