using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.ExtractosCliente;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Linq;
using System.Net.Http;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;
using System.Web.Http.Results;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;
using NestoAPI.Models.RecursosHumanos;

namespace NestoAPI.Controllers
{
    [RoutePrefix("api/PlazosPago")]
    public class PlazosPagoController : ApiController
    {
        private NVEntities db;
        private readonly IFacturasConReembolsoPendienteDeEntrega facturasConReembolsoPendiente;
        // Pedido 934358 (30/12/26): el recibo que la remesa retiene por la entrega no es cartera vencida
        private readonly RecibosRetenidosPorEntrega recibosRetenidos;

        // Carlos 06/11/15: lo pongo para desactivar el Lazy Loading
        public PlazosPagoController() : this(new NVEntities())
        {
        }

        // Constructor interno para testing (inyección de dependencias)
        internal PlazosPagoController(NVEntities dbContext) : this(dbContext, null)
        {
        }

        /// <param name="facturasConReembolsoPendiente">NestoAPI#815: null = la de verdad, sobre <paramref name="dbContext"/>.</param>
        /// <param name="facturasRetenidasPorEntrega">Pedido 934358: null = el gating de la remesa (<see cref="RecibosRetenidosPorEntrega"/>).</param>
        internal PlazosPagoController(NVEntities dbContext, IFacturasConReembolsoPendienteDeEntrega facturasConReembolsoPendiente,
            Func<string, IEnumerable<string>, IDictionary<string, short>> facturasRetenidasPorEntrega = null)
        {
            db = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            db.Configuration.LazyLoadingEnabled = false;
            this.facturasConReembolsoPendiente = facturasConReembolsoPendiente ?? new FacturasConReembolsoPendienteDeEntrega(db);
            recibosRetenidos = new RecibosRetenidosPorEntrega(db, facturasRetenidasPorEntrega);
        }

        // GET: api/PlazosPago
        //public IQueryable<PlazoPago> GetPlazosPago(string empresa)
        //{
        //    return db.PlazosPago.Where(p => p.Empresa == empresa);
        //}

        [ResponseType(typeof(PlazoPagoDTO))]
        public async Task<IHttpActionResult> GetPlazosPago(string empresa)
        //public IQueryable<FormaPago> GetFormasPago(string empresa)
        {
            List<PlazoPagoDTO> plazosPago = await db.PlazosPago.Where(l => l.Empresa == empresa).
                Select(p => new PlazoPagoDTO
                {
                    plazoPago = p.Número.Trim(),
                    descripcion = p.Descripción.Trim(),
                    numeroPlazos = p.Nº_Plazos,
                    diasPrimerPlazo = p.DíasPrimerPlazo,
                    diasEntrePlazos = p.DíasEntrePlazos,
                    mesesPrimerPlazo = p.MesesPrimerPlazo,
                    mesesEntrePlazos = p.MesesEntrePlazos,
                    descuentoPP = p.DtoProntoPago,
                    financiacion = p.Financiacion
                }).ToListAsync();

            return Ok(plazosPago);
        }


