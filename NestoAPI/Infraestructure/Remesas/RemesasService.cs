using NestoAPI.Models;
using NestoAPI.Models.Remesas;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Remesas
{
    public class RemesasService : IRemesasService
    {
        // Nesto#666: las gestiones de cada recibo devuelto (null = el lector de verdad, con la cadena de la configuración).
        private readonly Func<ModeloImpagados.ILectorAvisosImpagado> lectorAvisos;

        public RemesasService() : this(null)
        {
        }

        internal RemesasService(Func<ModeloImpagados.ILectorAvisosImpagado> lectorAvisos)
        {
            this.lectorAvisos = lectorAvisos ?? (() => ModeloImpagados.LectorAvisosImpagado.DesdeConfiguracion());
        }

        // Nesto#340 Fase 1C.14 slice 2: la tabla Remesas NO está mapeada en el EDMX de NestoAPI,
        // pero no hace falta mapearla (mismo patrón que Cargos/EstadosCCC/ExtractoInmovilizado):
        // SQL crudo aliasando la columna con acento a ASCII para materializar el DTO directamente.
        public async Task<List<RemesaDTO>> LeerRemesasAsync(string empresa, int? top)
        {
            using (NVEntities db = new NVEntities())
            {
                List<RemesaDTO> remesas = top.HasValue
                    ? await db.Database.SqlQuery<RemesaDTO>(
                        "SELECT TOP (@p1) [Número] AS Numero, Fecha, Importe, Banco FROM Remesas WHERE Empresa = @p0 ORDER BY [Número] DESC",
                        empresa, top.Value).ToListAsync().ConfigureAwait(false)
                    : await db.Database.SqlQuery<RemesaDTO>(
                        "SELECT [Número] AS Numero, Fecha, Importe, Banco FROM Remesas WHERE Empresa = @p0 ORDER BY [Número] DESC",
                        empresa).ToListAsync().ConfigureAwait(false);

                foreach (RemesaDTO remesa in remesas)
                {
                    remesa.Banco = remesa.Banco?.Trim();
                }
                return remesas;
            }
        }

        // Nesto#340 Fase 1C.14 slice 3: sustituye la lectura EF de DbContext.ExtractoCliente del
        // RemesasViewModel. TipoApunte 3 = pago (los efectos que van en la remesa).
        public async Task<List<MovimientoRemesaDTO>> LeerMovimientosAsync(string empresa, int remesa)
        {
            using (NVEntities db = new NVEntities())
            {
                List<ExtractoCliente> movimientos = await db.ExtractosCliente
                    .Where(e => e.Empresa == empresa && e.Remesa == remesa
                        && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.PAGO)
                    .OrderBy(e => e.Nº_Orden)
                    .ToListAsync()
                    .ConfigureAwait(false);

                // Se materializa y se proyecta en memoria para poder usar ?.Trim() (no traducible
                // por EF), igual que en Alquileres.
                return movimientos.Select(MapearMovimiento).ToList();
            }
        }

        // Nesto#340 Fase 1C.14 slice 4: asientos de impagados agrupados (TipoApunte 4), que el
        // RemesasViewModel calculaba con un GROUP BY de EF sobre ExtractoCliente.
        public async Task<List<ImpagadoRemesaDTO>> LeerImpagadosAsync(string empresa, int? top)
        {
            using (NVEntities db = new NVEntities())
            {
                IQueryable<ImpagadoRemesaDTO> consulta = db.ExtractosCliente
                    .Where(e => e.Empresa == empresa && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.IMPAGADO)
                    .GroupBy(e => new { e.Asiento, e.Fecha })
                    .OrderByDescending(g => g.Key.Asiento)
                    .Select(g => new ImpagadoRemesaDTO
                    {
                        Asiento = g.Key.Asiento,
                        Fecha = g.Key.Fecha,
                        Cuenta = g.Count()
                    });

                if (top.HasValue)
                {
                    consulta = consulta.Take(top.Value);
                }

                return await consulta.ToListAsync().ConfigureAwait(false);
            }
        }

        // Nesto#340 Fase 1C.14 slice 5: movimientos de un asiento de impagados (grid derecho).
        public async Task<List<MovimientoRemesaDTO>> LeerMovimientosImpagadoAsync(string empresa, int asiento)
        {
            using (NVEntities db = new NVEntities())
            {
                List<ExtractoCliente> movimientos = await db.ExtractosCliente
                    .Where(e => e.Empresa == empresa && e.Asiento == asiento
                        && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.IMPAGADO)
                    .OrderBy(e => e.Nº_Orden)
                    .ToListAsync()
                    .ConfigureAwait(false);

                List<MovimientoRemesaDTO> resultado = movimientos.Select(MapearMovimiento).ToList();
                // Nesto#666: cómo se avisó al cliente de cada recibo (una lectura para todo el asiento).
                AnadirAvisos(empresa, asiento, resultado, lectorAvisos);
                return resultado;
            }
        }

        /// <summary>
        /// Nesto#666: pone el aviso a cada recibo devuelto con UNA lectura de las gestiones del asiento. Si la lectura falla, ELMAH y
        /// los avisos a null: la lista sale igual (nunca un 500 por esto).
        /// </summary>
        internal static void AnadirAvisos(string empresa, int asiento, List<MovimientoRemesaDTO> movimientos,
            Func<ModeloImpagados.ILectorAvisosImpagado> lector)
        {
            if (movimientos == null || movimientos.Count == 0)
            {
                return;
            }
            ModeloImpagados.ReglaAvisoImpagado.Aplicar(movimientos, LeerGestiones(empresa, asiento, lector));
        }

        /// <summary>
        /// Carlos 23/12/26: lo mismo para las tareas de Planner del asiento (la persona a la que se asigna la tarea ve en ella si se
        /// llamó, se mandó un WhatsApp o solo el correo estándar, y las notas). Misma lectura y misma regla que la pestaña Impagados.
        /// </summary>
        internal static void AnadirAvisos(string empresa, int asiento, List<TareaImpagadoDTO> tareas,
            Func<ModeloImpagados.ILectorAvisosImpagado> lector)
        {
            if (tareas == null || tareas.Count == 0)
            {
                return;
            }
            Dictionary<int, List<ModeloImpagados.GestionImpagoDTO>> gestiones = LeerGestiones(empresa, asiento, lector);
            foreach (TareaImpagadoDTO tarea in tareas.Where(t => t != null))
            {
                tarea.Aviso = gestiones == null || ModeloImpagados.ReglaAvisoImpagado.EsApunteDeGastos(tarea.Concepto)
                    ? null
                    : ModeloImpagados.ReglaAvisoImpagado.Decidir(
                        gestiones.TryGetValue(tarea.Id, out List<ModeloImpagados.GestionImpagoDTO> suyas) ? suyas : null);
            }
        }

        /// <summary>Las gestiones de cada impagado del asiento; null si la lectura falla (a ELMAH, nunca un 500 por esto).</summary>
        private static Dictionary<int, List<ModeloImpagados.GestionImpagoDTO>> LeerGestiones(string empresa, int asiento,
            Func<ModeloImpagados.ILectorAvisosImpagado> lector)
        {
            try
            {
                return lector().Leer(empresa, asiento);
            }
            catch (System.Exception ex)
            {
                ElmahHelper.Log(new System.Exception(
                    $"[Aviso de impagados] No se han podido leer las gestiones del asiento {asiento} (empresa {empresa}): {ex.Message}", ex));
                return null;
            }
        }

        // NestoAPI#332: el selector núcleo+estrategias vive en SelectorEfectosCobrables
        // (compartido a futuro con la remesa de tarjetas #181).
        public async Task<List<EfectoCandidatoDTO>> LeerEfectosCandidatosSepaAsync(string empresa, System.DateTime? hasta = null)
        {
            using (NVEntities db = new NVEntities())
            {
                return await new SelectorEfectosCobrables(db).CandidatosSepa(empresa, hasta: hasta).ConfigureAwait(false);
            }
        }

        // NestoAPI#345: hoy + DiasAntelacionRemesa del usuario (default 1), saltando al
        // siguiente laborable (GestorFestivos: fines de semana + festivos nacionales/empresa).
        public async Task<System.DateTime> FechaCargoPropuestaAsync(string usuario)
        {
            int dias = 1;
            if (!string.IsNullOrWhiteSpace(usuario))
            {
                using (NVEntities db = new NVEntities())
                {
                    string usuarioSinDominio = usuario.Substring(usuario.IndexOf("\\") + 1).Trim();
                    ParametroUsuario parametro = await db.ParametrosUsuario.FirstOrDefaultAsync(p =>
                        p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO
                        && p.Usuario == usuarioSinDominio
                        && p.Clave == Parametros.Claves.DiasAntelacionRemesa)
                        .ConfigureAwait(false);
                    if (int.TryParse(parametro?.Valor?.Trim(), out int configurado))
                    {
                        dias = configurado;
                    }
                }
            }
            return CrearRemesaService.ProximaFechaCargo(System.DateTime.Today, dias,
                f => Models.RecursosHumanos.GestorFestivos.EsFestivo(f, Constantes.Almacenes.ALGETE));
        }

        public async Task<CrearRemesaResponse> CrearRemesaAsync(CrearRemesaRequest peticion, string usuario)
        {
            using (NVEntities db = new NVEntities())
            {
                CrearRemesaResponse respuesta = await new CrearRemesaService(db).CrearRemesa(peticion, usuario).ConfigureAwait(false);
                // NestoAPI#896 (EN SOMBRA): con la remesa ya creada y confirmada, se encola apuntar la probabilidad de devolución de
                // cada efecto. Solo encola (Hangfire) y nunca lanza: ni rompe ni retrasa la remesa. No se enseña nada a nadie.
                ModeloImpagados.SombraImpagosRemesa.AlCrearRemesa(peticion?.Empresa, respuesta?.NumeroRemesa ?? 0);
                return respuesta;
            }
        }

        // Nesto#340 Fase 1C.14 slice 6: único call site del SP que genera el XML SEPA. El SP
        // devuelve el fichero troceado en filas de texto (así lo consumía el VB con EF):
        // se concatena y se devuelve entero. Timeout largo: remesas grandes tardan.
        public async Task<string> CrearFicheroRemesaAsync(int remesa, string codigo, System.DateTime fechaCobro)
        {
            using (NVEntities db = new NVEntities())
            {
                db.Database.CommandTimeout = 600;

                // NestoAPI#368: el SP aborta si CUALQUIER cliente de la BD (esté o no en esta
                // remesa) tiene la Secuencia distinta entre contactos del mismo CCC. Saneamos
                // antes lo que es seguro (FRST/RCUR de la misma cuenta → RCUR) y lo demás se
                // convierte en un error accionable en vez de un 500 que solo se veía en ELMAH.
                await SanearSecuenciasCccAsync(db, remesa).ConfigureAwait(false);

                try
                {
                    List<string> lineas = await db.Database.SqlQuery<string>(
                        "EXEC prdCrearRemesaIso20022 @remesa, @codigo, @fechaCobro",
                        new System.Data.SqlClient.SqlParameter("@remesa", remesa),
                        new System.Data.SqlClient.SqlParameter("@codigo", codigo ?? string.Empty),
                        new System.Data.SqlClient.SqlParameter("@fechaCobro", fechaCobro))
                        .ToListAsync().ConfigureAwait(false);
                    return string.Concat(lineas);
                }
                catch (System.Exception ex) when (
                    ResolutorSecuenciasCcc.EsErrorDeSecuencias(ex.Message)
                    || ResolutorSecuenciasCcc.EsErrorDeSecuencias(ex.InnerException?.Message))
                {
                    // Red de seguridad: el raiserror del SP llega al usuario con instrucciones.
                    string motivo = ResolutorSecuenciasCcc.EsErrorDeSecuencias(ex.Message)
                        ? ex.Message
                        : ex.InnerException.Message;
                    throw new Exceptions.NestoBusinessException(
                        $"No se puede generar el fichero de la remesa {remesa}: {motivo} " +
                        "Unifica la Secuencia (FRST/RCUR) en las fichas CCC de ese cliente y vuelve a " +
                        "generar el fichero. OJO: ese cliente bloquea TODAS las remesas aunque no esté en esta.",
                        ex);
                }
            }
        }

        /// <summary>
        /// NestoAPI#368: replica el chequeo global del SP y lo resuelve ANTES de generar el
        /// fichero: FRST/RCUR de la misma cuenta se unifican a RCUR (mismo mandato, ya cobrado)
        /// con rastro en ELMAH; el resto de incoherencias paran con el detalle exacto.
        /// </summary>
        private static async Task SanearSecuenciasCccAsync(NVEntities db, int remesa)
        {
            List<CCC> incoherentes = await db.CCCs
                .Where(c => c.Estado >= 0 && c.Secuencia != null && db.CCCs.Any(i =>
                    i.Empresa == c.Empresa && i.Cliente == c.Cliente && i.Número == c.Número
                    && i.Contacto != c.Contacto && i.Estado >= 0 && i.Secuencia != null
                    && i.Secuencia != c.Secuencia))
                .ToListAsync().ConfigureAwait(false);
            if (!incoherentes.Any())
            {
                return;
            }

            ResolucionSecuencias resolucion = ResolutorSecuenciasCcc.Resolver(incoherentes.Select(c => new CccSecuencia
            {
                Empresa = c.Empresa,
                Cliente = c.Cliente,
                Ccc = c.Número,
                Contacto = c.Contacto,
                Secuencia = c.Secuencia,
                CuentaBancaria = $"{c.Pais}{c.DC_IBAN}{c.Entidad}{c.Oficina}{c.DC}{c.Nº_Cuenta}"
            }));

            if (resolucion.Errores.Any())
            {
                throw new Exceptions.NestoBusinessException(
                    $"No se puede generar el fichero de la remesa {remesa}. " +
                    string.Join(" | ", resolucion.Errores));
            }

            foreach (GrupoCccUnificar grupo in resolucion.UnificarARcur)
            {
                foreach (CCC ccc in incoherentes.Where(c => c.Empresa?.Trim() == grupo.Empresa
                    && c.Cliente?.Trim() == grupo.Cliente && c.Número?.Trim() == grupo.Ccc
                    && c.Secuencia?.Trim() == ResolutorSecuenciasCcc.FRST))
                {
                    ccc.Secuencia = ResolutorSecuenciasCcc.RCUR;
                }
                ElmahHelper.Log(new System.Exception(
                    $"Remesas (#368): unificada a RCUR la Secuencia del cliente {grupo.Cliente} " +
                    $"CCC {grupo.Ccc} ({grupo.Detalle}) al generar el fichero de la remesa {remesa}: " +
                    "es el mismo mandato para todos los contactos y ya tuvo cobros."));
            }
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
        }

        // Nesto#340 Fase 1C.14 slice 7: único call site del SP que contabiliza las devoluciones
        // del fichero SEPA de impagados del banco.
        public async Task ContabilizarImpagadosAsync(string fichero, string usuario)
        {
            using (NVEntities db = new NVEntities())
            {
                db.Database.CommandTimeout = 600;
                // @usuario se forwardea a prdContabilizar dentro del SP. Si va NULL (llamada sin
                // Identity), el SP cae al SYSTEM_USER como antes; con Identity, graba el usuario real.
                // NestoAPI#364: reintento ante deadlock (el SP abre su propia transacción: la
                // víctima se revierte entera). Los SqlParameter se crean dentro del intento.
                _ = await ReintentosSql.ReintentarSiDeadlockAsync(async () =>
                    await db.Database.ExecuteSqlCommandAsync(
                        "EXEC prdContabilizarImpagadosSepa @fichero, @usuario",
                        new System.Data.SqlClient.SqlParameter("@fichero", System.Data.SqlDbType.Xml) { Value = fichero },
                        new System.Data.SqlClient.SqlParameter("@usuario", System.Data.SqlDbType.VarChar, 30)
                        {
                            Value = string.IsNullOrWhiteSpace(usuario) ? (object)System.DBNull.Value : usuario
                        })
                    .ConfigureAwait(false)).ConfigureAwait(false);
            }
            // Pago de un efecto liquidado, A3 (Carlos 11/12/26): los impagados que acaban de entrar pueden ser de recibos con un cobro
            // reservado: se liquidan por Hangfire (sin la tabla, el job no hace nada). Encolar nunca tumba la contabilización.
            try
            {
                _ = Hangfire.BackgroundJob.Enqueue(() => Cobros.EfectosLiquidados.ServicioLiquidarCobrosReservados.EjecutarJob());
            }
            catch (System.Exception ex)
            {
                ElmahHelper.Log(new System.Exception($"{Cobros.EfectosLiquidados.ServicioLiquidarCobrosReservados.PREFIJO} No se ha podido encolar la liquidación tras los impagados: {ex.Message}", ex));
            }
        }

        // Nesto#340 Fase 1C.14 slice 8: datos para las tareas de Planner de un asiento de
        // impagados. Replica el join EF del VM (ExtractoCliente × Clientes, sin los apuntes
        // "Gastos Impagado "); el nombre de la empresa se resuelve una sola vez.
        public async Task<List<TareaImpagadoDTO>> LeerTareasImpagadoAsync(string empresa, int asiento)
        {
            using (NVEntities db = new NVEntities())
            {
                var filas = await db.ExtractosCliente
                    .Where(e => e.Empresa == empresa && e.Asiento == asiento
                        && !e.Concepto.StartsWith("Gastos Impagado "))
                    .Join(db.Clientes,
                        e => new { e.Empresa, Cliente = e.Número, e.Contacto },
                        c => new { c.Empresa, Cliente = c.Nº_Cliente, c.Contacto },
                        (e, c) => new { e.Nº_Orden, e.Número, e.Contacto, e.Fecha, e.Importe, e.Concepto, c.Vendedor, c.Nombre, c.Dirección, c.Ruta })
                    .ToListAsync()
                    .ConfigureAwait(false);

                string nombreEmpresa = await db.Empresas
                    .Where(emp => emp.Número == empresa)
                    .Select(emp => emp.Nombre)
                    .FirstOrDefaultAsync()
                    .ConfigureAwait(false);

                List<TareaImpagadoDTO> tareas = filas.Select(f => new TareaImpagadoDTO
                {
                    Id = f.Nº_Orden,
                    Cliente = f.Número?.Trim(),
                    Contacto = f.Contacto?.Trim(),
                    Fecha = f.Fecha,
                    Importe = f.Importe,
                    Concepto = f.Concepto?.Trim(),
                    Vendedor = f.Vendedor?.Trim(),
                    NombreCliente = f.Nombre?.Trim(),
                    Direccion = f.Dirección?.Trim(),
                    Ruta = f.Ruta?.Trim(),
                    NombreEmpresa = nombreEmpresa?.Trim()
                }).ToList();
                // Carlos 23/12/26: cómo se avisó de cada recibo, para el texto de la tarea (una lectura para todo el asiento).
                AnadirAvisos(empresa, asiento, tareas, lectorAvisos);
                return tareas;
            }
        }

        internal static MovimientoRemesaDTO MapearMovimiento(ExtractoCliente e)
        {
            return new MovimientoRemesaDTO
            {
                Id = e.Nº_Orden,
                Cliente = e.Número?.Trim(),
                Contacto = e.Contacto?.Trim(),
                Documento = e.Nº_Documento?.Trim(),
                Efecto = e.Efecto?.Trim(),
                Concepto = e.Concepto?.Trim(),
                Importe = e.Importe,
                Ccc = e.CCC?.Trim(),
                Fecha = e.Fecha,
                ImportePdte = e.ImportePdte,
                FechaVto = e.FechaVto,
                Ruta = e.Ruta?.Trim(),
                Vendedor = e.Vendedor?.Trim()
            };
        }
    }
}
