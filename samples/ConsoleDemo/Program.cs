using System.Security.Cryptography.X509Certificates;
using ARSoftware.Cfdi.DescargaMasiva;
using ARSoftware.Cfdi.DescargaMasiva.Enumerations;
using ARSoftware.Cfdi.DescargaMasiva.Helpers;
using ARSoftware.Cfdi.DescargaMasiva.Interfaces;
using ARSoftware.Cfdi.DescargaMasiva.Models;
using ConsoleDemo;
using System.Data.SqlClient;
using System.Data;
using System.IO.Compression;

// Configuración del Host y Servicios
IHost host = Host.CreateDefaultBuilder(args)
    .ConfigureServices(services =>
    {
        services.AddCfdiDescargaMasivaServices();
    })
    .Build();

// --- 1. LECTURA DE CONFIGURACIÓN ---
ConexionBD connConfig = new ConexionBD("SELECT horasRango, rutaPFX, passwordPFX, rfcEmisor, rfcReceptor, rfcSolicitante, rutaZIP, rutaXML FROM dbo.configmenor");
DataTable dtConf = connConfig.GetConfig();
var rutaCertificadoPfx = dtConf.Rows[0]["rutaPFX"].ToString();
var certificadoPassword = dtConf.Rows[0]["passwordPFX"].ToString();
var rfcEmisor = dtConf.Rows[0]["rfcEmisor"].ToString();
var rfcReceptores = new List<string> { dtConf.Rows[0]["rfcReceptor"].ToString() };
var rfcSolicitante = dtConf.Rows[0]["rfcSolicitante"].ToString();
var rutaDescarga = dtConf.Rows[0]["rutaZIP"].ToString();
var rutaXMLConsultados = dtConf.Rows[0]["rutaXML"].ToString();
CancellationTokenSource cancellationTokenSource = new();
CancellationToken cancellationToken = cancellationTokenSource.Token;
await host.StartAsync(cancellationToken);
var logger = host.Services.GetRequiredService<ILogger<Program>>();
logger.LogInformation(">>> INICIANDO PROCESO AUTOMÁTICO (METADATA CONTEO) <<<");

// --- 2. AUTENTICACIÓN ---
byte[] certificadoPfx = await File.ReadAllBytesAsync(rutaCertificadoPfx, cancellationToken);
X509Certificate2 certificadoSat = X509Certificate2Helper.GetCertificate(certificadoPfx, certificadoPassword);
var autenticacionService = host.Services.GetRequiredService<IAutenticacionService>();
var autenticacionRequest = AutenticacionRequest.CreateInstance();
AutenticacionResult autenticacionResult = await autenticacionService.SendSoapRequestAsync(autenticacionRequest, certificadoSat, cancellationToken);
if (!autenticacionResult.AccessToken.IsValid)
{
    logger.LogError($"Fallo Autenticación. {autenticacionResult.FaultString}");
    throw new Exception("Error al autenticar con el SAT");
}
logger.LogInformation("Autenticación Exitosa.");

// --- 3. CÁLCULO DE FECHAS ---
DateTime fechaActual = DateTime.Now;
DateTime fechaInicio;
DateTime fechaFin = fechaActual;

if (fechaActual.Day <= 3)
{
    fechaInicio = fechaActual.AddDays(-3);
    logger.LogInformation("Modo: Inicio de Mes (Recuperando cierre del mes anterior)");
}
else
{
    fechaInicio = new DateTime(fechaActual.Year, fechaActual.Month, 1, 0, 0, 0);
    logger.LogInformation("Modo: Mes en curso (Descarga acumulada del mes actual)");
}
logger.LogInformation($"Consultando Metadata del rango: {fechaInicio} a {fechaFin}");

// --- 4. SOLICITUD DE DESCARGA ---
var solicitudService = host.Services.GetRequiredService<ISolicitudService>();
var solicitudPorRangoFecha = SolicitudRequest.CreateInstance(
    fechaInicio, fechaFin, TipoSolicitud.Metadata, rfcEmisor, rfcReceptores, rfcSolicitante, autenticacionResult.AccessToken);
SolicitudResult solicitudResult = await solicitudService.SendSoapRequestAsync(solicitudPorRangoFecha, certificadoSat, cancellationToken);
if (string.IsNullOrEmpty(solicitudResult.RequestId))
{
    logger.LogError($"La solicitud falló. Status:{solicitudResult.RequestStatusCode} Message:{solicitudResult.RequestStatusMessage}");
    throw new Exception("No se obtuvo un RequestId del SAT.");
}
logger.LogInformation($"Solicitud enviada. ID: {solicitudResult.RequestId}");

// --- 5. VERIFICACIÓN ---
var verificaSolicitudService = host.Services.GetRequiredService<IVerificacionService>();
VerificacionResult verificacionResult = null;
bool descargaLista = false;
do
{
    logger.LogInformation("Verificando estado de la solicitud...");
    var verificacionRequest = VerificacionRequest.CreateInstance(solicitudResult.RequestId, rfcSolicitante, autenticacionResult.AccessToken);
    verificacionResult = await verificaSolicitudService.SendSoapRequestAsync(verificacionRequest, certificadoSat, cancellationToken);
    string estado = verificacionResult.DownloadRequestStatusNumber;
    if (estado == EstadoSolicitud.Terminada.Value.ToString())
    {
        descargaLista = true;
        break;
    }
    if (estado == EstadoSolicitud.Rechazada.Value.ToString() || estado == EstadoSolicitud.Error.Value.ToString())
    {
        logger.LogError($"Solicitud rechazada o con error. Estado: {estado}");
        break;
    }
    logger.LogInformation($"El SAT sigue procesando (Estado: {estado}). Esperando 60 segundos...");
    await Task.Delay(60000);
} while (true);