        [ResponseType(typeof(PlazoPagoDTO))]
        [AutorizadoOApiKey("ApiKeyPrestashop", "X-API-KEY")]
        public async Task<IHttpActionResult> GetPlazosPago(string empresa, string cliente)
        //public IQueryable<FormaPago> GetFormasPago(string empresa)
        {
            // NestoAPI#500: BuscarPrincipal en vez de SingleOrDefault: con dos fichas principales
            // (79 clientes lo estaban) esto devolvía un 500 en vez de los plazos de pago.
            Cliente clienteBuscado = db.Clientes.Include(p => p.CondPagoClientes).BuscarPrincipal(empresa, cliente);

            List<PlazoPagoDTO> plazosPago = await db.PlazosPago.Where(l => l.Empresa == empresa).
                Select(p => new PlazoPagoDTO
                {
                    plazoPago = p.Número.Trim(),
                    descripcion = p.Descripción.Trim(),
                    numeroPlazos = p.Nº_Plazos,
                    diasPrimerPlazo = p.DíasPrimerPlazo,
                    diasEntrePlazos = p.DíasEntrePlazos,
                    mesesPrimerPlazo = p.MesesPrimerPlazo,
                    mesesEntrePlazos = p.MesesEntrePlazos,
                    descuentoPP = p.DtoProntoPago,
                    financiacion = p.Financiacion
                }).ToListAsync();

            // Si el cliente es CR no se puede poner otro plazo de pago
            if (clienteBuscado == null || clienteBuscado.CondPagoClientes.Where(c => c.PlazosPago.Trim() == Constantes.PlazosPago.CONTADO_RIGUROSO).Any()) {
                plazosPago = plazosPago.Where(p => p.plazoPago == Constantes.PlazosPago.CONTADO_RIGUROSO || p.plazoPago == Constantes.PlazosPago.PREPAGO).ToList();
                return Ok(plazosPago);
            } 

            // Si el cliente tiene impagados o facturas vencidas, solo admitimos formas de pago de contado
            DateTime fechaDesdeVencida = System.DateTime.Today;
            DateTime diaLaborableAnterior = CalcularDiaLaborableAnterior(fechaDesdeVencida);
            // Carlos 11/12/26: la deuda del cliente, solo en las empresas 1 y 3 (EmpresasDeLaDeuda); lo pendiente en otras (la 4) no cuenta.
            string[] empresasDeuda = EmpresasDeLaDeuda.Todas;
            ExtractoCliente impagado = db.ExtractosCliente.Where(e => e.Número == cliente && empresasDeuda.Contains(e.Empresa) && e.ImportePdte > 0 && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.IMPAGADO).FirstOrDefault();
            // NestoAPI#815: sin las facturas contra reembolso pendientes de que la agencia entregue el pedido.
            bool tieneDeudaVencida = CarteraVencida(cliente, fechaDesdeVencida, diaLaborableAnterior).Any();

            if (impagado != null || tieneDeudaVencida)
            {
                plazosPago = plazosPago.Where(p => p.diasPrimerPlazo == 0 && p.mesesPrimerPlazo == 0 && p.numeroPlazos == 1).ToList();
                return Ok(plazosPago);
            }

            bool tuvoImpagados = db.ExtractosCliente.Where(e => e.Número == cliente && empresasDeuda.Contains(e.Empresa) && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.IMPAGADO).Any();
            bool tieneSuficientesRecibos = db.ExtractosCliente.Where(e => e.Número == cliente && empresasDeuda.Contains(e.Empresa) && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.PAGO && e.CCC != null).Take(10).Count() == 10;
            DateTime haceUnAnno = DateTime.Today.AddYears(-1);
            bool tieneSuficienteAntiguedad = db.ExtractosCliente.Where(e => e.Número == cliente && empresasDeuda.Contains(e.Empresa) && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.PAGO && e.CCC != null && e.Fecha > haceUnAnno).Any();

            // Si el cliente nunca ha tenido un impagado, nos compra hace tiempo y ya se le han girado varios recibos, dejamos financiar hasta 6 meses
            // En estos dos últimos casos aceptamos cualquier forma de pago que haya en la ficha del cliente, para dar flexibilidad y que se puedan hacer excepciones
            if (!tuvoImpagados && tieneSuficienteAntiguedad && tieneSuficientesRecibos)
            {
                plazosPago = plazosPago.Where(p => (p.numeroPlazos <= 6 && p.financiacion <= 105) || clienteBuscado.CondPagoClientes.Select(c => c.PlazosPago?.Trim()).Contains(p.plazoPago)).ToList();
                return Ok(plazosPago);
            }
            else
            {
                plazosPago = plazosPago.Where(p => (p.numeroPlazos <= 3 && p.financiacion <= 60) || clienteBuscado.CondPagoClientes.Select(c => c.PlazosPago?.Trim()).Contains(p.plazoPago)).ToList();
                return Ok(plazosPago);
            }
        }

