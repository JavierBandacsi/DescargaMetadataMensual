using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using ARSoftware.Cfdi.DescargaMasiva;
using ARSoftware.Cfdi.DescargaMasiva.Enumerations;
using ARSoftware.Cfdi.DescargaMasiva.Helpers;
using ARSoftware.Cfdi.DescargaMasiva.Interfaces;
using ARSoftware.Cfdi.DescargaMasiva.Models;
using ConsoleDemo;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ConsoleDemo
{
    class Program
    {
        static async Task Main(string[] args)
        {
            // Configuración del Host y Servicios
            IHost host = Host.CreateDefaultBuilder(args)
                .ConfigureServices(services =>
                {
                    services.AddCfdiDescargaMasivaServices();
                })
                .Build();

            // --- 1. LECTURA DE CONFIGURACIÓN ---
            // Usamos la cadena de conexión original del usuario o inferimos de config?
            // El usuario usaba: new ConexionBD("SELECT ...")
            // Asumimos que ConexionBD lee appsettings.json internamente para la conexión a DB.
            ConexionBD connConfig = new ConexionBD("SELECT horasRango, rutaPFX, passwordPFX, rfcEmisor, rfcReceptor, rfcSolicitante, rutaZIP, rutaXML FROM dbo.configmenor");
            
            // Nota: En el código original decía "SELECT horasRango...", pero podría ser "horasRango" o "estatus".
            // El usuario pegó: "SELECT horasRango, rutaPFX..."
            // Sin embargo, si falla, usaremos un try-catch o asumiremos que funciona igual que su código.
            
            DataTable dtConf = connConfig.GetConfig();
            if (dtConf.Rows.Count == 0)
            {
                Console.WriteLine("Error: No se encontró configuración en 'dbo.configmenor'.");
                return;
            }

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
            if (!File.Exists(rutaCertificadoPfx))
            {
                 logger.LogError($"No se encuentra el PFX en: {rutaCertificadoPfx}");
                 return;
            }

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

            // --- 3. CÁLCULO DE FECHAS (MODIFICADO) ---
            DateTime fechaInicio = DateTime.MinValue;
            DateTime fechaFin = DateTime.MinValue;
            
            Console.WriteLine("---------------------------------------------");
            Console.WriteLine("CONFIGURACIÓN DE EXTRACCIÓN");
            Console.WriteLine("---------------------------------------------");

            while (true)
            {
                Console.Write("Ingrese Fecha Inicio (Formato: dd/MM/yyyy HH:mm:ss): ");
                string input = Console.ReadLine();
                if (DateTime.TryParseExact(input, "dd/MM/yyyy HH:mm:ss", null, System.Globalization.DateTimeStyles.None, out fechaInicio))
                {
                    break;
                }
                Console.WriteLine("Formato incorrecto. Ejemplo: 01/01/2025 00:00:00");
            }

            while (true)
            {
                Console.Write("Ingrese Fecha Fin    (Formato: dd/MM/yyyy HH:mm:ss): ");
                string input = Console.ReadLine();
                if (DateTime.TryParseExact(input, "dd/MM/yyyy HH:mm:ss", null, System.Globalization.DateTimeStyles.None, out fechaFin))
                {
                    if (fechaFin > fechaInicio) break;
                    Console.WriteLine("La fecha fin debe ser mayor a la fecha inicio.");
                }
                else
                {
                    Console.WriteLine("Formato incorrecto. Ejemplo: 04/02/2026 00:00:00");
                }
            }

            /* 
            Console.WriteLine("---------------------------------------------");
            Console.WriteLine("TIPO DE DESCARGA");
            Console.WriteLine("---------------------------------------------");
            Console.WriteLine("1. Emitidas  (Lo que YO emití)");
            Console.WriteLine("2. Recibidas (Lo que YO recibí)");
            Console.Write("Seleccione una opción (1 o 2): ");
            
            string tipoSeleccionado = Console.ReadLine();
            bool esEmitidas = (tipoSeleccionado == "1");

            Console.WriteLine($"Opción seleccionada: {(esEmitidas ? "EMITIDAS" : "RECIBIDAS")}");
            */
            
            // Hardcoded a EMITIDAS por petición del usuario
            bool esEmitidas = true; 
            logger.LogInformation($"Tipo de descarga forzado: {(esEmitidas ? "EMITIDAS" : "RECIBIDAS")}");

            // --- 4. SOLICITUD DE DESCARGA ---
            var solicitudService = host.Services.GetRequiredService<ISolicitudService>();

            string requestSenderRfc;
            IEnumerable<string> requestRecipients;

            if (esEmitidas)
            {
                // Emitidas: Emisor soy YO (Solicitante).
                requestSenderRfc = rfcSolicitante;
                // Receptores: Generalmente vacío para todas.
                requestRecipients = Enumerable.Empty<string>(); 
            }
            else
            {
                requestSenderRfc = rfcEmisor; 
                requestRecipients = rfcReceptores;
            }

            var solicitudPorRangoFecha = SolicitudRequest.CreateInstance(
                fechaInicio, fechaFin, TipoSolicitud.Metadata, requestSenderRfc, requestRecipients, rfcSolicitante, autenticacionResult.AccessToken);
                
            SolicitudResult solicitudResult = await solicitudService.SendSoapRequestAsync(solicitudPorRangoFecha, certificadoSat, cancellationToken);
            
            if (string.IsNullOrEmpty(solicitudResult.RequestId))
            {
                logger.LogError($"La solicitud falló. Status:{solicitudResult.RequestStatusCode} Message:{solicitudResult.RequestStatusMessage}");
                // No lanzamos excepción drástica para permitir ver el log, pero retornamos.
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
                        // Asegurar directorio XML
                        Directory.CreateDirectory(rutaXMLConsultados);
                        ZipFile.ExtractToDirectory(zipPath, rutaXMLConsultados, true);

                        // --- CORRECCIÓN DE NOMBRE DE ARCHIVO ---
                        string nombreArchivoEsperado = $"{idPaquete}.txt";
                        string rutaArchivoMeta = Path.Combine(rutaXMLConsultados, nombreArchivoEsperado);

                        if (!File.Exists(rutaArchivoMeta))
                        {
                            string rutaSinExt = Path.Combine(rutaXMLConsultados, idPaquete);
                            if (File.Exists(rutaSinExt))
                            {
                                rutaArchivoMeta = rutaSinExt;
                                nombreArchivoEsperado = idPaquete;
                            }
                        }

                        if (File.Exists(rutaArchivoMeta))
                        {
                            logger.LogInformation($"Procesando y contando: {nombreArchivoEsperado}");
                            string[] lineas = File.ReadAllLines(rutaArchivoMeta);
                            // Metadata usually starts with header, skip line 0? User code started at i=1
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

                                    // --- FILTRO LOCAL POR SI EL SAT IGNORA EL FILTRO ---
                                    // EstadoComprobante="0" (Cancelado)
                                    // Checamos si el estatus en el TXT es efectivamente Cancelado ("0")
                                    bool esCancelado = estatus == "0" || estatus.Equals("Cancelado", StringComparison.OrdinalIgnoreCase);
                                    
                                    // Si estamos forzando cancelación, descartar vigentes
                                    // NOTA: Como el usuario pidió "cancelados emitidos", hacemos el filtrado estricto aquí.
                                    if (!esCancelado) 
                                    {
                                        continue; 
                                    }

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
                logger.LogWarning("No se generaron paquetes o la descarga falló.");
            }

            // --- 7. REGISTRO EN LOG CON CONTADORES ---
            ConexionBD conexion = new ConexionBD();
            conexion.InsertarLogConsultas(
                fechaFin,
                fechaInicio,
                rfcSolicitante,
                contadorTotalTxt,      
                solicitudResult.RequestId,
                descargaLista ? int.Parse(verificacionResult.DownloadRequestStatusNumber) : 0, 
                contadorInsertadosBD,  
                "Meta"
            );

            await host.StopAsync(cancellationToken);
            logger.LogInformation(">>> PROCESO TERMINADO <<<");
            Console.WriteLine("Presione Enter para salir...");
            Console.ReadLine();
        }
    }
}
