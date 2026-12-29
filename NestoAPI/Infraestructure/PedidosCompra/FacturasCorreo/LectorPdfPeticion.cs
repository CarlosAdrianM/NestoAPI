using NestoAPI.Infraestructure.Novedades;
using NestoAPI.Models.Novedades;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo
{
    /// <summary>NestoAPI#935/#934: UN PDF de una petición multipart (campo «fichero»), con las reglas de los adjuntos (10 MB, que sea un PDF).</summary>
    public static class LectorPdfPeticion
    {
        public const string MENSAJE_UNO = "Envíe un PDF, y solo uno, en el campo «fichero» (multipart/form-data).";

        public static async Task<(string Error, AdjuntoNovedadAGrabar Pdf)> LeerUno(HttpRequestMessage peticion)
        {
            if (peticion?.Content == null || !peticion.Content.IsMimeMultipartContent())
            {
                return (MENSAJE_UNO, null);
            }
            MultipartMemoryStreamProvider partes = await peticion.Content.ReadAsMultipartAsync(new MultipartMemoryStreamProvider()).ConfigureAwait(false);
            var ficheros = new List<(string Nombre, string Tipo, byte[] Contenido)>();
            foreach (HttpContent parte in partes.Contents)
            {
                ContentDispositionHeaderValue disposicion = parte.Headers.ContentDisposition;
                string campo = disposicion?.Name?.Trim('"');
                string nombre = disposicion?.FileNameStar ?? disposicion?.FileName?.Trim('"');
                if (string.Equals(campo, ReglasAdjuntosNovedades.CAMPO_FICHERO, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(nombre))
                {
                    ficheros.Add((nombre, parte.Headers.ContentType?.MediaType, await parte.ReadAsByteArrayAsync().ConfigureAwait(false)));
                }
            }
            if (ficheros.Count != 1)
            {
                return (MENSAJE_UNO, null);
            }
            ValidacionAdjuntosNovedad validacion = ReglasAdjuntosNovedades.Validar(ficheros);
            if (validacion.Error != null)
            {
                return (validacion.Error, null);
            }
            AdjuntoNovedadAGrabar pdf = validacion.Adjuntos[0];
            return pdf.Tipo == ReglasAdjuntosNovedades.TIPO_PDF ? ((string)null, pdf) : ($"«{pdf.Nombre}» no es un PDF.", null);
        }
    }
}