        [ResponseType(typeof(PlazoPagoDTO))]
        [AutorizadoOApiKey("ApiKeyPrestashop", "X-API-KEY")]
        public async Task<IHttpActionResult> GetPlazosPago(string empresa, string cliente, string formaPago, decimal totalPedido)
        {
            // NestoAPI#500: BuscarPrincipal en vez de SingleOrDefault: con dos fichas principales
            // (79 clientes lo estaban) esto devolvía un 500 en vez de los plazos de pago.
            Cliente clienteBuscado = db.Clientes.Include(p => p.CondPagoClientes).BuscarPrincipal(empresa, cliente);

            IHttpActionResult result = await GetPlazosPago(empresa, cliente).ConfigureAwait(false);
            
            if (!(result is OkNegotiatedContentResult<List<PlazoPagoDTO>> okResult))
            {
                return BadRequest("La solicitud es incorrecta o incompleta.");
            }

            var plazosPago = okResult.Content;

            // NestoAPI#458: la regla de los 150 EUR por efecto vive en PoliticaImporteMinimoEfecto y
            // la comparte CondicionesPago (tienda y app). Antes estaba inline aqui y con un catch
            // que, si el filtro lanzaba, devolvia la lista SIN filtrar (#396); la politica es pura
            // y no lanza, asi que el catch sobra.
            List<PoliticaImporteMinimoEfecto.CondicionFicha> ficha = AFicha(clienteBuscado?.CondPagoClientes);
            var plazosPagoCliente = PoliticaImporteMinimoEfecto.CondicionesQueAplican(ficha, totalPedido);

            if (formaPago == Constantes.FormasPago.EFECTIVO)
            {
                plazosPago = plazosPago.Where(p => p.numeroPlazos == 1 && p.diasPrimerPlazo == 0 && p.mesesPrimerPlazo == 0 || plazosPagoCliente.Any(c => c.PlazosPago?.Trim() == p.plazoPago)).ToList();
            }

            plazosPago = PoliticaImporteMinimoEfecto.Filtrar(plazosPago, totalPedido, ficha);

            return Ok(plazosPago);
        }

        [HttpGet]
        [Route("ConInfoDeuda")]
        [ResponseType(typeof(PlazosPagoResponse))]
        [AutorizadoOApiKey("ApiKeyPrestashop", "X-API-KEY")]
        public async Task<IHttpActionResult> GetPlazosPagoConInfoDeuda(string empresa, string cliente)
        {
            // Reutiliza la lógica existente obteniendo el resultado
            IHttpActionResult result = await GetPlazosPago(empresa, cliente);

            if (!(result is OkNegotiatedContentResult<List<PlazoPagoDTO>> okResult))
            {
                return result; // Si hubo error, lo propagamos
            }

            var plazosPago = okResult.Content;
            var infoDeuda = ObtenerInfoDeuda(cliente);

            // Si el cliente tiene deuda vencida o impagados, recomendar PRE (prepago)
            // En caso contrario, no hay recomendación específica (el frontend usará el valor del cliente)
            string plazoPagoRecomendado = null;
            if (infoDeuda.TieneImpagados || infoDeuda.TieneDeudaVencida)
            {
                plazoPagoRecomendado = Constantes.PlazosPago.PREPAGO;
            }

            return Ok(new PlazosPagoResponse
            {
                PlazosPago = plazosPago,
                InfoDeuda = infoDeuda,
                PlazoPagoRecomendado = plazoPagoRecomendado
            });
        }

