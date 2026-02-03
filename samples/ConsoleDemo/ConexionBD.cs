using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace ConsoleDemo {
    public class ConexionBD
    {
        SqlConnectionStringBuilder builder;
        public string Query { get; set; }
       
        public ConexionBD(string Query) {
            
            builder = new SqlConnectionStringBuilder();
            builder.UserID = "controlq";
            builder.Password = "Admin*2022";
            builder.InitialCatalog = "arcanet-recibo";
            builder.DataSource = "D12848E\\MSSQLSERVER2019";
            builder.ConnectTimeout = 30;
            builder.TrustServerCertificate = true;
            this.Query = Query;
        }
        public ConexionBD()
        {

            builder = new SqlConnectionStringBuilder();
            builder.UserID = "controlq";
            builder.Password = "Admin*2022";
            builder.InitialCatalog = "arcanet-recibo";
            builder.DataSource = "D12848E\\MSSQLSERVER2019";
            builder.ConnectTimeout = 30;
            builder.TrustServerCertificate = true;
        }
        //public ConexionBD(string Query)
        //{

        //    builder = new SqlConnectionStringBuilder();
        //    builder.UserID = "angelD";
        //    builder.Password = "angel123";
        //    builder.InitialCatalog = "arcanet-recibo";
        //    builder.DataSource = "LAPTOP-VC1LC43Q";
        //    builder.ConnectTimeout = 30;
        //    builder.TrustServerCertificate = true;
        //    this.Query = Query;
        //}
        //public ConexionBD()
        //{

        //    builder = new SqlConnectionStringBuilder();
        //    builder.UserID = "angelD";
        //    builder.Password = "angel123";
        //    builder.InitialCatalog = "arcanet-recibo";
        //    builder.DataSource = "LAPTOP-VC1LC43Q";
        //    builder.ConnectTimeout = 30;
        //    builder.TrustServerCertificate = true;
        //}

        public DataTable GetConfig()
        {
            DataTable dt = new DataTable();
            using (SqlConnection connection = new SqlConnection(builder.ConnectionString))
            {
                connection.Open();
                using (SqlCommand command = new SqlCommand(Query, connection))
                {
                    using (SqlDataAdapter da = new SqlDataAdapter(command))
                    {
                        da.Fill(dt);
                        return dt;
                    }
                }
            }
        }


        public DateTime GetFechaInicio()
        {
            // Establecer la conexión
            using (SqlConnection connection = new SqlConnection(builder.ConnectionString))
            {
                connection.Open();
                using (SqlCommand command = new SqlCommand(Query, connection))
                {
                    using (SqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            // Acceder a los datos del resultado
                            DateTime fechaI = reader.GetDateTime(0);
                            return fechaI;
                        }
                        return DateTime.MinValue;
                    }
                }

            }
        }

        public int GetIdPaqueteBD()
        {
            // Establecer la conexión
            using (SqlConnection connection = new SqlConnection(builder.ConnectionString))
            {
                connection.Open();
                using (SqlCommand command = new SqlCommand(Query, connection))
                {
                    using (SqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            // Acceder a los datos del resultado
                            int id = reader.GetInt32(0);
                            return id;
                        }
                        return 0;
                    }
                }

            }
        }

        public void ActualizarLogConsultas(int id, int estatusConsulta, int numeroDeCfdis)
        {
            try
            {
                Query = @"UPDATE [dbo].[logConsultasSAT] 
                                    SET estatusConsulta = @estatusConsulta, numeroDeCfdis = @numeroDeCfdis 
                                    WHERE id = @id";

                using (SqlConnection conn = new SqlConnection(builder.ConnectionString))
                {
                    conn.Open();
                    using (SqlCommand cmd = new SqlCommand(Query, conn))
                    {
                        cmd.Parameters.Add(new SqlParameter("@estatusConsulta", estatusConsulta));
                        cmd.Parameters.Add(new SqlParameter("@numeroDeCfdis", numeroDeCfdis));
                        cmd.Parameters.Add(new SqlParameter("@id", id));


                        int filas = cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex)
            {
                throw ex;
            }
        }

        // Se agregó el parámetro 'tipoSolicitud' al final
        // Agregamos int cfdisInsertados al final (antes de tipoSolicitud)
        public void InsertarLogConsultas(DateTime fechaFin, DateTime fechaInicio, string rfc, int numeroDeCfdis, string idPaquete, int estatusConsulta, int cfdisInsertados, string tipoSolicitud)
        {
            try
            {
                Query = @"INSERT INTO [dbo].[logConsultasSAT] 
                    ([fechaInicio], [fechaFin], [rfc], [numeroDeCfdis], [idPaquete], [estatusConsulta], [cfdisInsertados], [tipoSolicitud]) 
                  VALUES 
                    (@fechaInicio, @fechaFin, @rfc, @numeroDeCfdis, @idPaquete, @estatusConsulta, @cfdisInsertados, @tipoSolicitud)";

                using (SqlConnection conn = new SqlConnection(builder.ConnectionString))
                {
                    conn.Open();
                    using (SqlCommand cmd = new SqlCommand(Query, conn))
                    {
                        cmd.Parameters.Add(new SqlParameter("@fechaInicio", fechaInicio));
                        cmd.Parameters.Add(new SqlParameter("@fechaFin", fechaFin));
                        cmd.Parameters.Add(new SqlParameter("@rfc", rfc));
                        cmd.Parameters.Add(new SqlParameter("@numeroDeCfdis", numeroDeCfdis)); // Este será el Total del TXT
                        cmd.Parameters.Add(new SqlParameter("@idPaquete", idPaquete));
                        cmd.Parameters.Add(new SqlParameter("@estatusConsulta", estatusConsulta));

                        // Nuevo parámetro
                        cmd.Parameters.Add(new SqlParameter("@cfdisInsertados", cfdisInsertados)); // Este será los nuevos insertados

                        cmd.Parameters.Add(new SqlParameter("@tipoSolicitud", tipoSolicitud ?? (object)DBNull.Value));

                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex)
            {
                throw ex;
            }
        }
        // Agrega este método en tu clase ConexionBD
        // Cambiamos void por int
        public int InsertarFacturaMetadata(string uuid, string rfcEmisor, string nombreEmisor, string rfcReceptor, string nombreReceptor, DateTime fechaEmision, decimal monto, string efectoComprobante, string estatusSat)
        {
            
                try
                {
                    // Filter: Only process if status is Cancelled ("0" or "Cancelado")
                    bool isCancelled = estatusSat == "0" || estatusSat.Equals("Cancelado", StringComparison.OrdinalIgnoreCase);
                    if (!isCancelled) return 0;

                    Query = @"
            IF EXISTS (SELECT 1 FROM [dbo].[factura] WHERE [UUID] = @UUID)
            BEGIN
                UPDATE [dbo].[factura]
                SET 
                    [EstadoComprobante] = @EstadoComprobante,
                    [estatus] = 'Cancelado', -- Reset status to process cancellation if needed
                    [total] = @total -- Update total if it changed (rare but possible)
                WHERE [UUID] = @UUID
            END
            ELSE
            BEGIN
                INSERT INTO [dbo].[factura]
                ([UUID], [rfc], [nombre], [RfcReceptor], [RazonSocialReceptor], [fecha], [total], [TipoDeComprobante], [EstadoComprobante], [estatus], [descargado], [procesado])
                VALUES
                (@UUID, @rfc, @nombre, @RfcReceptor, @RazonSocialReceptor, @fecha, @total, @TipoDeComprobante, @EstadoComprobante, 'Cancelado', 0, 0)
            END";

                    using (SqlConnection conn = new SqlConnection(builder.ConnectionString))
                    {
                        conn.Open();
                        using (SqlCommand cmd = new SqlCommand(Query, conn))
                        {
                            cmd.Parameters.AddWithValue("@UUID", uuid);
                            cmd.Parameters.AddWithValue("@rfc", rfcEmisor);
                            cmd.Parameters.AddWithValue("@nombre", nombreEmisor);
                            cmd.Parameters.AddWithValue("@RfcReceptor", rfcReceptor);
                            cmd.Parameters.AddWithValue("@RazonSocialReceptor", nombreReceptor);
                            cmd.Parameters.AddWithValue("@fecha", fechaEmision);
                            cmd.Parameters.AddWithValue("@total", monto);
                            cmd.Parameters.AddWithValue("@TipoDeComprobante", efectoComprobante);
                            cmd.Parameters.AddWithValue("@EstadoComprobante", estatusSat);

                            // Retornamos el número de filas afectadas
                            // 1 = Insertado, -1 = No insertado (ya existía)
                            return cmd.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error al insertar UUID {uuid}: {ex.Message}");
                    return 0; // Error cuenta como no insertado
                }
            }
    }
    }
    
