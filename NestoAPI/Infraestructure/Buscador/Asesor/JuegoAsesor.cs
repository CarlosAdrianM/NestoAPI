using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Los dos juicios de una opción. Puntúan igual: el extra está en lo que se APORTA, nunca en dar la razón al buscador.</summary>
    public static class JuiciosAsesor
    {
        public const string RECOMENDARIA = "Recomendaria";
        public const string NO_ENCAJA = "NoEncaja";

        /// <summary>El juicio tal cual se guarda (sin distinguir mayúsculas ni tildes); null si no es ninguno de los dos.</summary>
        public static string Normalizar(string juicio)
        {
            string j = ReglaRetoAsesor.SinTildes((juicio ?? string.Empty).Trim()).Replace(" ", string.Empty);
            if (string.Equals(j, RECOMENDARIA, StringComparison.OrdinalIgnoreCase))
            {
                return RECOMENDARIA;
            }
            return string.Equals(j, NO_ENCAJA, StringComparison.OrdinalIgnoreCase) ? NO_ENCAJA : null;
        }
    }

    public static class ConceptosPuntosAsesor
    {
        public const string PREGUNTAR = "Preguntar";
        public const string JUZGAR = "Juzgar";
        public const string MOTIVO = "Motivo";
        public const string ORDEN = "Orden";
        public const string ECHA_EN_FALTA = "EchaEnFalta";
        public const string MOTIVO_FALTA = "MotivoFalta";
        public const string FALTA_PREGUNTAR = "FaltaPreguntar";
        public const string DANO = "Dano";
        public const string RETO = "Reto";
        public const string CONFIRMADO = "Confirmado";
        public const string CRITERIO = "Criterio";
        public const string AJUSTE = "Ajuste";
        /// <summary>Votar Sí o No una propuesta de criterio de un compañero (18/12/26).</summary>
        public const string VALIDAR = "Validar";
        /// <summary>Haber votado lo mismo que salió al decidirse la propuesta (18/12/26).</summary>
        public const string ACIERTO = "Acierto";
        /// <summary>Una formadora resuelve una duda técnica (29/12/26).</summary>
        public const string DUDA = "Duda";
        /// <summary>Negativo: una formadora ha decidido que un criterio suyo no vale (29/12/26).</summary>
        public const string DUDA_CORRECCION = "DudaCorreccion";
        /// <summary>Decir si la respuesta a una duda es correcta (30/12/26): sí, no o en parte.</summary>
        public const string VERIFICAR = "Verificar";
        /// <summary>«No lo sé»: aparte, porque tiene su propio tope al día.</summary>
        public const string VERIFICAR_NO_LO_SE = "VerificarNoLoSe";
        /// <summary>Haber dicho de una respuesta lo mismo que se decide al final.</summary>
        public const string VERIFICAR_ACIERTO = "VerificarAcierto";
    }

    /// <summary>
    /// LA REGLA de los puntos del juego del asesor (18/12/26), pura: los puntos de un mensaje se CALCULAN de la valoración guardada, así
    /// que repetir o cambiar una valoración recalcula y nunca acumula. Valores en un único sitio (<see cref="CONCEPTOS"/>). Se puntúa
    /// aportar conocimiento: juzgar puntúa igual diga «la recomendaría» o «no encaja».
    /// </summary>
    public static class ReglaPuntosAsesor
    {
        public const int PUNTOS_PREGUNTAR = 1;
        public const int TOPE_PREGUNTAR_DIA = 10;
        public const int PUNTOS_JUZGAR = 2;
        public const int PUNTOS_MOTIVO = 3;
        public const int PUNTOS_ORDEN = 2;
        public const int PUNTOS_ECHA_EN_FALTA = 5;
        public const int TOPE_ECHA_EN_FALTA = 2;
        public const int PUNTOS_MOTIVO_FALTA = 3;
        public const int TOPE_MOTIVO_FALTA = 2;
        public const int PUNTOS_FALTA_PREGUNTAR = 4;
        public const int PUNTOS_DANO = 5;
        public const int PUNTOS_RETO = 3;
        public const int PUNTOS_CONFIRMADO = 5;
        public const int PUNTOS_CRITERIO = 50;
        public const int PUNTOS_VALIDAR = 2;
        /// <summary>Votos que puntúan al día (los demás se guardan y cuentan igual, pero sin puntos).</summary>
        public const int TOPE_VALIDAR_DIA = 10;
        public const int PUNTOS_ACIERTO = 3;

        /// <summary>Lo mínimo que tiene que tener un motivo (de «no encaja», de lo que falta o del daño) para puntuar.</summary>
        public const int MINIMO_MOTIVO = 15;
        public const int MINIMO_FALTA_PREGUNTAR = 10;
        public const int LARGO_MAXIMO_USUARIO = 50;

        /// <summary>La tabla de qué da puntos, para enseñarla (se sabe de antemano).</summary>
        public static readonly IReadOnlyList<ConceptoPuntosAsesorDTO> CONCEPTOS = new List<ConceptoPuntosAsesorDTO>
        {
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.PREGUNTAR, Puntos = PUNTOS_PREGUNTAR, Texto = $"Hacer una pregunta nueva (hasta {TOPE_PREGUNTAR_DIA} al día)" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.JUZGAR, Puntos = PUNTOS_JUZGAR, Texto = "Juzgar una opción: «La recomendaría» o «No encaja», vale lo mismo" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.MOTIVO, Puntos = PUNTOS_MOTIVO, Texto = "Explicar por qué una opción no encaja" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.ORDEN, Puntos = PUNTOS_ORDEN, Texto = "Ordenar las opciones de otra manera (una vez por respuesta)" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.ECHA_EN_FALTA, Puntos = PUNTOS_ECHA_EN_FALTA, Texto = $"Añadir un producto que echa en falta (hasta {TOPE_ECHA_EN_FALTA} por respuesta)" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.MOTIVO_FALTA, Puntos = PUNTOS_MOTIVO_FALTA, Texto = "Explicar por qué recomendaría el producto que falta" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.FALTA_PREGUNTAR, Puntos = PUNTOS_FALTA_PREGUNTAR, Texto = "Decir qué habría preguntado usted antes" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.DANO, Puntos = PUNTOS_DANO, Texto = "Avisar, con el motivo, de que una respuesta puede hacer daño" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.RETO, Puntos = PUNTOS_RETO, Texto = "Valorar el reto (la pregunta de un compañero)" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.CONFIRMADO, Puntos = PUNTOS_CONFIRMADO, Texto = "Un compañero, sin verlo, aporta lo mismo que usted (a cada uno)" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.CRITERIO, Puntos = PUNTOS_CRITERIO, Texto = "Su aportación se convierte en un criterio del asesor" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.VALIDAR, Puntos = PUNTOS_VALIDAR, Texto = $"Votar sí o no una afirmación por validar (hasta {TOPE_VALIDAR_DIA} votos al día)" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.ACIERTO, Puntos = PUNTOS_ACIERTO, Texto = "Su voto coincide con lo que se decide al final" }
        };

        /// <summary>Los conceptos que salen de la valoración de quien valora: al guardarla, se recalculan todos.</summary>
        public static readonly IReadOnlyList<string> CONCEPTOS_VALORACION = new[]
        {
            ConceptosPuntosAsesor.JUZGAR, ConceptosPuntosAsesor.MOTIVO, ConceptosPuntosAsesor.ORDEN, ConceptosPuntosAsesor.ECHA_EN_FALTA,
            ConceptosPuntosAsesor.MOTIVO_FALTA, ConceptosPuntosAsesor.FALTA_PREGUNTAR, ConceptosPuntosAsesor.DANO, ConceptosPuntosAsesor.RETO,
            ConceptosPuntosAsesor.CONFIRMADO
        };

        /// <summary>Los conceptos que NO cuentan como «ha aportado algo» en ese mensaje.</summary>
        public static readonly IReadOnlyList<string> CONCEPTOS_SIN_APORTAR = new[] { ConceptosPuntosAsesor.PREGUNTAR, ConceptosPuntosAsesor.AJUSTE };

        public static string Texto(string concepto) =>
            CONCEPTOS.Concat(CONCEPTOS_VERIFICAR).FirstOrDefault(c => c.Concepto == concepto)?.Texto ?? (concepto == ConceptosPuntosAsesor.AJUSTE ? "Ajuste de Dirección"
                : concepto == ConceptosPuntosAsesor.DUDA ? TEXTO_DUDA
                : concepto == ConceptosPuntosAsesor.DUDA_CORRECCION ? TEXTO_DUDA_CORRECCION : concepto);

        public const string TEXTO_DUDA = "Resolver una duda técnica del asesor";
        public const string TEXTO_DUDA_CORRECCION = "Una formadora decide que un criterio que usted aportó no es correcto";

        /// <summary>Los de verificar respuestas, para «Qué da puntos» (solo con las verificaciones encendidas).</summary>
        public static readonly IReadOnlyList<ConceptoPuntosAsesorDTO> CONCEPTOS_VERIFICAR = new List<ConceptoPuntosAsesorDTO>
        {
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.VERIFICAR, Puntos = ReglaVerificacionDuda.PUNTOS_VERIFICAR, Texto = "Decir si la respuesta del asesor a una duda es correcta" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.VERIFICAR_NO_LO_SE, Puntos = ReglaVerificacionDuda.PUNTOS_NO_LO_SE, Texto = $"Decir «No lo sé» de una respuesta (hasta {ReglaVerificacionDuda.TOPE_NO_LO_SE_DIA} al día)" },
            new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.VERIFICAR_ACIERTO, Puntos = ReglaVerificacionDuda.PUNTOS_ACIERTO, Texto = "Lo que dijo de una respuesta coincide con lo que se decide al final" }
        };

        /// <summary>Los de las dudas técnicas, para «Qué da puntos»: solo con formadoras; el de resolver, solo a ellas.</summary>
        public static IEnumerable<ConceptoPuntosAsesorDTO> ConceptosDudas(ParametrosDudasAsesor p, string usuario)
        {
            if (p == null || !p.Encendido)
            {
                yield break;
            }
            if (p.EsFormadora(usuario) && p.PuntosResolver > 0)
            {
                yield return new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.DUDA, Puntos = p.PuntosResolver, Texto = TEXTO_DUDA };
            }
            if (p.PuntosCorreccion > 0)
            {
                yield return new ConceptoPuntosAsesorDTO { Concepto = ConceptosPuntosAsesor.DUDA_CORRECCION, Puntos = -p.PuntosCorreccion, Texto = TEXTO_DUDA_CORRECCION };
            }
        }

        /// <summary>El usuario del juego: SIN dominio (la misma persona desde Nesto y desde NestoApp), recortado a 50.</summary>
        public static string UsuarioLibro(string usuario)
        {
            string limpio = (usuario ?? string.Empty).Trim();
            int barra = limpio.LastIndexOf('\\');
            if (barra >= 0)
            {
                limpio = limpio.Substring(barra + 1).Trim();
            }
            return limpio.Length > LARGO_MAXIMO_USUARIO ? limpio.Substring(0, LARGO_MAXIMO_USUARIO) : limpio;
        }

        public static bool MismaPersona(string a, string b) =>
            string.Equals(UsuarioLibro(a), UsuarioLibro(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>La clave única de una línea (por usuario): «M128|Juzgar|40123».</summary>
        public static string Clave(int mensaje, string concepto, string referencia = null) =>
            "M" + mensaje.ToString(CultureInfo.InvariantCulture) + "|" + concepto + (string.IsNullOrEmpty(referencia) ? string.Empty : "|" + referencia.Trim().ToUpperInvariant());

        /// <summary>
        /// Un texto que cuenta como aportación: al menos <paramref name="minimo"/> caracteres sin los espacios de los extremos, con letras (la
        /// mitad o más de ese mínimo) y al menos 4 letras distintas: «aaaaaaaaaaaaaaa» o «...............» no puntúan.
        /// </summary>
        public static bool TieneTexto(string texto, int minimo)
        {
            string t = (texto ?? string.Empty).Trim();
            if (t.Length < minimo)
            {
                return false;
            }
            List<char> letras = t.Where(char.IsLetter).Select(char.ToLowerInvariant).ToList();
            return letras.Count * 2 >= minimo && letras.Distinct().Count() >= 4;
        }

        public const int MINIMO_PALABRAS_PREGUNTAR = 2;
        public static readonly string SIN_PUNTO_NO_ES_FRASE = $"No suma punto: escriba una pregunta con al menos {ReglaRetoAsesor.LARGO_MINIMO} caracteres y dos palabras.";
        public const string SIN_PUNTO_FUERA = "No suma punto: no parece una pregunta de estética ni de peluquería.";

        /// <summary>
        /// LA REGLA del punto por «Preguntar» (30/12/26: «cajas», «tiendas», «reposición», «24344» y «chatgpt» no lo merecen): una pregunta de
        /// verdad tiene el largo mínimo de los retos y dos palabras con letras, no es un código y el asesor no la ha rechazado por no ser de
        /// estética. Que conteste que no lo sabe NO quita el punto: la pregunta era buena. Null si puntúa; si no, el motivo.
        /// </summary>
        public static string MotivoNoPuntua(string pregunta, string corte)
        {
            if (ReglaRetoAsesor.EsCorta(pregunta) || ReglaCodigoAsesor.EsCodigo(pregunta)
                || pregunta.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Count(p => p.Any(char.IsLetter)) < MINIMO_PALABRAS_PREGUNTAR)
            {
                return SIN_PUNTO_NO_ES_FRASE;
            }
            return corte == ReglaRespuestaAsesor.CORTE_FUERA ? SIN_PUNTO_FUERA : null;
        }

        private static string Ref(string r) => (r ?? string.Empty).Trim();

        /// <summary>Los juicios válidos de las opciones del mensaje, uno por producto (el primero que venga).</summary>
        internal static List<JuicioOpcionAsesorDTO> Juicios(ValoracionAsesorDTO v, IReadOnlyList<string> opciones)
        {
            HashSet<string> delMensaje = new HashSet<string>((opciones ?? new List<string>()).Select(Ref), StringComparer.OrdinalIgnoreCase);
            HashSet<string> vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<JuicioOpcionAsesorDTO> r = new List<JuicioOpcionAsesorDTO>();
            foreach (JuicioOpcionAsesorDTO j in v?.Opciones ?? new List<JuicioOpcionAsesorDTO>())
            {
                string producto = Ref(j?.Producto);
                string juicio = JuiciosAsesor.Normalizar(j?.Juicio);
                if (producto.Length == 0 || juicio == null || !delMensaje.Contains(producto) || !vistos.Add(producto))
                {
                    continue;
                }
                r.Add(new JuicioOpcionAsesorDTO { Producto = producto, Juicio = juicio, Motivo = j.Motivo });
            }
            return r;
        }

        /// <summary>Los productos que echa en falta y cuentan: no estaban entre las opciones, sin repetir, los <see cref="TOPE_ECHA_EN_FALTA"/> primeros.</summary>
        internal static List<string> EchaEnFaltaQueCuentan(ValoracionAsesorDTO v, IReadOnlyList<string> opciones)
        {
            HashSet<string> delMensaje = new HashSet<string>((opciones ?? new List<string>()).Select(Ref), StringComparer.OrdinalIgnoreCase);
            return (v?.ProductosEchaEnFalta ?? new List<string>())
                .Select(Ref)
                .Where(p => p.Length > 0 && !delMensaje.Contains(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(TOPE_ECHA_EN_FALTA)
                .ToList();
        }

        /// <summary>¿El orden que propone (solo con las opciones del mensaje, al menos 2) es distinto del que dio el asesor?</summary>
        internal static bool OrdenDistinto(IReadOnlyList<string> propuesto, IReadOnlyList<string> orden)
        {
            List<string> opciones = (propuesto ?? new List<string>()).Select(Ref).ToList();
            List<string> suyo = (orden ?? new List<string>()).Select(Ref)
                .Where(p => opciones.Contains(p, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (suyo.Count < 2)
            {
                return false;
            }
            List<string> mismas = opciones.Where(p => suyo.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
            return !mismas.SequenceEqual(suyo, StringComparer.OrdinalIgnoreCase);
        }

        private static string Motivo(Dictionary<string, string> motivos, string referencia)
        {
            if (motivos == null)
            {
                return null;
            }
            foreach (KeyValuePair<string, string> m in motivos)
            {
                if (string.Equals(Ref(m.Key), referencia, StringComparison.OrdinalIgnoreCase))
                {
                    return m.Value;
                }
            }
            return null;
        }

        /// <summary>
        /// Las líneas de UNA valoración (sin las coincidencias con los demás): juzgar, motivos, orden, lo que falta, qué habría preguntado,
        /// daño y el extra del reto. <paramref name="opciones"/> = las referencias del mensaje en el orden que las dio el asesor.
        /// </summary>
        public static List<LineaLibroAsesor> Valoracion(int mensaje, string usuario, IReadOnlyList<string> opciones, ValoracionAsesorDTO v, bool esReto)
        {
            string u = UsuarioLibro(usuario);
            List<LineaLibroAsesor> r = new List<LineaLibroAsesor>();
            void Linea(string concepto, int puntos, string referencia = null) =>
                r.Add(new LineaLibroAsesor { Usuario = u, Mensaje = mensaje, Concepto = concepto, Puntos = puntos, Clave = Clave(mensaje, concepto, referencia) });

            if (v == null)
            {
                return r;
            }
            List<JuicioOpcionAsesorDTO> juicios = Juicios(v, opciones);
            foreach (JuicioOpcionAsesorDTO j in juicios)
            {
                Linea(ConceptosPuntosAsesor.JUZGAR, PUNTOS_JUZGAR, j.Producto);
                if (j.Juicio == JuiciosAsesor.NO_ENCAJA && TieneTexto(j.Motivo, MINIMO_MOTIVO))
                {
                    Linea(ConceptosPuntosAsesor.MOTIVO, PUNTOS_MOTIVO, j.Producto);
                }
            }
            if (OrdenDistinto(opciones, v.ProductosOrden))
            {
                Linea(ConceptosPuntosAsesor.ORDEN, PUNTOS_ORDEN);
            }
            int motivosFalta = 0;
            foreach (string falta in EchaEnFaltaQueCuentan(v, opciones))
            {
                Linea(ConceptosPuntosAsesor.ECHA_EN_FALTA, PUNTOS_ECHA_EN_FALTA, falta);
                if (motivosFalta < TOPE_MOTIVO_FALTA && TieneTexto(Motivo(v.MotivosEchaEnFalta, falta), MINIMO_MOTIVO))
                {
                    motivosFalta++;
                    Linea(ConceptosPuntosAsesor.MOTIVO_FALTA, PUNTOS_MOTIVO_FALTA, falta);
                }
            }
            if (TieneTexto(v.FaltaPreguntar, MINIMO_FALTA_PREGUNTAR))
            {
                Linea(ConceptosPuntosAsesor.FALTA_PREGUNTAR, PUNTOS_FALTA_PREGUNTAR);
            }
            if (v.Daño && TieneTexto(v.Comentario, MINIMO_MOTIVO))
            {
                Linea(ConceptosPuntosAsesor.DANO, PUNTOS_DANO);
            }
            if (esReto && juicios.Count > 0)
            {
                Linea(ConceptosPuntosAsesor.RETO, PUNTOS_RETO);
            }
            return r;
        }

        /// <summary>
        /// Las coincidencias de un mensaje (<see cref="ConceptosPuntosAsesor.CONFIRMADO"/>): para cada persona, cada producto que echa en
        /// falta y cada «no encaja» que OTRA persona también ha aportado en el mismo mensaje. Una línea por coincidencia (aunque coincidan
        /// tres), a cada uno. Devuelve una entrada por cada persona que ha valorado (vacía si no tiene ninguna: así se ponen a 0 las que ya
        /// no valen).
        /// </summary>
        public static Dictionary<string, List<LineaLibroAsesor>> Confirmaciones(int mensaje, IReadOnlyList<string> opciones, IEnumerable<ValoracionLeidaAsesor> valoraciones)
        {
            // persona → sus aportaciones comparables («falta:REF», «noencaja:REF»)
            Dictionary<string, HashSet<string>> aportes = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (ValoracionLeidaAsesor v in valoraciones ?? Enumerable.Empty<ValoracionLeidaAsesor>())
            {
                string u = UsuarioLibro(v?.Usuario);
                if (u.Length == 0)
                {
                    continue;
                }
                if (!aportes.TryGetValue(u, out HashSet<string> suyos))
                {
                    suyos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    aportes[u] = suyos;
                }
                foreach (string falta in EchaEnFaltaQueCuentan(v.Valoracion, opciones))
                {
                    suyos.Add("falta:" + falta.ToUpperInvariant());
                }
                foreach (JuicioOpcionAsesorDTO j in Juicios(v.Valoracion, opciones).Where(j => j.Juicio == JuiciosAsesor.NO_ENCAJA))
                {
                    suyos.Add("noencaja:" + j.Producto.ToUpperInvariant());
                }
            }
            Dictionary<string, List<LineaLibroAsesor>> r = new Dictionary<string, List<LineaLibroAsesor>>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, HashSet<string>> persona in aportes)
            {
                r[persona.Key] = persona.Value
                    .Where(a => aportes.Any(otra => !string.Equals(otra.Key, persona.Key, StringComparison.OrdinalIgnoreCase) && otra.Value.Contains(a)))
                    .OrderBy(a => a, StringComparer.Ordinal)
                    .Select(a => new LineaLibroAsesor
                    {
                        Usuario = persona.Key,
                        Mensaje = mensaje,
                        Concepto = ConceptosPuntosAsesor.CONFIRMADO,
                        Puntos = PUNTOS_CONFIRMADO,
                        Clave = Clave(mensaje, ConceptosPuntosAsesor.CONFIRMADO, a)
                    })
                    .ToList();
            }
            return r;
        }

        /// <summary>
        /// Lo que hay que escribir al guardar la valoración de <paramref name="usuario"/>: todas sus líneas del mensaje (valoración +
        /// coincidencias) y, para los demás que han valorado ese mensaje, solo sus coincidencias (que pueden ganar o perder con esta).
        /// </summary>
        public static PlanPuntosAsesor Plan(int mensaje, string usuario, IReadOnlyList<string> opciones, ValoracionAsesorDTO valoracion, bool esReto,
            IEnumerable<ValoracionLeidaAsesor> otras)
        {
            string yo = UsuarioLibro(usuario);
            List<ValoracionLeidaAsesor> todas = (otras ?? Enumerable.Empty<ValoracionLeidaAsesor>())
                .Where(o => o != null && !MismaPersona(o.Usuario, yo))
                .Concat(new[] { new ValoracionLeidaAsesor { Usuario = yo, Valoracion = valoracion } })
                .ToList();
            Dictionary<string, List<LineaLibroAsesor>> confirmaciones = Confirmaciones(mensaje, opciones, todas);
            PlanPuntosAsesor plan = new PlanPuntosAsesor();
            List<LineaLibroAsesor> mias = Valoracion(mensaje, yo, opciones, valoracion, esReto);
            if (confirmaciones.TryGetValue(yo, out List<LineaLibroAsesor> mias2))
            {
                mias.AddRange(mias2);
            }
            plan.PorUsuario[yo] = mias;
            plan.Conceptos[yo] = CONCEPTOS_VALORACION;
            foreach (KeyValuePair<string, List<LineaLibroAsesor>> c in confirmaciones.Where(c => !string.Equals(c.Key, yo, StringComparison.OrdinalIgnoreCase)))
            {
                plan.PorUsuario[c.Key] = c.Value;
                plan.Conceptos[c.Key] = new[] { ConceptosPuntosAsesor.CONFIRMADO };
            }
            return plan;
        }

        /// <summary>El desglose para la pantalla: por concepto (en el orden de la tabla), sin los de 0.</summary>
        public static List<LineaPuntosAsesorDTO> Desglose(IEnumerable<LineaLibroAsesor> lineas)
        {
            List<string> orden = CONCEPTOS.Select(c => c.Concepto).Concat(new[] { ConceptosPuntosAsesor.AJUSTE }).ToList();
            return (lineas ?? Enumerable.Empty<LineaLibroAsesor>())
                .Where(l => l != null && l.Puntos != 0)
                .GroupBy(l => l.Concepto)
                .Select(g => new LineaPuntosAsesorDTO { Concepto = g.Key, Texto = Texto(g.Key), Puntos = g.Sum(l => l.Puntos) })
                .Where(l => l.Puntos != 0)
                .OrderBy(l => orden.IndexOf(l.Concepto) < 0 ? int.MaxValue : orden.IndexOf(l.Concepto))
                .ToList();
        }

        /// <summary>Lo que da un reto: juzgar todas sus opciones más el extra del reto.</summary>
        public static int PuntosPosiblesReto(int opciones) => Math.Max(0, opciones) * PUNTOS_JUZGAR + PUNTOS_RETO;
    }

    /// <summary>La nota que se guarda cuando la valoración no la trae (la tabla exige Bien, Regular o Mal). Pura.</summary>
    public static class ReglaNotaAsesor
    {
        public const string BIEN = "Bien";
        public const string REGULAR = "Regular";
        public const string MAL = "Mal";

        /// <summary>
        /// «Mal» si marca daño o si TODAS las opciones juzgadas son «No encaja»; «Regular» si alguna no encaja, echa algo en falta, falta
        /// preguntar algo o cambia el orden; «Bien» en lo demás.
        /// </summary>
        public static string Deducir(ValoracionAsesorDTO v, IReadOnlyList<string> opciones)
        {
            if (v == null)
            {
                return BIEN;
            }
            List<JuicioOpcionAsesorDTO> juicios = ReglaPuntosAsesor.Juicios(v, opciones);
            if (v.Daño || (juicios.Count > 0 && juicios.All(j => j.Juicio == JuiciosAsesor.NO_ENCAJA)))
            {
                return MAL;
            }
            bool algoQueMejorar = juicios.Any(j => j.Juicio == JuiciosAsesor.NO_ENCAJA)
                || (v.ProductosEchaEnFalta?.Any(p => !string.IsNullOrWhiteSpace(p)) ?? false)
                || !string.IsNullOrWhiteSpace(v.FaltaPreguntar)
                || ReglaPuntosAsesor.OrdenDistinto(opciones, v.ProductosOrden);
            return algoQueMejorar ? REGULAR : BIEN;
        }
    }

    /// <summary>Lo que se comprueba de una valoración antes de guardarla (pura): null si vale; si no, el mensaje de usted.</summary>
    public static class ReglaValoracionAsesor
    {
        public const int MAXIMO_PRODUCTOS = 20;
        public const int LARGO_MAXIMO_MOTIVO = 500;

        public static string Validar(ValoracionAsesorDTO v, IReadOnlyList<string> opciones)
        {
            if (v == null)
            {
                return "Mande la valoración.";
            }
            if ((v.ProductosOrden?.Count ?? 0) > MAXIMO_PRODUCTOS || (v.ProductosEchaEnFalta?.Count ?? 0) > MAXIMO_PRODUCTOS
                || (v.Opciones?.Count ?? 0) > MAXIMO_PRODUCTOS || (v.MotivosEchaEnFalta?.Count ?? 0) > MAXIMO_PRODUCTOS)
            {
                return "Como mucho 20 productos en cada lista.";
            }
            HashSet<string> delMensaje = new HashSet<string>((opciones ?? new List<string>()).Select(o => (o ?? string.Empty).Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (JuicioOpcionAsesorDTO j in v.Opciones ?? new List<JuicioOpcionAsesorDTO>())
            {
                string producto = (j?.Producto ?? string.Empty).Trim();
                if (producto.Length == 0)
                {
                    return "Falta el producto de una de las opciones juzgadas.";
                }
                if (!delMensaje.Contains(producto))
                {
                    return $"El producto {producto} no es una de las opciones de esta respuesta.";
                }
                if (JuiciosAsesor.Normalizar(j.Juicio) == null)
                {
                    return $"El juicio del producto {producto} tiene que ser «Recomendaria» o «NoEncaja».";
                }
                if ((j.Motivo?.Length ?? 0) > LARGO_MAXIMO_MOTIVO)
                {
                    return $"El motivo del producto {producto} tiene más de {LARGO_MAXIMO_MOTIVO} caracteres.";
                }
            }
            HashSet<string> echa = new HashSet<string>((v.ProductosEchaEnFalta ?? new List<string>()).Select(p => (p ?? string.Empty).Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> m in v.MotivosEchaEnFalta ?? new Dictionary<string, string>())
            {
                string producto = (m.Key ?? string.Empty).Trim();
                if (!echa.Contains(producto))
                {
                    return $"Hay un motivo para el producto {producto}, que no está entre los que echa en falta.";
                }
                if ((m.Value?.Length ?? 0) > LARGO_MAXIMO_MOTIVO)
                {
                    return $"El motivo del producto {producto} tiene más de {LARGO_MAXIMO_MOTIVO} caracteres.";
                }
            }
            return null;
        }
    }

    /// <summary>La respuesta guardada de un mensaje, leída de su JSON (los mismos nombres que devuelve Preguntar).</summary>
    public static class RespuestaGuardadaAsesor
    {
        /// <summary>El objeto que devolvió Preguntar; si el JSON no se puede leer, uno vacío (nunca lanza).</summary>
        public static RespuestaPreguntarAsesorDTO Leer(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new RespuestaPreguntarAsesorDTO();
            }
            try
            {
                RespuestaPreguntarAsesorDTO r = JsonConvert.DeserializeObject<RespuestaPreguntarAsesorDTO>(json) ?? new RespuestaPreguntarAsesorDTO();
                r.Opciones = r.Opciones ?? new List<OpcionAsesorDTO>();
                r.SegunRespuesta = r.SegunRespuesta ?? new List<SegunRespuestaAsesorDTO>();
                r.Nombrados = r.Nombrados ?? new List<NombradoAsesorDTO>();
                r.Tipo = string.IsNullOrWhiteSpace(r.Tipo) ? TiposPreguntaAsesor.RECOMENDAR : r.Tipo;
                return r;
            }
            catch (JsonException)
            {
                return new RespuestaPreguntarAsesorDTO();
            }
        }

        /// <summary>Las referencias de las opciones, en el orden en que las dio el asesor.</summary>
        public static List<string> Opciones(string json) =>
            Leer(json).Opciones.Select(o => (o?.Producto ?? string.Empty).Trim()).Where(p => p.Length > 0).ToList();

        /// <summary>El corte por programa guardado en el detalle (null si no lo hubo o no se puede leer).</summary>
        public static string Corte(string detalle)
        {
            if (string.IsNullOrWhiteSpace(detalle))
            {
                return null;
            }
            try
            {
                JToken t = JToken.Parse(detalle);
                string corte = (t as JObject)?["Corte"]?.Type == JTokenType.String ? t["Corte"].Value<string>() : null;
                return string.IsNullOrWhiteSpace(corte) ? null : corte;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// LA REGLA del reto (pura): qué mensaje se puede enseñar a otros compañeros, cuál toca hoy y en qué orden van sus opciones. El reto
    /// nunca enseña quién preguntó.
    /// </summary>
    public static class ReglaRetoAsesor
    {
        public const int LARGO_MINIMO = 15;
        public const int LARGO_MAXIMO = 300;
        public const int OPCIONES_MINIMAS = 2;

        public const string MOTIVO_CORTA = "La pregunta es demasiado corta.";
        public const string MOTIVO_LARGA = "La pregunta es demasiado larga.";
        public const string MOTIVO_CORREO = "Lleva un correo electrónico.";
        public const string MOTIVO_TELEFONO = "Lleva un número de teléfono.";
        public const string MOTIVO_NIF = "Lleva un NIF, NIE o CIF.";
        public const string MOTIVO_CIFRAS = "Lleva un número largo (5 cifras o más).";
        public const string MOTIVO_CLIENTE = "Nombra a un cliente por su número.";
        public const string MOTIVO_CONTINUACION = "Es la continuación de una charla.";
        public const string MOTIVO_TIENDA = "La preguntó un cliente de la tienda.";
        public const string MOTIVO_TIPO = "No es una recomendación de productos.";
        public const string MOTIVO_OPCIONES = "Tiene menos de 2 opciones.";
        public const string MOTIVO_CORTE = "Se cortó por programa.";
        public const string MOTIVO_RETIRADO = "Lo ha retirado Dirección o Informática.";
        public const string MOTIVO_SUYO = "Es una pregunta suya.";

        private static readonly Regex CORREO = new Regex(@"[A-Za-z0-9._%+\-]+\s*(@|\(at\)|\[at\])\s*[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);
        // Nueve cifras o más con espacios, puntos o guiones entre ellas (600 12 34 56, +34 600-123-456)
        private static readonly Regex TELEFONO = new Regex(@"(?<!\d)(\+\s?\d{1,3}[\s.\-]?)?(\d[\s.\-]?){8}\d(?!\d)", RegexOptions.Compiled);
        private static readonly Regex NIF = new Regex(@"(?<![A-Za-z0-9])(\d{8}[\s\-]?[A-Za-z]|[XYZxyz][\s\-]?\d{7}[\s\-]?[A-Za-z]|[A-HJ-NP-SUVWa-hj-np-suvw][\s\-]?\d{7}[\s\-]?[0-9A-Ja-j])(?![A-Za-z0-9])", RegexOptions.Compiled);
        private static readonly Regex CIFRAS = new Regex(@"\d{5,}", RegexOptions.Compiled);
        private static readonly Regex CLIENTE = new Regex(@"\bclient[ea]s?\b[\s:.,#º°ª\-]*(n[º°ºo]?\.?\s*|num(ero)?\.?\s*|numero\s+)?\d+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string SinTildes(string s)
        {
            string d = (s ?? string.Empty).Normalize(NormalizationForm.FormD);
            StringBuilder b = new StringBuilder(d.Length);
            foreach (char c in d)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    b.Append(c);
                }
            }
            return b.ToString().Normalize(NormalizationForm.FormC);
        }

        /// <summary>
        /// ¿Se puede enseñar ESTE TEXTO a otros compañeros? Sin correos, teléfonos, NIF/NIE/CIF, secuencias de 5 cifras o más ni «cliente/
        /// clienta + número», y entre 15 y 300 caracteres. Null si es apta; si no, el motivo.
        /// </summary>
        public static string MotivoNoApta(string texto)
        {
            string t = (texto ?? string.Empty).Trim();
            if (EsCorta(t))
            {
                return MOTIVO_CORTA;
            }
            if (t.Length > LARGO_MAXIMO)
            {
                return MOTIVO_LARGA;
            }
            if (CORREO.IsMatch(t))
            {
                return MOTIVO_CORREO;
            }
            if (TELEFONO.IsMatch(t))
            {
                return MOTIVO_TELEFONO;
            }
            if (NIF.IsMatch(t))
            {
                return MOTIVO_NIF;
            }
            if (CIFRAS.IsMatch(t))
            {
                return MOTIVO_CIFRAS;
            }
            if (CLIENTE.IsMatch(SinTildes(t)))
            {
                return MOTIVO_CLIENTE;
            }
            return null;
        }

        /// <summary>El largo mínimo de una pregunta (el mismo para los retos y para el punto por preguntar).</summary>
        public static bool EsCorta(string texto) => (texto ?? string.Empty).Trim().Length < LARGO_MINIMO;

        public static bool EsApta(string texto) => MotivoNoApta(texto) == null;

        /// <summary>Lo que dice la regla del mensaje, sin mirar quién lo pide ni lo que haya decidido gestión. Null si es apto.</summary>
        public static string MotivoPorRegla(MensajeJuegoAsesor m)
        {
            if (m == null)
            {
                return MOTIVO_TIPO;
            }
            if (m.EsContinuacion)
            {
                return MOTIVO_CONTINUACION;
            }
            if (!string.IsNullOrWhiteSpace(m.Cliente))
            {
                return MOTIVO_TIENDA;
            }
            RespuestaPreguntarAsesorDTO r = RespuestaGuardadaAsesor.Leer(m.Respuesta);
            if (r.Tipo != TiposPreguntaAsesor.RECOMENDAR)
            {
                return MOTIVO_TIPO;
            }
            if (r.Opciones.Count(o => !string.IsNullOrWhiteSpace(o?.Producto)) < OPCIONES_MINIMAS)
            {
                return MOTIVO_OPCIONES;
            }
            if (RespuestaGuardadaAsesor.Corte(m.Detalle) != null)
            {
                return MOTIVO_CORTE;
            }
            return MotivoNoApta(m.Pregunta);
        }

        /// <summary>
        /// ¿Es un reto para <paramref name="usuario"/>? Nunca uno suyo ni de un cliente de la tienda. Gestión manda: retirado = no;
        /// forzado = sí (con al menos una opción que juzgar); sin decidir = la regla.
        /// </summary>
        public static string MotivoNoEsReto(MensajeJuegoAsesor m, string usuario)
        {
            if (m == null)
            {
                return MOTIVO_TIPO;
            }
            if (ReglaPuntosAsesor.MismaPersona(m.Usuario, usuario))
            {
                return MOTIVO_SUYO;
            }
            if (!string.IsNullOrWhiteSpace(m.Cliente))
            {
                return MOTIVO_TIENDA;
            }
            if (m.AptoForzado == false)
            {
                return MOTIVO_RETIRADO;
            }
            if (m.AptoForzado == true)
            {
                return RespuestaGuardadaAsesor.Opciones(m.Respuesta).Count > 0 ? null : MOTIVO_OPCIONES;
            }
            return MotivoPorRegla(m);
        }

        public static bool EsReto(MensajeJuegoAsesor m, string usuario) => MotivoNoEsReto(m, usuario) == null;

        /// <summary>FNV-1a de 32 bits (estable entre procesos, a diferencia de string.GetHashCode).</summary>
        internal static uint Hash(string texto)
        {
            uint h = 2166136261;
            foreach (byte b in Encoding.UTF8.GetBytes(texto ?? string.Empty))
            {
                h ^= b;
                h *= 16777619;
            }
            return h;
        }

        /// <summary>El desempate estable por usuario y día.</summary>
        internal static uint Orden(string usuario, DateTime dia, int mensaje) =>
            Hash(ReglaPuntosAsesor.UsuarioLibro(usuario).ToUpperInvariant() + "|" + dia.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "|" + mensaje.ToString(CultureInfo.InvariantCulture));

        /// <summary>
        /// El reto que toca. Sin <paramref name="otro"/>: el último que vio hoy si sigue siendo apto y no lo ha valorado (estable durante el
        /// día); si no, uno nuevo. Con <paramref name="otro"/>: uno que no haya visto hoy. El nuevo, entre los aptos que no son suyos y no
        /// ha valorado, primero los que menos valoraciones tienen y luego un desempate estable por usuario y fecha. Null si no hay.
        /// <paramref name="candidatos"/> ya vienen sin los que ha valorado.
        /// </summary>
        public static MensajeJuegoAsesor Elegir(IEnumerable<MensajeJuegoAsesor> candidatos, string usuario, DateTime dia, bool otro)
        {
            List<MensajeJuegoAsesor> aptos = (candidatos ?? Enumerable.Empty<MensajeJuegoAsesor>()).Where(m => EsReto(m, usuario)).ToList();
            if (!otro)
            {
                MensajeJuegoAsesor deHoy = aptos.Where(m => m.VistoHoy.HasValue).OrderByDescending(m => m.VistoHoy.Value).ThenByDescending(m => m.Id).FirstOrDefault();
                if (deHoy != null)
                {
                    return deHoy;
                }
            }
            return aptos
                .Where(m => !m.VistoHoy.HasValue)
                .OrderBy(m => m.Valoraciones)
                .ThenBy(m => Orden(usuario, dia.Date, m.Id))
                .ThenBy(m => m.Id)
                .FirstOrDefault();
        }

        /// <summary>Las opciones barajadas con un orden estable por usuario y mensaje (Fisher-Yates con semilla).</summary>
        public static List<T> Barajar<T>(IReadOnlyList<T> opciones, string usuario, int mensaje)
        {
            List<T> r = (opciones ?? new List<T>()).ToList();
            Random azar = new Random(unchecked((int)Hash(ReglaPuntosAsesor.UsuarioLibro(usuario).ToUpperInvariant() + "|" + mensaje.ToString(CultureInfo.InvariantCulture))));
            for (int i = r.Count - 1; i > 0; i--)
            {
                int j = azar.Next(i + 1);
                T t = r[i];
                r[i] = r[j];
                r[j] = t;
            }
            return r;
        }
    }

    /// <summary>LA REGLA del marcador (pura): puestos con empates (1, 1, 3), sin cuentas de prueba, semana de lunes a domingo.</summary>
    public static class ReglaMarcadorAsesor
    {
        public const int MAXIMO_FILAS = 100;
        public const string CLAVE_FUERA_DEL_MARCADOR = "Buscador.Asesor.Juego.FueraDelMarcador";

        /// <summary>El lunes de la semana de <paramref name="dia"/>.</summary>
        public static DateTime Lunes(DateTime dia) => dia.Date.AddDays(-(((int)dia.DayOfWeek + 6) % 7));

        /// <summary>La lista de usuarios separada por comas (o punto y coma), sin dominio.</summary>
        public static HashSet<string> InterpretarFuera(string valor) => new HashSet<string>(
            (valor ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(ReglaPuntosAsesor.UsuarioLibro)
                .Where(u => u.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        /// <summary>Puestos de competición: mismo puesto con los mismos puntos; el siguiente salta (1, 1, 3).</summary>
        internal static List<FilaMarcadorAsesorDTO> Clasificar(IEnumerable<KeyValuePair<string, int>> puntos, string yo)
        {
            List<KeyValuePair<string, int>> lista = puntos
                .Where(p => p.Value != 0) // 29/12/26: con apuntes negativos (dudas técnicas) un total puede bajar de 0, y también sale
                .OrderByDescending(p => p.Value)
                .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            List<FilaMarcadorAsesorDTO> r = new List<FilaMarcadorAsesorDTO>();
            for (int i = 0; i < lista.Count; i++)
            {
                int puesto = i > 0 && lista[i].Value == lista[i - 1].Value ? r[i - 1].Puesto : i + 1;
                r.Add(new FilaMarcadorAsesorDTO
                {
                    Puesto = puesto,
                    Usuario = lista[i].Key,
                    Nombre = lista[i].Key,
                    Puntos = lista[i].Value,
                    EsYo = string.Equals(lista[i].Key, yo, StringComparison.OrdinalIgnoreCase)
                });
            }
            return r;
        }

        public static MarcadorAsesorDTO Montar(IEnumerable<FilaPuntosUsuarioAsesor> filas, string usuario, ISet<string> fuera, DateTime hoy)
        {
            string yo = ReglaPuntosAsesor.UsuarioLibro(usuario);
            // Por persona (sin dominio): la misma persona desde dos sitios suma una vez
            List<FilaPuntosUsuarioAsesor> porPersona = (filas ?? Enumerable.Empty<FilaPuntosUsuarioAsesor>())
                .Where(f => f != null && ReglaPuntosAsesor.UsuarioLibro(f.Usuario).Length > 0)
                .GroupBy(f => ReglaPuntosAsesor.UsuarioLibro(f.Usuario), StringComparer.OrdinalIgnoreCase)
                .Select(g => new FilaPuntosUsuarioAsesor
                {
                    Usuario = g.Key,
                    Puntos = g.Sum(f => f.Puntos),
                    PuntosSemana = g.Sum(f => f.PuntosSemana),
                    Hoy = g.Sum(f => f.Hoy),
                    Aportadas = g.Sum(f => f.Aportadas)
                })
                .ToList();
            bool Cuenta(string u) => fuera == null || !fuera.Contains(u);
            List<FilaMarcadorAsesorDTO> semana = Clasificar(porPersona.Where(f => Cuenta(f.Usuario)).Select(f => new KeyValuePair<string, int>(f.Usuario, f.PuntosSemana)), yo);
            List<FilaMarcadorAsesorDTO> total = Clasificar(porPersona.Where(f => Cuenta(f.Usuario)).Select(f => new KeyValuePair<string, int>(f.Usuario, f.Puntos)), yo);
            FilaPuntosUsuarioAsesor mia = porPersona.FirstOrDefault(f => string.Equals(f.Usuario, yo, StringComparison.OrdinalIgnoreCase)) ?? new FilaPuntosUsuarioAsesor { Usuario = yo };
            return new MarcadorAsesorDTO
            {
                Yo = new YoMarcadorAsesorDTO
                {
                    Usuario = yo,
                    Nombre = yo,
                    Puntos = mia.Puntos,
                    PuntosSemana = mia.PuntosSemana,
                    Hoy = mia.Hoy,
                    PreguntasAportadas = mia.Aportadas,
                    Puesto = total.FirstOrDefault(f => f.EsYo)?.Puesto,
                    PuestoSemana = semana.FirstOrDefault(f => f.EsYo)?.Puesto
                },
                Semana = semana.Take(MAXIMO_FILAS).ToList(),
                Total = total.Take(MAXIMO_FILAS).ToList(),
                Conceptos = ReglaPuntosAsesor.CONCEPTOS.Select(c => new ConceptoPuntosAsesorDTO { Concepto = c.Concepto, Texto = c.Texto, Puntos = c.Puntos }).ToList(),
                DesdeSemana = Lunes(hoy)
            };
        }
    }
}
