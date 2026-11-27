using System;
using System.Net;
using System.Threading.Tasks;

using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;

namespace Function
{
    public class Func2
    {
        [Function("Func2")]
        public async Task<HttpResponseData> Run([HttpTrigger(AuthorizationLevel.Anonymous, "get")] HttpRequestData request)
        {
            await Task.Delay(Random.Shared.Next(0, 10001)).ConfigureAwait(false);

            HttpResponseData response = request.CreateResponse(HttpStatusCode.OK);
            await response.WriteStringAsync("done processing Func2").ConfigureAwait(false);

            return response;
        }
    }
}