        /// <summary>
        /// Condiciones de pago que se le pueden ofrecer a un cliente.
        /// </summary>
        /// <param name="canal">
        /// NestoAPI#436: canal desde el que se pide (hoy solo <c>APP</c>, la app móvil). Sin canal
        /// se devuelve la política general de siempre, que es la que usan Nesto y NestoApp. La
        /// política de cada canal vive en <see cref="PoliticaPagoCanal"/> para que el selector y
        /// el endpoint que crea el pedido no puedan acabar aplicando reglas distintas.
        /// </param>
        [HttpGet]
        [Route("CondicionesPago")]
        [ResponseType(typeof(CondicionesPagoResponse))]
        [AutorizadoOApiKey("ApiKeyPrestashop", "X-API-KEY")]
        /// <param name="totalPedido">
        /// NestoAPI#458: importe del pedido. Si viene, se aplican los 150 EUR por efecto
        /// (PoliticaImporteMinimoEfecto) DESPUES de la politica del canal, como en GET api/PlazosPago
        /// con importe. Sin el, comportamiento de siempre (TNV no lo manda todavia).
        /// </param>
        public async Task<IHttpActionResult> GetCondicionesPago(string empresa, string cliente, string canal = null, decimal? totalPedido = null)
        {
            // Obtener plazos de pago
            IHttpActionResult resultPlazos = await GetPlazosPago(empresa, cliente);
            if (!(resultPlazos is OkNegotiatedContentResult<List<PlazoPagoDTO>> okPlazos))
            {
                return resultPlazos;
            }
            var plazosPago = okPlazos.Content;

            // Obtener info de deuda
            var infoDeuda = ObtenerInfoDeuda(cliente);

            // Obtener formas de pago y filtrar según deuda
            var formasPago = await ObtenerFormasPagoFiltradas(empresa, cliente, infoDeuda);

            // Determinar recomendaciones
            string plazoPagoRecomendado = null;
            string formaPagoRecomendada = null;

            if (infoDeuda.TieneImpagados || infoDeuda.TieneDeudaVencida)
            {
                plazoPagoRecomendado = Constantes.PlazosPago.PREPAGO;
                // Recomendar efectivo como primera opción segura
                formaPagoRecomendada = Constantes.FormasPago.EFECTIVO;
            }

            CondicionesPagoResponse condiciones = new CondicionesPagoResponse
            {
                PlazosPago = plazosPago,
                FormasPago = formasPago,
                InfoDeuda = infoDeuda,
                PlazoPagoRecomendado = plazoPagoRecomendado,
                FormaPagoRecomendada = formaPagoRecomendada
            };

            if (PoliticaPagoCanal.EsApp(canal))
            {
                condiciones = PoliticaPagoCanal.AplicarPoliticaApp(condiciones, LeerCondicionesFicha(empresa, cliente));
            }

            if (totalPedido.HasValue)
            {
                List<CondPagoCliente> condicionesCliente = db.CondPagoClientes
                    .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente)
                    .ToList();
                condiciones = PoliticaImporteMinimoEfecto.AplicarSiHayImporte(condiciones, totalPedido, AFicha(condicionesCliente));
            }

            return Ok(condiciones);
        }

        /// <summary>
        /// NestoAPI#436: formas y plazos de pago que el cliente tiene en su ficha. En la app son
        /// los únicos con los que se le puede ofrecer crédito.
        /// </summary>
        /// <summary>NestoAPI#458: CondPagoClientes reducido a lo que necesita la regla del importe.</summary>
        private static List<PoliticaImporteMinimoEfecto.CondicionFicha> AFicha(IEnumerable<CondPagoCliente> condiciones)
        {
            return (condiciones ?? Enumerable.Empty<CondPagoCliente>())
                .Select(c => new PoliticaImporteMinimoEfecto.CondicionFicha { PlazosPago = c.PlazosPago, ImporteMinimo = c.ImporteMínimo })
                .ToList();
        }

        private PoliticaPagoCanal.CondicionesFicha LeerCondicionesFicha(string empresa, string cliente)
        {
            List<CondPagoCliente> condicionesCliente = db.CondPagoClientes
                .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente)
                .ToList();

