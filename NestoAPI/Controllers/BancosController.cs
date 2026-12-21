using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Seguridad;
using NestoAPI.Models;
using NestoAPI.Models.ApuntesBanco;
using NestoAPI.Models.Bancos;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;
using System.Transactions;
using System.Web.Http;
using System.Web.Http.Description;

namespace NestoAPI.Controllers
{
    public class BancosController : ApiController
    {
        private readonly NVEntities db;

        public BancosController()
        {
            db = new NVEntities();
            db.Configuration.LazyLoadingEnabled = false;
        }

        // Nesto#425: constructor para tests (patrón habitual de inyectar NVEntities).
        internal BancosController(NVEntities db)
        {
            this.db = db;
        }

        /// <summary>NestoAPI#615: sustituible en tests.</summary>
        internal Infraestructure.Eventos.EncoladorPropuestasSenales EncoladorPropuestas { get; set; } = new Infraestructure.Eventos.EncoladorPropuestasSenales();

        // GET: api/Bancos
        public IQueryable<Banco> GetBancos()
        {
            return db.Bancos;
        }

        // Nesto#425: lista ligera por empresa para el SelectorBanco (combo con nombre);
        // el GET sin parámetros de arriba devuelve las entidades enteras de TODAS las empresas.
        [HttpGet]
        [Route("api/Bancos/Selector")]
        [ResponseType(typeof(List<BancoSelectorDTO>))]
        public async Task<IHttpActionResult> GetBancosSelector(string empresa)
        {
            List<Banco> bancos = await db.Bancos
                .Where(b => b.Empresa == empresa)
                .OrderBy(b => b.Número)
                .ToListAsync()
                .ConfigureAwait(false);

            return Ok(bancos.Select(b => new BancoSelectorDTO
            {
                Numero = b.Número?.Trim(),
                Nombre = b.Descripción?.Trim(),
                Entidad = b.Entidad?.Trim(),
                Sucursal = b.Sucursal?.Trim()
            }).ToList());
        }
        // GET: api/Bancos/5
        [ResponseType(typeof(Banco))]
        public async Task<IHttpActionResult> GetBanco(string empresa, string codigoBanco)
        {
            Banco banco = await db.Bancos.SingleAsync(b => b.Empresa == empresa && b.Número == codigoBanco);
            return banco == null ? NotFound() : (IHttpActionResult)Ok(banco);
        }

        // GET: api/Bancos/5
        [ResponseType(typeof(Banco))]
        public async Task<IHttpActionResult> GetBanco(string entidad, string oficina, string cuenta)
        {
            Banco banco = await db.Bancos.SingleAsync(b => b.Entidad == entidad && b.Sucursal == oficina && b.Nº_Cuenta == cuenta);
            return banco == null ? NotFound() : (IHttpActionResult)Ok(banco);
        }