// --- 6. DESCARGA, EXTRACCIÓN Y CONTEO ---
int contadorTotalTxt = 0;
int contadorInsertadosBD = 0;

if (descargaLista && verificacionResult.PackageIds != null)
{
    var descargarSolicitudService = host.Services.GetRequiredService<IDescargaService>();
    ConexionBD connBD = new ConexionBD();

    foreach (string idPaquete in verificacionResult.PackageIds)
    {
        logger.LogInformation($"Descargando paquete METADATA: {idPaquete}");
        var descargaRequest = DescargaRequest.CreateInstace(idPaquete, rfcSolicitante, autenticacionResult.AccessToken);
        DescargaResult descargaResult = await descargarSolicitudService.SendSoapRequestAsync(descargaRequest, certificadoSat, cancellationToken);

        string zipPath = Path.Combine(rutaDescarga, $"{idPaquete}.zip");
        File.WriteAllBytes(zipPath, Convert.FromBase64String(descargaResult.Package));

        try
        {
            ZipFile.ExtractToDirectory(zipPath, rutaXMLConsultados, true);

            // --- CORRECCIÓN DE NOMBRE DE ARCHIVO ---
            // El idPaquete ya trae el "_01", así que solo agregamos ".txt"
            string nombreArchivoEsperado = $"{idPaquete}.txt";
            string rutaArchivoMeta = Path.Combine(rutaXMLConsultados, nombreArchivoEsperado);

            // Verificación de seguridad: A veces el SAT manda el archivo SIN extensión .txt
            // Si no existe con .txt, buscamos sin extensión.
            if (!File.Exists(rutaArchivoMeta))
            {
                string rutaSinExt = Path.Combine(rutaXMLConsultados, idPaquete);
                if (File.Exists(rutaSinExt))
                {
                    // Si existe sin extensión, le agregamos .txt para poder leerlo bien o lo usamos directo
                    rutaArchivoMeta = rutaSinExt;
                    nombreArchivoEsperado = idPaquete;
                }
            }

            if (File.Exists(rutaArchivoMeta))
            {
                logger.LogInformation($"Procesando y contando: {nombreArchivoEsperado}");
                string[] lineas = File.ReadAllLines(rutaArchivoMeta);

                for (int i = 1; i < lineas.Length; i++)
                {
                    string linea = lineas[i];
                    if (string.IsNullOrWhiteSpace(linea)) continue;

                    string[] datos = linea.Split('~');
                    if (datos.Length >= 10)
                    {
                        contadorTotalTxt++;

                        string uuid = datos[0];
                        string rfcEmisorMeta = datos[1];
                        string nombreEmisorMeta = datos[2];
                        string rfcReceptorMeta = datos[3];
                        string nombreReceptorMeta = datos[4];

                        DateTime fechaEmision;
                        if (!DateTime.TryParse(datos[6], out fechaEmision)) fechaEmision = DateTime.MinValue;

                        decimal monto;
                        if (!decimal.TryParse(datos[8], out monto)) monto = 0;

                        string efecto = datos[9];
                        string estatus = datos[10];

                        int resultadoInsert = connBD.InsertarFacturaMetadata(
                            uuid, rfcEmisorMeta, nombreEmisorMeta, rfcReceptorMeta, nombreReceptorMeta,
                            fechaEmision, monto, efecto, estatus
                        );

                        if (resultadoInsert > 0)
                        {
                            contadorInsertadosBD++;
                        }
                    }
                }
                logger.LogInformation($"Resultados Paquete: TXT={contadorTotalTxt}, Nuevos Insertados={contadorInsertadosBD}");
            }
            else
            {
                // Listamos qué archivos SÍ hay en la carpeta para depurar si falla
                string[] archivosEncontrados = Directory.GetFiles(rutaXMLConsultados);
                logger.LogWarning($"No se encontró: {nombreArchivoEsperado}. Archivos en carpeta: {string.Join(", ", archivosEncontrados)}");
            }
        }
        catch (Exception ex)
        {
            logger.LogError($"Error al procesar el paquete {idPaquete}: {ex.Message}");
        }
    }
}
else
{
    logger.LogWarning("No se generaron paquetes.");
}

// --- 7. REGISTRO EN LOG CON CONTADORES ---
ConexionBD conexion = new ConexionBD();
conexion.InsertarLogConsultas(
    fechaFin,
    fechaInicio,
    rfcSolicitante,
    contadorTotalTxt,      // Columna 'numeroDeCfdis' (Total del TXT)
    solicitudResult.RequestId,
    int.Parse(verificacionResult.DownloadRequestStatusNumber),
    contadorInsertadosBD,  // Columna 'cfdisInsertados' (Realmente insertados)
    "Meta"
);

await host.StopAsync(cancellationToken);
logger.LogInformation(">>> PROCESO TERMINADO <<<");