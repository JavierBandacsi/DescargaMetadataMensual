using System;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using ARSoftware.Cfdi.DescargaMasiva.Constants;
using ARSoftware.Cfdi.DescargaMasiva.Exceptions;
using ARSoftware.Cfdi.DescargaMasiva.Helpers;
using ARSoftware.Cfdi.DescargaMasiva.Interfaces;
using ARSoftware.Cfdi.DescargaMasiva.Models;

namespace ARSoftware.Cfdi.DescargaMasiva.Services
{
    public sealed class SolicitudService : ISolicitudService
    {
        private readonly IHttpSoapClient _httpSoapClient;

        // Configuración para RECIBIDOS
        private const string SatNamespaceUrl = "http://DescargaMasivaTerceros.sat.gob.mx";
        private const string SoapActionUrl = "http://DescargaMasivaTerceros.sat.gob.mx/ISolicitaDescargaService/SolicitaDescargaRecibidos";
        private const string ServiceEndpointUrl = "https://cfdidescargamasivasolicitud.clouda.sat.gob.mx/SolicitaDescargaService.svc";

        public SolicitudService(IHttpSoapClient httpSoapClient)
        {
            _httpSoapClient = httpSoapClient;
        }

        public string GenerateSoapRequestEnvelopeXmlContent(SolicitudRequest solicitudRequest, X509Certificate2 certificate)
        {
            var xmlDocument = new XmlDocument();

            // 1. Envelope
            XmlElement envelopElement = xmlDocument.CreateElement(CfdiDescargaMasivaNamespaces.S11Prefix, "Envelope", CfdiDescargaMasivaNamespaces.S11NamespaceUrl);
            envelopElement.SetAttribute($"xmlns:{CfdiDescargaMasivaNamespaces.S11Prefix}", CfdiDescargaMasivaNamespaces.S11NamespaceUrl);
            envelopElement.SetAttribute($"xmlns:{CfdiDescargaMasivaNamespaces.DesPrefix}", SatNamespaceUrl);
            envelopElement.SetAttribute($"xmlns:{CfdiDescargaMasivaNamespaces.DsPrefix}", CfdiDescargaMasivaNamespaces.DsNamespaceUrl);
            xmlDocument.AppendChild(envelopElement);

            XmlElement headerElement = xmlDocument.CreateElement(CfdiDescargaMasivaNamespaces.S11Prefix, "Header", CfdiDescargaMasivaNamespaces.S11NamespaceUrl);
            envelopElement.AppendChild(headerElement);

            XmlElement bodyElement = xmlDocument.CreateElement(CfdiDescargaMasivaNamespaces.S11Prefix, "Body", CfdiDescargaMasivaNamespaces.S11NamespaceUrl);
            envelopElement.AppendChild(bodyElement);

            // 2. Elemento Raíz (Recibidos)
            XmlElement solicitaDescargaElement = xmlDocument.CreateElement(CfdiDescargaMasivaNamespaces.DesPrefix, "SolicitaDescargaRecibidos", SatNamespaceUrl);
            bodyElement.AppendChild(solicitaDescargaElement);

            XmlElement solicitudElement = xmlDocument.CreateElement(CfdiDescargaMasivaNamespaces.DesPrefix, "solicitud", SatNamespaceUrl);

            // -------------------------------------------------------------------------
            // 3. ATRIBUTOS ORDENADOS ALFABÉTICAMENTE (A-Z) - REQUERIDO POR EL SAT
            // -------------------------------------------------------------------------

            // [C] Complemento
            if (solicitudRequest.HasComplement)
                solicitudElement.SetAttribute("Complemento", solicitudRequest.Complement);

            // [E] EstadoComprobante 
            // CORRECCIÓN: Usamos "Vigente" textualmente.
            solicitudElement.SetAttribute("EstadoComprobante", "Cancelado");

            // [F] FechaFinal
            if (!solicitudRequest.HasUuid)
                solicitudElement.SetAttribute("FechaFinal", solicitudRequest.EndDate.ToSoapEndDateString());

            // [F] FechaInicial
            if (!solicitudRequest.HasUuid)
                solicitudElement.SetAttribute("FechaInicial", solicitudRequest.StartDate.ToSoapStartDateString());

            // [F] Folio
            if (solicitudRequest.HasUuid)
                solicitudElement.SetAttribute("Folio", solicitudRequest.Uuid);

            // [R] RfcACuentaTerceros
            if (solicitudRequest.HasThirdPartyRfc)
                solicitudElement.SetAttribute("RfcACuentaTerceros", solicitudRequest.ThirdPartyRfc);

            // [R] RfcReceptor (TÚ eres el receptor)
            if (!solicitudRequest.HasUuid)
                solicitudElement.SetAttribute("RfcReceptor", solicitudRequest.RequestingRfc);

            // [R] RfcSolicitante
            solicitudElement.SetAttribute("RfcSolicitante", solicitudRequest.RequestingRfc);

            // [T] TipoComprobante
            if (solicitudRequest.HasDocumentType)
                solicitudElement.SetAttribute("TipoComprobante", solicitudRequest.DocumentType.Value);

            // [T] TipoSolicitud
            solicitudElement.SetAttribute("TipoSolicitud", solicitudRequest.RequestType.Name);

            // -------------------------------------------------------------------------

            // 4. Firmado
            XmlElement signatureElement = SignedXmlHelper.SignRequest(solicitudElement, certificate);
            solicitudElement.AppendChild(signatureElement);
            solicitaDescargaElement.AppendChild(solicitudElement);

            // DEBUG PARA VERIFICAR
            string finalXml = xmlDocument.OuterXml;
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("\n[DEBUG XML VIGENTES]:");
            Console.WriteLine(finalXml);
            Console.WriteLine("--------------------------------------------------\n");
            Console.ResetColor();

            return finalXml;
        }

