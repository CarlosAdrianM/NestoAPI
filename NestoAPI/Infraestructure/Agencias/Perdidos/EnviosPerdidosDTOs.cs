using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.Agencias.Perdidos
{
    /// <summary>Envíos que pierde la agencia (17/12/26): una línea del envío perdido, tal como la enseña la pantalla.</summary>
    public class EnvioPerdidoLineaDTO
    {
        public int NumeroOrden { get; set; }
        public string Producto { get; set; }
        public string Texto { get; set; }
        /// <summary>Las unidades que salieron en el envío.</summary>
        public int Cantidad { get; set; }
        /// <summary>Coste UNITARIO: el de la línea o, si es 0, el precio medio de la ficha. Null salvo para Dirección, Informática y Compras (VeCoste).</summary>
        public decimal? Coste { get; set; }
        /// <summary>El disponible de hoy en el almacén de la línea (null si no se ha podido leer).</summary>
        public int? Disponible { get; set; }
    }

    /// <summary>Un recibo que se retendría (o se ha retenido) mientras llega la reposición.</summary>
    public class EnvioPerdidoEfectoDTO
    {
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal Importe { get; set; }
        public DateTime? Vencimiento { get; set; }
    }

    /// <summary>GET api/EnviosAgencias/{id}/Perdido: todo lo que hace falta para decidir antes de registrar.</summary>
    public class EnvioPerdidoPreparacionDTO
    {
        public int Envio { get; set; }
        public int? Pedido { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public int Agencia { get; set; }
        public string NombreAgencia { get; set; }
        public bool Registrado { get; set; }
        public bool PuedeRegistrar { get; set; }
        /// <summary>«Abonar» (sin reponer) sigue bloqueado con 409 ABONAR_PENDIENTE: siempre false, para que la pantalla no deje elegirlo.</summary>
        public bool PuedeAbonar => false;
        public string MotivoNoPuedeAbonar => ServicioEnviosPerdidos.MENSAJE_ABONAR_PENDIENTE;
        /// <summary>
        /// «Ha aparecido: ha vuelto al almacén» (17/12/26): el del registro, si lo hay (entra el stock y se deshace el coste). Sin registro,
        /// false con el motivo.
        /// </summary>
        public bool PuedeHaVuelto => Registro?.PuedeHaVuelto ?? false;
        public string MotivoNoPuedeHaVuelto => Registro == null ? "El envío no está dado por perdido." : Registro.MotivoNoPuedeHaVuelto;
        /// <summary>Aditivo: si quien pregunta puede registrar y apuntar que ha aparecido (Administración, Almacén, Dirección e Informática).</summary>
        public bool PuedeGestionar { get; set; }
        /// <summary>Si quien pregunta ve los costes (Dirección, Informática y Compras). Sin él, todos los Coste van a null.</summary>
        public bool VeCoste { get; set; }
        /// <summary>Por qué no se puede registrar (de usted), o null.</summary>
        public string MotivoNoPuede { get; set; }
        /// <summary>El código del motivo (el mismo que daría el POST), o null.</summary>
        public string CodigoNoPuede { get; set; }
        public List<EnvioPerdidoLineaDTO> Lineas { get; set; } = new List<EnvioPerdidoLineaDTO>();
        /// <summary>Coste total de todas las líneas (null salvo VeCoste).</summary>
        public decimal? Coste { get; set; }
        public List<string> Facturas { get; set; } = new List<string>();
        public List<EnvioPerdidoEfectoDTO> EfectosARetener { get; set; } = new List<EnvioPerdidoEfectoDTO>();
        public string CuentaCoste { get; set; }
        public string NombreCuentaCoste { get; set; }
        /// <summary>«GLS ha perdido el envío…»: el nombre de la agencia para los textos.</summary>
        public string AgenciaPerdio { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public EnvioPerdidoDTO Registro { get; set; }
    }

    /// <summary>Una línea pedida en el POST (sin ninguna, todas).</summary>
    public class EnvioPerdidoLineaPeticionDTO
    {
        public int NumeroOrden { get; set; }
        public int Cantidad { get; set; }
    }

    /// <summary>POST api/EnviosAgencias/{id}/Perdido.</summary>
    public class EnvioPerdidoPeticionDTO
    {
        /// <summary>Reponer | Abonar.</summary>
        public string Solucion { get; set; }
        public List<EnvioPerdidoLineaPeticionDTO> Lineas { get; set; }
        public string Motivo { get; set; }
        public bool RetenerRecibo { get; set; } = true;
        public bool Ensayo { get; set; } = true;
    }

    /// <summary>El resultado del POST de registro (y de «Ha aparecido»).</summary>
    public class EnvioPerdidoResultadoDTO
    {
        public bool Ensayo { get; set; }
        /// <summary>Si quien pregunta ve los costes (Dirección, Informática y Compras).</summary>
        public bool VeCoste { get; set; }
        public int Envio { get; set; }
        public string Solucion { get; set; }
        public int? NotaReposicion { get; set; }
        public int? AsientoCoste { get; set; }
        /// <summary>Null salvo VeCoste.</summary>
        public decimal? Coste { get; set; }
        public string Rectificativa { get; set; }
        public List<EnvioPerdidoEfectoDTO> EfectosRetenidos { get; set; } = new List<EnvioPerdidoEfectoDTO>();
        public List<string> Avisos { get; set; } = new List<string>();
        /// <summary>Sin importes de coste (lo lee cualquiera).</summary>
        public string Mensaje { get; set; }
        public EnvioPerdidoDTO Registro { get; set; }
    }

    /// <summary>Una fila de dbo.EnviosAgenciaPerdidos con lo que añade la lista.</summary>
    public class EnvioPerdidoDTO
    {
        public int Envio { get; set; }
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public int Agencia { get; set; }
        public string Solucion { get; set; }
        public string Estado { get; set; }
        /// <summary>Null salvo VeCoste.</summary>
        public decimal? Coste { get; set; }
        /// <summary>La cuenta de gasto con la que se apuntó el coste.</summary>
        public string CuentaCoste { get; set; }
        public int? NotaReposicion { get; set; }
        public int? AsientoCoste { get; set; }
        public int? AsientoDeshecho { get; set; }
        public string Rectificativa { get; set; }
        public List<EfectoRetenidoPerdido> EfectosRetenidos { get; set; } = new List<EfectoRetenidoPerdido>();
        public DateTime? EfectosLiberados { get; set; }
        public List<LineaPerdida> Lineas { get; set; } = new List<LineaPerdida>();
        public string Aparecido { get; set; }
        public string Motivo { get; set; }
        public string UsuarioRegistro { get; set; }
        /// <summary>Quién lo registró (lo mismo que UsuarioRegistro; es lo que lee Nesto).</summary>
        public string Usuario => UsuarioRegistro;
        public DateTime FechaRegistro { get; set; }
        public string UsuarioAparecido { get; set; }
        public DateTime? FechaAparecido { get; set; }

        // Lo que añade la lista (GET api/EnviosAgencias/Perdidos)
        public string Nombre { get; set; }
        public string NombreAgencia { get; set; }
        /// <summary>«Pendiente de salir», «Enviada en el envío N (tramitado)», «Entregada el dd/MM/yy», «Anulada»…</summary>
        public string EstadoReposicion { get; set; }
        public int? EnvioReposicion { get; set; }
        /// <summary>La reposición ya está entregada (o la nota anulada): fuera de «soloAbiertos».</summary>
        public bool ReposicionTerminada { get; set; }
        /// <summary>Fecha del envío perdido (la que cuenta para el KPI por agencia).</summary>
        public DateTime? FechaEnvio { get; set; }
        public bool PuedeAparecer { get; set; }
        /// <summary>«Abonar» (sin reponer) sigue bloqueado con 409 ABONAR_PENDIENTE: siempre false, para que la pantalla no deje elegirlo.</summary>
        public bool PuedeAbonar => false;
        public string MotivoNoPuedeAbonar => ServicioEnviosPerdidos.MENSAJE_ABONAR_PENDIENTE;
        /// <summary>
        /// «Ha aparecido: ha vuelto al almacén» (17/12/26): la caja entera vuelve, entra el stock (diario de productos _PerdAgen) y se deshace
        /// el coste. False con el motivo si ya apareció, está anulado o falta el diario (<see cref="ReglasEnvioPerdido.MotivoNoPuedeHaVuelto"/>).
        /// </summary>
        public bool PuedeHaVuelto { get; set; }
        public string MotivoNoPuedeHaVuelto { get; set; }
        /// <summary>Si quien pregunta ve los costes (Dirección, Informática y Compras).</summary>
        public bool VeCoste { get; set; }
    }

    /// <summary>Un recibo retenido (en el JSON de la fila): su estado anterior para devolverlo tal cual.</summary>
    public class EfectoRetenidoPerdido
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public decimal Importe { get; set; }
        public DateTime? Vencimiento { get; set; }
        /// <summary>El Estado que tenía (null o NRM).</summary>
        public string EstadoAnterior { get; set; }
    }

    /// <summary>Una línea perdida (en el JSON de la fila).</summary>
    public class LineaPerdida
    {
        public int NumeroOrden { get; set; }
        public string Producto { get; set; }
        /// <summary>La descripción de la línea (recortada a 50).</summary>
        public string Texto { get; set; }
        public int Cantidad { get; set; }
        /// <summary>Null salvo VeCoste (se guarda siempre, para deshacer el asiento igual).</summary>
        public decimal? CosteUnitario { get; set; }
        public string Grupo { get; set; }
    }

    /// <summary>POST …/{id}/Perdido/Aparecido.</summary>
    public class EnvioPerdidoAparecidoDTO
    {
        /// <summary>AntesDeReponer | HaVuelto | Entregado.</summary>
        public string Que { get; set; }
        public List<EnvioPerdidoLineaPeticionDTO> Lineas { get; set; }
        public string Motivo { get; set; }
        public bool Ensayo { get; set; } = true;
    }

    /// <summary>GET api/EnviosAgencias/Perdidos/Productos: lo que se pierde por agencia y producto (control de productos).</summary>
    public class EnvioPerdidoProductoDTO
    {
        public int Agencia { get; set; }
        public string NombreAgencia { get; set; }
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public int Unidades { get; set; }
        /// <summary>En cuántos envíos perdidos distintos.</summary>
        public int Envios { get; set; }
        /// <summary>Null salvo Dirección, Informática y Compras.</summary>
        public decimal? Coste { get; set; }
    }
}