        // GET: api/Banco/5
        [ResponseType(typeof(List<ApunteBancarioDTO>))]
        public async Task<IHttpActionResult> GetBanco(string empresa, string codigoBanco, DateTime fechaDesde, DateTime fechaHasta)
        {
            DateTime fechaHastaMenor = fechaHasta.AddDays(1);
            try
            {
                Banco banco = db.Bancos.Where(b => b.Empresa == empresa && b.Número == codigoBanco).Single();
                if (banco == null)
                {
                    return NotFound();
                }

                // Filtrar FicherosCuaderno43 por entidad, oficina y número de cuenta
                IQueryable<ApunteBancarioDTO> apuntesQuery = db.FicherosCuaderno43
                    .Where(f => f.ClaveEntidad == banco.Entidad && f.ClaveOficina == banco.Sucursal && f.NumeroCuenta == banco.Nº_Cuenta)
                    .SelectMany(f => f.ApuntesBancarios)
                    .Where(a => a.FechaOperacion >= fechaDesde && a.FechaOperacion < fechaHastaMenor)
                    .Select(a => new ApunteBancarioDTO
                    {
                        Id = a.Id,
                        ClaveOficinaOrigen = a.ClaveOficinaOrigen,
                        FechaOperacion = a.FechaOperacion,
                        FechaValor = a.FechaValor,
                        ConceptoComun = a.ConceptoComun,
                        ConceptoPropio = a.ConceptoPropio,
                        ClaveDebeOHaberMovimiento = a.ClaveDebeOHaberMovimiento,
                        ImporteMovimiento = a.ImporteMovimiento,
                        NumeroDocumento = a.NumeroDocumento,
                        Referencia1 = a.Referencia1,
                        Referencia2 = a.Referencia2,
                        // Mapeo de relaciones
                        RegistrosConcepto = a.RegistroComplementarioConceptoes.Select(rc => new ConceptoComplementario
                        {
                            CodigoDatoConcepto = rc.CodigoDato,
                            Concepto = rc.Concepto,
                            Concepto2 = rc.Concepto2
                        }).ToList(),

                        ImporteEquivalencia = a.RegistroComplementarioEquivalencias.Select(re => new EquivalenciaDivisas
                        {
                            CodigoDatoEquivalencia = re.CodigoDato,
                            ClaveDivisaOrigen = re.ClaveDivisaOrigen,
                            ImporteEquivalencia = re.ImporteEquivalencia,
                        }).FirstOrDefault()
                    });

                List<ApunteBancarioDTO> apuntesBancariosDTO = await apuntesQuery.ToListAsync();

                // 23/09/26: lo punteado de TODOS los apuntes en una consulta agrupada (antes eran dos
                // consultas por apunte: ~10 s para abrir La Caixa con 555 apuntes).
                Dictionary<int, decimal> punteado = await SumasPunteo
                    .PorApunteBancoAsync(db.ConciliacionesBancariasPunteos, apuntesBancariosDTO.Select(a => a.Id))
                    .ConfigureAwait(false);

                // Realizar la conversión después de obtener los resultados
                foreach (ApunteBancarioDTO apunte in apuntesBancariosDTO)
                {
                    apunte.TextoConceptoComun = GestorContabilidad.ObtenerTextoConceptoComun(apunte.ConceptoComun);
                    decimal sumaPunteada = SumasPunteo.SumaDe(punteado, apunte.Id);
                    apunte.EstadoPunteo = sumaPunteada == apunte.ImporteConSigno ? EstadoPunteo.CompletamentePunteado :
                        sumaPunteada != 0 ? EstadoPunteo.ParcialmentePunteado : EstadoPunteo.SinPuntear;
                }

                return Ok(apuntesBancariosDTO.OrderBy(a => a.FechaOperacion).ThenBy(a => a.Id));
            }
            catch (Exception ex)
            {
                throw ex;
            }
        }

        /*
        // PUT: api/Bancos/5
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> PutBanco(string id, Banco banco)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            if (id != banco.Empresa)
            {
                return BadRequest();
            }

            db.Entry(banco).State = EntityState.Modified;

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!BancoExists(id))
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
        */


        // POST: api/Bancos/CargarFichero
        [HttpPost]
        [Route("api/Bancos/CargarFichero")]
        [ResponseType(typeof(ContenidoCuaderno43))]
        public async Task<IHttpActionResult> CargarFichero([FromBody] dynamic contenidoUsuario)
        {
            // Acceder a los datos del tipo anónimo
            string contenido = contenidoUsuario.Contenido;
            string usuario = contenidoUsuario.Usuario;
            try
            {
                ContenidoCuaderno43 apuntes = await GestorContabilidad.LeerCuaderno43(contenido);
                apuntes.Usuario = usuario;
                ContabilidadService servicio = new ContabilidadService();
                GestorContabilidad gestorContabilidad = new GestorContabilidad(servicio);
                _ = await gestorContabilidad.PersistirCuaderno43(apuntes);
                return Ok(apuntes);
            }
            catch (Infraestructure.Exceptions.NestoBusinessException)
            {
                // Error de negocio con motivo (banco no dado de alta, fichero vacío o repetido):
                // debe llegar como 400 con su mensaje, no envuelto en un 500 genérico.
                throw;
            }
            catch (Exception ex)
            {
                throw new Exception("Error al cargar el fichero de movimientos", ex);
            }
        }

