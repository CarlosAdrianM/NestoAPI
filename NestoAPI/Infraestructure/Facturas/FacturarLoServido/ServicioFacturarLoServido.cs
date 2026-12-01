using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.PedidosVenta.Autorizaciones;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.FacturarLoServido
{
    /// <summary>Carlos 01/12/26: el permiso de «Facturar lo servido» (ParametrosUsuario PermitirFacturarLoServido = «1» en la fila del usuario).</summary>
    public static class PermisoFacturarLoServido
    {
        public const string CLAVE = Constantes.ParametrosUsuario.PERMITIR_FACTURAR_LO_SERVIDO;

        public const string MOTIVO_SIN_PERMISO =
            "No tiene permiso para facturar lo servido de un pedido sin completar: pídaselo a Facturación.";

        /// <summary>Solo la fila del propio usuario (la de «(defecto)» no da permiso y leer no crea filas). Usuario con o sin dominio.</summary>
        public static bool Tiene(string empresa, string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return false;
            }
            return ReglaOmitirValidacionPedido.ValorActivado(
                ParametrosUsuarioController.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario, CLAVE));
        }
    }

    public interface IServicioFacturarLoServido
    {
        Task<FacturarLoServidoDTO> Ejecutar(FacturarLoServidoRequestDTO peticion, string usuario);
    }

    /// <summary>
    /// Carlos 01/12/26 (Dirección): un pedido en modo de facturación «Al completar el pedido» (MantenerJunto = 1), o con plazos de pago
    /// distintos de los de la ficha (que los triggers dejan «al completar»), no se factura hasta completarlo, y hay pedidos que se quedan
    /// meses con mercancía entregada sin facturar (hay que facturar antes del día 16 del mes siguiente a la entrega). Quien tiene el permiso
    /// (Alfredo y Santiago, Facturación/Almacén) factura lo que ya está en albarán, avisado antes de qué entra y qué queda (Ensayo).
    /// Mecanismo: el del fin de mes (<see cref="MantenerJuntoTemporal"/>: quitar la marca, rastro en Modificaciones, CrearFactura y volver
    /// a ponerla). NO salta la regla de la P.O. (<see cref="ReglaPOEntera"/>).
    /// </summary>
    public class ServicioFacturarLoServido : IServicioFacturarLoServido
    {
        internal const string TABLA_MODIFICACIONES = ServicioFacturarFinDeMes.TABLA_MODIFICACIONES;
        internal const string PROCESO = "Facturar lo servido";
        public const string CODIGO_NO_SE_PUEDE = "FACTURAR_LO_SERVIDO_NO_SE_PUEDE";

        private readonly NVEntities db;
        private readonly IServicioFacturas servicioFacturas;

        public ServicioFacturarLoServido(NVEntities db, IServicioFacturas servicioFacturas)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.servicioFacturas = servicioFacturas ?? throw new ArgumentNullException(nameof(servicioFacturas));
        }

        /// <summary>La fecha de la factura (CrearFactura pasa DateTime.Today). Se fakea en los tests.</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        internal ILectorPlazoLegalPedido LectorPlazoLegal
        {
            get => lectorPlazoLegal ?? (lectorPlazoLegal = new LectorPlazoLegalPedidoEf(db));
            set => lectorPlazoLegal = value;
        }
        private ILectorPlazoLegalPedido lectorPlazoLegal;

        /// <summary>La lectura de la regla de la P.O. entera (empresa, pedido → datos o null). Se fakea en los tests.</summary>
        internal Func<string, int, Task<DatosPOEnteraPedido>> LectorPOEntera { get; set; }

        /// <summary>El interruptor de la P.O. entera. Se fakea en los tests.</summary>
        internal Func<bool> POSoloEntera { get; set; } = () => InterruptorPOSoloEntera.Activo;

        public async Task<FacturarLoServidoDTO> Ejecutar(FacturarLoServidoRequestDTO peticion, string usuario)
        {
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.Empresa) || peticion.Pedido <= 0)
            {
                throw new NestoBusinessException("Indique la empresa y el pedido.");
            }
            string empresa = peticion.Empresa.Trim();
            int numero = peticion.Pedido;
            CabPedidoVta pedido = db.CabPedidoVtas
                .Include(p => p.LinPedidoVtas)
                .SingleOrDefault(p => p.Empresa == empresa && p.Número == numero);
            if (pedido == null)
            {
                throw new NestoBusinessException($"El pedido {numero} no existe en la empresa {empresa}.") { StatusCode = HttpStatusCode.NotFound };
            }

            List<LinPedidoVta> enAlbaran = CalculoPlazoLegalPedido.LineasEnAlbaran(pedido.LinPedidoVtas);
            FacturarLoServidoDTO resultado = Describir(pedido, empresa, peticion.Ensayo);
            resultado.Motivo = ReglaFacturarLoServido.Motivo(pedido, await LeerPOEntera(pedido, empresa).ConfigureAwait(true));
            resultado.SePuedeFacturar = resultado.Motivo == null;

            PlazoLegalPago plazoLegal = CalculoPlazoLegalPedido.CalcularParaPedido(LectorPlazoLegal, empresa, pedido, enAlbaran, Hoy());
            resultado.PlazoLegal = plazoLegal;
            resultado.Vencimientos = plazoLegal?.Vencimientos?.ToList() ?? new List<DateTime>();
            if (plazoLegal?.Supera == true)
            {
                resultado.Avisos.Add(plazoLegal.Texto);
            }
            if (resultado.LineasPendientes.Any() && resultado.SePuedeFacturar)
            {
                resultado.Avisos.Add(ReglaFacturarLoServido.AvisoLoQueQueda(pedido, resultado.LineasPendientes.Count));
            }

            if (peticion.Ensayo)
            {
                return resultado;
            }
            if (!resultado.SePuedeFacturar)
            {
                string codigo = ReglaPOEntera.Aplica(pedido.SuPedido) && ReglaFacturarLoServido.EsMotivoPO(resultado.Motivo)
                    ? ReglaPOEntera.CODIGO
                    : CODIGO_NO_SE_PUEDE;
                throw new FacturacionException(resultado.Motivo, codigo, empresa: empresa, pedido: numero, usuario: usuario);
            }
            if (plazoLegal?.Supera == true && peticion.PlazoLegalAceptado == false)
            {
                throw ReglaFacturarLoServido.PlazoLegalSinAceptar(plazoLegal, empresa, numero, usuario);
            }

            bool quitado = MantenerJuntoTemporal.Quitar(pedido);
            _ = db.Modificaciones.Add(Rastro(pedido, empresa, enAlbaran, resultado, quitado, plazoLegal, peticion.PlazoLegalAceptado, usuario));
            _ = await db.SaveChangesAsync().ConfigureAwait(true);

            CrearFacturaResponseDTO factura;
            try
            {
                factura = await servicioFacturas.CrearFactura(empresa, numero, usuario, usuario).ConfigureAwait(true);
            }
            catch
            {
                if (quitado)
                {
                    _ = MantenerJuntoTemporal.Restaurar(db, empresa, numero, PROCESO);
                }
                throw;
            }
            if (quitado)
            {
                string aviso = MantenerJuntoTemporal.Restaurar(db, factura?.Empresa ?? empresa, numero, PROCESO);
                if (aviso != null)
                {
                    resultado.Avisos.Add(aviso);
                }
            }
            resultado.NumeroFactura = factura?.NumeroFactura;
            resultado.EmpresaFactura = factura?.Empresa ?? empresa;
            if (factura?.Avisos != null)
            {
                resultado.Avisos.AddRange(factura.Avisos);
            }
            return resultado;
        }

        private async Task<DatosPOEnteraPedido> LeerPOEntera(CabPedidoVta pedido, string empresa)
        {
            if (!ReglaPOEntera.Aplica(pedido.SuPedido) || !POSoloEntera())
            {
                return null;
            }
            // La (a) se sabe sin leer nada: le queda algo sin entregar. La (b) (otro pedido de la misma P.O.) hay que leerla.
            var enMemoria = new DatosPOEnteraPedido
            {
                Pedido = pedido.Número,
                SuPedido = pedido.SuPedido,
                Cliente = pedido.Nº_Cliente?.Trim(),
                QuedanSinEntregar = ReglaPOEntera.QuedanSinEntregar(pedido.LinPedidoVtas)
            };
            if (enMemoria.QuedanSinEntregar)
            {
                return enMemoria;
            }
            try
            {
                return LectorPOEntera != null
                    ? await LectorPOEntera(empresa, pedido.Número).ConfigureAwait(true)
                    : (await LectorPOEnteraSql.LeerAsync(db, empresa, new[] { pedido.Número }).ConfigureAwait(true))
                        .TryGetValue(pedido.Número, out DatosPOEnteraPedido leido) ? leido : enMemoria;
            }
            catch (Exception ex)
            {
                // Como en CrearFactura: si no se puede leer, lo comprueba CrearFactura (y el procedimiento, última barrera).
                ElmahHelper.Log(new Exception($"[{PROCESO}] No se ha podido comprobar la P.O. del pedido {pedido.Número}: {ex.Message}", ex));
                return enMemoria;
            }
        }

        /// <summary>Lo que entra (por albarán) y lo que se queda, con sus importes. No lee nada.</summary>
        internal static FacturarLoServidoDTO Describir(CabPedidoVta pedido, string empresa, bool ensayo)
        {
            List<LinPedidoVta> lineas = (pedido.LinPedidoVtas ?? new List<LinPedidoVta>()).Where(l => l != null).ToList();
            List<LinPedidoVta> enAlbaran = CalculoPlazoLegalPedido.LineasEnAlbaran(lineas);
            List<LinPedidoVta> pendientes = lineas.Where(l => l.Estado < Constantes.EstadosLineaVenta.ALBARAN).OrderBy(l => l.Nº_Orden).ToList();
            byte modo = Constantes.Pedidos.ModosFacturacion.Efectivo(pedido.ModoFacturacion, pedido.MantenerJunto);
            var resultado = new FacturarLoServidoDTO
            {
                Empresa = empresa,
                Pedido = pedido.Número,
                Ensayo = ensayo,
                Cliente = pedido.Nº_Cliente?.Trim(),
                Contacto = pedido.Contacto?.Trim(),
                ModoFacturacion = Constantes.Pedidos.ModosFacturacion.Nombre(modo),
                FormaPago = pedido.Forma_Pago?.Trim(),
                PlazosPago = pedido.PlazosPago?.Trim(),
                Albaranes = enAlbaran
                    .GroupBy(l => l.Nº_Albarán)
                    .OrderBy(g => g.Min(l => l.Fecha_Albarán) ?? DateTime.MaxValue).ThenBy(g => g.Key)
                    .Select(g => new AlbaranFacturarLoServidoDTO
                    {
                        Albaran = g.Key,
                        Fecha = g.Min(l => l.Fecha_Albarán)?.Date,
                        BaseImponible = g.Sum(l => l.Base_Imponible),
                        Total = g.Sum(l => l.Total),
                        Lineas = g.OrderBy(l => l.Nº_Orden).Select(Linea).ToList()
                    })
                    .ToList(),
                LineasPendientes = pendientes.Select(Linea).ToList(),
                BaseImponiblePendiente = pendientes.Sum(l => l.Base_Imponible),
                TotalPendiente = pendientes.Sum(l => l.Total)
            };
            resultado.BaseImponible = resultado.Albaranes.Sum(a => a.BaseImponible);
            resultado.Total = resultado.Albaranes.Sum(a => a.Total);
            return resultado;
        }

        private static LineaFacturarLoServidoDTO Linea(LinPedidoVta l) => new LineaFacturarLoServidoDTO
        {
            Linea = l.Nº_Orden,
            Producto = l.Producto?.Trim(),
            Descripcion = l.Texto?.Trim(),
            Cantidad = l.Cantidad ?? 0,
            BaseImponible = l.Base_Imponible,
            Total = l.Total,
            Estado = l.Estado,
            Picking = l.Picking
        };

        private static Modificacion Rastro(CabPedidoVta pedido, string empresa, List<LinPedidoVta> enAlbaran, FacturarLoServidoDTO resultado,
            bool mantenerJuntoQuitado, PlazoLegalPago plazoLegal, bool? aceptado, string usuario)
        {
            return new Modificacion
            {
                Tabla = TABLA_MODIFICACIONES,
                Anterior = JsonConvert.SerializeObject(new
                {
                    Proceso = PROCESO,
                    Empresa = empresa,
                    Pedido = pedido.Número,
                    Cliente = pedido.Nº_Cliente?.Trim(),
                    ModoFacturacion = resultado.ModoFacturacion,
                    MantenerJunto = mantenerJuntoQuitado || pedido.MantenerJunto,
                    LineasPendientes = resultado.LineasPendientes.Select(l => l.Linea).ToList()
                }),
                Nuevo = JsonConvert.SerializeObject(new
                {
                    Proceso = PROCESO,
                    Pedido = pedido.Número,
                    Albaranes = resultado.Albaranes.Select(a => a.Albaran).ToList(),
                    LineasFacturadas = enAlbaran.Select(l => l.Nº_Orden).OrderBy(n => n).ToList(),
                    resultado.BaseImponible,
                    resultado.Total,
                    MantenerJuntoQuitadoYRepuesto = mantenerJuntoQuitado,
                    PlazoLegal = plazoLegal?.Supera == true
                        ? new
                        {
                            plazoLegal.Dias,
                            plazoLegal.DiasDeExceso,
                            plazoLegal.AlbaranMasAntiguo,
                            FechaEntregaMasAntigua = plazoLegal.FechaEntregaMasAntigua?.ToString("yyyy-MM-dd"),
                            UltimoVencimiento = plazoLegal.UltimoVencimiento?.ToString("yyyy-MM-dd"),
                            plazoLegal.PlazosPago,
                            Aceptado = aceptado == true ? "Aceptado por el usuario" : "Sin confirmación"
                        }
                        : null
                }),
                Usuario = usuario
            };
        }
    }

    /// <summary>Carlos 01/12/26: cuándo NO se puede facturar lo servido de un pedido, y los textos. Pura.</summary>
    public static class ReglaFacturarLoServido
    {
        /// <summary>Por qué no se puede facturar lo servido (de usted), o null si se puede.</summary>
        /// <param name="poEntera">Lo de la regla de la P.O. (null si el pedido no lleva P.O. o el interruptor está apagado).</param>
        public static string Motivo(CabPedidoVta pedido, DatosPOEnteraPedido poEntera)
        {
            if (pedido == null)
            {
                return "No se encuentra el pedido.";
            }
            if (pedido.NotaEntrega)
            {
                return $"El pedido {pedido.Número} es una nota de entrega: no se factura.";
            }
            if (pedido.Periodo_Facturacion?.Trim() == Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES && !pedido.Agrupada)
            {
                return $"El pedido {pedido.Número} es de fin de mes: lo servido se factura en el fin de mes.";
            }
            if (Traspasos.ServicioTraspasoEmpresa.VaAEmpresaEspejo(pedido.IVA))
            {
                return $"El pedido {pedido.Número} no lleva IVA y se factura en la otra empresa: «Facturar lo servido» no lo hace. Facture el pedido desde Nesto.";
            }
            if (!CalculoPlazoLegalPedido.LineasEnAlbaran(pedido.LinPedidoVtas).Any())
            {
                return $"El pedido {pedido.Número} no tiene nada en albarán: no hay nada que facturar.";
            }
            return ReglaPOEntera.MotivoNoSePuedeFacturar(poEntera);
        }

        internal static bool EsMotivoPO(string motivo) => motivo != null && motivo.Contains("P.O.");

        /// <summary>Lo que se queda en el pedido, con su modo.</summary>
        public static string AvisoLoQueQueda(CabPedidoVta pedido, int lineasPendientes)
        {
            string modo = Constantes.Pedidos.ModosFacturacion.Nombre(Constantes.Pedidos.ModosFacturacion.Efectivo(pedido.ModoFacturacion, pedido.MantenerJunto));
            string lineas = lineasPendientes == 1 ? "1 línea sin albarán se queda" : $"{lineasPendientes} líneas sin albarán se quedan";
            return $"Se factura solo lo que está en albarán: {lineas} en el pedido {pedido.Número}, que sigue en modo de facturación «{modo}».";
        }

        /// <summary>El 409 PLAZO_LEGAL_SIN_ACEPTAR (mismo código que el fin de mes), con el bloque PlazoLegal en los detalles.</summary>
        public static FacturacionException PlazoLegalSinAceptar(PlazoLegalPago plazoLegal, string empresa, int pedido, string usuario)
        {
            return new FacturacionException(
                    $"{plazoLegal.Texto} No se ha facturado: para facturarlo igualmente, acéptelo y vuelva a facturar.",
                    ReglaPlazoLegalPago.CODIGO_SIN_ACEPTAR, empresa: empresa, pedido: pedido, usuario: usuario)
                .WithData("PlazoLegal", plazoLegal)
                .WithStatusCode(HttpStatusCode.Conflict)
                .AsWarning();
        }
    }
}