            // NestoAPI#436: el CCC de la ficha principal, que es la que se usa para crear el pedido
            // de la app. Sin él no se puede ofrecer una forma de pago domiciliada.
            string ccc = db.Clientes
                .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.ClientePrincipal)
                .Select(c => c.CCC)
                .FirstOrDefault();

            return new PoliticaPagoCanal.CondicionesFicha
            {
                FormasPago = condicionesCliente.Select(c => c.FormaPago).Where(f => f != null).ToList(),
                PlazosPago = condicionesCliente.Select(c => c.PlazosPago).Where(p => p != null).ToList(),
                Ccc = ccc
            };
        }

        private async Task<List<FormaPagoDTO>> ObtenerFormasPagoFiltradas(string empresa, string cliente, InfoDeudaClienteDTO infoDeuda)
        {
            // Cargar todas las formas de pago estándar
            var formasPago = await db.FormasPago
                .Where(l => l.Empresa == empresa && !l.BloquearPagos && l.Número != "TAL")
                .Select(f => new FormaPagoDTO
                {
                    formaPago = f.Número.Trim(),
                    descripcion = f.Descripción.Trim(),
                    bloquearPagos = f.BloquearPagos,
                    cccObligatorio = f.CCCObligatorio
                })
                .ToListAsync();

            // Si el cliente no tiene ningún CCC, quitar las formas de pago que requieran CCC
            CCC ccc = db.CCCs.Where(c => c.Empresa == empresa && c.Cliente == cliente && c.Estado >= 0).FirstOrDefault();
            if (ccc == null)
            {
                formasPago = formasPago.Where(f => f.cccObligatorio == false).ToList();
            }

            // Si el cliente tiene deuda (impagados o vencida), solo permitir formas de pago seguras
            if (infoDeuda.TieneImpagados || infoDeuda.TieneDeudaVencida)
            {
                formasPago = formasPago
                    .Where(f => Constantes.FormasPago.FORMAS_PAGO_SEGURAS.Contains(f.formaPago))
                    .ToList();
            }

            return formasPago;
        }

        /*
        // GET: api/PlazosPago/5
        [ResponseType(typeof(PlazoPago))]
        public async Task<IHttpActionResult> GetPlazoPago(string id)
        {
            PlazoPago plazoPago = await db.PlazosPago.FindAsync(id);
            if (plazoPago == null)
            {
                return NotFound();
            }

            return Ok(plazoPago);
        }

        // PUT: api/PlazosPago/5
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> PutPlazoPago(string id, PlazoPago plazoPago)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            if (id != plazoPago.Empresa)
            {
                return BadRequest();
            }

            db.Entry(plazoPago).State = EntityState.Modified;

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!PlazoPagoExists(id))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }

            return StatusCode(HttpStatusCode.NoContent);
        }

        // POST: api/PlazosPago
        [ResponseType(typeof(PlazoPago))]
        public async Task<IHttpActionResult> PostPlazoPago(PlazoPago plazoPago)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            db.PlazosPago.Add(plazoPago);

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                if (PlazoPagoExists(plazoPago.Empresa))
                {
                    return Conflict();
                }
                else
                {
                    throw;
                }
            }

            return CreatedAtRoute("DefaultApi", new { id = plazoPago.Empresa }, plazoPago);
        }

        // DELETE: api/PlazosPago/5
        [ResponseType(typeof(PlazoPago))]
        public async Task<IHttpActionResult> DeletePlazoPago(string id)
        {
            PlazoPago plazoPago = await db.PlazosPago.FindAsync(id);
            if (plazoPago == null)
            {
                return NotFound();
            }

            db.PlazosPago.Remove(plazoPago);
            await db.SaveChangesAsync();

            return Ok(plazoPago);
        }
        */

        internal InfoDeudaClienteDTO ObtenerInfoDeuda(string cliente)
        {
            DateTime fechaDesdeVencida = System.DateTime.Today;
            DateTime diaLaborableAnterior = CalcularDiaLaborableAnterior(fechaDesdeVencida);

            // Buscar impagados (Carlos 11/12/26: solo en las empresas 1 y 3, EmpresasDeLaDeuda)
            string[] empresasDeuda = EmpresasDeLaDeuda.Todas;
            var impagados = db.ExtractosCliente
                .Where(e => e.Número == cliente
                    && empresasDeuda.Contains(e.Empresa)
                    && e.ImportePdte > 0
                    && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.IMPAGADO)
                .ToList();

            // Buscar cartera vencida (excluyendo impagados, efectos pendientes de remesar y, NestoAPI#815, facturas
            // contra reembolso cuyo pedido la agencia aún no ha entregado)
            List<ExtractoCliente> deudasVencidas = CarteraVencida(cliente, fechaDesdeVencida, diaLaborableAnterior);

            bool tieneImpagados = impagados.Any();
            bool tieneDeudaVencida = deudasVencidas.Any();
            decimal? importeImpagados = tieneImpagados ? impagados.Sum(e => e.ImportePdte) : (decimal?)null;
            decimal? importeDeudaVencida = tieneDeudaVencida ? deudasVencidas.Sum(e => e.ImportePdte) : (decimal?)null;
            int? diasVencimiento = null;
            string motivoRestriccion = null;

            if (tieneDeudaVencida)
            {
                var deudaMasAntigua = deudasVencidas.First();
                diasVencimiento = (DateTime.Today - deudaMasAntigua.FechaVto)?.Days;
                motivoRestriccion = "Cartera vencida";
            }

            if (tieneImpagados)
            {
                motivoRestriccion = tieneDeudaVencida ? "Impagados y cartera vencida" : "Impagados";
            }

            return new InfoDeudaClienteDTO
            {
                TieneDeudaVencida = tieneDeudaVencida,
                ImporteDeudaVencida = importeDeudaVencida,
                DiasVencimiento = diasVencimiento,
                TieneImpagados = tieneImpagados,
                ImporteImpagados = importeImpagados,
                MotivoRestriccion = motivoRestriccion
            };
        }

        /// <summary>
        /// Cartera vencida del cliente, de la más antigua a la más moderna: lo pendiente con el vencimiento pasado, sin los
        /// impagados (van aparte), sin los efectos que aún no se han podido remesar y, NestoAPI#815, sin las facturas contra
        /// reembolso cuyo pedido la agencia aún no ha entregado (reembolso diferido, #742: se contabiliza al entregar).
        /// La usan GetPlazosPago (solo contado/prepago) y ObtenerInfoDeuda (InfoDeuda, formas de pago, política del canal).
        /// </summary>
        private List<ExtractoCliente> CarteraVencida(string cliente, DateTime fechaDesdeVencida, DateTime diaLaborableAnterior)
        {
            // Carlos 11/12/26: solo las empresas 1 y 3 (EmpresasDeLaDeuda); lo pendiente en otras (la 4) no es cartera vencida.
            string[] empresasDeuda = EmpresasDeLaDeuda.Todas;
            List<ExtractoCliente> vencidas = db.ExtractosCliente
                .Where(e => e.Número == cliente
                    && empresasDeuda.Contains(e.Empresa)
                    && e.ImportePdte > 0
                    && e.FechaVto < fechaDesdeVencida
                    && !(e.FechaVto == e.Fecha && e.FechaVto >= diaLaborableAnterior)
                    && e.TipoApunte != Constantes.ExtractosCliente.TiposApunte.IMPAGADO)
                .OrderBy(e => e.FechaVto)
                .ToList();
            if (!vencidas.Any())
            {
                return vencidas;
            }
            IDictionary<string, int> pendientesDeEntrega = facturasConReembolsoPendiente.Leer(vencidas.Select(e => e.Nº_Documento));
            if (pendientesDeEntrega.Count > 0)
            {
                vencidas = vencidas
                    .Where(e => string.IsNullOrWhiteSpace(e.Nº_Documento) || !pendientesDeEntrega.ContainsKey(e.Nº_Documento.Trim()))
                    .ToList();
            }
            // Pedido 934358 (Carlos 30/12/26): lo que no hemos girado nosotros porque el envío sigue sin confirmar la entrega, tampoco
            return recibosRetenidos.SinRetenidos(vencidas);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private bool PlazoPagoExists(string id)
        {
            return db.PlazosPago.Count(e => e.Empresa == id) > 0;
        }

        /// <summary>
        /// Calcula el día laborable anterior a la fecha dada, retrocediendo fines de semana y festivos.
        /// Se usa para no contar como vencidos efectos que aún no han podido ser remesados
        /// (no se remesa el mismo día de la factura, sino el siguiente día laborable).
        /// </summary>
        internal static DateTime CalcularDiaLaborableAnterior(DateTime fecha)
        {
            DateTime dia = fecha.AddDays(-1);
            while (GestorFestivos.EsFestivo(dia, ""))
            {
                dia = dia.AddDays(-1);
            }
            return dia;
        }
    }
}