        // POST: api/Bancos/CargarFichero
        [HttpPost]
        [Route("api/Bancos/CargarFicheroTarjetas")]
        [ResponseType(typeof(List<MovimientoTPVDTO>))]
        public async Task<IHttpActionResult> CargarFicheroTarjetas([FromBody] dynamic contenidoUsuario)
        {
            // Acceder a los datos del tipo anónimo
            string contenido = contenidoUsuario.Contenido;
            string usuario = contenidoUsuario.Usuario;

            List<MovimientoTPVDTO> movimientosTPV = GestorContabilidad.LeerMovimientosTPV(contenido, usuario);
            if (movimientosTPV != null && movimientosTPV.Any())
            {
                using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
                {
                    ContabilidadService servicio = new ContabilidadService();
                    GestorContabilidad gestorContabilidad = new GestorContabilidad(servicio);
                    // Fichero repetido (04/12/26): NestoBusinessException → 400 con su mensaje, sin guardar ni contabilizar.
                    await gestorContabilidad.CargarMovimientosTPV(movimientosTPV);
                    scope.Complete();
                }
            }

            return Ok(movimientosTPV);
        }


        [HttpGet]
        [Route("api/Bancos/LeerPrepagoPendientePorImporte")]
        [ResponseType(typeof(List<Prepago>))]
        public async Task<IHttpActionResult> LeerPrepagoPendientePorImporte(decimal importe)
        {
            IQueryable<Prepago> prepagos = db.Prepagos.Where(p => p.Factura == null && p.Importe == importe);
            return Ok(prepagos);
        }


        [HttpGet]
        [Route("api/Bancos/LeerMovimientosTPV")]
        [ResponseType(typeof(List<MovimientoTPVDTO>))]
        public async Task<IHttpActionResult> LeerMovimientosTPV(DateTime fechaCaptura, string tipoDatafono)
        {
            ContabilidadService servicio = new ContabilidadService();
            List<MovimientoTPVDTO> movimientos = await servicio.LeerMovimientosTPV(fechaCaptura, tipoDatafono);
            return Ok(movimientos);
        }

        [HttpGet]
        [Route("api/Bancos/LeerProveedorPorNif")]
        [ResponseType(typeof(string))]
        public async Task<IHttpActionResult> LeerProveedorPorNif(string nifProveedor)
        {
            ContabilidadService servicio = new ContabilidadService();
            string proveedor = await servicio.LeerProveedorPorNif(nifProveedor);
            return Ok(proveedor);
        }

        [HttpGet]
        [Route("api/Bancos/LeerProveedorPorNombre")]
        [ResponseType(typeof(string))]
        public async Task<IHttpActionResult> LeerProveedorPorNombre(string nombreProveedor)
        {
            ContabilidadService servicio = new ContabilidadService();
            string proveedor = await servicio.LeerProveedorPorNombre(nombreProveedor);
            return Ok(proveedor);
        }

        [HttpGet]
        [Route("api/Bancos/PagoPendienteUnico")]
        [ResponseType(typeof(ExtractoProveedorDTO))]
        public async Task<IHttpActionResult> PagoPendienteUnico(string proveedor, decimal importe)
        {
            ContabilidadService servicio = new ContabilidadService();
            ExtractoProveedorDTO pagoPendiente = await servicio.PagoPendienteUnico(proveedor, importe);
            return Ok(pagoPendiente);
        }

        /// <summary>Carlos 02/12/26: sustituible en tests.</summary>
        internal Func<ServicioSubvencionesCurso> CrearServicioSubvenciones { get; set; } = () => new ServicioSubvencionesCurso();

