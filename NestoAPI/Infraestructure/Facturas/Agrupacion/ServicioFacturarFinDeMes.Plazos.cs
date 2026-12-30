using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// Carlos 01/12/26 (Facturación: «ver los pedidos agrupados antes de facturar, para cambiar plazos de pago»): cambiar la
    /// forma y los plazos de pago de un grupo desde la vista previa, a TODOS sus pedidos (la factura sale con ellos sea cual sea el
    /// destino). Lo mínimo del PUT de un pedido con esos campos: forma de pago que existe, CCC según la forma (la del pedido o la
    /// de la ficha; sin ella, 400), plazos que existen, primer vencimiento recalculado como al crear el pedido (salvo
    /// FijarPrimerVto), usuario y fecha de modificación. No manda correos ni toca líneas. El disparador trgCabPedidoVtaUpd no pone
    /// MantenerJunto porque los pedidos del fin de mes son de periodo FDM (está exento).
    /// </summary>
    public partial class ServicioFacturarFinDeMes
    {
        internal const string MOTIVO_GRUPO_CAMBIADO = "El grupo ha cambiado desde la vista previa (pedidos, albaranes, importes, destino o plazos de pago): actualice la vista previa y vuelva a intentarlo.";
        internal const string PROCESO_CAMBIO_PLAZOS = "Fin de mes: forma y plazos de pago del grupo desde la vista previa";

        /// <summary>
        /// Encargo C de NestoAPI#926: los contactos del cliente que tienen esos plazos en su ficha (CondPagoClientes), la misma pregunta
        /// que el disparador (empresa, cliente, plazos). Sustituible en los tests.
        /// </summary>
        internal Func<string, string, string, List<string>> ContactosConPlazosEnFicha { get; set; }

        /// <summary>Encargo C de NestoAPI#926: el modo efectivo que ha quedado en la BD de cada pedido, sin seguimiento (empresa, pedidos).</summary>
        internal Func<string, List<int>, Dictionary<int, byte>> LeerModosGuardados { get; set; }

        private List<string> LeerContactosConPlazos(string empresa, string cliente, string plazos)
            => db.CondPagoClientes.Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.PlazosPago == plazos)
                .Select(c => c.Contacto).ToList().Select(c => c?.Trim()).ToList();

        private Dictionary<int, byte> LeerModos(string empresa, List<int> numeros)
            => db.CabPedidoVtas.AsNoTracking().Where(c => c.Empresa == empresa && numeros.Contains(c.Número))
                .Select(c => new { c.Número, c.ModoFacturacion, c.MantenerJunto }).ToList()
                .ToDictionary(c => c.Número, c => Constantes.Pedidos.ModosFacturacion.Efectivo(c.ModoFacturacion, c.MantenerJunto));

        public CambioPlazosGrupoFinDeMes CambiarPlazosGrupo(OpcionesCambioPlazosFinDeMes opciones, string usuario)
        {
            if (opciones == null)
            {
                throw new ArgumentNullException(nameof(opciones));
            }
            string empresa = (opciones.Empresa ?? string.Empty).Trim();
            DateTime fechaCorte = opciones.FechaCorte.Date;
            string clave = (opciones.Clave ?? string.Empty).Trim();
            string cliente = ReglaCambioPlazosFinDeMes.ClienteDeLaClave(clave);
            if (cliente == null)
            {
                throw new NestoBusinessException($"La clave del grupo «{clave}» no es válida: cópiela de la vista previa.");
            }
            string plazosNuevos = (opciones.PlazosPago ?? string.Empty).Trim();
            if (plazosNuevos.Length == 0)
            {
                throw new NestoBusinessException("Indique los plazos de pago.");
            }
            string formaNueva = string.IsNullOrWhiteSpace(opciones.FormaPago) ? null : opciones.FormaPago.Trim();

            // Novedad 1811: con los mismos grupos que la vista previa (los «Al completar» sin completar, aparte).
            GrupoPedidosFinDeMes grupo = PrepararAlCompletar(new OpcionesFinDeMes { Empresa = empresa, FechaCorte = fechaCorte },
                    estrategia.SeleccionarGrupos(empresa, fechaCorte, cliente, null).ToList(), new List<string>()).Grupos
                .FirstOrDefault(g => string.Equals(g.Clave, clave, StringComparison.OrdinalIgnoreCase));
            if (grupo == null || grupo.Pedidos == null || !grupo.Pedidos.Any())
            {
                throw Conflicto($"El grupo {clave} ya no está en el fin de mes (facturado, cambiado de periodo o sin albaranes en el corte): actualice la vista previa.");
            }

            var avisos = new List<string>();
            var opcionesPlan = new OpcionesFinDeMes { Empresa = empresa, FechaCorte = fechaCorte };
            DatosPlazoLegalFinDeMes datos = LeerDatosPlazoLegal(empresa, new List<GrupoPedidosFinDeMes> { grupo }, avisos);
            PlanGrupo plan = Planificar(grupo, opcionesPlan, datos);
            // Lo que ElegirDestino pone en memoria se deshace YA: aquí se graba y no puede colarse el contacto principal.
            plan.DeshacerContacto();
            if (plan.MotivoSalto != null)
            {
                throw Conflicto($"Este grupo no se facturaría en el fin de mes: {plan.MotivoSalto}");
            }
            if (!string.Equals((opciones.Huella ?? string.Empty).Trim(), plan.Huella, StringComparison.OrdinalIgnoreCase))
            {
                throw Conflicto(MOTIVO_GRUPO_CAMBIADO);
            }

            // Maestros: la forma (si cambia) y los plazos tienen que existir en la empresa.
            List<FormaPago> formas = db.FormasPago.Where(f => f.Empresa == empresa).ToList();
            FormaPago formaPagoNueva = null;
            if (formaNueva != null)
            {
                formaPagoNueva = formas.FirstOrDefault(f => string.Equals(f.Número?.Trim(), formaNueva, StringComparison.OrdinalIgnoreCase));
                if (formaPagoNueva == null)
                {
                    throw new NestoBusinessException($"No existe la forma de pago {formaNueva} en la empresa {empresa}.");
                }
            }
            PlazoPago plazoPago = db.PlazosPago.Where(p => p.Empresa == empresa).ToList()
                .FirstOrDefault(p => string.Equals(p.Número?.Trim(), plazosNuevos, StringComparison.OrdinalIgnoreCase));
            if (plazoPago == null)
            {
                throw new NestoBusinessException($"No existen los plazos de pago {plazosNuevos} en la empresa {empresa}.");
            }

            List<int> numeros = grupo.Pedidos.Select(p => p.Número).Distinct().ToList();
            // Los vencimientos puestos a mano mandan sobre los plazos al facturar: con ellos, cambiar los plazos no serviría de nada.
            List<int> conEfectos = db.EfectosPedidosVentas.Where(e => e.Empresa == empresa && numeros.Contains(e.Pedido)).Select(e => e.Pedido).Distinct().ToList();
            string motivoEfectos = ReglaCambioPlazosFinDeMes.MotivoEfectosAMano(conEfectos);
            if (motivoEfectos != null)
            {
                throw new NestoBusinessException(motivoEfectos);
            }

            // CCC (como el PUT): si la forma la exige, la del pedido o la de la ficha de su contacto; si no, ninguna.
            List<Cliente> fichas = formaPagoNueva == null ? new List<Cliente>()
                : db.Clientes.Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente).ToList();
            var nuevos = new Dictionary<int, string>();
            var sinCcc = new List<int>();
            if (formaPagoNueva != null)
            {
                foreach (CabPedidoVta pedido in grupo.Pedidos)
                {
                    string cccFicha = fichas.FirstOrDefault(f => string.Equals(f.Contacto?.Trim(), pedido.Contacto?.Trim(), StringComparison.OrdinalIgnoreCase))?.CCC;
                    string ccc = ReglaCambioPlazosFinDeMes.CccResultante(formaPagoNueva.CCCObligatorio, pedido.CCC, cccFicha);
                    if (formaPagoNueva.CCCObligatorio && ccc == null)
                    {
                        sinCcc.Add(pedido.Número);
                    }
                    nuevos[pedido.Número] = ccc;
                }
            }
            string motivoCcc = ReglaCambioPlazosFinDeMes.MotivoSinCcc(sinCcc, formaNueva);
            if (motivoCcc != null)
            {
                throw new NestoBusinessException(motivoCcc);
            }

            // Como el PUT (NestoAPI#686): no se entra en «contado con Mantener junto». Los del fin de mes (FDM) nunca son
            // contado contra reembolso, pero se mira igual por si cambia la selección.
            List<int> contadoJunto = grupo.Pedidos
                .Where(p => p.MantenerJunto
                    && MantenerJuntoContado.EsContado(formaNueva ?? p.Forma_Pago, plazosNuevos, formaPagoNueva == null ? p.CCC : nuevos[p.Número], p.Periodo_Facturacion, p.NotaEntrega)
                    && !MantenerJuntoContado.EsContado(p))
                .Select(p => p.Número).ToList();
            if (contadoJunto.Any())
            {
                throw new NestoBusinessException($"{MantenerJuntoContado.MENSAJE} (pedidos {string.Join(", ", contadoJunto)}).");
            }

            // Encargo C de NestoAPI#926: aquí NO se conserva «Al completar el pedido». Con plazos de la ficha, el disparador lo pasa a «por
            // entregas»; conservarlo dejaría el grupo en «Al completar» sin completar y Nesto lo desmarca por defecto en la vista previa, así
            // que cambiaría qué se factura. Se dice, pedido a pedido, con lo que va a pasar (y, si no es ensayo, con lo que ha pasado).
            var modosAntes = grupo.Pedidos.ToDictionary(p => p.Número, p => Constantes.Pedidos.ModosFacturacion.Efectivo(p.ModoFacturacion, p.MantenerJunto));
            var modosPrevistos = new Dictionary<int, byte>();
            try
            {
                List<string> contactosFicha = (ContactosConPlazosEnFicha ?? LeerContactosConPlazos)(empresa, cliente, plazoPago.Número?.Trim()) ?? new List<string>();
                foreach (CabPedidoVta p in grupo.Pedidos)
                {
                    string contactoCobro = (string.IsNullOrWhiteSpace(p.ContactoCobro) ? p.Contacto : p.ContactoCobro)?.Trim();
                    bool deLaFicha = contactosFicha.Contains(contactoCobro, StringComparer.OrdinalIgnoreCase);
                    // Lo mismo que mira el disparador: «contado», «cr» o periodo FDM no se juntan.
                    bool exento = string.Equals(plazosNuevos, Constantes.PlazosPago.CONTADO, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(plazosNuevos, Constantes.PlazosPago.CONTADO_RIGUROSO, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(p.Periodo_Facturacion?.Trim(), Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES, StringComparison.OrdinalIgnoreCase);
                    modosPrevistos[p.Número] = ReglaPlazosModoFacturacion.ModoTrasDisparador(modosAntes[p.Número],
                        ReglaPlazosModoFacturacion.PlazosCambian(p.PlazosPago, plazoPago.Número), deLaFicha, exento);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, plazos] No se ha podido prever el modo de facturación del grupo {grupo.Clave}: {ex.Message}", ex));
            }

            // Aplicar en memoria (y, si no es ensayo, grabar).
            DatosPlazosPago datosPlazos = DatosPlazosPago.De(plazoPago);
            var anteriores = new Dictionary<int, (string Forma, string Plazos, string Ccc, DateTime? PrimerVto, string Usuario, DateTime FechaModificacion)>();
            var respuesta = new CambioPlazosGrupoFinDeMes { Ensayo = opciones.Ensayo };
            foreach (CabPedidoVta pedido in grupo.Pedidos)
            {
                anteriores[pedido.Número] = (pedido.Forma_Pago, pedido.PlazosPago, pedido.CCC, pedido.Primer_Vencimiento, pedido.Usuario, pedido.Fecha_Modificación);
                string contactoCobro = string.IsNullOrWhiteSpace(pedido.ContactoCobro) ? pedido.Contacto : pedido.ContactoCobro;
                List<int> diasPago = null;
                _ = datos?.DiasPago.TryGetValue(DatosPlazoLegalFinDeMes.ClaveDiasPago(cliente, contactoCobro), out diasPago);
                DateTime? primerVto = ReglaCambioPlazosFinDeMes.PrimerVencimiento(pedido.Fecha, datosPlazos, diasPago, pedido.FijarPrimerVto, pedido.Primer_Vencimiento);

                var cambio = new CambioPlazosPedidoFinDeMes
                {
                    Pedido = pedido.Número,
                    FormaPagoAnterior = pedido.Forma_Pago?.Trim(),
                    PlazosPagoAnterior = pedido.PlazosPago?.Trim(),
                    PrimerVencimientoAnterior = pedido.Primer_Vencimiento
                };
                if (formaPagoNueva != null)
                {
                    pedido.Forma_Pago = formaPagoNueva.Número;
                    string ccc = nuevos[pedido.Número];
                    cambio.CccCambiada = !string.Equals(pedido.CCC?.Trim() ?? string.Empty, ccc?.Trim() ?? string.Empty, StringComparison.Ordinal);
                    pedido.CCC = ccc;
                }
                pedido.PlazosPago = plazoPago.Número;
                pedido.Primer_Vencimiento = primerVto;
                cambio.FormaPago = pedido.Forma_Pago?.Trim();
                cambio.PlazosPago = pedido.PlazosPago?.Trim();
                cambio.PrimerVencimiento = pedido.Primer_Vencimiento;
                respuesta.Pedidos.Add(cambio);
                if (pedido.FijarPrimerVto)
                {
                    respuesta.Avisos.Add($"El pedido {pedido.Número} tiene el primer vencimiento fijado ({pedido.Primer_Vencimiento:dd/MM/yyyy}): no se ha cambiado.");
                }
            }

            try
            {
                // El grupo tal como lo daría la previa, ya con los plazos nuevos (Huella nueva y PlazoLegal).
                PlanGrupo despues = Planificar(grupo, opcionesPlan, datos);
                try
                {
                    respuesta.Grupo = despues.MotivoSalto == null ? ResumirGrupo(despues, fechaCorte) : null;
                }
                finally
                {
                    despues.DeshacerContacto();
                }
                foreach (string aviso in avisos)
                {
                    respuesta.Avisos.Add(aviso);
                }

                if (!opciones.Ensayo)
                {
                    DateTime ahora = DateTime.Now;
                    foreach (CabPedidoVta pedido in grupo.Pedidos)
                    {
                        pedido.Usuario = usuario;
                        pedido.Fecha_Modificación = ahora;
                    }
                    _ = db.Modificaciones.Add(new Modificacion
                    {
                        Tabla = TABLA_MODIFICACIONES,
                        Anterior = JsonConvert.SerializeObject(new
                        {
                            Proceso = PROCESO_CAMBIO_PLAZOS,
                            Empresa = empresa,
                            Clave = grupo.Clave,
                            Pedidos = respuesta.Pedidos.Select(c => new
                            {
                                c.Pedido,
                                FormaPago = c.FormaPagoAnterior,
                                PlazosPago = c.PlazosPagoAnterior,
                                PrimerVencimiento = c.PrimerVencimientoAnterior?.ToString("yyyy-MM-dd")
                            }).ToList()
                        }),
                        Nuevo = JsonConvert.SerializeObject(new
                        {
                            Proceso = PROCESO_CAMBIO_PLAZOS,
                            Huella = respuesta.Grupo?.Huella,
                            Pedidos = respuesta.Pedidos.Select(c => new
                            {
                                c.Pedido,
                                c.FormaPago,
                                c.PlazosPago,
                                PrimerVencimiento = c.PrimerVencimiento?.ToString("yyyy-MM-dd"),
                                c.CccCambiada
                            }).ToList(),
                            PlazoLegal = respuesta.Grupo?.PlazoLegal == null ? null : new
                            {
                                respuesta.Grupo.PlazoLegal.Dias,
                                respuesta.Grupo.PlazoLegal.Supera,
                                UltimoVencimiento = respuesta.Grupo.PlazoLegal.UltimoVencimiento?.ToString("yyyy-MM-dd")
                            }
                        }),
                        Usuario = usuario
                    });
                    _ = db.SaveChanges();
                }
                AvisarModosFacturacion(respuesta, empresa, grupo.Pedidos.Select(p => p.Número).ToList(), modosAntes, modosPrevistos, opciones.Ensayo, usuario);
            }
            finally
            {
                if (opciones.Ensayo)
                {
                    foreach (CabPedidoVta pedido in grupo.Pedidos)
                    {
                        var a = anteriores[pedido.Número];
                        pedido.Forma_Pago = a.Forma;
                        pedido.PlazosPago = a.Plazos;
                        pedido.CCC = a.Ccc;
                        pedido.Primer_Vencimiento = a.PrimerVto;
                        pedido.Usuario = a.Usuario;
                        pedido.Fecha_Modificación = a.FechaModificacion;
                    }
                }
            }
            return respuesta;
        }

        /// <summary>
        /// Encargo C de NestoAPI#926: un aviso por pedido cuyo modo de facturación cambia (en ensayo, el previsto; si no, el que ha quedado en
        /// la BD) y, si lo que ha quedado no es lo previsto, ELMAH «[Modo de facturación no guardado]». Nunca lanza.
        /// </summary>
        private void AvisarModosFacturacion(CambioPlazosGrupoFinDeMes respuesta, string empresa, List<int> numeros, Dictionary<int, byte> antes,
            Dictionary<int, byte> previstos, bool ensayo, string usuario)
        {
            try
            {
                Dictionary<int, byte> finales = ensayo ? previstos : ((LeerModosGuardados ?? LeerModos)(empresa, numeros) ?? new Dictionary<int, byte>());
                foreach (int numero in numeros.OrderBy(n => n))
                {
                    if (!antes.TryGetValue(numero, out byte modoAntes) || !finales.TryGetValue(numero, out byte modoFinal))
                    {
                        continue;
                    }
                    string mensaje = ReglaPlazosModoFacturacion.MensajeModoCambiado(modoAntes, modoFinal, MOTIVO_MODO_FIN_DE_MES);
                    if (mensaje != null)
                    {
                        respuesta.Avisos.Add($"Pedido {numero}{(ensayo ? " (si lo cambia)" : string.Empty)}: {mensaje}");
                    }
                    if (!ensayo && previstos.TryGetValue(numero, out byte previsto) && previsto != modoFinal)
                    {
                        string noGuardado = ReglaPlazosModoFacturacion.MensajeModoNoGuardado(previsto, true, modoFinal, Constantes.Pedidos.ModosFacturacion.EsAlCompletar(modoFinal));
                        respuesta.Avisos.Add($"Pedido {numero}: {noGuardado}");
                        ElmahHelper.Log(new Exception($"{ReglaPlazosModoFacturacion.PREFIJO_ELMAH_NO_GUARDADO} Pedido {numero} (empresa {empresa}): fin de mes, " +
                            $"previsto «{Constantes.Pedidos.ModosFacturacion.Nombre(previsto)}», guardado «{Constantes.Pedidos.ModosFacturacion.Nombre(modoFinal)}»; usuario {usuario}."));
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, plazos] No se ha podido comprobar el modo de facturación de los pedidos {string.Join(", ", numeros)}: {ex.Message}", ex));
            }
        }

        internal const string MOTIVO_MODO_FIN_DE_MES = "los plazos nuevos son los de la ficha del cliente y así lo hace siempre el programa; lo servido se factura igual en este fin de mes";

        private static NestoBusinessException Conflicto(string mensaje)
            => new NestoBusinessException(mensaje) { StatusCode = HttpStatusCode.Conflict };
    }
}