        public async Task<SoapRequestResult> SendSoapRequestAsync(string soapRequestContent, AccessToken accessToken, CancellationToken cancellationToken = default)
        {
            return await _httpSoapClient.SendRequestAsync(ServiceEndpointUrl, SoapActionUrl, accessToken, soapRequestContent, cancellationToken);
        }

        public async Task<SolicitudResult> SendSoapRequestAsync(SolicitudRequest solicitudRequest, X509Certificate2 certificate, CancellationToken cancellationToken = default)
        {
            string soapRequestContent = GenerateSoapRequestEnvelopeXmlContent(solicitudRequest, certificate);
            SoapRequestResult soapRequestResult = await _httpSoapClient.SendRequestAsync(ServiceEndpointUrl, SoapActionUrl, solicitudRequest.AccessToken, soapRequestContent, cancellationToken);
            return GetSoapResponseResult(soapRequestResult);
        }

        public SolicitudResult GetSoapResponseResult(SoapRequestResult soapRequestResult)
        {
            var xmlDocument = new XmlDocument();
            xmlDocument.LoadXml(soapRequestResult.ResponseContent);

            var elements = xmlDocument.GetElementsByTagName("SolicitaDescargaResult");
            if (elements.Count == 0)
                elements = xmlDocument.GetElementsByTagName("SolicitaDescargaRecibidosResult");

            if (elements.Count == 0)
                throw new InvalidResponseContentException("Element SolicitaDescargaResult is missing in response.", soapRequestResult.ResponseContent);

            XmlNode element = elements[0];
            if (element.Attributes is null)
                throw new InvalidResponseContentException("Attributes property of Element is null.", soapRequestResult.ResponseContent);

            string requestId = element.Attributes.GetNamedItem("IdSolicitud")?.Value ?? string.Empty;
            string requestStatusCode = element.Attributes.GetNamedItem("CodEstatus")?.Value ?? string.Empty;
            string requestStatusMessage = element.Attributes.GetNamedItem("Mensaje")?.Value ?? string.Empty;

            return SolicitudResult.CreateInstance(requestId, requestStatusCode, requestStatusMessage, soapRequestResult.HttpStatusCode, soapRequestResult.ResponseContent);
        }
    }
}