        /// <summary>
        /// Carlos 02/12/26: los datos para que la regla del cuadre de banco de Nesto contabilice el cobro de una subvención de curso de la
        /// Comunidad de Madrid (texto del banco «… EST FCCC/2026/9543 - L2 - …»): pagos anteriores del expediente en la 47080001, curso,
        /// subvención, número de pago, porcentaje (25 % o 35 %), concepto propuesto y si es contabilizable. Solo los pagos 1 y 2; el final,
        /// siempre a mano. Solo lectura (<see cref="ReglaPagoSubvencionCurso"/>). El controlador no lleva [Authorize]: este endpoint, nuevo,
        /// sí (y cerrado a clientes de la tienda).
        /// GET api/Bancos/SubvencionExpediente?empresa=1&amp;expediente=2026/9543&amp;importe=28460.25
        /// </summary>
        [HttpGet]
        [Authorize]
        [CerradoAClientesTienda]
        [Route("api/Bancos/SubvencionExpediente")]
        [ResponseType(typeof(SubvencionExpedienteDTO))]
        public async Task<IHttpActionResult> GetSubvencionExpediente(string expediente, decimal importe, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (importe <= 0)
            {
                return BadRequest("El importe del cobro tiene que ser mayor que cero.");
            }
            SubvencionExpedienteDTO resultado = await CrearServicioSubvenciones().Leer(empresa, expediente, importe).ConfigureAwait(false);
            if (resultado == null)
            {
                return BadRequest($"«{expediente}» no es un expediente (se espera AAAA/NNNN, como 2026/9543).");
            }
            return Ok(resultado);
        }

        /// <summary>Carlos 09/12/26: sustituible en tests.</summary>
        internal Func<Infraestructure.PedidosCompra.FacturasMeta.ServicioPagoMetaPendiente> CrearServicioPagoMeta { get; set; } =
            () => new Infraestructure.PedidosCompra.FacturasMeta.ServicioPagoMetaPendiente(
                new Infraestructure.PedidosCompra.FacturasMeta.LectorPagoMetaPendienteSql(), FacturasProveedorController.LeerParametros);

        /// <summary>
        /// Carlos 09/12/26: los datos para que la regla del cuadre de banco de Nesto pague una factura de Meta registrada desde su PDF
        /// (POST api/FacturasProveedor/Meta): dado el importe y la fecha de un cargo de PayPal, la cartera PENDIENTE del proveedor de Meta
        /// (Compras.FacturasMeta.Proveedor, 1252) de ese importe exacto (con cualquier signo) y con fecha a ±5 días; la más cercana, o todas
        /// y «Dudoso» si hay varias igual de cercanas, con su nº de orden del extracto del proveedor. Solo lectura, una consulta.
        /// GET api/Bancos/PagoMetaPendiente?importe=-50.27&amp;fecha=2026-11-26
        /// </summary>
        [HttpGet]
        [Authorize]
        [CerradoAClientesTienda]
        [Route("api/Bancos/PagoMetaPendiente")]
        [ResponseType(typeof(Infraestructure.PedidosCompra.FacturasMeta.PagoMetaPendienteDTO))]
        public async Task<IHttpActionResult> GetPagoMetaPendiente(decimal importe, DateTime fecha, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (importe == 0)
            {
                return BadRequest("El importe del cargo no puede ser cero.");
            }
            return Ok(await CrearServicioPagoMeta().Buscar(empresa, importe, fecha).ConfigureAwait(false));
        }

        /// <summary>Carlos 21/12/26: sustituible en tests.</summary>
        internal Func<ServicioEmbargoNominaPendiente> CrearServicioEmbargoNomina { get; set; } = () => new ServicioEmbargoNominaPendiente();

