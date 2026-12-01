using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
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

            GrupoPedidosFinDeMes grupo = estrategia.SeleccionarGrupos(empresa, fechaCorte, cliente, null)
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

        private static NestoBusinessException Conflicto(string mensaje)
            => new NestoBusinessException(mensaje) { StatusCode = HttpStatusCode.Conflict };
    }
}
