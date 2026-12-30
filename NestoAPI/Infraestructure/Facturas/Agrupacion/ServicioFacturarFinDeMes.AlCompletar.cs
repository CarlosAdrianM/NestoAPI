using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// Novedad 1811 (Carlos 30/12/26): los pedidos «Al completar el pedido» sin completar, con límite de tiempo
    /// (<see cref="ReglaAlCompletarConLimite"/>). Cuando la regla aplica, cada uno sale de su grupo y forma el SUYO (clave con el pedido al final):
    /// pasa por el mismo Planificar que los demás (excluidos, retenidos, P.O. obligatorio, datos fiscales, IVA, plazo legal) y, si le toca, se
    /// factura lo servido por el MISMO camino (MantenerJuntoTemporal + CrearFactura). «Facturar lo servido» no se puede llamar tal cual: no
    /// admite pedidos de fin de mes sin agrupar, que es justo lo que resuelve este servicio.
    /// </summary>
    public partial class ServicioFacturarFinDeMes
    {
        internal IRepositorioAlCompletarFinDeMes ValidacionesAlCompletar
        {
            get => validacionesAlCompletar ?? (validacionesAlCompletar = new RepositorioAlCompletarFinDeMesSql());
            set => validacionesAlCompletar = value;
        }
        private IRepositorioAlCompletarFinDeMes validacionesAlCompletar;

        internal const string AVISO_INTERRUPTOR_NO_LEIDO = "No se ha podido leer si los pedidos «Al completar el pedido» tienen límite de tiempo: se tratan como hasta ahora.";
        internal const string AVISO_VALIDACIONES_NO_LEIDAS = "No se han podido leer las validaciones de los pedidos «Al completar el pedido»: los que necesitan decisión salen como pendientes de decidir.";
        internal const string AVISO_FACTURAR_LO_SERVIDO_SIN_LIMITE = "No se ha tenido en cuenta «Facturar lo servido» de los pedidos {0}: el límite de tiempo de los pedidos «Al completar el pedido» no se aplica en este cierre.";
        internal const string MOTIVO_OBLIGATORIO_SIN_CONFIRMACION = "Facturado sin confirmación porque el pedido lleva tres cierres o más sin completarse; se ha avisado a Administración.";

        internal const string PREFIJO_NO_APLICA = "(Solo informativo: el límite no se aplica en este cierre) ";

        private sealed class PlanAlCompletar
        {
            public ModoAlCompletarConLimite Modo { get; set; }
            public bool Aplica { get; set; }
            public bool FaltaTabla { get; set; }
            public DateTime Cierre { get; set; }
            /// <summary>Los grupos con los que se trabaja: los de la estrategia o, si la regla aplica, con esos pedidos aparte.</summary>
            public List<GrupoPedidosFinDeMes> Grupos { get; set; }
            public List<PedidoSinCompletarFinDeMes> Pedidos { get; } = new List<PedidoSinCompletarFinDeMes>();
        }

        private PlanAlCompletar PrepararAlCompletar(OpcionesFinDeMes opciones, List<GrupoPedidosFinDeMes> grupos, IList<string> avisos)
        {
            DateTime fechaCorte = opciones.FechaCorte.Date;
            var plan = new PlanAlCompletar { Grupos = grupos, Cierre = ReglaAlCompletarConLimite.CierreDe(fechaCorte) };
            var facturarDe = new HashSet<int>(opciones.FacturarLoServidoDe ?? new List<int>());
            try
            {
                plan.Modo = InterruptorAlCompletarConLimite.Leer();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Fin de mes, al completar] No se ha podido leer el interruptor: {ex.Message}", ex));
                avisos.Add(AVISO_INTERRUPTOR_NO_LEIDO);
            }

            var validaciones = new Dictionary<int, ValidacionAlCompletar>();
            if (plan.Modo != ModoAlCompletarConLimite.Apagado)
            {
                bool tabla = false;
                try
                {
                    tabla = ValidacionesAlCompletar.TablaExiste();
                    if (tabla)
                    {
                        validaciones = (ValidacionesAlCompletar.Leer(opciones.Empresa, plan.Cierre) ?? new List<ValidacionAlCompletar>())
                            .GroupBy(v => v.Pedido).ToDictionary(g => g.Key, g => g.First());
                    }
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Fin de mes, al completar] No se han podido leer las validaciones: {ex.Message}", ex));
                    avisos.Add(AVISO_VALIDACIONES_NO_LEIDAS);
                    // No se sabe quién ha validado qué: la regla sigue y solo se factura lo obligatorio.
                    tabla = true;
                    facturarDe.Clear();
                }
                plan.FaltaTabla = !tabla;
                if (!tabla)
                {
                    avisos.Add(RepositorioAlCompletarFinDeMesSql.MOTIVO_SIN_TABLA);
                }
                plan.Aplica = plan.Modo == ModoAlCompletarConLimite.Encendido && tabla && plan.Cierre >= ReglaAlCompletarConLimite.PRIMER_CIERRE;
            }

            if (facturarDe.Any() && !plan.Aplica)
            {
                avisos.Add(string.Format(AVISO_FACTURAR_LO_SERVIDO_SIN_LIMITE, string.Join(", ", facturarDe.OrderBy(n => n))));
                facturarDe.Clear();
            }
            if (plan.Modo == ModoAlCompletarConLimite.Apagado)
            {
                return plan;
            }

            var resultado = new List<GrupoPedidosFinDeMes>();
            foreach (GrupoPedidosFinDeMes grupo in grupos)
            {
                var aparte = new List<GrupoPedidosFinDeMes>();
                foreach (CabPedidoVta pedido in grupo.Pedidos ?? new List<CabPedidoVta>())
                {
                    PedidoSinCompletarFinDeMes entrada = DescribirSinCompletar(pedido, fechaCorte, plan.Cierre);
                    if (entrada == null)
                    {
                        continue;
                    }
                    _ = validaciones.TryGetValue(pedido.Número, out ValidacionAlCompletar validacion);
                    ReglaAlCompletarConLimite.Aplicar(entrada, validacion, facturarDe.Contains(pedido.Número), plan.Cierre);
                    if (!plan.Aplica)
                    {
                        entrada.Texto = PREFIJO_NO_APLICA + entrada.Texto;
                    }
                    plan.Pedidos.Add(entrada);
                    aparte.Add(new GrupoPedidosFinDeMes
                    {
                        Empresa = grupo.Empresa,
                        Cliente = grupo.Cliente,
                        IVA = grupo.IVA,
                        Contacto = grupo.Contacto,
                        JuntarContactos = grupo.JuntarContactos,
                        AlCompletar = entrada,
                        Pedidos = new List<CabPedidoVta> { pedido }
                    });
                }
                if (!plan.Aplica)
                {
                    grupo.SinCompletarConLimite = aparte.Select(g => g.AlCompletar).ToList();
                    continue;
                }
                if (aparte.Any())
                {
                    grupo.Pedidos = grupo.Pedidos.Where(p => !aparte.Any(g => g.Pedidos[0] == p)).ToList();
                }
                if (grupo.Pedidos.Any())
                {
                    resultado.Add(grupo);
                }
                resultado.AddRange(aparte);
            }
            if (plan.Aplica)
            {
                plan.Grupos = resultado;
                AvisarFacturarLoServidoSinEfecto(facturarDe, plan.Pedidos, avisos);
            }
            return plan;
        }

        /// <summary>Los datos de un pedido «Al completar» sin completar con algo servido hasta el corte; null si no lo es.</summary>
        internal static PedidoSinCompletarFinDeMes DescribirSinCompletar(CabPedidoVta pedido, DateTime fechaCorte, DateTime cierre)
        {
            PedidoSinCompletarFinDeMes entrada = ReglaSinCompletarFinDeMes.PedidosSinCompletar(new[] { pedido }).SingleOrDefault();
            List<LinPedidoVta> servidas = (pedido?.LinPedidoVtas ?? new List<LinPedidoVta>())
                .Where(l => MotorAgrupacionPedidos.LineaAgrupable(l, fechaCorte)).ToList();
            if (entrada == null || !servidas.Any())
            {
                return null;
            }
            entrada.Empresa = pedido.Empresa?.Trim();
            entrada.Cliente = pedido.Nº_Cliente?.Trim();
            entrada.Contacto = pedido.Contacto?.Trim();
            entrada.FechaPrimerAlbaran = servidas.Min(l => l.Fecha_Albarán)?.Date;
            entrada.MesesSinCompletar = ReglaAlCompletarConLimite.Meses(servidas.Select(l => l.Fecha_Albarán.Value), cierre);
            entrada.BaseImponibleServida = servidas.Sum(l => l.Base_Imponible);
            entrada.TotalServido = servidas.Sum(l => l.Total);
            return entrada;
        }

        private static void AvisarFacturarLoServidoSinEfecto(HashSet<int> facturarDe, List<PedidoSinCompletarFinDeMes> pedidos, IList<string> avisos)
        {
            foreach (int numero in facturarDe.OrderBy(n => n))
            {
                PedidoSinCompletarFinDeMes pedido = pedidos.FirstOrDefault(p => p.Pedido == numero);
                if (pedido == null)
                {
                    avisos.Add($"Ha pedido facturar lo servido del pedido {numero}, pero no está entre los pedidos «Al completar el pedido» sin completar de este fin de mes.");
                }
                else if (pedido.Tramo == ReglaAlCompletarConLimite.TRAMO_MES_DEL_PEDIDO)
                {
                    avisos.Add($"Ha pedido facturar lo servido del pedido {numero}, pero es su primer cierre sin completarse: espera a completarse y no se factura.");
                }
                else if (pedido.Decision?.Tipo == ReglaAlCompletarConLimite.DECISION_SE_QUEDA)
                {
                    avisos.Add($"Ha pedido facturar lo servido del pedido {numero}, pero {ReglaRetencionFinDeMes.SinDominio(pedido.Decision.Usuario)} validó que se quede otro mes: quite antes esa validación.");
                }
            }
        }

        /// <summary>Lo que Planificar dice del grupo propio de un pedido, en su ficha de la vista previa y del resultado.</summary>
        private static void CompletarConPlan(PedidoSinCompletarFinDeMes entrada, PlanGrupo plan, bool conClave)
        {
            if (entrada == null)
            {
                return;
            }
            if (plan.MotivoSalto != null)
            {
                entrada.MotivoNoSeFactura = plan.MotivoSalto;
                entrada.SeFactura = false;
                entrada.PendienteDeDecidir = false;
                return;
            }
            if (conClave && entrada.Tramo != ReglaAlCompletarConLimite.TRAMO_MES_DEL_PEDIDO)
            {
                entrada.Clave = plan.Grupo.Clave;
                entrada.Huella = plan.Huella;
                entrada.SuperaPlazoLegal = plan.PlazoLegal?.Supera == true;
                entrada.TextoPlazoLegal = entrada.SuperaPlazoLegal ? plan.PlazoLegal.Texto : null;
            }
        }

        private static PreviaAlCompletarFinDeMes ResumirAlCompletar(PlanAlCompletar plan) => new PreviaAlCompletarFinDeMes
        {
            Modo = plan.Modo.ToString(),
            Aplica = plan.Aplica,
            Cierre = ReglaAlCompletarConLimite.TextoCierre(plan.Cierre),
            FaltaTabla = plan.FaltaTabla,
            PendientesDeDecidir = plan.Pedidos.Count(p => p.PendienteDeDecidir),
            Pedidos = plan.Pedidos
        };

        /// <summary>El que no se factura: a Saltados con su código y a su lista del resultado (null en la vista previa).</summary>
        private static void SaltarAlCompletar(IList<ClienteFinDeMesSaltado> saltados, GrupoPedidosFinDeMes grupo, List<int> numeros, ResultadoAlCompletarFinDeMes resultado)
        {
            PedidoSinCompletarFinDeMes pedido = grupo.AlCompletar;
            Saltar(saltados, grupo, numeros, pedido.Texto, ReglaAlCompletarConLimite.CodigoSalto(pedido));
            if (resultado != null)
            {
                (pedido.PendienteDeDecidir ? resultado.PendientesDeDecidir : resultado.SeQuedan).Add(pedido);
            }
        }

        private static void AvisarPendientesDeDecidir(ResultadoFacturacionFinDeMes resultado)
        {
            IList<PedidoSinCompletarFinDeMes> pendientes = resultado.AlCompletar.PendientesDeDecidir;
            if (pendientes.Any())
            {
                resultado.Avisos.Add($"El fin de mes no está terminado: {(pendientes.Count == 1 ? "queda 1 pedido" : $"quedan {pendientes.Count} pedidos")} «Al completar el pedido» "
                    + $"({string.Join(", ", pendientes.Select(p => p.Pedido).OrderBy(n => n))}) sin decidir si se {(pendientes.Count == 1 ? "queda" : "quedan")} otro mes o se factura lo servido.");
            }
        }
    }
}
