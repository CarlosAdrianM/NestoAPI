using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using System.Web.Http.Description;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Models;

namespace NestoAPI.Controllers
{
    // Carlos 17/12/26: solo con token (ver docs/claude/plataforma-avisos.md)
    [Authorize]
    [NestoAPI.Infraestructure.Seguridad.CerradoAClientesTienda]
    public class PreContabilidadesController : ApiController
    {
        private NVEntities db = new NVEntities();
        private readonly IContabilidadService servicio = new ContabilidadService();
        private readonly GestorContabilidad gestorContabilidad;
        public PreContabilidadesController()
        {
            gestorContabilidad = new GestorContabilidad(servicio);
        }

        /// <summary>NestoAPI#615: sustituible en tests.</summary>
        internal EncoladorPropuestasSenales EncoladorPropuestas { get; set; } = new EncoladorPropuestasSenales();

        // GET: api/PreContabilidades
        public IQueryable<PreContabilidad> GetPreContabilidades()
        {
            return db.PreContabilidades;
        }

        // GET: api/PreContabilidades/5
        [ResponseType(typeof(PreContabilidad))]
        public async Task<IHttpActionResult> GetPreContabilidad(string id)
        {
            PreContabilidad preContabilidad = await db.PreContabilidades.FindAsync(id);
            if (preContabilidad == null)
            {
                return NotFound();
            }

            return Ok(preContabilidad);
        }

        // PUT: api/PreContabilidades/5
        [ResponseType(typeof(void))]
        public async Task<IHttpActionResult> PutPreContabilidad(int id, PreContabilidad preContabilidad)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            if (id != preContabilidad.Nº_Orden)
            {
                return BadRequest();
            }

            db.Entry(preContabilidad).State = EntityState.Modified;

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!PreContabilidadExists(id))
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

        // POST: api/PreContabilidades
        [ResponseType(typeof(int))]
        public async Task<IHttpActionResult> PostPreContabilidad([FromBody] dynamic parametros)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }
            try
            {
                List<PreContabilidad> lineas = parametros.lineas.ToObject<List<PreContabilidad>>();
                bool contabilizar = parametros.contabilizar;

                if (lineas is null || !lineas.Any())
                {
                    return BadRequest(ModelState);
                }

                int asiento;
                if (contabilizar)
                {
                    asiento = await gestorContabilidad.CrearLineasDiarioYContabilizar(lineas);
                    // NestoAPI#615: si es un cobro a cuenta de un cliente, se busca (en segundo plano) si es la señal de un
                    // evento. Con el interruptor Eventos:ProponerSenales apagado no hace nada; nunca falla la contabilización.
                    EncoladorPropuestas.TrasContabilizar(lineas, asiento);
                }
                else
                {
                    asiento = await gestorContabilidad.CrearLineasDiario(lineas);
                }

                return Ok(asiento);
            }
            catch (ArgumentException ex)
            {
                // Issue #284: error de validación (p. ej. FormaPago inexistente en línea de
                // cliente) → 400 con mensaje claro, en vez del 500 de SQL desde dentro del SP.
                // También el cobro en una ficha anulada (Carlos 28/12/26).
                return BadRequest(ex.Message);
            }
            catch (Exception ex)
            {
                throw new Exception("No se pudo contabilizar", ex);
            }
        }

        // DELETE: api/PreContabilidades/5
        [ResponseType(typeof(PreContabilidad))]
        public async Task<IHttpActionResult> DeletePreContabilidad(string id)
        {
            PreContabilidad preContabilidad = await db.PreContabilidades.FindAsync(id);
            if (preContabilidad == null)
            {
                return NotFound();
            }

            db.PreContabilidades.Remove(preContabilidad);
            await db.SaveChangesAsync();

            return Ok(preContabilidad);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }
            base.Dispose(disposing);
        }

        private bool PreContabilidadExists(int id)
        {
            return db.PreContabilidades.Count(e => e.Nº_Orden == id) > 0;
        }
    }
}