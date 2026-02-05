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

        // Configuración para SOLICITUD
        // Usamos .sat.gob.mx como indican los documentos oficiales y el servicio de Recibidos.
        private const string SatNamespaceUrl = "http://DescargaMasivaTerceros.sat.gob.mx";
        
        // Acciones SOAP
        private const string SoapActionUrlRecibidos = "http://DescargaMasivaTerceros.sat.gob.mx/ISolicitaDescargaService/SolicitaDescargaRecibidos";
        // Según documentación del WSDL para este servicio específico, la acción espejo a Recibidos es Emitidos.
        private const string SoapActionUrlEmitidos = "http://DescargaMasivaTerceros.sat.gob.mx/ISolicitaDescargaService/SolicitaDescargaEmitidos";
        
        private const string ServiceEndpointUrl = "https://cfdidescargamasivasolicitud.clouda.sat.gob.mx/SolicitaDescargaService.svc";

        public SolicitudService(IHttpSoapClient httpSoapClient)
        {
            _httpSoapClient = httpSoapClient;
        }

        public string GenerateSoapRequestEnvelopeXmlContent(SolicitudRequest solicitudRequest, X509Certificate2 certificate)
        {
            var xmlDocument = new XmlDocument();

            // Determinar si es Emitidos o Recibidos
            bool isEmitidos = false;
            // Si el Emisor (Sender) es el Solicitante (Requesting), entonces pedimos lo que YO emití.
            if (string.Equals(solicitudRequest.SenderRfc, solicitudRequest.RequestingRfc, StringComparison.OrdinalIgnoreCase))
            {
                isEmitidos = true;
            }

            // Nombre del elemento raíz en el Body
            string actionElementName = isEmitidos ? "SolicitaDescargaEmitidos" : "SolicitaDescargaRecibidos";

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

            // 2. Elemento Raíz (SolicitaDescargaEmitidos o Recibidos)
            XmlElement solicitaDescargaElement = xmlDocument.CreateElement(CfdiDescargaMasivaNamespaces.DesPrefix, actionElementName, SatNamespaceUrl);
            bodyElement.AppendChild(solicitaDescargaElement);

            XmlElement solicitudElement = xmlDocument.CreateElement(CfdiDescargaMasivaNamespaces.DesPrefix, "solicitud", SatNamespaceUrl);

            // -------------------------------------------------------------------------
            // 3. ATRIBUTOS ORDENADOS ALFABÉTICAMENTE (A-Z) - REQUERIDO POR EL SAT
            // -------------------------------------------------------------------------

            // [C] Complemento
            if (solicitudRequest.HasComplement)
                solicitudElement.SetAttribute("Complemento", solicitudRequest.Complement);

            // [E] EstadoComprobante 
            // Intentamos con "Cancelado" explícitamente como pide el usuario y la documentación estándar (no "0")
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

            // [R] RfcReceptor 
            if (!solicitudRequest.HasUuid) 
            {
               if (isEmitidos)
               {
                   // Para Emitidos, RfcEmisor se asume (somos nosotros).
                   // RfcReceptor opcional (si queremos filtrar a quién le emitimos).
                   // Normalmente vacío para traer todo.
                   var recipients = solicitudRequest.RecipientsRfcs;
                   if (recipients != null)
                   {
                        foreach(var r in recipients)
                        {
                            if (!string.IsNullOrEmpty(r))
                            {
                                solicitudElement.SetAttribute("RfcReceptor", r); 
                                break; 
                            }
                        }
                   }
                   
                    solicitudElement.SetAttribute("RfcEmisor", solicitudRequest.RequestingRfc);
               }
               else
               {
                   // Recibidos
                   solicitudElement.SetAttribute("RfcReceptor", solicitudRequest.RequestingRfc);
                   if (!string.Equals(solicitudRequest.SenderRfc, solicitudRequest.RequestingRfc, StringComparison.OrdinalIgnoreCase))
                   {
                        // Si se especificó un emisor concreto de quien recibimos
                        if(!string.IsNullOrEmpty(solicitudRequest.SenderRfc))
                             solicitudElement.SetAttribute("RfcEmisor", solicitudRequest.SenderRfc);
                   }
               }
            }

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
            Console.WriteLine($"\n[DEBUG XML {(isEmitidos ? "EMITIDOS" : "RECIBIDOS")}]:");
            Console.WriteLine(finalXml);
            Console.WriteLine("--------------------------------------------------\n");
            Console.ResetColor();

            return finalXml;
        }

        public async Task<SoapRequestResult> SendSoapRequestAsync(string soapRequestContent, string soapAction, AccessToken accessToken, CancellationToken cancellationToken = default)
        {
            return await _httpSoapClient.SendRequestAsync(ServiceEndpointUrl, soapAction, accessToken, soapRequestContent, cancellationToken);
        }
        
        // Mantener compatibilidad si se llama sin soapAction explícito (fallback a Recibidos por defecto o error)
        // Pero ISolicitudService ya fue actualizado para requerirlo?
        // No, ISolicitudService tiene una sobrecarga antigua? No, la cambié.
        // Espera, ISolicitudService tiene DOS métodos SendSoapRequestAsync.
        // 1. (string, string, token...) -> OK.
        // 2. (SolicitudRequest, certificate...) -> ESTE ES EL PRINCIPAL.

        public async Task<SolicitudResult> SendSoapRequestAsync(SolicitudRequest solicitudRequest, X509Certificate2 certificate, CancellationToken cancellationToken = default)
        {
            string soapRequestContent = GenerateSoapRequestEnvelopeXmlContent(solicitudRequest, certificate);
            
            // Determine Action
            bool isEmitidos = string.Equals(solicitudRequest.SenderRfc, solicitudRequest.RequestingRfc, StringComparison.OrdinalIgnoreCase);
            string soapAction = isEmitidos ? SoapActionUrlEmitidos : SoapActionUrlRecibidos;

            Console.WriteLine($"[DEBUG] Enviando Action: {soapAction}");

            SoapRequestResult soapRequestResult = await _httpSoapClient.SendRequestAsync(ServiceEndpointUrl, soapAction, solicitudRequest.AccessToken, soapRequestContent, cancellationToken);
            return GetSoapResponseResult(soapRequestResult);
        }

        public SolicitudResult GetSoapResponseResult(SoapRequestResult soapRequestResult)
        {
            var xmlDocument = new XmlDocument();
            xmlDocument.LoadXml(soapRequestResult.ResponseContent);

            var elements = xmlDocument.GetElementsByTagName("SolicitaDescargaResult"); // Possible response for SolicitaDescarga
            if (elements.Count == 0)
                elements = xmlDocument.GetElementsByTagName("SolicitaDescargaRecibidosResult");
            if (elements.Count == 0)
                elements = xmlDocument.GetElementsByTagName("SolicitaDescargaEmitidosResult"); // Check if this exists

            if (elements.Count == 0)
                throw new InvalidResponseContentException("Element SolicitaDescargaResult (or Emitidos/Recibidos variant) is missing in response.", soapRequestResult.ResponseContent);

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