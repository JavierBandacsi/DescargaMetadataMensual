using System.Security.Cryptography.X509Certificates;
using ARSoftware.Cfdi.DescargaMasiva;
using ARSoftware.Cfdi.DescargaMasiva.Enumerations;
using ARSoftware.Cfdi.DescargaMasiva.Helpers;
using ARSoftware.Cfdi.DescargaMasiva.Interfaces;
using ARSoftware.Cfdi.DescargaMasiva.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Data.SqlClient;
using System.Data;
using ConsoleDemo;

// See https://aka.ms/new-console-template for more information
Console.WriteLine("Hello, World!");

IHost host = Host.CreateDefaultBuilder(args)
    .ConfigureServices(services => {
        // Registrar servicios de descarga masiva con el proveedor de servicios
        services.AddCfdiDescargaMasivaServices();
    })
    .Build();

//Datos de variables
ConexionBD connConfig = new ConexionBD("SELECT horasRango, rutaPFX, passwordPFX, rfcEmisor, rfcReceptor, rfcSolicitante, rutaZIP, rutaXML FROM dbo.configmenor");
DataTable dtConf = connConfig.GetConfig();

var rutaCertificadoPfx = dtConf.Rows[0]["rutaPFX"].ToString(); //Certificado PFX del cliente
var certificadoPassword = dtConf.Rows[0]["passwordPFX"].ToString(); //Contraseña del certificado colocada en openssl al ser creada
var rfcEmisor = dtConf.Rows[0]["rfcEmisor"].ToString(); //No es necesario ponerlo, buscamos los rfc del receptor
var rfcReceptores = new List<string> { dtConf.Rows[0]["rfcReceptor"].ToString() }; //Colocar RFC del cliente
var rfcSolicitante = dtConf.Rows[0]["rfcSolicitante"].ToString(); //Colocar RFC del cliente
var rutaDescarga = dtConf.Rows[0]["rutaZIP"].ToString(); //Ruta de descarga de zip con los CFDIs
var rutaXMLConsultados = dtConf.Rows[0]["rutaXML"].ToString(); //Ruta donde se colocan los XML descomprimidos, que es la ruta de consulta del servicio web propio

CancellationTokenSource cancellationTokenSource = new();
CancellationToken cancellationToken = cancellationTokenSource.Token;

await host.StartAsync(cancellationToken);

var logger = host.Services.GetRequiredService<ILogger<Program>>();

byte[] certificadoPfx = await File.ReadAllBytesAsync(rutaCertificadoPfx, cancellationToken);

logger.LogInformation("Creando el certificado SAT con el certificado PFX y contrasena.");
X509Certificate2 certificadoSat = X509Certificate2Helper.GetCertificate(certificadoPfx, certificadoPassword);

// Peticion De Autenticacion
logger.LogInformation("Buscando el servicio de autenticacion en el contenedor de servicios (Dependency Injection).");
var autenticacionService = host.Services.GetRequiredService<IAutenticacionService>();

logger.LogInformation("Creando solicitud de autenticacion.");
var autenticacionRequest = AutenticacionRequest.CreateInstance();

logger.LogInformation("Enviando solicitud de autenticacion.");
AutenticacionResult autenticacionResult =
    await autenticacionService.SendSoapRequestAsync(autenticacionRequest, certificadoSat, cancellationToken);

if (!autenticacionResult.AccessToken.IsValid) {
    logger.LogError("La solicitud de autenticacion no fue exitosa. FaultCode:{0} FaultString:{1}",
        autenticacionResult.FaultCode,
        autenticacionResult.FaultString);
    throw new Exception();
}

logger.LogInformation("La solicitud de autenticacion fue exitosa. AccessToken:{0}", autenticacionResult.AccessToken.DecodedValue);

// Paremetros para buscar ID del paquete ya buscado pero no terminado
Console.WriteLine("Ingresa ID del paquete a buscar:");
string idPaquete = Console.ReadLine();

