using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ConsoleDemo {
    public  class DescompressFiles {
        public string rutaArchivoZip { get; set; }
        public string rutaDestino { get; set; }

        public DescompressFiles(string rutaZip, string rutaDestino) {
            this.rutaDestino = rutaDestino;
            rutaArchivoZip = rutaZip;
        }

        public int ExtraerXMLFromZip() {
            // Crear el directorio de destino si no existe
            Directory.CreateDirectory(rutaDestino);
            int totalFiles = 0;

            // Extraer los XML del archivo ZIP
            using (ZipArchive archivoZip = ZipFile.OpenRead(rutaArchivoZip)) {
                foreach (ZipArchiveEntry entrada in archivoZip.Entries) {
                    // Verificar si la entrada es un archivo XML
                    if (entrada.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) {
                        // Construir la ruta de destino para el archivo XML
                        string rutaXMLDestino = Path.Combine(rutaDestino, entrada.FullName);

                        // Extraer y guardar el archivo XML
                        if (!File.Exists(rutaXMLDestino))
                        {
                            entrada.ExtractToFile(rutaXMLDestino);
                            totalFiles++;
                        }
                        
                    }
                }
            }

            Console.WriteLine($"Total de Archivos Descomprimidos: {totalFiles}");
            return totalFiles;
        }

    }
}
