using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ARSoftware.Cfdi.DescargaMasiva.Interfaces;
using ARSoftware.Cfdi.DescargaMasiva.Models;

namespace ARSoftware.Cfdi.DescargaMasiva.Services
{
    public sealed class HttpSoapClient : IHttpSoapClient
    {
        private readonly HttpClient _httpClient;

        public HttpSoapClient(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public async Task<SoapRequestResult> SendRequestAsync(string url,
                                                              string soapAction,
                                                              AccessToken accessToken,
                                                              string requestContent,
                                                              CancellationToken cancellationToken)
        {
            // --- DEBUG: IMPRIMIENDO DATOS EN CONSOLA ---
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[DEBUG] Enviando a URL: {url}");
            Console.WriteLine($"[DEBUG] Action original recibida: {soapAction}");

            _httpClient.DefaultRequestHeaders.Clear();

            var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypeNames.Text.Xml));

            // Aseguramos las comillas
            string finalSoapAction = soapAction.Trim();
            if (!finalSoapAction.StartsWith("\""))
            {
                finalSoapAction = $"\"{finalSoapAction}\"";
            }

            Console.WriteLine($"[DEBUG] Action FINAL enviada: {finalSoapAction}");
            Console.ResetColor();
            // -------------------------------------------

            request.Headers.TryAddWithoutValidation("SOAPAction", finalSoapAction);

            if (accessToken.IsValid)
                request.Headers.Add("Authorization", accessToken.HttpAuthorizationHeader);

            request.Content = new StringContent(requestContent, Encoding.UTF8, MediaTypeNames.Text.Xml);

            HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
            return SoapRequestResult.CreateInstance(response.StatusCode, await response.Content.ReadAsStringAsync());
        }
    }
}