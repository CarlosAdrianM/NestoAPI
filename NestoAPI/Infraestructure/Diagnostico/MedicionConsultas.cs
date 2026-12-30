using Hangfire;
using NestoAPI.Infraestructure.Contabilidad;
using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Infraestructure.PedidosVenta.Autorizaciones;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Models;
using NestoAPI.Models.Informes;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Diagnostico
{
    // Carlos 01/12/26: «que las lance el servidor de noche». Las consultas nuevas del día que no se han podido medir contra datos reales
    // (en horario no se recorren tablas grandes de producción) se miden por Hangfire fuera de horario, UNA detrás de otra, por su camino
    // real y SOLO LECTURA. El resultado, en ELMAH (prefijo «[Medición de consultas 01/12/26]») y en Modificaciones (Tabla
    // «MedicionConsultas»). Ver docs/claude/plataforma-avisos.md.

    /// <summary>Lo que devuelve una consulta medida: cuántas filas y, si hace falta, una frase.</summary>
    public class MedidaConsulta
    {
        public int? Filas { get; set; }
        public string Detalle { get; set; }
    }

    /// <summary>Una consulta de la lista: su nombre, el camino por el que se llama y la llamada.</summary>
    public class ConsultaAMedir
    {
        public string Nombre { get; set; }
        public string Camino { get; set; }
        [JsonIgnore]
        public Func<Task<MedidaConsulta>> Ejecutar { get; set; }
    }

    public class ResultadoConsultaMedida
    {
        public string Nombre { get; set; }
        public string Camino { get; set; }
        public long Milisegundos { get; set; }
        public int? Filas { get; set; }
        public string Detalle { get; set; }
        /// <summary>Null si ha ido bien.</summary>
        public string Error { get; set; }
        public bool Fallo => Error != null;
    }

    /// <summary>Una medición entera (lo que se guarda en Modificaciones y devuelve GET api/Diagnostico/MedirConsultas/Ultima).</summary>
    public class MedicionConsultasDTO
    {
        public DateTime Inicio { get; set; }
        public DateTime Fin { get; set; }
        /// <summary>Quién la programó (null: nadie).</summary>
        public string Usuario { get; set; }
        public List<ResultadoConsultaMedida> Consultas { get; set; } = new List<ResultadoConsultaMedida>();
        /// <summary>El mismo texto que queda en ELMAH: cabecera y una línea por consulta.</summary>
        public string Texto { get; set; }
    }

    /// <summary>POST api/Diagnostico/MedirConsultas.</summary>
    public class LanzamientoMedicionConsultasDTO
    {
        /// <summary>Null en ensayo.</summary>
        public string JobId { get; set; }
        public bool Ensayo { get; set; }
        /// <summary>Cuándo arranca (o arrancaría), hora de Madrid.</summary>
        public DateTime Programado { get; set; }
        /// <summary>«Nombre — camino», en el orden en que se miden.</summary>
        public List<string> Consultas { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>El medidor: una detrás de otra, nunca en paralelo; el fallo de una no para las demás.</summary>
    public static class MedidorConsultas
    {
        /// <summary>A partir de aquí, una consulta sale en el resumen de arriba.</summary>
        public const int MILISEGUNDOS_LENTA = 2000;

        public static string Prefijo(DateTime dia) => $"[Medición de consultas {dia:dd/MM/yy}]";

        public static async Task<MedicionConsultasDTO> MedirAsync(IEnumerable<ConsultaAMedir> consultas, Func<DateTime> ahora, string usuario)
        {
            var medicion = new MedicionConsultasDTO { Inicio = ahora(), Usuario = usuario };
            foreach (ConsultaAMedir consulta in consultas ?? Enumerable.Empty<ConsultaAMedir>())
            {
                var resultado = new ResultadoConsultaMedida { Nombre = consulta.Nombre, Camino = consulta.Camino };
                Stopwatch reloj = Stopwatch.StartNew();
                try
                {
                    MedidaConsulta medida = await consulta.Ejecutar().ConfigureAwait(false);
                    reloj.Stop();
                    resultado.Filas = medida?.Filas;
                    resultado.Detalle = medida?.Detalle;
                }
                catch (Exception ex)
                {
                    reloj.Stop();
                    resultado.Error = MensajeCompleto(ex);
                }
                resultado.Milisegundos = reloj.ElapsedMilliseconds;
                medicion.Consultas.Add(resultado);
            }
            medicion.Fin = ahora();
            medicion.Texto = Texto(medicion);
            return medicion;
        }

        public static string Linea(ResultadoConsultaMedida r)
        {
            if (r.Fallo)
            {
                return $"- {r.Nombre}: ERROR tras {r.Milisegundos} ms: {r.Error}";
            }
            string filas = r.Filas.HasValue ? $"{r.Filas.Value} filas" : "sin filas";
            return $"- {r.Nombre}: {r.Milisegundos} ms, {filas}." + (string.IsNullOrWhiteSpace(r.Detalle) ? string.Empty : " " + r.Detalle.Trim());
        }

        public static string Texto(MedicionConsultasDTO m)
        {
            int fallos = m.Consultas.Count(c => c.Fallo);
            string quien = string.IsNullOrWhiteSpace(m.Usuario) ? string.Empty : $", programada por {m.Usuario}";
            string cabecera = $"{Prefijo(m.Inicio)} {m.Consultas.Count} consultas, una detrás de otra, del {m.Inicio:dd/MM/yyyy HH:mm} a las {m.Fin:HH:mm}{quien}; " +
                (fallos == 0 ? "ninguna con error." : $"{fallos} con error.");
            return cabecera + Environment.NewLine + Resumen(m) + Environment.NewLine + string.Join(Environment.NewLine, m.Consultas.Select(Linea));
        }

        /// <summary>Lo que hay que mirar cada mañana, antes que nada: lo que ha fallado y lo que tarda más de 2 s, de más a menos.</summary>
        internal static string Resumen(MedicionConsultasDTO m)
        {
            List<string> fallos = m.Consultas.Where(c => c.Fallo).Select(c => c.Nombre).ToList();
            List<string> lentas = m.Consultas.Where(c => !c.Fallo && c.Milisegundos > MILISEGUNDOS_LENTA).OrderByDescending(c => c.Milisegundos)
                .Select(c => $"{c.Nombre} ({c.Milisegundos / 1000m:N1} s)").ToList();
            return (fallos.Count == 0 ? "HAN FALLADO: ninguna." : $"HAN FALLADO ({fallos.Count}): {string.Join(" | ", fallos)}.") + Environment.NewLine +
                (lentas.Count == 0 ? "MÁS DE 2 S: ninguna." : $"MÁS DE 2 S ({lentas.Count}): {string.Join(" | ", lentas)}.");
        }

        internal static string MensajeCompleto(Exception ex)
        {
            var partes = new List<string>();
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                partes.Add(e.Message);
            }
            return string.Join(" → ", partes.Distinct());
        }
    }

    /// <summary>
    /// El contraste del resumen de ventas con Unión Láser aparte (sugerencia 1533): (sin UL + UL) por vendedor y grupo frente al
    /// oficial, la parte de UL que se descarta por no tener fila en el oficial y las filas donde UL pasa del oficial. Pura.
    /// </summary>
    public static class ContrasteUnionLaser
    {
        public static string Frase(IList<ResumenVentasDTO> oficial, IList<VentaUnionLaserDTO> unionLaser)
        {
            oficial = oficial ?? new List<ResumenVentasDTO>();
            unionLaser = unionLaser ?? new List<VentaUnionLaserDTO>();
            List<ResumenVentasUnionLaserDTO> separado = GestorResumenVentasUnionLaser.Separar(oficial, unionLaser);
            decimal mayor = 0;
            string donde = null;
            int ulMayorQueOficial = 0;
            for (int i = 0; i < oficial.Count; i++)
            {
                ResumenVentasComparativaDTO comparativa = GeneradorPdfResumenVentas.Comparar(oficial[i]);
                ResumenVentasUnionLaserDTO s = separado[i];
                decimal diferencia = Math.Max(Math.Abs(s.AnnoActual + s.UnionLaserActual - comparativa.AnnoActual),
                    Math.Abs(s.AnnoAnterior + s.UnionLaserAnterior - comparativa.AnnoAnterior));
                if (diferencia > mayor)
                {
                    mayor = diferencia;
                    donde = $"{oficial[i].Vendedor?.Trim()}/{oficial[i].Grupo?.Trim()}";
                }
                if ((s.UnionLaserActual > 0 && s.AnnoActual < 0) || (s.UnionLaserAnterior > 0 && s.AnnoAnterior < 0))
                {
                    ulMayorQueOficial++;
                }
            }
            var claves = new HashSet<string>(oficial.Select(o => Clave(o.Vendedor, o.Grupo)), StringComparer.OrdinalIgnoreCase);
            List<VentaUnionLaserDTO> descartadas = unionLaser.Where(u => !claves.Contains(Clave(u.Vendedor, u.Grupo))).ToList();

            string cuadre = mayor == 0
                ? $"CUADRA: sin UL + UL = oficial en las {oficial.Count} filas por vendedor y grupo."
                : $"NO CUADRA: la mayor diferencia es de {mayor:N2} € ({donde}).";
            string ul = unionLaser.Count == 0
                ? "ATENCIÓN: 0 filas de Unión Láser en todo el periodo: el filtro de familia no casa (o no se ha vendido nada de Unión Láser)."
                : $"Unión Láser: {unionLaser.Count} filas, {unionLaser.Where(u => !u.Anterior).Sum(u => u.Venta):N2} € este periodo y " +
                  $"{unionLaser.Where(u => u.Anterior).Sum(u => u.Venta):N2} € el año anterior.";
            string resto = $" Descartadas por no tener fila en el oficial: {descartadas.Count} ({descartadas.Sum(u => u.Venta):N2} €). " +
                $"Filas donde UL pasa del oficial (sin UL negativo): {ulMayorQueOficial}.";
            return cuadre + " " + ul + resto;
        }

        private static string Clave(string vendedor, string grupo) => (vendedor ?? "").Trim() + "|" + (grupo ?? "").Trim();
    }

    /// <summary>
    /// La lista de consultas de hoy (01/12/26), cada una por su camino real y de SOLO LECTURA: cada una abre su contexto con
    /// <see cref="TIEMPO_ESPERA"/> s de espera y lo cierra SIN SaveChanges. Nada de avisos, correos, campana ni rastro de «ya avisado».
    /// </summary>
    public static partial class CatalogoMedicionConsultas
    {
        public const int TIEMPO_ESPERA = 120;

        /// <summary>«l.»: el expediente del último cobro de subvención de curso (para medir la consulta con datos reales).</summary>
        internal const string SQL_ULTIMO_EXPEDIENTE_SUBVENCION = @"
SELECT TOP 1 RTRIM([Nº Documento]) FROM dbo.Contabilidad
WHERE Empresa = '1' AND [Nº Cuenta] = @Cuenta AND Haber > 0 AND [Nº Documento] LIKE '[12][0-9][0-9][0-9]/%'
ORDER BY Fecha DESC, [Nº Orden] DESC";
        private static readonly string[] EMPRESAS = { "1", "3" };

        internal static NVEntities Contexto()
        {
            NVEntities db = CrearContexto();
            db.Database.CommandTimeout = TIEMPO_ESPERA;
            return db;
        }

        /// <param name="ahora">Hora de Madrid del arranque: el mes anterior y el corte del fin de mes salen de aquí.</param>
        public static List<ConsultaAMedir> Crear(DateTime ahora)
        {
            DateTime hoy = ahora.Date;
            DateTime mesAnterior = ReglaRetencionFinDeMes.MesAnterior(hoy);
            DateTime finMesAnterior = mesAnterior.AddMonths(1).AddDays(-1);
            DateTime primeroDeAnno = new DateTime(finMesAnterior.Year, 1, 1);
            string nombreMes = $"{mesAnterior:MM/yyyy}";
            var lista = new List<ConsultaAMedir>();

            // a. Albaranes del mes anterior sin facturar.
            foreach (string empresa in EMPRESAS)
            {
                lista.Add(new ConsultaAMedir
                {
                    Nombre = $"a. Albaranes sin facturar de {nombreMes}, empresa {empresa}",
                    Camino = "LectorAlbaranesSinFacturarEf.Leer y .Nombres",
                    Ejecutar = () =>
                    {
                        using (NVEntities db = Contexto())
                        {
                            var lector = new LectorAlbaranesSinFacturarEf(db);
                            IList<AlbaranSinFacturar> albaranes = lector.Leer(empresa, mesAnterior);
                            List<string> clientes = albaranes.Select(x => x.Cliente).Distinct().ToList();
                            IDictionary<string, string> nombres = lector.Nombres(empresa, clientes);
                            return Task.FromResult(new MedidaConsulta
                            {
                                Filas = albaranes.Count,
                                Detalle = $"{clientes.Count} clientes ({nombres.Count} con nombre), {albaranes.Sum(x => x.Base):N2} € de base."
                            });
                        }
                    }
                });
            }

            // b. «Ya avisado» del aviso de albaranes pendientes (solo la lectura).
            lista.Add(new ConsultaAMedir
            {
                Nombre = "b. «Ya avisado» de los albaranes sin facturar (Modificaciones)",
                Camino = "AvisoAlbaranesSinFacturarJobsService.YaAvisado",
                Ejecutar = () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        bool ya = AvisoAlbaranesSinFacturarJobsService.YaAvisado(db, hoy);
                        return Task.FromResult(new MedidaConsulta { Filas = ya ? 1 : 0, Detalle = ya ? "Hoy ya se había avisado." : "Hoy no se había avisado." });
                    }
                }
            });

            // c. Prepagos huérfanos: la principal y, para un huérfano, los posibles destinos.
            FilaPrepagoVigilado huerfano = null;
            lista.Add(new ConsultaAMedir
            {
                Nombre = "c1. Prepagos huérfanos (consulta principal)",
                Camino = "LectorPrepagosHuerfanosSql.Leer (sin el aviso)",
                Ejecutar = () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        List<FilaPrepagoVigilado> filas = new LectorPrepagosHuerfanosSql(db).Leer(ReglaPrepagosHuerfanos.DESDE);
                        List<FilaPrepagoVigilado> huerfanos = filas.Where(f => ReglaPrepagosHuerfanos.Clasificar(f, ahora) != null).ToList();
                        huerfano = huerfanos.FirstOrDefault(f => ReglaPrepagosHuerfanos.Clasificar(f, ahora) != ReglaPrepagosHuerfanos.CASO_PEDIDO_FACTURADO);
                        return Task.FromResult(new MedidaConsulta { Filas = filas.Count, Detalle = $"{huerfanos.Count} huérfanos." });
                    }
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "c2. Prepagos huérfanos: posibles destinos de uno",
                Camino = "LectorPrepagosHuerfanosSql.PosiblesDestinos",
                Ejecutar = () =>
                {
                    if (huerfano == null)
                    {
                        return Task.FromResult(new MedidaConsulta { Detalle = "No hay ningún huérfano (sin facturar): no se ha medido." });
                    }
                    using (NVEntities db = Contexto())
                    {
                        List<int> destinos = new LectorPrepagosHuerfanosSql(db).PosiblesDestinos(huerfano.Empresa?.Trim(), huerfano.Cliente?.Trim(), huerfano.Pedido);
                        return Task.FromResult(new MedidaConsulta { Filas = destinos.Count, Detalle = $"Prepago {huerfano.Id} (pedido {huerfano.Pedido})." });
                    }
                }
            });

            // d. Estado de un cobro con tarjeta: el último PagosTPV autorizado.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "d. Estado del último cobro con tarjeta autorizado",
                Camino = "LectorEstadoCobroTPVEf.LeerPago y .LeerEstado",
                Ejecutar = async () =>
                {
                    int id;
                    using (NVEntities db = Contexto())
                    {
                        string autorizado = Constantes.EstadosPagoTPV.AUTORIZADO;
                        id = db.PagosTPV.Where(p => p.Estado == autorizado).OrderByDescending(p => p.Id).Select(p => p.Id).FirstOrDefault();
                    }
                    if (id == 0)
                    {
                        return new MedidaConsulta { Detalle = "No hay ningún PagosTPV autorizado: no se ha medido." };
                    }
                    var lector = new LectorEstadoCobroTPVEf(Contexto);
                    PagoTPV pago = await lector.LeerPago(id).ConfigureAwait(false);
                    DatosEstadoCobroTPV estado = await lector.LeerEstado(pago).ConfigureAwait(false);
                    return new MedidaConsulta
                    {
                        Filas = estado.Apuntes.Count + estado.Prepagos.Count + estado.PendienteEfectos.Count,
                        Detalle = $"Pago {id}: {estado.Apuntes.Count} apuntes, {estado.Prepagos.Count} prepagos, {estado.PendienteEfectos.Count} efectos."
                    };
                }
            });

            // e. Resumen de ventas con Unión Láser aparte, y el oficial para contrastar.
            AgregarResumenVentas(lista, $"{nombreMes}", mesAnterior, finMesAnterior);
            AgregarResumenVentas(lista, $"{primeroDeAnno:dd/MM/yyyy}-{finMesAnterior:dd/MM/yyyy}", primeroDeAnno, finMesAnterior);

            // f. Vista previa del fin de mes (solo lectura) y g. el cambio de plazos de un grupo en ENSAYO.
            GrupoPreviaFinDeMes grupoEnsayo = null;
            foreach (string empresa in EMPRESAS)
            {
                lista.Add(new ConsultaAMedir
                {
                    Nombre = $"f. Vista previa del fin de mes, empresa {empresa}, corte {hoy:dd/MM/yyyy}",
                    Camino = "ServicioFacturarFinDeMes.Previa",
                    Ejecutar = () =>
                    {
                        using (NVEntities db = Contexto())
                        {
                            PreviaFinDeMes previa = ServicioFinDeMes(db).Previa(new OpcionesFinDeMes { Empresa = empresa, FechaCorte = hoy });
                            int sinCalcular = previa.Grupos.Count(g => g.PlazoLegal == null || !g.PlazoLegal.Calculable);
                            if (grupoEnsayo == null)
                            {
                                grupoEnsayo = previa.Grupos.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g.PlazosPago));
                            }
                            return Task.FromResult(new MedidaConsulta
                            {
                                Filas = previa.Grupos.Count,
                                Detalle = $"{previa.Grupos.Count} grupos: {previa.GruposQueSuperanPlazoLegal?.Cantidad ?? 0} superan los 60 días, " +
                                    $"{sinCalcular} sin calcular. {previa.Saltados.Count} saltados, {previa.Retenidos?.Count ?? 0} retenidos, " +
                                    $"{previa.Errores.Count} errores, {previa.Avisos.Count} avisos."
                            });
                        }
                    }
                });
            }
            lista.Add(new ConsultaAMedir
            {
                Nombre = "g. Cambio de plazos de un grupo del fin de mes, en ENSAYO",
                Camino = "ServicioFacturarFinDeMes.CambiarPlazosGrupo (Ensayo = true, los mismos plazos)",
                Ejecutar = () =>
                {
                    if (grupoEnsayo == null)
                    {
                        return Task.FromResult(new MedidaConsulta { Detalle = "La vista previa no ha dado ningún grupo con plazos: no se ha medido." });
                    }
                    using (NVEntities db = Contexto())
                    {
                        CambioPlazosGrupoFinDeMes cambio = ServicioFinDeMes(db).CambiarPlazosGrupo(new OpcionesCambioPlazosFinDeMes
                        {
                            Empresa = grupoEnsayo.Empresa,
                            FechaCorte = hoy,
                            Clave = grupoEnsayo.Clave,
                            Huella = grupoEnsayo.Huella,
                            PlazosPago = grupoEnsayo.PlazosPago,
                            FormaPago = null,
                            Ensayo = true
                        }, "Sistema (medición de consultas)");
                        return Task.FromResult(new MedidaConsulta { Filas = cambio.Pedidos.Count, Detalle = $"Grupo {grupoEnsayo.Clave}." });
                    }
                }
            });

            // h. Autorizaciones pendientes (las pendientes no tienen límite de fecha).
            lista.Add(new ConsultaAMedir
            {
                Nombre = "h. Autorizaciones de pedidos pendientes",
                Camino = "RepositorioAutorizacionesPedido.Listado (soloPendientes), la consulta de ServicioAutorizacionesPedido.Listado",
                Ejecutar = async () =>
                {
                    var repositorio = new RepositorioAutorizacionesPedido(Contexto);
                    List<FilaAutorizacionPedido> filas = await repositorio.Listado(hoy.AddDays(-ReglasAutorizacionPedido.DIAS_LISTADO), true).ConfigureAwait(false);
                    return new MedidaConsulta { Filas = filas?.Count ?? 0 };
                }
            });

            // i. Incidencia 1556 (02/12/26): la consulta de las peticiones de autorización duplicadas (una más por listado con pendientes).
            lista.Add(new ConsultaAMedir
            {
                Nombre = "i. Autorizaciones de pedidos: posibles peticiones duplicadas",
                Camino = "RepositorioAutorizacionesPedido.ParejasPosiblesDuplicadas (todas), la consulta de ServicioAutorizacionesPedido.Listado con pendientes",
                Ejecutar = async () =>
                {
                    var repositorio = new RepositorioAutorizacionesPedido(Contexto);
                    List<FilaAutorizacionPedido> filas = await repositorio.ParejasPosiblesDuplicadas(null).ConfigureAwait(false);
                    int duplicadas = ReglaAutorizacionDuplicada.Duplicadas((filas ?? new List<FilaAutorizacionPedido>()).Select(SolicitudComparable.De)).Count;
                    return new MedidaConsulta { Filas = filas?.Count ?? 0, Detalle = $"{duplicadas} pendientes parecen duplicadas." };
                }
            });

            // j. Permisos de los pedidos (Carlos 02/12/26): los pedidos que creó un usuario, la lista de pendientes con ellos, la búsqueda y
            // el creador de un pedido. Sin dbo.PedidosVentaCreadores (falta el script), j1 y j2 no miden y lo dicen.
            string usuarioCreador = null;
            List<int> creadosPendientes = null;
            lista.Add(new ConsultaAMedir
            {
                Nombre = "j1. Permisos de pedidos: los pendientes que creó el usuario que más pedidos ha creado",
                Camino = "PedidosCreadosPorUsuario.Pendientes (dbo.PedidosVentaCreadores por IX_PedidosVentaCreadores_Usuario)",
                Ejecutar = () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        if (!TablaCreadoresPedido.Existe(db))
                        {
                            return Task.FromResult(new MedidaConsulta { Detalle = "Sin dbo.PedidosVentaCreadores (falta el script): no se ha medido." });
                        }
                        usuarioCreador = db.Database.SqlQuery<string>("SELECT TOP 1 RTRIM(Usuario) FROM dbo." + RegistroCreadorPedido.TABLA +
                            " GROUP BY Usuario ORDER BY COUNT(*) DESC").FirstOrDefault();
                        if (usuarioCreador == null)
                        {
                            return Task.FromResult(new MedidaConsulta { Filas = 0, Detalle = "La tabla está vacía: no se ha medido." });
                        }
                        creadosPendientes = PedidosCreadosPorUsuario.Pendientes(db, usuarioCreador);
                        return Task.FromResult(new MedidaConsulta { Filas = creadosPendientes.Count, Detalle = $"Usuario {usuarioCreador}." });
                    }
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "j2. Permisos de pedidos: lista de pendientes de un vendedor con los pedidos que creó el usuario",
                Camino = "PedidosVentaController.ResumirPedidos con FiltroPedidosDelUsuario (OR Número IN …)",
                Ejecutar = async () =>
                {
                    if (creadosPendientes == null || creadosPendientes.Count == 0)
                    {
                        return new MedidaConsulta { Detalle = "Sin pedidos creados pendientes: la lista es la de siempre; no se ha medido." };
                    }
                    string vendedor;
                    using (NVEntities db = Contexto())
                    {
                        vendedor = Controllers.ParametrosUsuarioController.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuarioCreador,
                            ServicioPermisosPedido.PARAMETRO_VENDEDOR)?.Trim()
                            ?? db.CabPedidoVtas.OrderByDescending(c => c.Número).Select(c => c.Vendedor).FirstOrDefault()?.Trim();
                    }
                    List<string> equipo = await new Vendedores.ServicioVendedores().VendedoresEquipoString(Constantes.Empresas.EMPRESA_POR_DEFECTO, vendedor)
                        .ConfigureAwait(false);
                    using (var controlador = new Controllers.PedidosVentaController(Contexto()))
                    {
                        List<ResumenPedidoVentaDTO> resumen = controlador.ResumirPedidos(equipo, null, true, null, creadosPendientes);
                        return new MedidaConsulta
                        {
                            Filas = resumen.Count,
                            Detalle = $"Vendedor {vendedor} ({equipo.Count} en su equipo), {creadosPendientes.Count} creados por {usuarioCreador}."
                        };
                    }
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "j3. Permisos de pedidos: búsqueda por nombre («SALON») con el alcance de un vendedor",
                Camino = "PedidosVentaController.BuscarPedidos (ReglaBusquedaPedidos.Clientes y .Alcance, PedidosCreadosPorUsuario.DeClientes)",
                Ejecutar = async () =>
                {
                    var usuario = new UsuarioAccesoPedido { Usuario = usuarioCreador ?? "medicion", Vendedor = "NV", Equipo = new List<string> { "NV" } };
                    using (var controlador = new Controllers.PedidosVentaController(Contexto()))
                    {
                        List<ResumenPedidoVentaDTO> resumen = await controlador.BuscarPedidos(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                            ReglaBusquedaPedidos.Clasificar("SALON"), usuario).ConfigureAwait(false);
                        return new MedidaConsulta { Filas = resumen.Count };
                    }
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "j4. Permisos de pedidos: búsqueda por teléfono con el alcance de Tiendas (cualquier pedido)",
                Camino = "PedidosVentaController.BuscarPedidos (REPLACE del teléfono de la ficha y LIKE)",
                Ejecutar = async () =>
                {
                    string telefono;
                    using (NVEntities db = Contexto())
                    {
                        telefono = db.Clientes.Where(c => c.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && c.Teléfono.Length >= 9)
                            .OrderByDescending(c => c.Nº_Cliente).Select(c => c.Teléfono).FirstOrDefault();
                    }
                    CriterioBusquedaPedidos criterio = ReglaBusquedaPedidos.Clasificar((telefono ?? string.Empty).Split('/')[0]);
                    if (criterio.Tipo != TipoBusquedaPedidos.Telefono)
                    {
                        return new MedidaConsulta { Detalle = $"El teléfono «{telefono}» no se lee como teléfono: no se ha medido." };
                    }
                    var tienda = new UsuarioAccesoPedido { Usuario = "medicion", Grupos = new List<string> { Constantes.GruposSeguridad.TIENDAS } };
                    using (var controlador = new Controllers.PedidosVentaController(Contexto()))
                    {
                        List<ResumenPedidoVentaDTO> resumen = await controlador.BuscarPedidos(Constantes.Empresas.EMPRESA_POR_DEFECTO, criterio, tienda)
                            .ConfigureAwait(false);
                        return new MedidaConsulta { Filas = resumen.Count, Detalle = $"Teléfono {criterio.Valor}." };
                    }
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "j5. Permisos de pedidos: quién creó el último pedido (tabla o primera línea)",
                Camino = "LectorCreadorPedido.Leer (la del PUT, el DELETE y el GET de un pedido)",
                Ejecutar = async () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        var ultimo = db.CabPedidoVtas.OrderByDescending(c => c.Número).Select(c => new { c.Empresa, c.Número }).FirstOrDefault();
                        if (ultimo == null)
                        {
                            return new MedidaConsulta { Detalle = "No hay pedidos." };
                        }
                        CreadorPedido creador = await LectorCreadorPedido.Leer(db, ultimo.Empresa, ultimo.Número).ConfigureAwait(false);
                        return new MedidaConsulta
                        {
                            Filas = creador.Conocido ? 1 : 0,
                            Detalle = $"Pedido {ultimo.Número}: {creador.Usuario ?? "desconocido"} ({creador.Fuente})."
                        };
                    }
                }
            });

            // k. Cuenta de explotación por sedes (Carlos 02/12/26): el lote de CuentaExplotacionSedes.sql, del 1 de enero al fin del mes anterior.
            lista.Add(new ConsultaAMedir
            {
                Nombre = $"k. Cuenta de explotación por sedes, {primeroDeAnno:dd/MM/yyyy}-{finMesAnterior:dd/MM/yyyy}",
                Camino = "ServicioCuentaExplotacionSedes.Leer (LectorCuentaExplotacionSedesSql: CuentaExplotacionSedes.sql en un lote)",
                Ejecutar = async () =>
                {
                    CuentaExplotacionSedesDTO cuenta = await new ServicioCuentaExplotacionSedes(new LectorCuentaExplotacionSedesSql())
                        .Leer(primeroDeAnno, finMesAnterior, true).ConfigureAwait(false);
                    return new MedidaConsulta
                    {
                        Filas = cuenta.Filas.Count,
                        Detalle = $"{cuenta.Cuadre?.Texto} {cuenta.CuentasSinClasificar.Count} cuentas sin clasificar, {cuenta.CuentasRepetidas.Count} repetidas."
                    };
                }
            });

            // l. Subvención de un expediente para el cuadre de banco (Carlos 02/12/26): la del último expediente cobrado en la 47080001.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "l. Subvención de curso de un expediente (cuadre de banco)",
                Camino = "ServicioSubvencionesCurso.Leer (LectorSubvencionesCursoSql: una consulta sobre Contabilidad)",
                Ejecutar = async () =>
                {
                    string expediente;
                    using (NVEntities db = Contexto())
                    {
                        expediente = db.Database.SqlQuery<string>(SQL_ULTIMO_EXPEDIENTE_SUBVENCION,
                            new System.Data.SqlClient.SqlParameter("@Cuenta", ReglaPagoSubvencionCurso.CUENTA_SUBVENCION)).FirstOrDefault();
                    }
                    if (expediente == null)
                    {
                        return new MedidaConsulta { Detalle = "No hay ningún cobro de subvención en la 47080001: no se ha medido." };
                    }
                    SubvencionExpedienteDTO s = await new ServicioSubvencionesCurso(new LectorSubvencionesCursoSql(Contexto))
                        .Leer(Constantes.Empresas.EMPRESA_POR_DEFECTO, expediente, 1M).ConfigureAwait(false);
                    return new MedidaConsulta
                    {
                        Filas = s?.PagosAnteriores.Count,
                        Detalle = $"Expediente {expediente}: curso {s?.Curso ?? "?"}, {s?.PagosAnteriores.Count ?? 0} pago(s)."
                    };
                }
            });
            // l. Circuito de devoluciones (02/12/26): lo pendiente de Devueltos sin el límite de 60 días y las líneas para abonar de un envío.
            AgregarCircuitoDevoluciones(lista);

            // m. Concesión de cursos subvencionados (NestoAPI#901 corte 2b, 03/12/26): las dos lecturas nuevas de Contabilidad.
            lista.Add(new ConsultaAMedir
            {
                Nombre = $"m. Concesiones de cursos: la 47080001 al Debe desde {new DateTime(hoy.Year - 1, 1, 1):dd/MM/yyyy} y los cobros del último expediente",
                Camino = "RepositorioProyectos.LeerApuntesDeuda (la del contexto de la concesión) y LeerCobrosConcesion (la de la ficha del proyecto)",
                Ejecutar = async () =>
                {
                    string expediente;
                    using (NVEntities db = Contexto())
                    {
                        expediente = db.Database.SqlQuery<string>(SQL_ULTIMO_EXPEDIENTE_SUBVENCION,
                            new System.Data.SqlClient.SqlParameter("@Cuenta", ReglaPagoSubvencionCurso.CUENTA_SUBVENCION)).FirstOrDefault();
                    }
                    Proyectos.RepositorioProyectos repositorio = Proyectos.RepositorioProyectos.DesdeConfiguracion();
                    List<Proyectos.FilaApunteContable> deuda = await repositorio.LeerApuntesDeuda(Constantes.Empresas.EMPRESA_POR_DEFECTO, new DateTime(hoy.Year - 1, 1, 1))
                        .ConfigureAwait(false);
                    List<Proyectos.FilaCobroConcesion> cobros = expediente == null ? new List<Proyectos.FilaCobroConcesion>()
                        : await repositorio.LeerCobrosConcesion(Constantes.Empresas.EMPRESA_POR_DEFECTO, new List<string> { expediente }).ConfigureAwait(false);
                    return new MedidaConsulta
                    {
                        Filas = deuda.Count + cobros.Count,
                        Detalle = $"{deuda.Count} apunte(s) al Debe de la 47080001; {cobros.Count} cobro(s) del expediente {expediente ?? "(ninguno)"}."
                    };
                }
            });

            // n. KPI de códigos de barras con las lecturas en otro producto (NestoAPI#914, 09/12/26): las últimas 8 semanas, como el job.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "n. Códigos de barras añadidos desde Ariadna con sus lecturas en otro producto (8 semanas)",
                Camino = "FuentesKpiSql.CodigosBarrasAnadidos (SQL_CODIGOS_BARRAS_ANADIDOS con LecturasNoCasadasAlmacen)",
                Ejecutar = () =>
                {
                    List<Calidad.Tablero.CodigoBarrasAnadidoKpi> codigos = Calidad.Tablero.FuentesKpiSql.DesdeConfiguracion()
                        .CodigosBarrasAnadidos(hoy.AddDays(-56), hoy.AddDays(1));
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = codigos.Count,
                        Detalle = $"{codigos.Count(c => c.LecturasEnOtroProducto > 0)} con lecturas en otro producto " +
                            $"({codigos.Count(c => c.LecturasEnOtroProducto > 0 && !c.Activo)} ya de baja)."
                    });
                }
            });

            // o. Encuestas a clientes, corte E2 (NestoAPI#914, 09/12/26): las tres consultas nuevas, de solo lectura.
            lista.Add(new ConsultaAMedir
            {
                Nombre = $"o. Encuestas: historial del gobernador con las respuestas de E2 ({Calidad.Encuestas.ServicioEncuestas.DIAS_HISTORIAL} días)",
                Camino = "LectorEncuestasSql.LeerHistorial (SQL_HISTORIAL con CalidadEncuestasEnvios y CalidadEncuestasRespuestas)",
                Ejecutar = () =>
                {
                    List<Calidad.Encuestas.EncuestaHistorial> historial = Calidad.Encuestas.LectorEncuestasSql.DesdeConfiguracion()
                        .LeerHistorial(Constantes.Empresas.EMPRESA_POR_DEFECTO, hoy.AddDays(-Calidad.Encuestas.ServicioEncuestas.DIAS_HISTORIAL));
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = historial.Count,
                        Detalle = $"{historial.Count(h => h.Enviada)} enviadas, {historial.Count(h => h.Contestada)} contestadas."
                    });
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "o1. Encuestas: las decididas sin mandar de los últimos días (lo que leería el job de envío)",
                Camino = "RepositorioEnvioEncuestasSql.LeerPendientes (SQL_PENDIENTES)",
                Ejecutar = () =>
                {
                    Calidad.Encuestas.RepositorioEnvioEncuestasSql repo = Calidad.Encuestas.RepositorioEnvioEncuestasSql.DesdeConfiguracion();
                    if (!repo.ExistenTablas())
                    {
                        return Task.FromResult(new MedidaConsulta { Filas = 0, Detalle = "Sin las tablas de Scripts/Issue914v: no se lee nada." });
                    }
                    int filas = repo.LeerPendientes(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                        hoy.AddDays(-Calidad.Encuestas.ParametrosEnvioEncuestas.DIAS_PENDIENTE), hoy, Calidad.Encuestas.ParametrosEncuestas.TOPE_DIARIO_POR_DEFECTO).Count;
                    return Task.FromResult(new MedidaConsulta { Filas = filas });
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "o2. Encuestas: resultados de los últimos 90 días",
                Camino = "RepositorioEnvioEncuestasSql.LeerResultados (SQL_RESULTADOS)",
                Ejecutar = () =>
                {
                    Calidad.Encuestas.RepositorioEnvioEncuestasSql repo = Calidad.Encuestas.RepositorioEnvioEncuestasSql.DesdeConfiguracion();
                    if (!repo.ExistenTablas())
                    {
                        return Task.FromResult(new MedidaConsulta { Filas = 0, Detalle = "Sin las tablas de Scripts/Issue914v: no se lee nada." });
                    }
                    int filas = repo.LeerResultados(Constantes.Empresas.EMPRESA_POR_DEFECTO, hoy.AddDays(-90), hoy.AddDays(1)).Count;
                    return Task.FromResult(new MedidaConsulta { Filas = filas });
                }
            });

            // p. Club Oro y Platino (NestoAPI#918, 09/12/26): la consulta de la foto nocturna (12 meses de facturación sin aparatos y
            // 24 de impagados, empresa y espejo) y la del nivel vigente «al momento» (impagado sin liquidar de una clienta). Solo lectura.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "p. Club: compras de 12 meses sin aparatos e impagados de 24 por ficha (la foto nocturna)",
                Camino = "RepositorioClubSql.LeerCifras (SQL_CIFRAS)",
                Ejecutar = () =>
                {
                    List<Club.CifraFichaClub> cifras = Club.RepositorioClubSql.DesdeConfiguracion()
                        .LeerCifras(Constantes.Empresas.EMPRESA_POR_DEFECTO, hoy.AddMonths(-12), hoy.AddMonths(-24), hoy);
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = cifras.Count,
                        Detalle = $"{cifras.Count(c => c.Compras >= 2500m)} fichas desde 2.500 €, {cifras.Count(c => c.Impagados > 0)} con impagados."
                    });
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "p1. Club: impagado sin liquidar de una clienta (nivel vigente al momento)",
                Camino = "RepositorioClubSql.LeerImpagadoSinLiquidar (SQL_IMPAGADO_SIN_LIQUIDAR)",
                Ejecutar = () =>
                {
                    Club.RepositorioClubSql repo = Club.RepositorioClubSql.DesdeConfiguracion();
                    Club.FotoClub foto = repo.ExistenTablas() ? repo.LeerUltimaFoto(Constantes.Empresas.EMPRESA_POR_DEFECTO) : null;
                    List<string> fichas = foto?.Filas.OrderByDescending(f => f.Fichas.Count).Select(f => f.Fichas).FirstOrDefault()
                        ?? new List<string> { Constantes.ClientesEspeciales.EL_EDEN };
                    DateTime? masAntiguo = repo.LeerImpagadoSinLiquidar(Constantes.Empresas.EMPRESA_POR_DEFECTO, fichas, new DateTime(2000, 1, 1));
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = masAntiguo.HasValue ? 1 : 0,
                        Detalle = $"Fichas {string.Join(", ", fichas)}{(foto == null ? " (sin foto del club: El Edén de prueba)" : string.Empty)}."
                    });
                }
            });

            // q. Ofertas N+M en la tienda (NestoAPI#877, 09/12/26): la vista previa del reenvío completo, que lee las ofertas generales
            // y, en UNA consulta, los datos de la puerta de publicación de los productos de las que pueden ir activas (familias enteras).
            // Para medirla aunque nadie haya puesto todavía audiencia, se lee también con TODAS las vigentes como si la tuvieran.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "q. Ofertas en la tienda: productos de las ofertas N+M vigentes (vista previa del reenvío)",
                Camino = "FuenteOfertasTiendaSql.LeerOfertas + LeerProductos (ConstructorOfertasTienda.VistaPrevia)",
                Ejecutar = async () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        db.Configuration.LazyLoadingEnabled = false;
                        FuenteOfertasTiendaSql fuente = new FuenteOfertasTiendaSql(db);
                        List<FilaOfertaTienda> filas = await fuente.LeerOfertas(Constantes.Empresas.EMPRESA_POR_DEFECTO).ConfigureAwait(false);
                        List<FilaOfertaTienda> vigentes = filas.Where(f => !f.Denegar && !ReglaOfertaTienda.EstaCaducada(f, hoy)).ToList();
                        List<ProductoOfertaTienda> productos = await fuente.LeerProductos(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                            vigentes.Where(f => f.EsDeFamilia).Select(f => f.Familia).ToList(),
                            vigentes.Where(f => !f.EsDeFamilia).Select(f => f.Numero).ToList()).ConfigureAwait(false);
                        return new MedidaConsulta
                        {
                            Filas = productos.Count,
                            Detalle = $"{filas.Count} ofertas generales, {vigentes.Count} sin caducar ni denegar, {filas.Count(f => f.Audiencia > 0)} con audiencia."
                        };
                    }
                }
            });

            // r. Coste de la profesora (NestoAPI#901 corte 2c, 09/12/26): el contexto del ensayo, en UNA ida (apuntes de la 64000000 y la
            // 64200000 con documento NOMINA del mes anterior, sus imputaciones, proyectos, ejecuciones y costes registrados). Solo lectura.
            lista.Add(new ConsultaAMedir
            {
                Nombre = $"r. Coste de la profesora: apuntes de nóminas de {ReglaCosteProfesoraMes(hoy):MM/yyyy} con sus imputaciones y lo registrado",
                Camino = "RepositorioProyectos.LeerContextoCosteProfesora (SqlContextoCosteProfesora, el de POST api/Proyectos/CostesProfesora)",
                Ejecutar = async () =>
                {
                    Proyectos.RepositorioProyectos repositorio = Proyectos.RepositorioProyectos.DesdeConfiguracion();
                    if (!await repositorio.CostesProfesoraExisten().ConfigureAwait(false))
                    {
                        return new MedidaConsulta { Filas = 0, Detalle = "Sin Scripts/Issue901d_ProyectosCostesProfesora.sql: no se lee nada." };
                    }
                    Proyectos.ContextoCosteProfesora contexto = await repositorio.LeerContextoCosteProfesora(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                        ReglaCosteProfesoraMes(hoy), new List<int>(), new List<int>()).ConfigureAwait(false);
                    return new MedidaConsulta
                    {
                        Filas = contexto.Apuntes.Count,
                        Detalle = $"{contexto.Apuntes.Count} apunte(s) de nóminas, {contexto.Imputaciones.Count} imputación(es), {contexto.Costes.Count} coste(s) registrado(s)."
                    };
                }
            });

            // s. Sincronización sin repetidos (Carlos 09/12/26): la huella de un producto (la lectura que hace cada mensaje de producto en
            // sombra o encendido, por la clave primaria), el resumen de 30 días del GET api/ProductosPublicados/Resumen y lo enviado de las
            // ofertas (repaso nocturno). Solo lectura; sin Scripts/Sync_ProductosPublicados.sql no se lee nada.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "s. Productos publicados: huella de un producto y resumen de envíos de 30 días",
                Camino = "RepositorioProductosPublicadosSql.Leer + LeerResumen (PublicadorProductosTienda, GET api/ProductosPublicados/Resumen)",
                Ejecutar = async () =>
                {
                    Sincronizacion.ProductosPublicados.RepositorioProductosPublicadosSql repo = Sincronizacion.ProductosPublicados.RepositorioProductosPublicadosSql.DesdeConfiguracion();
                    if (!repo.HayTablas())
                    {
                        return new MedidaConsulta { Filas = 0, Detalle = "Sin Scripts/Sync_ProductosPublicados.sql: no se lee nada." };
                    }
                    Sincronizacion.ProductosPublicados.ProductoPublicadoRegistrado uno = await repo.Leer(Constantes.Empresas.EMPRESA_POR_DEFECTO, "17404").ConfigureAwait(false);
                    List<Sincronizacion.ProductosPublicados.FilaResumenEnviosProductos> resumen = await repo.LeerResumen(hoy.AddDays(-30), hoy).ConfigureAwait(false);
                    return new MedidaConsulta
                    {
                        Filas = resumen.Count,
                        Detalle = $"Huella del 17404: {(uno == null ? "sin fila" : "con fila")}; {resumen.Sum(f => f.Enviados)} enviados y {resumen.Sum(f => f.Omitidos)} omitidos en 30 días."
                    };
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "s1. Ofertas enviadas a la tienda (repaso nocturno)",
                Camino = "RepositorioOfertasTiendaEnviadasSql.LeerTodas (OfertasTiendaJobs.Repaso, GET api/OfertasTienda/Repaso)",
                Ejecutar = async () =>
                {
                    RepositorioOfertasTiendaEnviadasSql repo = RepositorioOfertasTiendaEnviadasSql.DesdeConfiguracion();
                    if (!repo.HayTabla())
                    {
                        return new MedidaConsulta { Filas = 0, Detalle = "Sin dbo.OfertasTiendaEnviadas: no se lee nada." };
                    }
                    List<OfertaTiendaEnviada> enviadas = await repo.LeerTodas(Constantes.Empresas.EMPRESA_POR_DEFECTO).ConfigureAwait(false);
                    return new MedidaConsulta { Filas = enviadas.Count };
                }
            });

            // t. Club Oro y Platino, la tienda (NestoAPI#918, 09/12/26): los NIF de las fichas de los miembros para GET api/Club/Tienda/Miembros
            // (un trozo de 500 fichas, el peor caso de una llamada). Solo lectura; sin miembros, con unas fichas cualesquiera.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "t. Club Oro y Platino: NIF de las fichas para la carga inicial de la tienda",
                Camino = "LectorNifsClubSql.LeerNifs (GET api/Club/Tienda/Miembros)",
                Ejecutar = () =>
                {
                    Club.ListadoMiembrosClubDTO listado = new Club.ServicioClub().Miembros(Constantes.Empresas.EMPRESA_POR_DEFECTO, null, null);
                    List<string> fichas = listado.Miembros.SelectMany(m => new[] { m.Cliente }.Concat(m.Fichas ?? new List<string>()))
                        .Where(f => !string.IsNullOrWhiteSpace(f)).Distinct().Take(Club.LectorNifsClubSql.TROZO).ToList();
                    if (fichas.Count == 0)
                    {
                        fichas = Enumerable.Range(15000, Club.LectorNifsClubSql.TROZO).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
                    }
                    Dictionary<string, List<string>> nifs = Club.LectorNifsClubSql.DesdeConfiguracion().LeerNifs(Constantes.Empresas.EMPRESA_POR_DEFECTO, fichas);
                    return Task.FromResult(new MedidaConsulta { Filas = nifs.Count, Detalle = $"{fichas.Count} fichas pedidas, {nifs.Count} con NIF." });
                }
            });

            // u. Facturas de Meta a partir de su PDF (Carlos 09/12/26): «sin repetir» (adjuntos, facturas y pedidos del 1252) y el pago
            // pendiente para el cuadre de banco. Solo lectura; con un número que no existe y un importe cualquiera.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "u. Facturas de Meta: ¿ya registrada? (adjuntos, CabFacturaCmp y CabPedidoCmp del proveedor)",
                Camino = "RepositorioFacturasMetaSql.BuscarRegistrada (POST api/FacturasProveedor/Meta)",
                Ejecutar = async () =>
                {
                    var repo = new PedidosCompra.FacturasMeta.RepositorioFacturasMetaSql();
                    PedidosCompra.FacturasMeta.FacturaMetaYaRegistrada ya = await repo.BuscarRegistrada(Constantes.Empresas.EMPRESA_POR_DEFECTO, "1252",
                        "FBADS-000-000000000", "FBADS-000-000000000", new string('0', 64)).ConfigureAwait(false);
                    return new MedidaConsulta { Filas = ya == null ? 0 : 1, Detalle = repo.ExisteTablaAdjuntos() ? "Con dbo.PedidosCompraAdjuntos." : "Sin dbo.PedidosCompraAdjuntos (solo facturas y pedidos)." };
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "u1. Facturas de Meta: cartera pendiente del 1252 por importe y ±5 días",
                Camino = "LectorPagoMetaPendienteSql.Leer (GET api/Bancos/PagoMetaPendiente)",
                Ejecutar = async () =>
                {
                    List<PedidosCompra.FacturasMeta.FacturaMetaPendienteDTO> filas = await new PedidosCompra.FacturasMeta.LectorPagoMetaPendienteSql()
                        .Leer(Constantes.Empresas.EMPRESA_POR_DEFECTO, "1252", 50.27m, hoy.AddDays(-5), hoy.AddDays(5)).ConfigureAwait(false);
                    return new MedidaConsulta { Filas = filas.Count };
                }
            });

            // v. «Mi club» de la app (NestoAPI#918, 10/12/26): los portes condonados por el club de una clienta en el año (la lectura de
            // GET api/Club/MiClub, por el índice de cliente de LinPedidoVta). Solo lectura; con la clienta de más fichas de la última foto
            // o, sin foto, con El Edén.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "v. Club Oro y Platino: portes condonados de una clienta en el año (Mi club de la app)",
                Camino = "LectorMiClubSql.LeerPortesCondonados (GET api/Club/MiClub)",
                Ejecutar = () =>
                {
                    Club.RepositorioClubSql repo = Club.RepositorioClubSql.DesdeConfiguracion();
                    Club.FotoClub foto = repo.ExistenTablas() ? repo.LeerUltimaFoto(Constantes.Empresas.EMPRESA_POR_DEFECTO) : null;
                    List<string> fichas = foto?.Filas.OrderByDescending(f => f.Fichas.Count).Select(f => f.Fichas).FirstOrDefault()
                        ?? new List<string> { Constantes.ClientesEspeciales.EL_EDEN };
                    (decimal _, int pedidos) = new Club.LectorMiClubSql().LeerPortesCondonados(Constantes.Empresas.EMPRESA_POR_DEFECTO, fichas,
                        new DateTime(hoy.Year, 1, 1), hoy.AddDays(1));
                    return Task.FromResult(new MedidaConsulta { Filas = pedidos, Detalle = $"Fichas {string.Join(", ", fichas)}: {pedidos} pedido(s)." });
                }
            });

            // w. Registro de beneficios del club (NestoAPI#918, 10/12/26): lo que lee «Mi club» de dbo.ClubBeneficios (una consulta por clienta)
            // y, w1, el resumen para Dirección (registro agrupado + portes de la tienda de las fichas de los miembros). Solo lectura.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "w. Club Oro y Platino: beneficios apuntados de una clienta en el año (Mi club de la app)",
                Camino = "RepositorioBeneficiosClubSql.LeerMiClub (GET api/Club/MiClub)",
                Ejecutar = () =>
                {
                    Club.RepositorioBeneficiosClubSql registro = Club.RepositorioBeneficiosClubSql.DesdeConfiguracion();
                    if (registro == null || !registro.ExisteTabla())
                    {
                        return Task.FromResult(new MedidaConsulta { Filas = 0, Detalle = "Sin la tabla dbo.ClubBeneficios (Scripts/Issue918_ClubBeneficios.sql)." });
                    }
                    Club.RepositorioClubSql repo = Club.RepositorioClubSql.DesdeConfiguracion();
                    Club.FotoClub foto = repo.ExistenTablas() ? repo.LeerUltimaFoto(Constantes.Empresas.EMPRESA_POR_DEFECTO) : null;
                    List<string> fichas = foto?.Filas.OrderByDescending(f => f.Fichas.Count).Select(f => f.Fichas).FirstOrDefault()
                        ?? new List<string> { Constantes.ClientesEspeciales.EL_EDEN };
                    List<Club.AgregadoBeneficioClub> filas = registro.LeerMiClub(Constantes.Empresas.EMPRESA_POR_DEFECTO, fichas, new DateTime(hoy.Year, 1, 1), hoy.AddDays(1));
                    return Task.FromResult(new MedidaConsulta { Filas = filas.Count, Detalle = $"Fichas {string.Join(", ", fichas)}: {filas.Count} clave(s)." });
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "w1. Club Oro y Platino: resumen de beneficios del año (registro + portes de la tienda de los miembros)",
                Camino = "ServicioBeneficiosClub.Resumen (GET api/Club/Beneficios/Resumen)",
                Ejecutar = () =>
                {
                    Club.ResumenBeneficiosClubDTO resumen = new Club.ServicioBeneficiosClub(new Club.ServicioClub())
                        .Resumen(Constantes.Empresas.EMPRESA_POR_DEFECTO, new DateTime(hoy.Year, 1, 1), hoy);
                    return Task.FromResult(resumen == null
                        ? new MedidaConsulta { Filas = 0, Detalle = "Sin la tabla dbo.ClubBeneficios (Scripts/Issue918_ClubBeneficios.sql)." }
                        : new MedidaConsulta { Filas = resumen.Niveles.Count, Detalle = $"{resumen.Niveles.Count} nivel(es), {resumen.Total?.Importe ?? 0m} €." });
                }
            });

            // w2. Condonación de portes del club (NestoAPI#918 corte 2, 11/12/26): la lectura del reconocedor nocturno (líneas de condonación
            // servidas en 35 días, por [Fecha Albarán]). Solo lectura; hoy no hay ninguna (la línea aún no se crea), mide el recorrido.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "w2. Club Oro y Platino: líneas de condonación de portes servidas en 35 días (reconocedor nocturno)",
                Camino = "LectorCondonacionesPortesClubSql.Leer (job club-calculo)",
                Ejecutar = () =>
                {
                    List<Club.CondonacionPortesServida> filas = new Club.LectorCondonacionesPortesClubSql()
                        .Leer(Constantes.Empresas.EMPRESA_POR_DEFECTO, hoy.AddDays(-Club.ReconocedorCondonacionPortesClub.DIAS_ATRAS), hoy.AddDays(1));
                    return Task.FromResult(new MedidaConsulta { Filas = filas.Count, Detalle = $"{filas.Count} pedido(s), {filas.Sum(f => f.Importe)} € condonados." });
                }
            });

            // w3/w4. Pantalla del club en Nesto (NestoAPI#918, 14/12/26): la población y el nombre del vendedor de las clientas de los listados (una
            // lectura por llamada) y el desglose de compras de una clienta (una ida por el índice de cliente). Solo lectura; con los miembros y la
            // clienta de más fichas de la última foto o, sin foto, con El Edén.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "w3. Club Oro y Platino: población y vendedor de las clientas de los listados (pantalla de Nesto)",
                Camino = "RepositorioClubSql.LeerDatosClientas (GET api/Club/Miembros y Propuestas)",
                Ejecutar = () =>
                {
                    Club.RepositorioClubSql repo = Club.RepositorioClubSql.DesdeConfiguracion();
                    Club.FotoClub foto = repo.ExistenTablas() ? repo.LeerUltimaFoto(Constantes.Empresas.EMPRESA_POR_DEFECTO) : null;
                    List<string> clientes = foto?.Filas.OrderByDescending(f => f.Compras12Meses).Take(Club.RepositorioClubSql.TROZO_DATOS).Select(f => f.Cliente).ToList()
                        ?? new List<string> { Constantes.ClientesEspeciales.EL_EDEN };
                    List<string> vendedores = foto?.Filas.Select(f => f.Vendedor).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().ToList() ?? new List<string>();
                    Club.DatosClientasClub datos = repo.LeerDatosClientas(Constantes.Empresas.EMPRESA_POR_DEFECTO, clientes, vendedores);
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = datos.Poblaciones.Count + datos.NombresVendedor.Count,
                        Detalle = $"{clientes.Count} clientas y {vendedores.Count} vendedores pedidos."
                    });
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "w4. Club Oro y Platino: desglose de compras de una clienta (12 meses por mes y ficha, aparatos e impagados)",
                Camino = "RepositorioClubSql.LeerDesgloseCompras (GET api/Club/Clientes/{empresa}/{cliente}/Compras)",
                Ejecutar = () =>
                {
                    Club.RepositorioClubSql repo = Club.RepositorioClubSql.DesdeConfiguracion();
                    Club.FotoClub foto = repo.ExistenTablas() ? repo.LeerUltimaFoto(Constantes.Empresas.EMPRESA_POR_DEFECTO) : null;
                    List<string> fichas = foto?.Filas.OrderByDescending(f => f.Fichas.Count).Select(f => f.Fichas).FirstOrDefault()
                        ?? new List<string> { Constantes.ClientesEspeciales.EL_EDEN };
                    (DateTime desde, DateTime hasta) = Club.ReglaPeriodoClub.Compras(hoy);
                    Club.DesgloseComprasClub d = repo.LeerDesgloseCompras(Constantes.Empresas.EMPRESA_POR_DEFECTO, fichas[0], fichas, desde, hasta.AddMonths(-24), hasta);
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = d.Compras.Count + d.Impagados.Count,
                        Detalle = $"Fichas {string.Join(", ", fichas)}: {d.Compras.Sum(c => c.Compras)} € que cuentan, {d.Compras.Sum(c => c.Aparatos)} € de aparatos, {d.Impagados.Count} impagado(s)."
                    });
                }
            });

            // x. Documentos de proveedor (Carlos 10/12/26): el estado de la tabla, el listado de un pedido y la búsqueda por la clave de anclaje.
            // Solo lectura, con un pedido y un proveedor que no existen.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "x. Documentos de proveedor: listado de un pedido (sin contenido, sin quitados)",
                Camino = "RepositorioAdjuntosPedidosCompraSql.Listar (GET api/PedidosCompra/{empresa}/{pedido}/Adjuntos)",
                Ejecutar = () =>
                {
                    var repo = new PedidosCompra.RepositorioAdjuntosPedidosCompraSql();
                    List<PedidosCompra.FilaDocumentoProveedor> filas = repo.Listar(Constantes.Empresas.EMPRESA_POR_DEFECTO, -1);
                    return Task.FromResult(new MedidaConsulta { Filas = filas.Count, Detalle = "Estado de la tabla: " + repo.Estado() + "." });
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "x1. Documentos de proveedor: búsqueda por empresa + proveedor + número",
                Camino = "RepositorioAdjuntosPedidosCompraSql.BuscarPorDocumento (GET api/Proveedores/{empresa}/{proveedor}/Documentos)",
                Ejecutar = () =>
                {
                    var repo = new PedidosCompra.RepositorioAdjuntosPedidosCompraSql();
                    List<PedidosCompra.FilaDocumentoProveedor> filas = repo.BuscarPorDocumento(Constantes.Empresas.EMPRESA_POR_DEFECTO, "-1", "NO-EXISTE");
                    return Task.FromResult(new MedidaConsulta { Filas = filas.Count, Detalle = PedidosCompra.EstadosTablaDocumentos.ConColumnasNuevas(repo.Estado())
                        ? "Con Scripts/DocumentosProveedor_Blob.sql." : "Sin Scripts/DocumentosProveedor_Blob.sql (no consulta)." });
                }
            });

            // x2/x3. Documentos de proveedor, corte 2 (Carlos 10/12/26): la sombra de las facturas del buzón y los datos con que se
            // reconoce un adjunto (proveedor por NIF y por remitente, facturas y pedidos con ese número, pendientes de facturar, huellas).
            // Solo lectura, con valores que no existen.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "x2. Facturas del buzón en sombra: lo reconocido en 60 días",
                Camino = "RepositorioFacturasCorreoSombraSql.Leer (GET api/FacturasProveedor/Correo/Sombra?dias=60)",
                Ejecutar = () =>
                {
                    var repo = new PedidosCompra.FacturasCorreo.RepositorioFacturasCorreoSombraSql();
                    if (!repo.ExisteTabla())
                    {
                        return Task.FromResult(new MedidaConsulta { Detalle = "Sin Scripts/DocumentosProveedor_FacturasCorreoSombra.sql (no consulta)." });
                    }
                    return Task.FromResult(new MedidaConsulta { Filas = repo.Leer(DateTime.Today.AddDays(-60), 1000).Count });
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "x3. Facturas del buzón en sombra: datos para reconocer un adjunto (NIF, remitente, número, pendientes, huella)",
                Camino = "RepositorioFacturasCorreoSombraSql.LeerDatos (job compras-facturas-correo-sombra)",
                Ejecutar = () =>
                {
                    PedidosCompra.FacturasCorreo.DatosFacturasCorreo datos = new PedidosCompra.FacturasCorreo.RepositorioFacturasCorreoSombraSql().LeerDatos(
                        new PedidosCompra.FacturasCorreo.PeticionDatosFacturasCorreo
                        {
                            Nifs = new List<string> { "B00000000" },
                            Direcciones = new List<string> { "no-existe@ejemplo.invalid" },
                            Dominios = new List<string> { "ejemplo.invalid" },
                            Numeros = new List<string> { "NO-EXISTE-0" },
                            Huellas = new List<string> { new string('0', 64) }
                        });
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = datos.Proveedores.Count + datos.Contactos.Count + datos.Registrados.Count + datos.PedidosPendientes.Count,
                        Detalle = $"{datos.NifsPropios.Count} NIF propios."
                    });
                }
            });

            // y. Sugerencia 1628 (Carlos 10/12/26): la búsqueda de rapports por una palabra solo en los clientes de un vendedor (EXISTS en
            // Clientes y en VendedoresClientesGruposProductos). Solo lectura.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "y. Rapports: búsqueda por una palabra («presoterapia») en los clientes de un vendedor",
                Camino = "ReglaRapportsFiltrados.Filtrar (GET api/SeguimientosClientes?filtro=&todosLosVendedores=false)",
                Ejecutar = async () =>
                {
                    List<string> equipo = await new Vendedores.ServicioVendedores().VendedoresEquipoString(Constantes.Empresas.EMPRESA_POR_DEFECTO, "NV")
                        .ConfigureAwait(false) ?? new List<string>();
                    if (!equipo.Contains("NV"))
                    {
                        equipo.Add("NV");
                    }
                    using (NVEntities db = Contexto())
                    {
                        int filas = Rapports.ReglaRapportsFiltrados.Proyectar(Rapports.ReglaRapportsFiltrados.Filtrar(db.SeguimientosClientes, db.Clientes,
                            db.VendedoresClientesGruposProductos, "presoterapia", equipo)).Count();
                        return new MedidaConsulta { Filas = filas, Detalle = $"Vendedor NV ({equipo.Count} en su equipo)." };
                    }
                }
            });

            // y1. Cobertura de cartera (Carlos 16/12/26): la consulta del correo diario de rapports y del KPI CoberturaCartera, con la ventana
            // del mes que acaba ayer. Solo lectura.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "y1. Rapports: cobertura de cartera por vendedor (fichas en estado 0 y 9 y las contactadas en un mes)",
                Camino = "LectorCoberturaCarteraSql.Leer (SQL_COBERTURA_CARTERA: correo diario de rapports y KPI CoberturaCartera del tablero)",
                Ejecutar = () =>
                {
                    Rapports.LecturaCoberturaCartera lectura = Rapports.LectorCoberturaCarteraSql.DesdeConfiguracion()
                        .Leer(Constantes.Empresas.EMPRESA_POR_DEFECTO, hoy.AddDays(-1));
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = lectura.Vendedores.Count,
                        Detalle = $"Del {lectura.Desde:dd/MM} al {lectura.Dia:dd/MM}: {lectura.Vendedores.Sum(v => v.Cartera)} fichas, " +
                            $"{lectura.Vendedores.Sum(v => v.Contactadas)} contactadas."
                    });
                }
            });

            // y2. Errores del reparto (NestoAPI#914, 23/12/26): las consultas del KPI ErroresReparto y de su sección, las últimas 4 semanas. Solo lectura.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "y2. Errores del reparto por repartidor (4 semanas)",
                Camino = "FuentesKpiSql.ErroresReparto (LectorErroresRepartoSql: KPI ErroresReparto y GET api/Calidad/Reparto/Errores)",
                Ejecutar = () =>
                {
                    Calidad.Tablero.LecturaErroresReparto lectura = Calidad.Tablero.FuentesKpiSql.DesdeConfiguracion().ErroresReparto(hoy.AddDays(-28), hoy);
                    List<Calidad.Tablero.ErrorRepartoDTO> hechos = Calidad.Tablero.ReglaErroresReparto.Hechos(lectura);
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = hechos.Count,
                        Detalle = $"{lectura.Repartidores.Count} repartidores, {hechos.Count(h => h.EsError)} errores " +
                            $"y {hechos.Count(h => h.MismoDia)} cambios de furgoneta el mismo día, {lectura.Cobros.Count} cobros comprobados con {lectura.ApuntesCaja.Count} apuntes de caja."
                    });
                }
            });

            AgregarRecientes(lista, ahora);

            // z. Incidencia 1629 (Carlos 10/12/26): las escrituras a medias apuntadas en ELMAH (Application + TimeUtc + Type). Solo lectura.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "z. Escrituras a medias: entradas de ELMAH de 31 días",
                Camino = "LectorEscriturasAMediasSql.Leer (GET api/Diagnostico/EscriturasAMedias?dias=31)",
                Ejecutar = () =>
                {
                    var filas = new EscriturasAMedias.LectorEscriturasAMediasSql().Leer(DateTime.UtcNow.AddDays(-31), 200);
                    return Task.FromResult(new MedidaConsulta { Filas = filas.Count });
                }
            });

            // z1. Incidencia 1629, capa 3 (Carlos 10/12/26): las consultas del vigilante de invariantes, una detrás de otra, SIN guardar
            // la pasada ni avisar (solo lectura). Lo que tarda cada una, en el detalle.
            lista.Add(new ConsultaAMedir
            {
                Nombre = "z1. Invariantes: todas las consultas del vigilante nocturno (sin guardar ni avisar)",
                Camino = "MedidorInvariantes.Medir con EjecutorInvariantesSql (CatalogoInvariantes, el job invariantes-vigilante)",
                Ejecutar = () =>
                {
                    List<Invariantes.ResultadoInvarianteDTO> resultados = Invariantes.MedidorInvariantes.Medir(Invariantes.CatalogoInvariantes.Crear(),
                        new Invariantes.EjecutorInvariantesSql(), () => DateTime.Now, Invariantes.CatalogoInvariantes.TOPE_EJEMPLOS);
                    return Task.FromResult(new MedidaConsulta
                    {
                        Filas = resultados.Sum(r => r.Total ?? 0),
                        Detalle = string.Join("; ", resultados.Select(r => r.NoSePudoMedir ? $"{r.Clave} ERROR" : $"{r.Clave} {r.Total} en {r.Milisegundos} ms"))
                    });
                }
            });

            return lista;
        }

        private static DateTime ReglaCosteProfesoraMes(DateTime hoy) => new DateTime(hoy.Year, hoy.Month, 1).AddMonths(-1);

        private static void AgregarCircuitoDevoluciones(List<ConsultaAMedir> lista)
        {
            lista.Add(new ConsultaAMedir
            {
                Nombre = "l1. Devueltos: lo pendiente de antes de la ventana (solo las tablas pequeñas)",
                Camino = "LectorDevueltosPendientes.LeerAsync (EnviosAgenciaReenvios + EnviosAgenciaVuelve)",
                Ejecutar = async () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        List<int> pendientes = await new Agencias.LectorDevueltosPendientes(db).LeerAsync().ConfigureAwait(false);
                        return new MedidaConsulta { Filas = pendientes.Count };
                    }
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "l2. Devueltos de la empresa 1 con lo pendiente sin límite (soloVuelven, como la pestaña)",
                Camino = "ServicioReenviosEnvio.LeerDevueltosAsync (DatosReenviosEnvioEF.LeerDevueltosEIncidentadosAsync + abonos)",
                Ejecutar = async () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        var servicio = new Agencias.ServicioReenviosEnvio(new Agencias.DatosReenviosEnvioEF(db),
                            new Agencias.RegistroPlazasAgencias(new Agencias.IPlazaYCodigoBarrasAgencia[0]),
                            haVuelto: new Agencias.RepositorioEnviosHaVuelto(db), vuelven: new Agencias.RepositorioEnviosVuelven(db),
                            abonos: new Agencias.RepositorioAbonosEnvio(db));
                        List<Agencias.EnvioDevueltoDTO> devueltos = await servicio.LeerDevueltosAsync(Constantes.Empresas.EMPRESA_POR_DEFECTO, null, true).ConfigureAwait(false);
                        if (devueltos == null)
                        {
                            return new MedidaConsulta { Detalle = "Sin la tabla de #699: no se ha medido." };
                        }
                        DateTime desde = DateTime.Today.AddDays(-Agencias.ServicioReenviosEnvio.DIAS_LISTADO);
                        return new MedidaConsulta
                        {
                            Filas = devueltos.Count,
                            Detalle = $"{devueltos.Count(d => d.Fecha < desde)} de antes de la ventana, {devueltos.Count(d => !d.Resuelto)} sin resolver."
                        };
                    }
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = "l3. Líneas para abonar del último envío decidido «Abonar»",
                Camino = "ServicioAbonoEnvioDevuelto.LineasParaAbonarAsync (pickings, LinPedidoVta por pedido, GestorCopiaPedidos.LineasParaCopiar, códigos de barras)",
                Ejecutar = async () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        if (!ColumnasOpcionales.ExisteTabla(db, Agencias.RepositorioReenviosEnvio.TABLA))
                        {
                            return new MedidaConsulta { Detalle = "Sin la tabla de #699: no se ha medido." };
                        }
                        int envio = db.Database.SqlQuery<int>(
                            $"SELECT TOP 1 EnvioOrigen FROM dbo.{Agencias.RepositorioReenviosEnvio.TABLA} WHERE Decision = @p0 ORDER BY Fecha DESC",
                            Agencias.DecisionesReenvio.ABONAR).FirstOrDefault();
                        if (envio == 0)
                        {
                            return new MedidaConsulta { Detalle = "Ningún envío decidido «Abonar»: no se ha medido." };
                        }
                        var servicio = new Agencias.ServicioAbonoEnvioDevuelto(new Agencias.DatosAbonoEnvioDevueltoEF(db),
                            () => new Rectificativas.GestorCopiaPedidos(db, new PedidosVenta.ServicioPedidosVenta(),
                                new AlbaranesVenta.ServicioAlbaranesVenta(db), new ServicioFacturas(db)),
                            null,
                            (empresa, lineas) => Productos.CompletadorCodigosBarras.Completar(new Productos.RepositorioCodigosBarras(db), empresa, lineas));
                        Agencias.ResultadoCircuito<Agencias.LineasParaAbonarEnvioDTO> r = await servicio.LineasParaAbonarAsync(envio).ConfigureAwait(false);
                        Agencias.LineasParaAbonarEnvioDTO d = r.Contenido;
                        return new MedidaConsulta
                        {
                            Filas = d?.Facturas.Sum(f => f.Lineas.Count),
                            Detalle = d == null ? r.Mensaje : $"Envío {envio}: criterio {d.Criterio}, {d.Facturas.Count} facturas. {d.Mensaje}"
                        };
                    }
                }
            });
        }

        private static void AgregarResumenVentas(List<ConsultaAMedir> lista, string periodo, DateTime desde, DateTime hasta)
        {
            List<VentaUnionLaserDTO> unionLaser = null;
            lista.Add(new ConsultaAMedir
            {
                Nombre = $"e. Resumen de ventas, solo Unión Láser, {periodo} (solo facturas)",
                Camino = "InformesService.LeerResumenVentasUnionLaserAsync (GestorResumenVentasUnionLaser.SQL_UNION_LASER)",
                Ejecutar = async () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        unionLaser = await new InformesService(db).LeerResumenVentasUnionLaserAsync(desde, hasta, true).ConfigureAwait(false);
                        return new MedidaConsulta
                        {
                            Filas = unionLaser.Count,
                            Detalle = unionLaser.Count == 0 ? "ATENCIÓN: 0 filas de Unión Láser: el filtro de familia no casa." : null
                        };
                    }
                }
            });
            lista.Add(new ConsultaAMedir
            {
                Nombre = $"e. Resumen de ventas oficial, {periodo} (solo facturas), y contraste",
                Camino = "InformesService.LeerResumenVentasAsync (prdInformeResumenVentas) y GestorResumenVentasUnionLaser.Separar",
                Ejecutar = async () =>
                {
                    using (NVEntities db = Contexto())
                    {
                        List<ResumenVentasDTO> oficial = await new InformesService(db).LeerResumenVentasAsync(desde, hasta, true).ConfigureAwait(false);
                        string contraste = unionLaser == null
                            ? "Sin contraste: la consulta de Unión Láser ha fallado."
                            : ContrasteUnionLaser.Frase(oficial, unionLaser);
                        return new MedidaConsulta { Filas = oficial.Count, Detalle = contraste };
                    }
                }
            });
        }

        /// <summary>Como lo crea FacturacionRutasController (CrearServicioFinDeMes).</summary>
        private static ServicioFacturarFinDeMes ServicioFinDeMes(NVEntities db) =>
            new ServicioFacturarFinDeMes(db, new EstrategiaAgrupacionFinDeMes(db), new MotorAgrupacionPedidos(db), new ServicioFacturas(db));
    }

    public interface IProgramadorMedicionConsultas
    {
        string Programar(DateTime cuandoMadrid, string usuario);
    }

    public class ProgramadorMedicionConsultasHangfire : IProgramadorMedicionConsultas
    {
        public string Programar(DateTime cuandoMadrid, string usuario)
        {
            DateTime utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(cuandoMadrid, DateTimeKind.Unspecified), Startup.ZonaHorariaPeninsular());
            return BackgroundJob.Schedule(() => MedicionConsultasJobsService.Medir(usuario), new DateTimeOffset(utc, TimeSpan.Zero));
        }
    }

    /// <summary>El trabajo de Hangfire (sin reintentos: es una medición, se relanza a mano si hace falta).</summary>
    public static class MedicionConsultasJobsService
    {
        public const string TABLA = "MedicionConsultas";
        public const string COLA = IndicadoresStock.IndicadoresStockJobsService.COLA;
        internal const string USUARIO_ELMAH = "Sistema (medición de consultas)";
        public const string JOB_ID = "diagnostico-medir-consultas";
        public const string CRON = "30 4 * * *";
        /// <summary>ParametrosUsuario «(defecto)»: sin fila = encendido; «0» o «Apagado» para la de cada madrugada (la de a mano, no).</summary>
        public const string CLAVE = "Diagnostico.MedirConsultas";
        internal const string USUARIO_JOB = "la medición de cada madrugada";
        /// <summary>La última medición se busca en Modificaciones de los últimos 30 días (acota la lectura).</summary>
        internal const int DIAS_ULTIMA = 30;

        internal static DateTime AhoraMadrid() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Startup.ZonaHorariaPeninsular());

        [Queue(COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static async Task Medir(string usuario)
        {
            _ = await Ejecutar(CatalogoMedicionConsultas.Crear(AhoraMadrid()), usuario, AhoraMadrid,
                ex => ElmahHelper.Log(ex, USUARIO_ELMAH), Guardar).ConfigureAwait(false);
        }

        /// <summary>Carlos 30/12/26: la de cada madrugada. Antes solo se medía si alguien lo programaba, y desde el 01/12 no lo había hecho nadie.</summary>
        [Queue(COLA)]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static Task MedirDeMadrugada() => MedirSiEncendido(LeerParametro, () => Medir(USUARIO_JOB));

        private static string LeerParametro()
            => new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, "(defecto)", CLAVE);

        /// <summary>Si no se puede leer el interruptor, se mide.</summary>
        internal static Task MedirSiEncendido(Func<string> leer, Func<Task> medir)
        {
            string valor = null;
            try
            {
                valor = leer()?.Trim().ToUpperInvariant();
            }
            catch
            {
                // encendido
            }
            return valor == "0" || valor == "APAGADO" || valor == "NO" ? Task.CompletedTask : medir();
        }

        /// <summary>Mide, deja UNA entrada en ELMAH con el texto y la guarda. Nunca lanza.</summary>
        internal static async Task<MedicionConsultasDTO> Ejecutar(IEnumerable<ConsultaAMedir> consultas, string usuario, Func<DateTime> ahora,
            Action<Exception> registrar, Action<MedicionConsultasDTO> guardar)
        {
            MedicionConsultasDTO medicion;
            try
            {
                medicion = await MedidorConsultas.MedirAsync(consultas, ahora, usuario).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{MedidorConsultas.Prefijo(ahora())} La medición ha fallado: {ex.Message}", ex));
                return null;
            }
            registrar(new Exception(medicion.Texto));
            try
            {
                guardar(medicion);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{MedidorConsultas.Prefijo(medicion.Inicio)} No se ha podido guardar la medición en Modificaciones: {ex.Message}", ex));
            }
            return medicion;
        }

        internal static void Guardar(MedicionConsultasDTO medicion)
        {
            using (var db = new NVEntities())
            {
                _ = db.Modificaciones.Add(new Modificacion
                {
                    Tabla = TABLA,
                    Anterior = $"{medicion.Inicio:yyyy-MM-dd HH:mm}",
                    Nuevo = JsonConvert.SerializeObject(medicion),
                    Usuario = "NestoAPI"
                });
                _ = db.SaveChanges();
            }
        }

        /// <summary>La última medición guardada (null: ninguna en los últimos <see cref="DIAS_ULTIMA"/> días).</summary>
        public static MedicionConsultasDTO LeerUltima()
        {
            using (var db = new NVEntities())
            {
                DateTime desde = DateTime.Now.Date.AddDays(-DIAS_ULTIMA);
                string json = db.Modificaciones
                    .Where(m => m.Fecha >= desde && m.Tabla == TABLA)
                    .OrderByDescending(m => m.id)
                    .Select(m => m.Nuevo)
                    .FirstOrDefault();
                return string.IsNullOrWhiteSpace(json) ? null : JsonConvert.DeserializeObject<MedicionConsultasDTO>(json);
            }
        }
    }
}