// Verificacion
logger.LogInformation("Buscando el servicio de verificacion en el contenedor de servicios (Dependency Injection).");
var verificaSolicitudService = host.Services.GetRequiredService<IVerificacionService>();

logger.LogInformation("Creando solicitud de verificacion.");
var verificacionRequest = VerificacionRequest.CreateInstance(idPaquete, rfcSolicitante, autenticacionResult.AccessToken);

logger.LogInformation("Enviando solicitud de verificacion.");
VerificacionResult verificacionResult = await verificaSolicitudService.SendSoapRequestAsync(verificacionRequest,
    certificadoSat,
    cancellationToken);

//Actualizar información del log
ConexionBD conexion = new("SELECT id FROM logConsultasSAT WHERE idPaquete = '" + idPaquete + "'");
int id = conexion.GetIdPaqueteBD();
conexion.ActualizarLogConsultas(id, int.Parse(verificacionResult.DownloadRequestStatusNumber), int.Parse(verificacionResult.NumberOfCfdis));

if (verificacionResult.DownloadRequestStatusNumber != EstadoSolicitud.Terminada.Value.ToString()) {
    logger.LogError(
        "La solicitud de verificacion no fue exitosa. DownloadRequestStatusNumber:{0} RequestStatusCode:{1} RequestStatusMessage:{2}",
        verificacionResult.DownloadRequestStatusNumber,
        verificacionResult.RequestStatusCode,
        verificacionResult.RequestStatusMessage);

    if (verificacionResult.DownloadRequestStatusNumber == EstadoSolicitud.Aceptada.Value.ToString())
        logger.LogInformation(
            "Es estado de la solicitud es Aceptada. Mandar otra solicitud de verificaion mas tarde para que el servicio web pueda procesar la solicitud.");
    else if (verificacionResult.DownloadRequestStatusNumber == EstadoSolicitud.EnProceso.Value.ToString())
        logger.LogInformation(
            "Es estado de la solicitud es En Proceso. Mandar otra solicitud de verificaion mas tarde para que el servicio web pueda procesar la solicitud.");

    throw new Exception();
}

logger.LogInformation("La solicitud de verificacion fue exitosa.");
foreach (string idsPaquete in verificacionResult.PackageIds)
    logger.LogInformation("PackageId:{0}", idsPaquete);

// Descarga
logger.LogInformation("Buscando el servicio de verificacion en el contenedor de servicios (Dependency Injection).");
var descargarSolicitudService = host.Services.GetRequiredService<IDescargaService>();

int numeroDeCfdis = 0;
foreach (string? idsPaquete in verificacionResult.PackageIds) {
    logger.LogInformation("Creando solicitud de descarga.");
    var descargaRequest = DescargaRequest.CreateInstace(idsPaquete, rfcSolicitante, autenticacionResult.AccessToken);

    logger.LogInformation("Enviando solicitud de descarga.");
    DescargaResult descargaResult = await descargarSolicitudService.SendSoapRequestAsync(descargaRequest,
        certificadoSat,
        cancellationToken);



    string fileName = Path.Combine(rutaDescarga, $"{idsPaquete}.zip");
    byte[] paqueteContenido = Convert.FromBase64String(descargaResult.Package);

    logger.LogInformation("Guardando paquete descargado en un archivo .zip en la ruta de descarga.");
    using (FileStream fileStream = File.Create(fileName, paqueteContenido.Length)) {
        await fileStream.WriteAsync(paqueteContenido, 0, paqueteContenido.Length, cancellationToken);
    }

    DescompressFiles extractor = new DescompressFiles(rutaDescarga + "\\" + idsPaquete + ".zip", rutaXMLConsultados);
    numeroDeCfdis = extractor.ExtraerXMLFromZip();
}

await host.StopAsync(cancellationToken);

logger.LogInformation("Proceso terminado.");