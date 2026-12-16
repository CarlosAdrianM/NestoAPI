using NestoAPI.Infraestructure.Calidad.Tablero;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace NestoAPI.Infraestructure.Rapports
{
    /// <summary>
    /// La parte con reglas del correo diario de rapports, separada de la base de datos y de OpenAI
    /// para poder probarla.
    ///
    /// El resumen lo redacta una IA, y una IA no garantiza nada: se dejaba vendedores sin nombrar y
    /// citaba clientes sin decir de quién eran. Por eso lo que el jefe de ventas necesita SIEMPRE
    /// (quién ha trabajado, cuánto, quién no ha metido nada y qué rapports son de clientes de un
    /// telefónico) se calcula aquí y va en una cabecera fija, delante de lo que escriba la IA. Y a
    /// la IA se le da cada rapport ya con el nombre del vendedor y del cliente, agrupado por
    /// vendedor, para que no tenga que adivinar de quién habla.
    /// </summary>
    public static class ResumenRapportsDia
    {
        /// <summary>Por debajo de esto el comentario no dice nada y no se le pasa a la IA.</summary>
        public const int LONGITUD_MINIMA_COMENTARIO = 10;

        public class Rapport
        {
            public string Vendedor { get; set; }
            public string Cliente { get; set; }
            public string Contacto { get; set; }
            public string NombreCliente { get; set; }
            /// <summary>El vendedor de la ficha del cliente, que puede no ser quien mete el rapport.</summary>
            public string VendedorCliente { get; set; }
            public string Tipo { get; set; }
            public string Comentarios { get; set; }
            public bool Pedido { get; set; }
            /// <summary>Quién lo tecleó (usuario de Windows, con o sin dominio).</summary>
            public string Usuario { get; set; }
            /// <summary>
            /// El rapport se guardó sin vendedor y se le ha puesto el de quien lo tecleó. Pasa cuando
            /// alguien mete un rapport de un cliente que no lleva él (Carlos, 30/09/26).
            /// </summary>
            public bool VendedorDeducidoDelUsuario { get; set; }
            /// <summary>
            /// Estado del seguimiento: 0 = vigente (se habló con la clienta), 1 = no contactado (se
            /// llamó y no lo cogió). Solo los vigentes cuentan como rapport (sugerencia 520).
            /// </summary>
            public short Estado { get; set; }
            /// <summary>NestoAPI#836: cuándo se hizo el rapport (SeguimientoCliente.Fecha; Nesto le pone la hora al crearlo).</summary>
            public DateTime Fecha { get; set; }
            /// <summary>
            /// NestoAPI#836: el vendedor que tenía la ficha al hacer el rapport, si ha cambiado DESPUÉS (el valor anterior del primer
            /// cambio de Clientes.Vendedor en LogModificaciones posterior al rapport). Null = no ha cambiado desde entonces: el de
            /// la ficha (<see cref="VendedorCliente"/>) es el de entonces. Lo pone <see cref="AplicarCambiosDeVendedor"/>.
            /// </summary>
            public string VendedorAlHacerElRapport { get; set; }
        }

        /// <summary>
        /// NestoAPI#836: un cambio de Clientes.Vendedor tal como lo apunta trgClientesUpd en LogModificaciones: Numero = el
        /// cliente (sin contacto), Fecha = cuándo, ValorAntiguo = el vendedor de antes.
        /// </summary>
        public class CambioVendedor
        {
            public string Cliente { get; set; }
            public DateTime Fecha { get; set; }
            public string VendedorAnterior { get; set; }
        }

        public class FichaVendedor
        {
            public string Numero { get; set; }
            public string Nombre { get; set; }
            public short Estado { get; set; }
        }

        public class ActividadVendedor
        {
            public string Vendedor { get; set; }
            /// <summary>Solo cuando no hay vendedor: el usuario que tecleó esos rapports.</summary>
            public string Usuario { get; set; }
            public int Rapports { get; set; }
            public int Visitas { get; set; }
            public int Telefono { get; set; }
            public int WhatsApp { get; set; }
            public int ConPedido { get; set; }
            /// <summary>Rapports sin comentario útil: son los que la IA no llega a leer.</summary>
            public int SinComentario { get; set; }
            /// <summary>
            /// Llamadas en las que no se pudo hablar con la clienta (Estado 1). No entran en ninguna
            /// de las otras columnas, que son solo de los rapports vigentes (sugerencia 520).
            /// </summary>
            public int NoContactado { get; set; }
        }

        public static IDictionary<string, FichaVendedor> IndexarFichas(IEnumerable<FichaVendedor> fichas)
        {
            return (fichas ?? Enumerable.Empty<FichaVendedor>())
                .Where(f => !string.IsNullOrWhiteSpace(f?.Numero))
                .GroupBy(f => f.Numero.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>«Jesús (JE)». Si no hay ficha o no tiene nombre, el código a secas.</summary>
        public static string NombreVendedor(string vendedor, IDictionary<string, FichaVendedor> fichas)
        {
            string codigo = vendedor?.Trim();
            if (string.IsNullOrEmpty(codigo))
            {
                return "(sin vendedor)";
            }
            string nombre = fichas != null && fichas.TryGetValue(codigo, out FichaVendedor ficha) ? ficha.Nombre?.Trim() : null;
            return string.IsNullOrEmpty(nombre) ? codigo : $"{nombre} ({codigo})";
        }

        public static string SinDominio(string usuario)
        {
            string limpio = usuario?.Trim() ?? string.Empty;
            return limpio.Substring(limpio.LastIndexOf('\\') + 1);
        }

        /// <summary>
        /// A los rapports guardados sin vendedor les pone el de quien los tecleó (su parámetro
        /// «Vendedor»). Sin esto salían todos juntos como «(sin vendedor)» en el correo del resto,
        /// aunque los hubiera metido un vendedor de un equipo. Si el usuario no es vendedor (alguien
        /// de oficina), se queda sin vendedor y se enseña su nombre de usuario.
        /// </summary>
        public static void DeducirVendedores(IEnumerable<Rapport> rapports, IDictionary<string, string> vendedorPorUsuario)
        {
            foreach (Rapport rapport in rapports ?? Enumerable.Empty<Rapport>())
            {
                if (!string.IsNullOrWhiteSpace(rapport.Vendedor) || vendedorPorUsuario == null)
                {
                    continue;
                }
                if (vendedorPorUsuario.TryGetValue(SinDominio(rapport.Usuario), out string vendedor) && !string.IsNullOrWhiteSpace(vendedor))
                {
                    rapport.Vendedor = vendedor.Trim();
                    rapport.VendedorDeducidoDelUsuario = true;
                }
            }
        }

        /// <summary>
        /// Cómo se llama al autor de un rapport: su vendedor o, si no tiene, el usuario que lo tecleó.
        /// </summary>
        public static string NombreAutor(Rapport rapport, IDictionary<string, FichaVendedor> fichas)
        {
            if (!string.IsNullOrWhiteSpace(rapport?.Vendedor))
            {
                return NombreVendedor(rapport.Vendedor, fichas);
            }
            string usuario = SinDominio(rapport?.Usuario);
            return string.IsNullOrEmpty(usuario) ? "(sin vendedor)" : $"{usuario} (sin vendedor)";
        }

        /// <summary>
        /// NestoAPI#836 (sugerencia 752 de Sancho): a cada rapport le pone el vendedor que tenía la ficha cuando se hizo, si
        /// después ha cambiado: el valor anterior del PRIMER cambio de vendedor del cliente posterior al rapport (si solo hay
        /// uno, que es lo normal, es también el último). Caso típico: «Quitar de mi listado» en el mismo rapport (Nesto guarda
        /// el rapport y luego llama a PUT Clientes/DejarDeVisitar, que cambia el vendedor; la marca no se guarda en
        /// SeguimientoCliente, el rastro es ese cambio). LogModificaciones apunta el cliente sin contacto: vale para todos.
        /// </summary>
        public static void AplicarCambiosDeVendedor(IEnumerable<Rapport> rapports, IEnumerable<CambioVendedor> cambios)
        {
            ILookup<string, CambioVendedor> porCliente = (cambios ?? Enumerable.Empty<CambioVendedor>())
                .Where(c => !string.IsNullOrWhiteSpace(c?.Cliente))
                .ToLookup(c => c.Cliente.Trim(), StringComparer.OrdinalIgnoreCase);
            foreach (Rapport rapport in rapports ?? Enumerable.Empty<Rapport>())
            {
                string cliente = rapport?.Cliente?.Trim();
                if (string.IsNullOrEmpty(cliente))
                {
                    continue;
                }
                CambioVendedor primero = porCliente[cliente]
                    .Where(c => c.Fecha > rapport.Fecha)
                    .OrderBy(c => c.Fecha)
                    .FirstOrDefault();
                rapport.VendedorAlHacerElRapport = primero == null ? null : primero.VendedorAnterior?.Trim() ?? string.Empty;
            }
        }

        /// <summary>
        /// NestoAPI#836: el cliente era del autor cuando hizo el rapport y el vendedor ha cambiado después (p. ej. lo quitó de su
        /// listado en ese mismo rapport). Entonces no es «cliente de otro vendedor», por ninguna de las dos reglas.
        /// </summary>
        public static bool EraSuyoAlHacerElRapport(Rapport rapport)
        {
            string autor = rapport?.Vendedor?.Trim();
            return !string.IsNullOrEmpty(autor) && rapport.VendedorAlHacerElRapport != null
                && string.Equals(rapport.VendedorAlHacerElRapport.Trim(), autor, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// El rapport es de un cliente que lleva otro vendedor: o lo dice la regla de siempre
        /// (presencial en cliente de telefónico) o el rapport se guardó sin vendedor y el cliente
        /// es de otro. NestoAPI#836: salvo que el cliente fuera del autor cuando hizo el rapport
        /// (<see cref="EraSuyoAlHacerElRapport"/>).
        /// </summary>
        public static bool EsDeClienteDeOtroVendedor(Rapport rapport, IDictionary<string, FichaVendedor> fichas)
        {
            if (EraSuyoAlHacerElRapport(rapport))
            {
                return false;
            }
            if (EsDeClienteDeTelefonico(rapport, fichas))
            {
                return true;
            }
            string autor = rapport?.Vendedor?.Trim();
            string delCliente = rapport?.VendedorCliente?.Trim();
            // El vendedor general (NV) no es «otro vendedor»: es un cliente que no lleva nadie en
            // estética (los de peluquería de Israel, por ejemplo)
            return rapport != null && rapport.VendedorDeducidoDelUsuario
                && !string.IsNullOrEmpty(delCliente)
                && !string.Equals(delCliente, Constantes.Vendedores.VENDEDOR_GENERAL, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(autor, delCliente, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>«12345/0 NOMBRE DEL CLIENTE». Null-safe: un registro cojo no tumba el correo (NestoAPI#374).</summary>
        public static string NombreCliente(Rapport rapport)
        {
            string codigo = $"{rapport?.Cliente?.Trim()}/{rapport?.Contacto?.Trim()}";
            string nombre = rapport?.NombreCliente?.Trim();
            return string.IsNullOrEmpty(nombre) ? codigo : $"{codigo} {nombre}";
        }

        public static string TipoEnTexto(string tipo)
        {
            switch (tipo?.Trim())
            {
                case "V":
                    return "Visita";
                case "T":
                    return "Teléfono";
                case "W":
                    return "WhatsApp";
                default:
                    return "Desconocido";
            }
        }

        public const short ESTADO_VIGENTE = 0;
        public const short ESTADO_NO_CONTACTADO = 1;

        /// <summary>
        /// Se habló con la clienta. Solo estos son rapports: los no contactados se cuentan aparte
        /// y nada más (sugerencia 520).
        /// </summary>
        public static bool EsVigente(Rapport rapport)
        {
            return rapport != null && rapport.Estado == ESTADO_VIGENTE;
        }

        public static bool TieneComentarioUtil(Rapport rapport)
        {
            return rapport?.Comentarios != null && rapport.Comentarios.Length >= LONGITUD_MINIMA_COMENTARIO;
        }

        /// <summary>
        /// Una fila por vendedor con rapports (o llamadas no contactadas) ese día, ordenadas por
        /// código. Todas las columnas cuentan solo los vigentes, menos NoContactado.
        /// </summary>
        public static List<ActividadVendedor> Actividad(IEnumerable<Rapport> rapports)
        {
            return (rapports ?? Enumerable.Empty<Rapport>())
                .GroupBy(ClaveAutor, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    List<Rapport> vigentes = g.Where(EsVigente).ToList();
                    return new ActividadVendedor
                    {
                        Vendedor = g.First().Vendedor?.Trim() ?? string.Empty,
                        Usuario = string.IsNullOrWhiteSpace(g.First().Vendedor) ? SinDominio(g.First().Usuario) : null,
                        Rapports = vigentes.Count,
                        Visitas = vigentes.Count(r => r.Tipo?.Trim() == "V"),
                        Telefono = vigentes.Count(r => r.Tipo?.Trim() == "T"),
                        WhatsApp = vigentes.Count(r => r.Tipo?.Trim() == "W"),
                        ConPedido = vigentes.Count(r => r.Pedido),
                        SinComentario = vigentes.Count(r => !TieneComentarioUtil(r)),
                        NoContactado = g.Count(r => r.Estado == ESTADO_NO_CONTACTADO)
                    };
                })
                .OrderBy(a => string.IsNullOrEmpty(a.Vendedor))
                .ThenBy(a => a.Vendedor, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Usuario, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Por quién se agrupan los rapports: por su vendedor o, los que siguen sin vendedor (los de
        /// alguien de oficina), por el usuario que los tecleó.
        /// </summary>
        private static string ClaveAutor(Rapport rapport)
        {
            return string.IsNullOrWhiteSpace(rapport?.Vendedor)
                ? "\u0001" + SinDominio(rapport?.Usuario)
                : rapport.Vendedor.Trim();
        }

        /// <summary>
        /// De los vendedores de los que se espera rapport, los que no han metido ninguno. Es lo que
        /// distingue «no ha trabajado» de «ha trabajado pero no había nada que destacar». Quien solo
        /// tiene llamadas no contactadas también ha trabajado y no sale aquí.
        /// </summary>
        public static List<string> SinRapports(IEnumerable<string> esperados, IEnumerable<Rapport> rapports)
        {
            var conRapport = new HashSet<string>(
                (rapports ?? Enumerable.Empty<Rapport>())
                    .Where(r => !string.IsNullOrWhiteSpace(r.Vendedor))
                    .Select(r => r.Vendedor.Trim()),
                StringComparer.OrdinalIgnoreCase);

            return (esperados ?? Enumerable.Empty<string>())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(v => !conRapport.Contains(v))
                .OrderBy(v => v, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Un vendedor presencial que mete un rapport de un cliente que lleva un telefónico: es raro
        /// y el jefe de ventas quiere verlo.
        /// </summary>
        public static bool EsDeClienteDeTelefonico(Rapport rapport, IDictionary<string, FichaVendedor> fichas)
        {
            string autor = rapport?.Vendedor?.Trim();
            string delCliente = rapport?.VendedorCliente?.Trim();
            if (string.IsNullOrEmpty(autor) || string.IsNullOrEmpty(delCliente) || fichas == null ||
                string.Equals(autor, delCliente, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return fichas.TryGetValue(autor, out FichaVendedor fichaAutor) &&
                   fichas.TryGetValue(delCliente, out FichaVendedor fichaCliente) &&
                   fichaAutor.Estado == Constantes.Vendedores.ESTADO_VENDEDOR_PRESENCIAL &&
                   fichaCliente.Estado == Constantes.Vendedores.ESTADO_VENDEDOR_TELEFONICO;
        }

        /// <summary>
        /// Lo que lee la IA: los rapports agrupados por vendedor, cada uno con el nombre del vendedor
        /// y del cliente. Los vendedores sin ningún comentario útil también salen, para que la IA
        /// pueda decir que no hay nada que destacar en vez de callárselos. Solo los vigentes: los no
        /// contactados no tienen conversación que resumir.
        /// </summary>
        public static string TextoParaIA(DateTime fecha, IEnumerable<Rapport> rapports, IDictionary<string, FichaVendedor> fichas)
        {
            List<Rapport> lista = (rapports ?? Enumerable.Empty<Rapport>()).Where(EsVigente).ToList();
            var texto = new StringBuilder();
            _ = texto.Append($"Rapports del día {fecha:dd/MM/yyyy}, agrupados por vendedor.\n\n");

            // Los que siguen sin vendedor, al final
            foreach (var grupo in lista
                .GroupBy(ClaveAutor, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => string.IsNullOrWhiteSpace(g.First().Vendedor))
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                string vendedor = NombreAutor(grupo.First(), fichas);
                List<Rapport> utiles = grupo.Where(TieneComentarioUtil).ToList();
                _ = texto.Append($"=== VENDEDOR: {vendedor}. Rapports: {grupo.Count()}, de ellos con comentario: {utiles.Count} ===\n\n");

                foreach (Rapport rapport in utiles)
                {
                    _ = texto.Append($"Vendedor: {vendedor}\n");
                    _ = texto.Append($"Cliente: {NombreCliente(rapport)}\n");
                    _ = texto.Append($"Tipo: {TipoEnTexto(rapport.Tipo)}\n");
                    if (EsDeClienteDeOtroVendedor(rapport, fichas))
                    {
                        _ = texto.Append($"OJO: este cliente no es suyo, lo lleva {NombreVendedor(rapport.VendedorCliente, fichas)}" +
                            $"{(EsDeClienteDeTelefonico(rapport, fichas) ? ", vendedor telefónico" : string.Empty)}.\n");
                    }
                    _ = texto.Append($"Comentario: {rapport.Comentarios.Trim()}\n");
                    _ = texto.Append($"Terminó en pedido: {(rapport.Pedido ? "Sí" : "No")}\n\n");
                }
            }

            return texto.ToString();
        }

        /// <summary>
        /// La cabecera fija del correo: actividad por vendedor, quién no ha metido nada y los
        /// rapports de clientes de un telefónico. No depende de la IA.
        /// </summary>
        /// <param name="cobertura">
        /// Cobertura de cartera (Carlos 16/12/26): con ella, una columna más al final de la tabla, su
        /// explicación debajo y la de cada vendedor sin rapports entre paréntesis. Null (no se ha
        /// podido leer): el correo sale como antes.
        /// </param>
        /// <param name="umbralesCobertura">
        /// Los umbrales de la cobertura vigentes esa semana (<see cref="ReglaCoberturaCartera.UmbralesVigentes"/>; Carlos 16/12/26): con ellos,
        /// cada cobertura lleva su nota escrita («· Regular») y su color, y debajo de la tabla una línea con los cortes. Null (sin umbrales
        /// aprobados o sin poder leerlos): sin nota ni color.
        /// </param>
        public static string CabeceraHtml(DateTime fecha, IEnumerable<Rapport> rapports,
            IDictionary<string, FichaVendedor> fichas, IEnumerable<string> esperados,
            LecturaCoberturaCartera cobertura = null, UmbralesKpi umbralesCobertura = null)
        {
            if (cobertura == null)
            {
                umbralesCobertura = null;
            }
            List<Rapport> lista = (rapports ?? Enumerable.Empty<Rapport>()).ToList();
            const string celda = "border:1px solid #ccc;padding:4px 10px;";
            const string numero = celda + "text-align:right;";

            var html = new StringBuilder();
            _ = html.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;\">");
            _ = html.Append($"<h2>Actividad del día {fecha:dd/MM/yyyy}</h2>");
            _ = html.Append("<table style=\"border-collapse:collapse;\"><tr style=\"background:#eee;\">");
            foreach (string titulo in new[] { "Vendedor", "Contactados", "No contactados", "Visitas", "Teléfono", "WhatsApp", "Con pedido", "Sin comentario" })
            {
                _ = html.Append($"<th style=\"{celda}\">{titulo}</th>");
            }
            if (cobertura != null)
            {
                _ = html.Append($"<th style=\"{celda}\">Cobertura de cartera</th>");
            }
            _ = html.Append("</tr>");
            foreach (ActividadVendedor actividad in Actividad(lista))
            {
                _ = html.Append("<tr>");
                _ = html.Append($"<td style=\"{celda}\">{Html(NombreAutor(new Rapport { Vendedor = actividad.Vendedor, Usuario = actividad.Usuario }, fichas))}</td>");
                foreach (int valor in new[] { actividad.Rapports, actividad.NoContactado, actividad.Visitas, actividad.Telefono, actividad.WhatsApp, actividad.ConPedido, actividad.SinComentario })
                {
                    _ = html.Append($"<td style=\"{numero}\">{valor}</td>");
                }
                if (cobertura != null)
                {
                    // Vacía en las filas sin vendedor (alguien de oficina) o sin cartera; con umbrales, en el color de su nota y con la nota escrita
                    CoberturaCarteraVendedor suya = cobertura.De(actividad.Vendedor);
                    NotaKpi? nota = ReglaCoberturaCartera.Nota(suya, umbralesCobertura);
                    string color = nota.HasValue ? $" bgcolor=\"{ColoresNotaKpi.De(nota).Fondo}\"" : string.Empty;
                    string estilo = nota.HasValue ? ColoresNotaKpi.EstiloSuave(nota) + "font-weight:bold;white-space:nowrap;" : string.Empty;
                    _ = html.Append($"<td{color} style=\"{numero}{estilo}\">{Html(ReglaCoberturaCartera.TextoConNota(suya, umbralesCobertura))}</td>");
                }
                _ = html.Append("</tr>");
            }
            _ = html.Append("</table>");
            _ = html.Append("<p style=\"font-size:12px;color:#666;\">Contactados: se habló con la clienta (las columnas siguientes, " +
                "salvo «No contactados», cuentan solo estos). No contactados: se llamó y no lo cogió; van aparte, no están dentro de los contactados.</p>");
            if (cobertura != null)
            {
                _ = html.Append($"<p style=\"font-size:12px;color:#666;\">{ReglaCoberturaCartera.Leyenda(fecha)}</p>");
                if (umbralesCobertura != null)
                {
                    _ = html.Append($"<p style=\"font-size:12px;color:#666;\">{LeyendaCortesHtml(umbralesCobertura)}</p>");
                }
            }

            List<string> sinRapports = SinRapports(esperados, lista);
            if (sinRapports.Any())
            {
                _ = html.Append("<p><strong>Sin ningún rapport este día:</strong> ");
                _ = html.Append(string.Join(", ", sinRapports.Select(v => NombreSinRapportsHtml(v, fichas, cobertura, umbralesCobertura))));
                _ = html.Append(".</p>");
            }

            List<Rapport> deTelefonico = lista.Where(r => EsVigente(r) && EsDeClienteDeOtroVendedor(r, fichas)).ToList();
            if (deTelefonico.Any())
            {
                _ = html.Append("<p><strong>Rapports a clientes de otro vendedor:</strong></p><ul>");
                foreach (Rapport rapport in deTelefonico)
                {
                    _ = html.Append("<li>");
                    _ = html.Append(Html($"{NombreVendedor(rapport.Vendedor, fichas)} → cliente {NombreCliente(rapport)}, " +
                        $"que lleva {NombreVendedor(rapport.VendedorCliente, fichas)} ({TipoEnTexto(rapport.Tipo).ToLowerInvariant()}" +
                        $"{(rapport.Pedido ? ", terminó en pedido" : string.Empty)})."));
                    _ = html.Append("</li>");
                }
                _ = html.Append("</ul>");
            }

            _ = html.Append("<hr/></div>");
            return html.ToString();
        }

        /// <summary>
        /// «David (DV): 0 de 274 (0 %)» si tiene cartera; si no (o sin la lectura), «David (DV)» como antes. Con umbrales, con la nota:
        /// «David (DV): 0 de 274 (0 %) · Mal».
        /// </summary>
        public static string NombreSinRapports(string vendedor, IDictionary<string, FichaVendedor> fichas, LecturaCoberturaCartera cobertura,
            UmbralesKpi umbralesCobertura = null)
        {
            string nombre = NombreVendedor(vendedor, fichas);
            string texto = ReglaCoberturaCartera.TextoConNota(cobertura?.De(vendedor), umbralesCobertura);
            return texto == null ? nombre : $"{nombre}: {texto}";
        }

        /// <summary>Lo mismo en HTML: la cobertura, en el color de su nota (sin nota, el texto llano).</summary>
        internal static string NombreSinRapportsHtml(string vendedor, IDictionary<string, FichaVendedor> fichas, LecturaCoberturaCartera cobertura,
            UmbralesKpi umbralesCobertura)
        {
            CoberturaCarteraVendedor suya = cobertura?.De(vendedor);
            NotaKpi? nota = ReglaCoberturaCartera.Nota(suya, umbralesCobertura);
            if (!nota.HasValue)
            {
                return Html(NombreSinRapports(vendedor, fichas, cobertura));
            }
            return $"{Html(NombreVendedor(vendedor, fichas))}: {ColoresNotaKpi.EtiquetaHtml(nota, Html(ReglaCoberturaCartera.TextoConNota(suya, umbralesCobertura)))}";
        }

        /// <summary>
        /// «Notas de la cobertura: Mal por debajo del 75 %, Regular del 75 al 85 %, Bien del 85 al 95 %, Excelente desde el 95 %.», cada nota en
        /// su color. Más es mejor: cada corte es el primer valor de la nota siguiente.
        /// </summary>
        internal static string LeyendaCortesHtml(UmbralesKpi u)
        {
            string E(NotaKpi n) => ColoresNotaKpi.EtiquetaHtml(n, Html(ReglaNotaKpi.Texto(n)));
            string C(decimal corte) => corte.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("es-ES"));
            return $"Notas de la cobertura: {E(NotaKpi.POOR)} por debajo del {C(u.CortePoorFair)} %, {E(NotaKpi.FAIR)} del {C(u.CortePoorFair)} " +
                $"al {C(u.CorteFairGood)} %, {E(NotaKpi.GOOD)} del {C(u.CorteFairGood)} al {C(u.CorteGoodFantastic)} %, {E(NotaKpi.FANTASTIC)} desde el " +
                $"{C(u.CorteGoodFantastic)} %.";
        }

        /// <summary>
        /// La IA a veces envuelve el HTML en un bloque de código (```html ... ```), que en el correo
        /// se vería como texto.
        /// </summary>
        public static string LimpiarHtmlDeIA(string respuesta)
        {
            if (string.IsNullOrWhiteSpace(respuesta))
            {
                return string.Empty;
            }
            string limpio = respuesta.Trim();
            if (limpio.StartsWith("```"))
            {
                int finPrimeraLinea = limpio.IndexOf('\n');
                limpio = finPrimeraLinea < 0 ? string.Empty : limpio.Substring(finPrimeraLinea + 1);
            }
            if (limpio.EndsWith("```"))
            {
                limpio = limpio.Substring(0, limpio.Length - 3);
            }
            return limpio.Trim();
        }

        private static string Html(string texto)
        {
            return WebUtility.HtmlEncode(texto ?? string.Empty);
        }
    }
}