        /// <summary>
        /// Carlos 21/12/26: para que la regla del cuadre de banco de Nesto (ReglaEmbargo) reconozca el embargo de nómina con el formato nuevo
        /// del banco (17/016, «01600054DIS / TRIBUTOS», sin nombre ni expediente, como cualquier tributo municipal): dado el importe y la fecha
        /// del cargo, si en la 46500004 hay UN embargo de nómina («Embargo …» al Haber) de ese importe sin saldar entre 60 días antes y 5 días
        /// después, con su concepto para el asiento. Varios empleados con el mismo importe = «Dudoso», a mano. Solo lectura, una consulta
        /// (<see cref="ReglaEmbargoNominaPendiente"/>).
        /// GET api/Bancos/EmbargoNominaPendiente?empresa=1&amp;importe=-11.69&amp;fecha=2026-11-26
        /// </summary>
        [HttpGet]
        [Authorize]
        [CerradoAClientesTienda]
        [Route("api/Bancos/EmbargoNominaPendiente")]
        [ResponseType(typeof(EmbargoNominaPendienteDTO))]
        public async Task<IHttpActionResult> GetEmbargoNominaPendiente(decimal importe, DateTime fecha, string empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO)
        {
            if (importe == 0)
            {
                return BadRequest("El importe del cargo no puede ser cero.");
            }
            return Ok(await CrearServicioEmbargoNomina().Buscar(empresa, importe, fecha).ConfigureAwait(false));
        }

        [HttpPost]
        [Route("api/Bancos/PuntearApuntes")]
        [ResponseType(typeof(ContenidoCuaderno43))]
        public async Task<IHttpActionResult> PuntearApuntes([FromBody] dynamic datosPunteo)
        {
            // Acceder a los datos del tipo anónimo
            int? apunteBancoId = datosPunteo.ApunteBancoId;
            int? apunteContabilidadId = datosPunteo.ApunteContabilidadId;
            decimal importePunteo = datosPunteo.ImportePunteo;
            string simboloPunteo = datosPunteo.SimboloPunteo;
            int? grupoPunteo = datosPunteo.GrupoPunteo;
            string usuario = datosPunteo.Usuario;

            int punteo = await GestorContabilidad.PuntearApuntes(apunteBancoId, apunteContabilidadId, importePunteo, simboloPunteo, grupoPunteo, usuario);
            // NestoAPI#615: con el banco punteado ya se sabe el concepto de la transferencia; se busca (en segundo plano) si
            // es la señal de un evento. Con el interruptor Eventos:ProponerSenales apagado no hace nada; nunca falla el punteo.
            EncoladorPropuestas.TrasPuntear(apunteBancoId, apunteContabilidadId);
            return Ok(punteo);
        }

        [HttpGet]
        [Route("api/Bancos/NumeroRecibosRemesa")]
        [ResponseType(typeof(int))]
        public async Task<IHttpActionResult> NumeroRecibosRemesa(int remesa)
        {
            ContabilidadService servicio = new ContabilidadService();
            int numeroRecibos = await servicio.NumeroRecibosRemesa(remesa);
            return Ok(numeroRecibos);
        }

        [HttpGet]
        [Route("api/Bancos/SaldoFinal")]
        [ResponseType(typeof(decimal))]
        public async Task<IHttpActionResult> SaldoFinal(string entidad, string oficina, string cuenta, DateTime fecha)
        {
            ContabilidadService servicio = new ContabilidadService();
            decimal saldo = await servicio.SaldoFinal(entidad, oficina, cuenta, fecha);
            return Ok(saldo);
        }

        [HttpGet]
        [Route("api/Bancos/SaldoInicial")]
        [ResponseType(typeof(decimal))]
        public async Task<IHttpActionResult> SaldoInicial(string entidad, string oficina, string cuenta, DateTime fecha)
        {
            ContabilidadService servicio = new ContabilidadService();
            decimal saldo = await servicio.SaldoInicial(entidad, oficina, cuenta, fecha);
            return Ok(saldo);
        }

