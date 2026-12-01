using System;
using System.Collections.Generic;

namespace NestoAPI.Models.PreparacionAlmacen
{
    /// <summary>
    /// NestoAPI#634: una diferencia entre lo enviado y lo recibido en una reposición (tabla DiferenciasReposiciones), para la
    /// ventana «Diferencias de reposición» de Nesto (Nesto#526) y la comprobación desde la PDA (Ariadna#25).
    /// </summary>
    public class DiferenciaReposicionDTO : IConFotoProducto, IConReferenciaProveedor
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public int Traspaso { get; set; }
        /// <summary>Donde se comprueba (de donde salió). Null si no se sabe.</summary>
        public string Origen { get; set; }
        public string Destino { get; set; }
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public int Enviado { get; set; }
        public int Leido { get; set; }
        /// <summary>Leído menos enviado: negativo falta (se recibió de menos), positivo sobra (se recibió de más).</summary>
        public int Diferencia { get; set; }
        /// <summary>«Falta» o «Sobra».</summary>
        public string Tipo => Diferencia < 0 ? "Falta" : "Sobra";
        /// <summary>«La tienda recibió 0 de 1», «Recibió 7 de 6».</summary>
        public string QuePaso { get; set; }
        /// <summary>Qué hay que comprobar en el origen, en palabras del almacén.</summary>
        public string QueComprobar { get; set; }
        /// <summary>El hueco del que salió el producto con este traspaso («005/005/004»), si lo hay.</summary>
        public string HuecoSalida { get; set; }
        /// <summary>Los huecos donde hay ahora stock libre del producto en el origen, separados por comas.</summary>
        public string Huecos { get; set; }
        public DateTime FechaRecepcion { get; set; }
        public string UsuarioRecepcion { get; set; }
        /// <summary>Quien creó o preparó el traspaso.</summary>
        public string Preparador { get; set; }

        /// <summary>Null (por hacer), «Hecho», «Apagado» (el interruptor estaba apagado: no se tocó el stock) o «Fallido».</summary>
        public string Ajuste { get; set; }
        public string AjusteMensaje { get; set; }
        /// <summary>ExtractoProducto.[Nº Orden] del ajuste en el origen.</summary>
        public int? NumOrdenAjuste { get; set; }

        /// <summary>«Pendiente» o «Resuelta».</summary>
        public string Estado { get; set; }
        /// <summary>Null, «Confirmada», «NoEstaba», «Sobraba» o «ErrorRecepcion».</summary>
        public string Resolucion { get; set; }
        public string UsuarioResolucion { get; set; }
        public DateTime? FechaResolucion { get; set; }
        public string Comentario { get; set; }
        public int? NumOrdenResolucion { get; set; }
        public int? NumOrdenResolucionDestino { get; set; }

        /// <summary>Las resoluciones que se pueden elegir (vacía si ya está resuelta).</summary>
        public List<string> ResolucionesPosibles { get; set; } = new List<string>();
        /// <summary>El origen lleva control de ubicaciones (Algete): solo la resuelven Almacén y Dirección.</summary>
        public bool OrigenConControlUbicaciones { get; set; }
        /// <summary>NestoAPI#653: la foto del producto (FichasProductoAlmacen). Null si no tiene.</summary>
        public string UrlFoto { get; set; }
        /// <summary>NestoAPI#906: null (sin discusión), «Abierta», «Acordada» o «Decidida».</summary>
        public string EstadoDiscusion { get; set; }
        /// <summary>NestoAPI#906: hasta cuándo puede contestar el destino (si la discusión está abierta).</summary>
        public DateTime? PlazoDiscusion { get; set; }
        /// <summary>NestoAPI#906: qué se decidió (o cómo se pusieron de acuerdo).</summary>
        public string ResumenDiscusion { get; set; }
        /// <summary>NestoAPI#906: se puede abrir «En discusión» (falta pendiente sin discusión y con el script lanzado).</summary>
        public bool PuedeAbrirDiscusion { get; set; }
        /// <summary>NestoAPI#681: la referencia del proveedor principal (ProveedoresProducto.ReferenciaProv con Orden = 1), recortada. Null si no hay.</summary>
        public string ReferenciaProveedor { get; set; }
    }

    /// <summary>NestoAPI#634: POST api/Reposiciones/Diferencias/{id}/Resolver.</summary>
    public class ResolverDiferenciaReposicionDTO
    {
        /// <summary>«Confirmada», «NoEstaba», «Sobraba» o «ErrorRecepcion».</summary>
        public string Resolucion { get; set; }
        public string Comentario { get; set; }
    }

    public class ResultadoResolverDiferenciaReposicionDTO
    {
        public DiferenciaReposicionDTO Diferencia { get; set; }
        /// <summary>Lo que ha pasado con el stock, para enseñárselo a quien resuelve.</summary>
        public string Mensaje { get; set; }
    }

    public class ContadorDiferenciasReposicionDTO
    {
        public string Almacen { get; set; }
        public int Pendientes { get; set; }
    }

    /// <summary>
    /// NestoAPI#634 (recordatorio, 01/12/26): lo que el job <c>reposiciones-diferencias-sin-resolver</c> manda (o mandaría) hoy.
    /// GET api/Reposiciones/Diferencias/Recordatorio.
    /// </summary>
    public class RecordatorioDiferenciasReposicionDTO
    {
        public DateTime Fecha { get; set; }
        /// <summary>Días laborables enteros sin resolver a partir de los cuales se recuerda (ParametrosUsuario «(defecto)» Reposiciones.DiferenciasRecordatorioDias).</summary>
        public int DiasLaborables { get; set; }
        /// <summary>Hoy es laborable en Algete (si no, el job no manda nada).</summary>
        public bool EsLaborable { get; set; }
        /// <summary>Las que entran hoy y no se han recordado ya hoy.</summary>
        public List<DiferenciaARecordarDTO> Diferencias { get; set; } = new List<DiferenciaARecordarDTO>();
        /// <summary>Un aviso por persona, con todas las suyas.</summary>
        public List<AvisoRecordatorioDiferenciasDTO> Avisos { get; set; } = new List<AvisoRecordatorioDiferenciasDTO>();
        /// <summary>Las que entrarían pero ya se recordaron hoy.</summary>
        public int YaRecordadasHoy { get; set; }
        /// <summary>Pendientes en discusión (NestoAPI#906) que no entran: tienen su propio plazo y recordatorio.</summary>
        public int EnDiscusion { get; set; }
        /// <summary>True si se ha mandado (job); false si solo se ha calculado (GET).</summary>
        public bool Enviado { get; set; }
    }

    public class DiferenciaARecordarDTO
    {
        public int Id { get; set; }
        public int Traspaso { get; set; }
        public string Origen { get; set; }
        public string Destino { get; set; }
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public int Enviado { get; set; }
        public int Leido { get; set; }
        public int Diferencia { get; set; }
        public DateTime FechaRecepcion { get; set; }
        public string Preparador { get; set; }
        /// <summary>Días laborables enteros desde la recepción (sin contar el de la recepción ni hoy).</summary>
        public int DiasLaborablesSinResolver { get; set; }
        /// <summary>La línea del aviso.</summary>
        public string Linea { get; set; }
        public List<string> Destinatarios { get; set; } = new List<string>();
    }

    public class AvisoRecordatorioDiferenciasDTO
    {
        /// <summary>Con dominio (NUEVAVISION\usuario).</summary>
        public string Usuario { get; set; }
        public string Titulo { get; set; }
        public string Cuerpo { get; set; }
        public List<int> Diferencias { get; set; } = new List<int>();
    }
}
