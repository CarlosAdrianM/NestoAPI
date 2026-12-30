using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// NestoAPI#727: facturación de fin de mes en la API (sustituye a prdAgruparAlbaranesVta + el paso del Nesto viejo).
    /// Por cada cliente: elige destino, reúne en él los albaranes hasta el corte de todos sus contactos (motor común con la
    /// agrupación por P.O.), lo apunta en Modificaciones y factura el destino con <see cref="IServicioFacturas.CrearFactura"/>.
    /// El motor marca el destino <c>Agrupada = true</c>, que es lo que hace que CrearFactura deje de contestar «FDM» y facture.
    /// </summary>
    public partial class ServicioFacturarFinDeMes : IServicioFacturarFinDeMes
    {
        internal const string TABLA_MODIFICACIONES = "Pedidos";

        private readonly NVEntities db;
        private readonly IEstrategiaAgrupacionFinDeMes estrategia;
        private readonly IMotorAgrupacionPedidos motor;
        private readonly IServicioFacturas servicioFacturas;

        public ServicioFacturarFinDeMes(
            NVEntities db,
            IEstrategiaAgrupacionFinDeMes estrategia,
            IMotorAgrupacionPedidos motor,
            IServicioFacturas servicioFacturas)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.estrategia = estrategia ?? throw new ArgumentNullException(nameof(estrategia));
            this.motor = motor ?? throw new ArgumentNullException(nameof(motor));
            this.servicioFacturas = servicioFacturas ?? throw new ArgumentNullException(nameof(servicioFacturas));
        }

        /// <summary>
        /// NestoAPI#723: ¿exige el cliente el P.O.? Los pedidos de fin de mes no lo llevan (los que lo llevan van por P.O.), así
        /// que CrearFactura los rechazaría DESPUÉS de reunirlos: se salta el cliente antes de tocar nada. Se fakea en los tests.
        /// </summary>
        internal Func<string, string, bool> ClienteExigeSuPedido { get; set; } =
            (empresa, cliente) => new Clientes.RepositorioSuPedidoObligatorio().ExigeSincronoSeguro(empresa, cliente);

        /// <summary>
        /// Factura CV2600877 (21/12/26): las fichas principales del cliente (null = no se ha podido leer). <c>null</c> = las de la BD
        /// (<see cref="ReglaDatosFiscalesParaFacturar.LeerSeguro"/>). Se fakea en los tests.
        /// </summary>
        internal Func<string, List<FichaFiscalPrincipal>> LeerFichasPrincipales { get; set; }

        /// <summary>Carlos 01/12/26: la fecha de la factura (CrearFactura pasa DateTime.Today a prdCrearFacturaVta). Se fakea en los tests.</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        /// <summary>Carlos 01/12/26: lecturas (agrupadas) para los vencimientos previstos. Se fakea en los tests.</summary>
        internal ILectorPlazoLegalFinDeMes LectorPlazoLegal
        {
            get => lectorPlazoLegal ?? (lectorPlazoLegal = new LectorPlazoLegalFinDeMesEf(db));
            set => lectorPlazoLegal = value;
        }
        private ILectorPlazoLegalFinDeMes lectorPlazoLegal;

        /// <summary>
        /// Carlos 01/12/26: encola (Hangfire) el aviso a Administración de las facturas por encima del plazo legal. Se fakea en los
        /// tests. Lo diferido, siempre por Hangfire.
        /// </summary>
        internal Action<AvisoPlazoLegalFinDeMes> EncolarAvisoPlazoLegal { get; set; } =
            aviso => Hangfire.BackgroundJob.Enqueue(() => AvisadorPlazoLegalFinDeMes.Enviar(aviso));

        /// <summary>
        /// Carlos 01/12/26: las retenciones del fin de mes (dbo.RetencionesFinDeMes): un cliente retenido no se factura (en los dos
        /// flujos) y sale en Saltados con «Retenido por X hasta el DD/MM: motivo». Se fakea en los tests.
        /// </summary>
        internal IRepositorioRetencionesFinDeMes Retenciones
        {
            get => retenciones ?? (retenciones = new RepositorioRetencionesFinDeMesSql());
            set => retenciones = value;
        }
        private IRepositorioRetencionesFinDeMes retenciones;

        internal const string CODIGO_RETENIDO = "RETENIDO";

        internal const string MOTIVO_SIN_CONFIRMACION_PLAZO_LEGAL ="Facturado sin confirmación (versión de Nesto anterior); se ha avisado a Administración.";
        internal const string AVISO_PLAZO_LEGAL_NO_COMPROBADO = "No se ha podido comprobar el plazo legal de pago (60 días desde la entrega): no se ha comprobado en ningún grupo.";

        internal const string MOTIVO_EXCLUIDO = "Excluido al lanzar el fin de mes";
        internal const string MOTIVO_NO_CONFIRMADO = "No estaba entre los grupos confirmados en la vista previa: no se ha facturado.";
        internal const string MOTIVO_CAMBIADO = "Ha cambiado desde la vista previa (pedidos, albaranes, importes o destino): no se ha facturado. Vuelva a sacar la vista previa, revíselo y facture.";

        /// <summary>Compatibilidad (tests y llamadas antiguas): sin excluidos ni grupos confirmados.</summary>
        public Task<ResultadoFacturacionFinDeMes> Facturar(string empresa, DateTime fechaCorte, string cliente, string contacto, string usuario)
        {
            return Facturar(new OpcionesFinDeMes { Empresa = empresa, FechaCorte = fechaCorte, Cliente = cliente, Contacto = contacto }, usuario);
        }

        public async Task<ResultadoFacturacionFinDeMes> Facturar(OpcionesFinDeMes opciones, string usuario)
        {
            if (opciones == null)
            {
                throw new ArgumentNullException(nameof(opciones));
            }
            DateTime fechaCorte = opciones.FechaCorte.Date;
            var resultado = new ResultadoFacturacionFinDeMes { Empresa = opciones.Empresa, FechaCorte = fechaCorte };
            string avisoPreferencias = AvisoPreferencias();
            if (avisoPreferencias != null)
            {
                resultado.Avisos.Add(avisoPreferencias);
            }
            Dictionary<string, string> confirmados = opciones.GruposConfirmados == null
                ? null
                : opciones.GruposConfirmados
                    .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Clave))
                    .GroupBy(g => g.Clave.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().Huella?.Trim(), StringComparer.OrdinalIgnoreCase);
            var clavesVistas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Carlos 01/12/26: solo con el flujo de la vista previa se puede aceptar (o no) el plazo legal.
            var plazoLegalAceptado = new HashSet<string>(
                (opciones.PlazoLegalAceptado ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()),
                StringComparer.OrdinalIgnoreCase);
            var filasPlazoLegal = new List<FilaAvisoPlazoLegal>();

            // Novedad 1811: si la regla aplica, los «Al completar» sin completar salen de su grupo y cada uno va por su cuenta.
            PlanAlCompletar alCompletar = PrepararAlCompletar(opciones,
                estrategia.SeleccionarGrupos(opciones.Empresa, fechaCorte, opciones.Cliente, opciones.Contacto).ToList(), resultado.Avisos);
            resultado.AlCompletar.Modo = alCompletar.Modo.ToString();
            resultado.AlCompletar.Aplica = alCompletar.Aplica;
            resultado.AlCompletar.Cierre = ReglaAlCompletarConLimite.TextoCierre(alCompletar.Cierre);
            List<GrupoPedidosFinDeMes> grupos = alCompletar.Grupos;
            DatosPlazoLegalFinDeMes datosPlazoLegal = LeerDatosPlazoLegal(opciones.Empresa, grupos, resultado.Avisos);
            IList<RetencionFinDeMes> retencionesVivas = LeerRetenciones(opciones.Empresa, fechaCorte, resultado.Avisos);
            foreach (GrupoPedidosFinDeMes grupo in grupos)
            {
                List<int> numeros = (grupo.Pedidos ?? new List<CabPedidoVta>()).Select(p => p.Número).ToList();
                if (!numeros.Any())
                {
                    continue;
                }
                _ = clavesVistas.Add(grupo.Clave);

                PlanGrupo plan = null;
                CabPedidoVta destino = null;
                bool reunido = false;
                bool mantenerJuntoQuitado = false;
                try
                {
                    // Sugerencia 1522: la MISMA decisión que la vista previa (excluidos, P.O. obligatorio, sin IVA, destino).
                    plan = Planificar(grupo, opciones, datosPlazoLegal, retencionesVivas);
                    if (plan.MotivoSalto != null)
                    {
                        Saltar(resultado.Saltados, grupo, numeros, plan.MotivoSalto, plan.Retencion == null ? null : CODIGO_RETENIDO);
                        continue;
                    }
                    if (grupo.AlCompletar?.SeFactura == false)
                    {
                        plan.DeshacerContacto();
                        SaltarAlCompletar(resultado.Saltados, grupo, numeros, resultado.AlCompletar);
                        continue;
                    }
                    // Novedad 1811: en su tercer cierre se factura «sí o sí»: aunque no esté confirmado y sin parar por el plazo legal (se avisa).
                    // Si está confirmado, su huella tiene que coincidir como la de todos.
                    bool obligatorio = grupo.AlCompletar?.Obligatorio == true;
                    if (confirmados != null && !(obligatorio && !confirmados.ContainsKey(grupo.Clave)))
                    {
                        string motivoConfirmacion = !confirmados.TryGetValue(grupo.Clave, out string huellaPrevia)
                            ? MOTIVO_NO_CONFIRMADO
                            : !string.Equals(huellaPrevia, plan.Huella, StringComparison.OrdinalIgnoreCase) ? MOTIVO_CAMBIADO : null;
                        if (motivoConfirmacion != null)
                        {
                            plan.DeshacerContacto();
                            Saltar(resultado.Saltados, grupo, numeros, motivoConfirmacion);
                            continue;
                        }
                    }

                    // Carlos 01/12/26 (Ley 3/2004): por encima de 60 días desde la entrega, solo si el usuario lo ha aceptado en la
                    // vista previa. Sin GruposConfirmados (Nesto anterior, que no puede confirmar nada) se factura y se avisa igual.
                    PlazoLegalPago plazoLegal = plan.PlazoLegal;
                    bool superaPlazoLegal = plazoLegal?.Supera == true;
                    bool plazoLegalConfirmado = false;
                    if (superaPlazoLegal && confirmados != null)
                    {
                        plazoLegalConfirmado = plazoLegalAceptado.Contains(grupo.Clave);
                        if (!plazoLegalConfirmado && !obligatorio)
                        {
                            plan.DeshacerContacto();
                            Saltar(resultado.Saltados, grupo, numeros,
                                plazoLegal.Texto + " No se ha facturado: para facturarlo igualmente, acéptelo al confirmar la vista previa.",
                                ReglaPlazoLegalPago.CODIGO_SIN_ACEPTAR, plazoLegal);
                            continue;
                        }
                    }

                    destino = plan.Destino;
                    List<LinPedidoVta> lineasMovidas = plan.LineasMovidas;
                    var anterior = new
                    {
                        Proceso = "Fin de mes (NestoAPI#727)",
                        FechaCorte = fechaCorte.ToString("yyyy-MM-dd"),
                        Empresa = grupo.Empresa,
                        Cliente = grupo.Cliente,
                        // Sugerencia 1522: el contacto del grupo (null = junta todos sus contactos).
                        ContactoGrupo = grupo.Contacto,
                        Pedidos = grupo.Pedidos.Select(p => new
                        {
                            Pedido = p.Número,
                            Contacto = plan.ContactosAnteriores.TryGetValue(p.Número, out string c) ? c : p.Contacto?.Trim(),
                            LineasAlbaranHastaCorte = (p.LinPedidoVtas ?? new List<LinPedidoVta>())
                                .Where(l => MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte))
                                .Select(l => l.Nº_Orden).ToList()
                        }).ToList()
                    };
                    // Si al destino le quedan líneas sin servir, no puede quedarse «agrupado»: CrearFactura lo facturaría a
                    // mitad de mes cuando se sirvan. Se le quita la marca después de facturar.
                    bool destinoConPendientes = plan.DestinoConPendientes;

                    _ = motor.Agrupar(grupo.Pedidos, destino, fechaCorte);

                    // Carlos 30/10/26: en el fin de mes se factura SOLO lo que está en albarán. Si el destino es «al completar»
                    // (MantenerJunto) y le quedan líneas sin servir, prdCrearFacturaVta se niega («tiene marcado el servir
                    // junto…»): se le quita la marca para esta factura y se le vuelve a poner después.
                    mantenerJuntoQuitado = destinoConPendientes && MantenerJuntoTemporal.Quitar(destino);

                    _ = db.Modificaciones.Add(new Modificacion
                    {
                        Tabla = TABLA_MODIFICACIONES,
                        Anterior = JsonConvert.SerializeObject(anterior),
                        Nuevo = JsonConvert.SerializeObject(new
                        {
                            Proceso = "Fin de mes (NestoAPI#727)",
                            PedidoDestino = destino.Número,
                            Contacto = destino.Contacto?.Trim(),
                            PedidosReunidos = numeros,
                            LineasMovidas = lineasMovidas.Select(l => l.Nº_Orden).ToList(),
                            // Novedad 1811: por qué se factura lo servido de un «Al completar» sin completar (null en los demás grupos).
                            AlCompletar = grupo.AlCompletar == null
                                ? null
                                : new { grupo.AlCompletar.Cierre, grupo.AlCompletar.MesesSinCompletar, grupo.AlCompletar.Obligatorio },
                            // Carlos 01/12/26: rastro de la factura por encima del plazo legal y de cómo se aceptó (null si no supera).
                            PlazoLegal = superaPlazoLegal
                                ? new
                                {
                                    plazoLegal.Dias,
                                    plazoLegal.DiasDeExceso,
                                    plazoLegal.AlbaranMasAntiguo,
                                    FechaEntregaMasAntigua = plazoLegal.FechaEntregaMasAntigua?.ToString("yyyy-MM-dd"),
                                    UltimoVencimiento = plazoLegal.UltimoVencimiento?.ToString("yyyy-MM-dd"),
                                    plazoLegal.PlazosPago,
                                    Aceptado = plazoLegalConfirmado ? "Aceptado en la vista previa" : obligatorio ? "Sin confirmación (tercer cierre o más sin completarse)" : "Sin confirmación (versión de Nesto anterior)"
                                }
                                : null
                        }),
                        Usuario = usuario
                    });
                    _ = db.SaveChanges();
                    reunido = true;

                    // Carlos 01/12/26: el plazo legal ya se ha comprobado (y aceptado) por grupo y se avisa aquí: CrearFactura no lo repite.
                    CrearFacturaResponseDTO factura = await servicioFacturas.CrearFactura(grupo.Empresa, destino.Número, usuario, null,
                        OpcionesPlazoLegalFactura.SinComprobar(OrigenesPlazoLegal.FIN_DE_MES));
                    if (factura == null || string.IsNullOrWhiteSpace(factura.NumeroFactura)
                        || factura.NumeroFactura == Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES)
                    {
                        throw new InvalidOperationException($"No se ha creado la factura del pedido {destino.Número}.");
                    }

                    // Carlos 15/12/26: la factura del grupo hecha al contado por el resto al contado (o por qué no), dicho a quien factura.
                    foreach (string avisoResto in factura.AvisosRestoAlContado)
                    {
                        resultado.Avisos.Add(avisoResto);
                    }

                    string aviso = null;
                    if (mantenerJuntoQuitado)
                    {
                        aviso = RestaurarMantenerJunto(factura.Empresa ?? grupo.Empresa, destino.Número);
                        mantenerJuntoQuitado = false;
                    }
                    if (destinoConPendientes)
                    {
                        try
                        {
                            QuitarMarcaAgrupada(factura.Empresa ?? grupo.Empresa, destino.Número);
                        }
                        catch (Exception exMarca)
                        {
                            // La factura ya está hecha: no es un error del cliente, pero hay que quitar la marca a mano.
                            aviso = (aviso == null ? string.Empty : aviso + " ") + $"Al pedido {destino.Número} le quedan líneas sin servir y no se le ha podido quitar la marca de agrupado ({exMarca.Message}): quítesela para que no se facture antes de fin de mes.";
                            ElmahHelper.Log(new Exception($"[Fin de mes #727] {aviso}", exMarca));
                        }
                    }

                    resultado.Facturas.Add(new FacturaFinDeMes
                    {
                        Empresa = factura.Empresa ?? grupo.Empresa,
                        Cliente = grupo.Cliente,
                        Contacto = destino.Contacto?.Trim(),
                        Clave = grupo.Clave,
                        PedidoDestino = destino.Número,
                        PedidosReunidos = numeros,
                        LineasMovidas = lineasMovidas.Count,
                        NumeroFactura = factura.NumeroFactura,
                        Aviso = aviso,
                        PlazoLegal = plazoLegal
                    });
                    if (grupo.AlCompletar != null)
                    {
                        grupo.AlCompletar.NumeroFactura = factura.NumeroFactura?.Trim();
                        grupo.AlCompletar.Texto = ReglaAlCompletarConLimite.TextoFacturado(grupo.AlCompletar);
                        resultado.AlCompletar.Facturados.Add(grupo.AlCompletar);
                    }

                    if (superaPlazoLegal)
                    {
                        filasPlazoLegal.Add(new FilaAvisoPlazoLegal
                        {
                            Origen = OrigenesPlazoLegal.FIN_DE_MES,
                            Pedido = destino.Número,
                            Empresa = factura.Empresa ?? grupo.Empresa,
                            Cliente = grupo.Cliente,
                            Contacto = destino.Contacto?.Trim(),
                            Factura = factura.NumeroFactura?.Trim(),
                            AlbaranMasAntiguo = plazoLegal.AlbaranMasAntiguo,
                            FechaEntregaMasAntigua = plazoLegal.FechaEntregaMasAntigua,
                            UltimoVencimiento = plazoLegal.UltimoVencimiento,
                            Dias = plazoLegal.Dias,
                            DiasDeExceso = plazoLegal.DiasDeExceso,
                            PlazosPago = plazoLegal.PlazosPago,
                            FormaPago = plazoLegal.FormaPago,
                            Confirmado = plazoLegalConfirmado,
                            AceptadoPor = usuario,
                            AceptadoEl = DateTime.Now,
                            Vendedor = destino.Vendedor?.Trim()
                        });
                        if (!plazoLegalConfirmado)
                        {
                            resultado.Avisos.Add($"Factura {factura.NumeroFactura?.Trim()}: {plazoLegal.Texto} {(obligatorio ? MOTIVO_OBLIGATORIO_SIN_CONFIRMACION : MOTIVO_SIN_CONFIRMACION_PLAZO_LEGAL)}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!reunido)
                    {
                        // Que lo que no se ha podido grabar de este cliente no se cuele en el SaveChanges del siguiente.
                        DescartarCambiosPendientes();
                    }
                    string avisoMantenerJunto = null;
                    if (reunido && mantenerJuntoQuitado)
                    {
                        avisoMantenerJunto = RestaurarMantenerJunto(grupo.Empresa, destino.Número);
                    }
                    string mensaje = reunido
                        ? $"Los albaranes ya están reunidos en el pedido {destino.Número} pero no se ha podido facturar: {ex.Message}. Cuando lo arregle, facture ese pedido desde Nesto."
                          + (avisoMantenerJunto == null ? string.Empty : " " + avisoMantenerJunto)
                        : ex.Message;
                    resultado.Errores.Add(new ErrorFinDeMes
                    {
                        Empresa = grupo.Empresa,
                        Cliente = grupo.Cliente,
                        Contacto = grupo.Contacto,
                        Clave = grupo.Clave,
                        PedidoDestino = reunido ? destino?.Número : null,
                        Mensaje = mensaje
                    });
                }
            }

            if (confirmados != null)
            {
                foreach (string clave in confirmados.Keys.Where(k => !clavesVistas.Contains(k)).OrderBy(k => k))
                {
                    resultado.Avisos.Add($"El grupo {clave} de la vista previa ya no está en el fin de mes (facturado, cambiado de periodo o sin albaranes en el corte): no se ha facturado nada de él.");
                }
            }

            AvisarPendientesDeDecidir(resultado);
            AvisarPlazoLegal(opciones, fechaCorte, usuario, filasPlazoLegal);
            return resultado;
        }

        /// <summary>
        /// Carlos 01/12/26: UN aviso resumen a Administración (correo y campana, por Hangfire) con las facturas por encima del plazo
        /// legal. Nunca rompe la facturación: si falla, ELMAH.
        /// </summary>
        private void AvisarPlazoLegal(OpcionesFinDeMes opciones, DateTime fechaCorte, string usuario, List<FilaAvisoPlazoLegal> filas)
        {
            if (!filas.Any())
            {
                return;
            }
            try
            {
                PonerNombres(filas);
                EncolarAvisoPlazoLegal(new AvisoPlazoLegalFinDeMes
                {
                    Empresa = opciones.Empresa,
                    FechaCorte = fechaCorte,
                    Usuario = usuario,
                    Facturas = filas
                });
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, plazo legal] No se ha podido encolar el aviso a Administración de {filas.Count} facturas por encima de {ReglaPlazoLegalPago.DIAS_MAXIMOS_LEGALES} días ({string.Join(", ", filas.Select(f => f.Factura))}): {ex.Message}", ex));
            }
        }

        /// <summary>Los nombres de las fichas, en una sola consulta (si falla, el aviso sale sin ellos).</summary>
        private void PonerNombres(List<FilaAvisoPlazoLegal> filas)
        {
            try
            {
                string empresa = filas[0].Empresa;
                List<string> clientes = filas.Select(f => f.Cliente).Distinct().ToList();
                var fichas = db.Clientes
                    .Where(c => c.Empresa == empresa && clientes.Contains(c.Nº_Cliente))
                    .Select(c => new { c.Nº_Cliente, c.Contacto, c.Nombre })
                    .ToList();
                foreach (FilaAvisoPlazoLegal fila in filas)
                {
                    fila.Nombre = fichas.FirstOrDefault(c => string.Equals(c.Nº_Cliente?.Trim(), fila.Cliente, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(c.Contacto?.Trim(), fila.Contacto, StringComparison.OrdinalIgnoreCase))?.Nombre?.Trim();
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, plazo legal] No se han podido leer los nombres para el aviso: {ex.Message}", ex));
            }
        }

        /// <summary>Carlos 01/12/26: las lecturas de todos los grupos de una vez. Si fallan, null (no se comprueba) y un aviso.</summary>
        private DatosPlazoLegalFinDeMes LeerDatosPlazoLegal(string empresa, List<GrupoPedidosFinDeMes> grupos, IList<string> avisos)
        {
            try
            {
                List<CabPedidoVta> pedidos = grupos.SelectMany(g => g.Pedidos ?? new List<CabPedidoVta>()).ToList();
                if (!pedidos.Any())
                {
                    return new DatosPlazoLegalFinDeMes();
                }
                return LectorPlazoLegal.Leer(empresa,
                    grupos.Select(g => g.Cliente).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    pedidos.Select(p => p.Número).Distinct().ToList());
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, plazo legal] No se han podido leer los plazos de pago para comprobar el plazo legal: {ex.Message}", ex));
                avisos.Add(AVISO_PLAZO_LEGAL_NO_COMPROBADO);
                return null;
            }
        }

        /// <summary>
        /// Carlos 01/12/26: el plazo legal de la factura que saldría del grupo: los albaranes que entran y los vencimientos previstos
        /// (<see cref="CalculadoraVencimientosPrevistos"/>, con la forma y plazos de pago del destino y la fecha de hoy). Nunca lanza.
        /// </summary>
        private PlazoLegalPago CalcularPlazoLegal(PlanGrupo plan, DateTime fechaCorte, DatosPlazoLegalFinDeMes datos)
        {
            GrupoPedidosFinDeMes grupo = plan.Grupo;
            CabPedidoVta destino = plan.Destino;
            try
            {
                List<LinPedidoVta> lineas = grupo.Pedidos
                    .SelectMany(p => (p.LinPedidoVtas ?? new List<LinPedidoVta>()).Where(l => MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte)))
                    .ToList();
                // Carlos 01/12/26: el núcleo común con el pedido suelto y «Facturar lo servido».
                return CalculoPlazoLegalPedido.Calcular(grupo.Empresa, grupo.Cliente, destino, lineas, datos, Hoy().Date);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, plazo legal] No se ha podido calcular el plazo legal del grupo {grupo.Clave}: {ex.Message}", ex));
                return ReglaPlazoLegalPago.Evaluar(grupo.Cliente, destino?.Contacto, null, null, Hoy().Date, destino?.PlazosPago, destino?.Forma_Pago);
            }
        }

        public PreviaFinDeMes Previa(OpcionesFinDeMes opciones)
        {
            if (opciones == null)
            {
                throw new ArgumentNullException(nameof(opciones));
            }
            DateTime fechaCorte = opciones.FechaCorte.Date;
            var previa = new PreviaFinDeMes { Empresa = opciones.Empresa, FechaCorte = fechaCorte };
            string avisoPreferencias = AvisoPreferencias();
            if (avisoPreferencias != null)
            {
                previa.Avisos.Add(avisoPreferencias);
            }

            PlanAlCompletar alCompletar = PrepararAlCompletar(opciones,
                estrategia.SeleccionarGrupos(opciones.Empresa, fechaCorte, opciones.Cliente, opciones.Contacto).ToList(), previa.Avisos);
            List<GrupoPedidosFinDeMes> grupos = alCompletar.Grupos;
            DatosPlazoLegalFinDeMes datosPlazoLegal = LeerDatosPlazoLegal(opciones.Empresa, grupos, previa.Avisos);
            IList<RetencionFinDeMes> retencionesVivas = LeerRetenciones(opciones.Empresa, fechaCorte, previa.Avisos);
            var retenidos = new List<PlanGrupo>();
            foreach (GrupoPedidosFinDeMes grupo in grupos)
            {
                List<int> numeros = (grupo.Pedidos ?? new List<CabPedidoVta>()).Select(p => p.Número).ToList();
                if (!numeros.Any())
                {
                    continue;
                }
                PlanGrupo plan = null;
                try
                {
                    plan = Planificar(grupo, opciones, datosPlazoLegal, retencionesVivas);
                    CompletarConPlan(grupo.AlCompletar, plan, true);
                    if (grupo.SinCompletarConLimite != null && plan.MotivoSalto != null)
                    {
                        foreach (PedidoSinCompletarFinDeMes enSombra in grupo.SinCompletarConLimite)
                        {
                            CompletarConPlan(enSombra, plan, false);
                        }
                    }
                    if (plan.MotivoSalto != null)
                    {
                        Saltar(previa.Saltados, grupo, numeros, plan.MotivoSalto, plan.Retencion == null ? null : CODIGO_RETENIDO);
                        if (plan.Retencion != null)
                        {
                            retenidos.Add(plan);
                        }
                        continue;
                    }
                    if (grupo.AlCompletar?.SeFactura == false)
                    {
                        SaltarAlCompletar(previa.Saltados, grupo, numeros, null);
                        continue;
                    }
                    previa.Grupos.Add(ResumirGrupo(plan, fechaCorte));
                }
                catch (Exception ex)
                {
                    previa.Errores.Add(new ErrorFinDeMes
                    {
                        Empresa = grupo.Empresa,
                        Cliente = grupo.Cliente,
                        Contacto = grupo.Contacto,
                        Clave = grupo.Clave,
                        Mensaje = ex.Message
                    });
                }
                finally
                {
                    // La previa no escribe: el contacto que ElegirDestino pone al destino (cliente que junta) se deshace.
                    plan?.DeshacerContacto();
                }
            }

            // Informativo: lo que el fin de mes no coge por llevar P.O. (va por «Agrupar por P.O.»).
            var excluidos = new HashSet<string>(opciones.ClientesExcluidos ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (IGrouping<string, CabPedidoVta> porCliente in estrategia.PedidosConPO(opciones.Empresa, fechaCorte, opciones.Cliente, opciones.Contacto)
                .GroupBy(p => (p.Nº_Cliente ?? string.Empty).Trim())
                .Where(g => !excluidos.Contains(g.Key))
                .OrderBy(g => g.Key))
            {
                previa.Saltados.Add(new ClienteFinDeMesSaltado
                {
                    Empresa = (opciones.Empresa ?? string.Empty).Trim(),
                    Cliente = porCliente.Key,
                    Pedidos = porCliente.Select(p => p.Número).ToList(),
                    Motivo = $"Con P.O. ({string.Join(", ", porCliente.Select(p => p.SuPedido.Trim()).Distinct())}): el fin de mes no los coge, van por «Agrupar por P.O.» (una factura por P.O.)."
                });
            }

            previa.AlCompletar = ResumirAlCompletar(alCompletar);
            previa.Retenidos = ResumirRetenidos(retenidos, fechaCorte);
            previa.BaseImponible = previa.Grupos.Sum(g => g.BaseImponible);
            previa.Total = previa.Grupos.Sum(g => g.Total);
            List<string> superan = previa.Grupos.Where(g => g.PlazoLegal?.Supera == true).Select(g => g.Clave).ToList();
            previa.GruposQueSuperanPlazoLegal = new ResumenPlazoLegalFinDeMes { Cantidad = superan.Count, Claves = superan };
            List<string> sinCompletar = previa.Grupos.Where(g => g.SinCompletar).Select(g => g.Clave).ToList();
            previa.GruposSinCompletar = new ResumenGruposFinDeMes { Cantidad = sinCompletar.Count, Claves = sinCompletar };
            return previa;
        }

        /// <summary>
        /// Sugerencia 1522: lo que se decide de un grupo ANTES de tocar nada, común a la previa y a la ejecución. Puede cambiar en
        /// memoria el contacto del destino (cliente que junta sus contactos: el principal); <see cref="PlanGrupo.DeshacerContacto"/> lo deshace.
        /// </summary>
        private PlanGrupo Planificar(GrupoPedidosFinDeMes grupo, OpcionesFinDeMes opciones, DatosPlazoLegalFinDeMes datosPlazoLegal,
            IList<RetencionFinDeMes> retencionesVivas = null)
        {
            DateTime fechaCorte = opciones.FechaCorte.Date;
            var plan = new PlanGrupo { Grupo = grupo };
            if (opciones.ClientesExcluidos != null
                && opciones.ClientesExcluidos.Any(c => string.Equals((c ?? string.Empty).Trim(), grupo.Cliente, StringComparison.OrdinalIgnoreCase)))
            {
                plan.MotivoSalto = MOTIVO_EXCLUIDO;
                return plan;
            }

            // Carlos 01/12/26: retenido (con nombre y tope el día 15 del mes siguiente) para el mes de alguno de sus albaranes que
            // entran: se excluye solo, como si viniera en ClientesExcluidos (también con Nesto 1.10.70.0).
            // Novedad 1811: al pedido apartado de su grupo le vale también la retención del mes que se cierra, aunque sus albaranes sean anteriores
            // (antes la heredaba de los demás pedidos del cliente).
            plan.Retencion = ReglaRetencionFinDeMes.RetencionQueAplica(grupo.Empresa, grupo.Cliente,
                LineasQueEntran(grupo, fechaCorte).Where(l => l.Fecha_Albarán.HasValue).Select(l => l.Fecha_Albarán.Value)
                    .Concat(grupo.AlCompletar == null ? new DateTime[0] : new[] { ReglaAlCompletarConLimite.CierreDe(fechaCorte) }), retencionesVivas);
            if (plan.Retencion != null)
            {
                plan.MotivoSalto = ReglaRetencionFinDeMes.MotivoSalto(plan.Retencion);
                return plan;
            }

            if (ClienteExigeSuPedido(grupo.Empresa, grupo.Cliente))
            {
                plan.MotivoSalto = $"El cliente {grupo.Cliente} exige el número de pedido (P.O.) y estos pedidos de fin de mes no lo tienen: póngaselo y se facturarán por P.O.";
                return plan;
            }

            // Factura CV2600877 (21/12/26): sin nombre fiscal en la ficha principal CrearFactura no factura; se salta al cliente ANTES de
            // reunir sus albaranes (si no, se quedarían reunidos y sin factura). Si no se puede leer, decide CrearFactura. Desde el
            // 22/12/26, también sin NIF (la factura del fin de mes es completa; en la espejo o sin IVA no se exige, como en CrearFactura).
            string motivoDatosFiscales = ReglaDatosFiscalesParaFacturar.MotivoSaltoFinDeMes(grupo.Cliente,
                (LeerFichasPrincipales ?? (c => ReglaDatosFiscalesParaFacturar.LeerSeguro(db, c)))(grupo.Cliente),
                ReglaDatosFiscalesParaFacturar.ExigeNif(grupo.Empresa, grupo.IVA, esRectificativa: false));
            if (motivoDatosFiscales != null)
            {
                plan.MotivoSalto = motivoDatosFiscales;
                return plan;
            }

            // Sin IVA el pedido se factura en la empresa espejo, previo traspaso; CrearFactura con el db compartido no
            // traspasa (eso lo hace el gestor de rutas) y además no se pueden mezclar en una factura con los que sí
            // llevan IVA. Se salta el grupo antes de tocar nada (ElegirDestino puede cambiar el contacto). NestoAPI#792:
            // los grupos son por IVA de cabecera, así que los del mismo cliente que sí llevan IVA se facturan aparte.
            List<int> sinIva = grupo.Pedidos
                .Where(p => Traspasos.ServicioTraspasoEmpresa.VaAEmpresaEspejo(p.IVA))
                .Select(p => p.Número)
                .ToList();
            if (sinIva.Any())
            {
                plan.MotivoSalto = $"Los pedidos {string.Join(", ", sinIva)} del cliente {grupo.Cliente} no tienen IVA (van a la empresa espejo): facture estos pedidos desde Nesto.";
                return plan;
            }

            // Los contactos tal cual estaban (ElegirDestino puede poner el principal al destino de un cliente que junta).
            Dictionary<int, string> crudos = grupo.Pedidos.GroupBy(p => p.Número).ToDictionary(g => g.Key, g => g.First().Contacto);
            plan.ContactosAnteriores = crudos.ToDictionary(kv => kv.Key, kv => kv.Value?.Trim());
            plan.Destino = estrategia.ElegirDestino(grupo, fechaCorte);
            if (plan.Destino == null)
            {
                plan.MotivoSalto = $"Todos los pedidos del cliente {grupo.Cliente}{(grupo.Contacto == null ? string.Empty : $" (contacto {grupo.Contacto})")} tienen albaranes posteriores al {fechaCorte:dd/MM/yyyy}: no hay ningún pedido en el que reunir solo los de este mes. Facture los albaranes posteriores o hágalo a mano.";
                return plan;
            }
            plan.ContactoDestinoOriginal = crudos.TryGetValue(plan.Destino.Número, out string crudo) ? crudo : plan.Destino.Contacto;
            // Lo que se mueve al destino (mismo criterio que el motor).
            plan.LineasMovidas = grupo.Pedidos
                .Where(p => p.Número != plan.Destino.Número)
                .SelectMany(p => (p.LinPedidoVtas ?? new List<LinPedidoVta>()).Where(l => MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte)))
                .ToList();
            plan.DestinoConPendientes = (plan.Destino.LinPedidoVtas ?? new List<LinPedidoVta>())
                .Any(l => l.Estado == Constantes.EstadosLineaVenta.PENDIENTE || l.Estado == Constantes.EstadosLineaVenta.EN_CURSO);
            plan.Huella = CalcularHuella(grupo, plan.Destino, fechaCorte);
            plan.PlazoLegal = CalcularPlazoLegal(plan, fechaCorte, datosPlazoLegal);
            return plan;
        }

        /// <summary>
        /// Sugerencia 1522: resumen de lo que se reúne (clave, destino, contacto de la factura y cada línea que entra con su
        /// base imponible). Si cambia entre la previa y la ejecución, el grupo no se factura.
        /// </summary>
        internal static string CalcularHuella(GrupoPedidosFinDeMes grupo, CabPedidoVta destino, DateTime fechaCorte)
        {
            var texto = new StringBuilder();
            _ = texto.Append(grupo.Clave).Append('#').Append(destino?.Número).Append('#').Append(destino?.Contacto?.Trim());
            // Carlos 01/12/26: también la forma y los plazos de pago del destino (los de la factura): si se cambian desde la vista
            // previa (PUT …/FinDeMes/Grupos/Plazos) o en el pedido, el plazo legal aceptado ya no vale.
            _ = texto.Append('#').Append(destino?.Forma_Pago?.Trim()).Append('#').Append(destino?.PlazosPago?.Trim());
            foreach (CabPedidoVta pedido in grupo.Pedidos.OrderBy(p => p.Número))
            {
                foreach (LinPedidoVta linea in (pedido.LinPedidoVtas ?? new List<LinPedidoVta>())
                    .Where(l => MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte))
                    .OrderBy(l => l.Nº_Orden))
                {
                    _ = texto.Append(';').Append(pedido.Número).Append(':').Append(linea.Nº_Orden).Append(':')
                        .Append(linea.Base_Imponible.ToString("0.00", CultureInfo.InvariantCulture));
                }
            }
            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(texto.ToString()));
                return string.Concat(hash.Take(8).Select(b => b.ToString("x2")));
            }
        }

        private GrupoPreviaFinDeMes ResumirGrupo(PlanGrupo plan, DateTime fechaCorte)
        {
            GrupoPedidosFinDeMes grupo = plan.Grupo;
            CabPedidoVta destino = plan.Destino;
            string contactoFactura = destino.Contacto?.Trim();
            var resumen = new GrupoPreviaFinDeMes
            {
                Clave = grupo.Clave,
                Huella = plan.Huella,
                Empresa = grupo.Empresa,
                Cliente = grupo.Cliente,
                Contacto = contactoFactura,
                JuntarContactos = grupo.JuntarContactos,
                ContactosIncluidos = grupo.Pedidos.Select(p => plan.ContactosAnteriores.TryGetValue(p.Número, out string c) ? c : p.Contacto?.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c).ToList(),
                IVA = grupo.IVA,
                PedidoDestino = destino.Número,
                FormaPago = destino.Forma_Pago?.Trim(),
                PlazosPago = destino.PlazosPago?.Trim()
            };
            foreach (CabPedidoVta pedido in grupo.Pedidos.OrderBy(p => p.Número))
            {
                List<LinPedidoVta> lineas = (pedido.LinPedidoVtas ?? new List<LinPedidoVta>())
                    .Where(l => MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte))
                    .ToList();
                resumen.Pedidos.Add(new PedidoPreviaFinDeMes
                {
                    Pedido = pedido.Número,
                    Contacto = plan.ContactosAnteriores.TryGetValue(pedido.Número, out string c) ? c : pedido.Contacto?.Trim(),
                    Albaranes = lineas.Where(l => l.Nº_Albarán.HasValue).Select(l => l.Nº_Albarán.Value).Distinct().OrderBy(n => n).ToList(),
                    // Carlos 01/12/26: con su fecha (aditivo; Albaranes se queda como estaba).
                    AlbaranesDetalle = lineas.Where(l => l.Nº_Albarán.HasValue)
                        .GroupBy(l => l.Nº_Albarán.Value)
                        .OrderBy(g => g.Key)
                        .Select(g => new AlbaranPreviaFinDeMes { Numero = g.Key, Fecha = g.Min(l => l.Fecha_Albarán) })
                        .ToList(),
                    Lineas = lineas.Count,
                    BaseImponible = lineas.Sum(l => l.Base_Imponible),
                    Total = lineas.Sum(l => l.Total)
                });
            }
            resumen.BaseImponible = resumen.Pedidos.Sum(p => p.BaseImponible);
            resumen.Total = resumen.Pedidos.Sum(p => p.Total);
            // Carlos 01/12/26 (Facturación): «Al completar el pedido» con parte servida, para decidir uno a uno.
            // Novedad 1811: el grupo propio de uno que ya toca facturar no se deja sin marcar (no hay nada que decidir).
            resumen.PedidoAlCompletar = grupo.AlCompletar?.Pedido ?? 0;
            resumen.PedidosSinCompletar = grupo.AlCompletar != null
                ? new List<PedidoSinCompletarFinDeMes>()
                : ReglaSinCompletarFinDeMes.PedidosSinCompletar(grupo.Pedidos);
            resumen.SinCompletar = resumen.PedidosSinCompletar.Any();

            Cliente ficha = db.Clientes
                .Where(f => f.Empresa == grupo.Empresa && f.Nº_Cliente == grupo.Cliente)
                .ToList()
                .FirstOrDefault(f => string.Equals((f.Contacto ?? string.Empty).Trim(), contactoFactura ?? string.Empty, StringComparison.OrdinalIgnoreCase));
            if (ficha != null)
            {
                resumen.Nombre = ficha.Nombre?.Trim();
                resumen.Direccion = ficha.Dirección?.Trim();
                resumen.CodigoPostal = ficha.CodPostal?.Trim();
                resumen.Poblacion = ficha.Población?.Trim();
                resumen.Provincia = ficha.Provincia?.Trim();
            }

            var avisos = new List<string>();
            if (grupo.AlCompletar != null)
            {
                avisos.Add(grupo.AlCompletar.Texto);
            }
            if (plan.ContactoDestinoOriginal != null
                && !string.Equals(plan.ContactoDestinoOriginal.Trim(), contactoFactura, StringComparison.OrdinalIgnoreCase))
            {
                avisos.Add($"La factura sale a nombre del contacto {contactoFactura} (la ficha principal), no del {plan.ContactoDestinoOriginal.Trim()} del pedido {destino.Número}; cada línea conserva su contacto.");
            }
            if (plan.DestinoConPendientes)
            {
                avisos.Add($"Al pedido {destino.Número} le quedan líneas sin servir: no entran en esta factura y se quedan en el pedido.");
            }
            if (ficha == null)
            {
                avisos.Add($"No se encuentra la ficha {grupo.Cliente}/{contactoFactura}.");
            }
            resumen.PlazoLegal = plan.PlazoLegal;
            if (plan.PlazoLegal?.Supera == true)
            {
                avisos.Add(plan.PlazoLegal.Texto);
            }
            resumen.Aviso = avisos.Any() ? string.Join(" ", avisos) : null;
            return resumen;
        }

        private static IEnumerable<LinPedidoVta> LineasQueEntran(GrupoPedidosFinDeMes grupo, DateTime fechaCorte)
            => (grupo.Pedidos ?? new List<CabPedidoVta>())
                .SelectMany(p => (p.LinPedidoVtas ?? new List<LinPedidoVta>()).Where(l => MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte)));

        /// <summary>
        /// Carlos 01/12/26: las retenciones vivas de los meses que puede tocar el corte (hasta un año atrás: la que aplica es la del
        /// mes de los albaranes que entran). Sin tabla, ninguna y un aviso. Nunca lanza.
        /// </summary>
        private IList<RetencionFinDeMes> LeerRetenciones(string empresa, DateTime fechaCorte, IList<string> avisos)
        {
            try
            {
                if (!Retenciones.TablaExiste())
                {
                    avisos.Add(RepositorioRetencionesFinDeMesSql.MOTIVO_SIN_TABLA);
                    return new List<RetencionFinDeMes>();
                }
                DateTime mes = ReglaRetencionFinDeMes.PrimerDiaDelMes(fechaCorte);
                return Retenciones.Vivas(empresa, mes.AddMonths(-12), mes) ?? new List<RetencionFinDeMes>();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, retenciones] No se han podido leer: {ex.Message}", ex));
                avisos.Add(AVISO_RETENCIONES_NO_LEIDAS);
                return new List<RetencionFinDeMes>();
            }
        }

        internal const string AVISO_RETENCIONES_NO_LEIDAS = "No se han podido leer las retenciones del fin de mes: no se ha retenido a nadie.";

        /// <summary>Carlos 01/12/26: el bloque Retenidos de la previa, uno por cliente (y empresa), con sus albaranes y su base.</summary>
        private IList<RetenidoFinDeMes> ResumirRetenidos(List<PlanGrupo> planes, DateTime fechaCorte)
        {
            var resultado = new List<RetenidoFinDeMes>();
            foreach (IGrouping<string, PlanGrupo> porCliente in planes.GroupBy(p => p.Grupo.Empresa + "|" + p.Grupo.Cliente).OrderBy(g => g.Key))
            {
                PlanGrupo primero = porCliente.First();
                List<AlbaranSinFacturar> albaranes = porCliente
                    .SelectMany(p => (p.Grupo.Pedidos ?? new List<CabPedidoVta>())
                        .SelectMany(ped => (ped.LinPedidoVtas ?? new List<LinPedidoVta>())
                            .Where(l => MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte))
                            .Select(l => new { Pedido = ped.Número, Linea = l })))
                    .GroupBy(x => x.Linea.Nº_Albarán ?? 0)
                    .Select(g => new AlbaranSinFacturar
                    {
                        Empresa = primero.Grupo.Empresa,
                        Cliente = primero.Grupo.Cliente,
                        Numero = g.Key,
                        Fecha = g.Min(x => x.Linea.Fecha_Albarán),
                        Pedido = g.Min(x => x.Pedido),
                        Base = g.Sum(x => x.Linea.Base_Imponible)
                    })
                    .OrderBy(a => a.Fecha).ThenBy(a => a.Numero)
                    .ToList();
                string nombre = null;
                try
                {
                    string empresa = primero.Grupo.Empresa;
                    string cliente = primero.Grupo.Cliente;
                    nombre = db.Clientes.Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente).ToList()
                        .OrderByDescending(c => c.ClientePrincipal).FirstOrDefault()?.Nombre?.Trim();
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Fin de mes, retenciones] No se ha podido leer el nombre del cliente {primero.Grupo.Cliente}: {ex.Message}", ex));
                }
                RetencionFinDeMes retencion = primero.Retencion;
                resultado.Add(new RetenidoFinDeMes
                {
                    Empresa = primero.Grupo.Empresa,
                    Cliente = primero.Grupo.Cliente,
                    Nombre = nombre,
                    Mes = ReglaRetencionFinDeMes.PrimerDiaDelMes(retencion.Mes),
                    Motivo = retencion.Motivo?.Trim(),
                    Usuario = retencion.Usuario?.Trim(),
                    FechaTope = ReglaRetencionFinDeMes.FechaTope(retencion.Mes),
                    Albaranes = albaranes,
                    Base = albaranes.Sum(a => a.Base)
                });
            }
            return resultado;
        }

        private string AvisoPreferencias()
        {
            try
            {
                return estrategia.PreferenciasDisponibles ? null : RepositorioClientesFinDeMesSql.MOTIVO_SIN_TABLA;
            }
            catch
            {
                return RepositorioClientesFinDeMesSql.MOTIVO_SIN_TABLA;
            }
        }

        private sealed class PlanGrupo
        {
            public GrupoPedidosFinDeMes Grupo { get; set; }
            public string MotivoSalto { get; set; }
            public CabPedidoVta Destino { get; set; }
            /// <summary>El contacto de cabecera del destino antes de ElegirDestino (tal cual, con su relleno).</summary>
            public string ContactoDestinoOriginal { get; set; }
            public Dictionary<int, string> ContactosAnteriores { get; set; } = new Dictionary<int, string>();
            public List<LinPedidoVta> LineasMovidas { get; set; } = new List<LinPedidoVta>();
            public bool DestinoConPendientes { get; set; }
            public string Huella { get; set; }
            /// <summary>Carlos 01/12/26: el plazo legal de pago de la factura que saldría.</summary>
            public PlazoLegalPago PlazoLegal { get; set; }
            /// <summary>Carlos 01/12/26: la retención que lo aparta del fin de mes (o null).</summary>
            public RetencionFinDeMes Retencion { get; set; }

            public void DeshacerContacto()
            {
                if (Destino != null && ContactoDestinoOriginal != null && !string.Equals(Destino.Contacto, ContactoDestinoOriginal, StringComparison.Ordinal))
                {
                    Destino.Contacto = ContactoDestinoOriginal;
                }
            }
        }

        private static void Saltar(IList<ClienteFinDeMesSaltado> saltados, GrupoPedidosFinDeMes grupo, List<int> numeros, string motivo,
            string codigo = null, PlazoLegalPago plazoLegal = null)
        {
            saltados.Add(new ClienteFinDeMesSaltado
            {
                Empresa = grupo.Empresa,
                Cliente = grupo.Cliente,
                Contacto = grupo.Contacto,
                Clave = grupo.Clave,
                Pedidos = numeros,
                Motivo = motivo,
                Codigo = codigo,
                PlazoLegal = plazoLegal
            });
        }

        private void QuitarMarcaAgrupada(string empresa, int numero)
        {
            CabPedidoVta cabecera = db.CabPedidoVtas.FirstOrDefault(c => c.Empresa == empresa && c.Número == numero);
            if (cabecera != null && cabecera.Agrupada)
            {
                cabecera.Agrupada = false;
                _ = db.SaveChanges();
            }
        }

        /// <summary>Vuelve a poner «al completar» (MantenerJunto) al destino. Devuelve un aviso si no se ha podido.</summary>
        private string RestaurarMantenerJunto(string empresa, int numero)
            => MantenerJuntoTemporal.Restaurar(db, empresa, numero, "Fin de mes #727");

        private void DescartarCambiosPendientes()
        {
            CambiosPendientesContexto.Descartar(db, "Fin de mes #727");
        }
    }
}