        /// <summary>
        /// Elimina el último registro de conciliación bancaria (Issue #77)
        /// </summary>
        [HttpDelete]
        [Route("api/Bancos/UltimaConciliacion")]
        [ResponseType(typeof(object))]
        public async Task<IHttpActionResult> DeshacerUltimaConciliacion()
        {
            ConciliacionBancariaPunteo ultimaConciliacion = await db.ConciliacionesBancariasPunteos
                .OrderByDescending(c => c.Id)
                .FirstOrDefaultAsync();

            if (ultimaConciliacion == null)
            {
                return NotFound();
            }

            // Guardamos los datos antes de eliminar para devolverlos
            var resultado = new
            {
                ultimaConciliacion.Id,
                ultimaConciliacion.ApunteBancoId,
                ultimaConciliacion.ApunteContabilidadId,
                ultimaConciliacion.ImportePunteado,
                ultimaConciliacion.SimboloPunteo,
                ultimaConciliacion.Usuario,
                ultimaConciliacion.FechaCreacion
            };

            db.ConciliacionesBancariasPunteos.Remove(ultimaConciliacion);
            await db.SaveChangesAsync();

            return Ok(resultado);
        }

        /// <summary>
        /// Elimina todas las conciliaciones bancarias asociadas a un apunte de contabilidad (Issue #285)
        /// Solo para usuarios del grupo Administración
        /// </summary>
        [HttpDelete]
        [Route("api/Bancos/ConciliacionPorApunte")]
        [ResponseType(typeof(List<object>))]
        public async Task<IHttpActionResult> DeshacerConciliacionPorApunte(int apunteContabilidadId, string usuario)
        {
            // Buscar todas las conciliaciones con ese ApunteContabilidadId
            List<ConciliacionBancariaPunteo> conciliaciones = await db.ConciliacionesBancariasPunteos
                .Where(c => c.ApunteContabilidadId == apunteContabilidadId)
                .ToListAsync();

            if (!conciliaciones.Any())
            {
                return Ok(new List<object>());
            }

            // Guardar los datos antes de eliminar para devolverlos y para auditoría
            var resultados = conciliaciones.Select(c => new
            {
                c.Id,
                c.ApunteBancoId,
                c.ApunteContabilidadId,
                c.ImportePunteado,
                c.SimboloPunteo,
                c.Usuario,
                c.FechaCreacion
            }).ToList();

            // Registrar en tabla Modificaciones para auditoría
            string jsonAnterior = Newtonsoft.Json.JsonConvert.SerializeObject(resultados);
            Modificacion modificacion = new Modificacion
            {
                Tabla = "ConciliacionesBancariasPunteos",
                Anterior = jsonAnterior,
                Nuevo = null,
                Usuario = usuario,
                Fecha = DateTime.Now
            };
            db.Modificaciones.Add(modificacion);

            // Eliminar las conciliaciones
            db.ConciliacionesBancariasPunteos.RemoveRange(conciliaciones);
            await db.SaveChangesAsync();

            return Ok(resultados);
        }

        /*
        // POST: api/Bancos
        [ResponseType(typeof(Banco))]
        public async Task<IHttpActionResult> PostBanco(Banco banco)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            db.Bancos.Add(banco);

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                if (BancoExists(banco.Empresa))
                {
                    return Conflict();
                }
                else
                {
                    throw;
                }
            }

            return CreatedAtRoute("DefaultApi", new { id = banco.Empresa }, banco);
        }

        // DELETE: api/Bancos/5
        [ResponseType(typeof(Banco))]
        public async Task<IHttpActionResult> DeleteBanco(string id)
        {
            Banco banco = await db.Bancos.FindAsync(id);
            if (banco == null)
            {
                return NotFound();
            }

            db.Bancos.Remove(banco);
            await db.SaveChangesAsync();

            return Ok(banco);
        }
        */

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private bool BancoExists(string empresa, string id)
        {
            return db.Bancos.Any(e => e.Empresa == empresa && e.Número == id);
        }
    }
}