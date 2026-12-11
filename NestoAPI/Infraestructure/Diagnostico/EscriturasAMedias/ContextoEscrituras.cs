using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Transactions;

namespace NestoAPI.Infraestructure.Diagnostico.EscriturasAMedias
{
    /// <summary>
    /// Incidencia 1629: lo que NO cuenta como «escritura a medias» aunque la petición falle, porque se escribe a propósito pase lo que pase
    /// (rastro, contadores, registros en sombra, mediciones, limitadores de avisos) o no escribe datos (bloqueos de aplicación, contexto de
    /// sesión, procedimientos de solo lectura). LA lista, en un solo sitio: para ampliarla, añadir el nombre (tabla o procedimiento, sin
    /// esquema; da igual mayúsculas o minúsculas).
    /// </summary>
    public static class ExclusionesEscrituraAMedias
    {
        public static readonly IReadOnlyCollection<string> Nombres = new[]
        {
            // Rastro y contadores
            "Modificaciones", "ELMAH_Error", "PedidosVentaCreadores", "ContadoresGlobales", "Nesto_sync",
            // Señales de calidad y mediciones
            "CalidadEventos", "CalidadLecturasDeMas", "RemesasModeloEntrenamientos", "PlazosProveedoresModeloEntrenamientos",
            // Registros en sombra y de lo enseñado
            "ModoServicioSombra", "PreciosMediosSombra", "SugerenciasProductosSombra", "SugerenciasProductosMostradas",
            "SugerenciasProductosSesiones", "OfertasClienteMostradas", "NestoViejoSombra", "GlobosVistos", "NovedadesVideoReproducciones",
            // Procedimientos que no escriben datos
            "sp_getapplock", "sp_releaseapplock", "sp_set_session_context", "prdFechaEsVálida", "prdProductosAlquilerLista",
            "prdUbicacionesParaInventario",
            // Cálculo puro: lee DíasPagoClientes y devuelve @FechaOut (falso positivo del 10/12/26 en un POST de pedido con 400)
            "prdAjustarDíasPagoCliente"
        };

        private static readonly HashSet<string> conjunto = new HashSet<string>(Nombres, StringComparer.OrdinalIgnoreCase);

        public static bool NoCuenta(string objeto) => objeto != null && conjunto.Contains(objeto);
    }

    /// <summary>Un grupo «tabla o procedimiento + tipo» con sus recuentos.</summary>
    public sealed class GrupoEscrituras
    {
        public string Objeto { get; internal set; }
        public TipoEscritura Tipo { get; internal set; }
        public string Letra { get; internal set; }
        public bool Cuenta { get; internal set; }
        public int Confirmadas { get; internal set; }
        public int Pendientes { get; internal set; }
        public int Descartadas { get; internal set; }
        public int Fallidas { get; internal set; }

        /// <summary>«LinPedidoVta U×3», «EXEC prdAlgo».</summary>
        internal string Nombre => Tipo == TipoEscritura.Exec ? "EXEC " + Objeto : Tipo == TipoEscritura.Ninguna ? "SQL " + Objeto : Objeto + " " + Letra;
    }

    /// <summary>Foto de lo apuntado en una petición o un job, para decidir y para el texto.</summary>
    public sealed class ResumenEscrituras
    {
        public List<GrupoEscrituras> Grupos { get; set; } = new List<GrupoEscrituras>();
        public List<string> MensajesFallo { get; set; } = new List<string>();
        public bool EscrituraParcialEsperada { get; set; }
        public bool Desbordado { get; set; }

        public int ConfirmadasQueCuentan => Grupos.Where(g => g.Cuenta).Sum(g => g.Confirmadas);
        public int Pendientes => Grupos.Sum(g => g.Pendientes);
    }

    /// <summary>
    /// Lo que escribe UNA petición (o un job): cada comando de escritura se apunta como CONFIRMADO al momento si va fuera de transacción;
    /// si va dentro, queda pendiente hasta el Committed de ESA transacción (la de EF por <see cref="DbTransaction"/> y/o la ambiente de
    /// System.Transactions por su identificador local); RolledBack o Disposed sin commit = descartado. Seguro entre hilos; nunca lanza; con
    /// topes de grupos, pendientes y mensajes. Cerrado, ya no apunta nada (lo que llegue de una tarea que siguió viva no cuenta).
    /// </summary>
    public sealed class ContextoEscrituras
    {
        public const int MAXIMO_GRUPOS = 60;
        public const int MAXIMO_PENDIENTES = 2000;
        public const int MAXIMO_MENSAJES_FALLO = 5;
        public const int LONGITUD_MENSAJE_FALLO = 600;

        private sealed class Pendiente
        {
            public GrupoEscrituras Grupo;
            public DbTransaction Transaccion;
            public string Ambiente;
            public bool TransaccionHecha;
            public bool AmbienteHecha;
        }

        private readonly object bloqueo = new object();
        private readonly List<GrupoEscrituras> grupos = new List<GrupoEscrituras>();
        private readonly Dictionary<string, GrupoEscrituras> porClave = new Dictionary<string, GrupoEscrituras>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Pendiente> pendientes = new List<Pendiente>();
        private readonly List<string> mensajesFallo = new List<string>();
        private readonly HashSet<string> ambientesSuscritos = new HashSet<string>(StringComparer.Ordinal);
        private bool desbordado;

        public ContextoEscrituras(string origen = null)
        {
            Origen = origen;
        }

        public string Origen { get; }
        public bool Cerrado { get; private set; }

        /// <summary>Lo pone <see cref="EscrituraParcialEsperadaAttribute"/>: el 4xx de esa acción deja rastro a propósito.</summary>
        public bool EscrituraParcialEsperada { get; set; }

        /// <summary>Un comando de escritura que ha ido bien. <paramref name="transaccion"/> y <paramref name="ambiente"/>: las suyas, si las hay.</summary>
        public void Escritura(ComandoClasificado comando, DbTransaction transaccion, Transaction ambiente)
        {
            try
            {
                if (!comando.EsEscritura)
                {
                    return;
                }
                string idAmbiente = IdAmbiente(ambiente);
                bool suscribir = false;
                lock (bloqueo)
                {
                    if (Cerrado)
                    {
                        return;
                    }
                    GrupoEscrituras grupo = Grupo(comando);
                    if (grupo == null)
                    {
                        return;
                    }
                    if (transaccion == null && idAmbiente == null)
                    {
                        grupo.Confirmadas++;
                        return;
                    }
                    if (pendientes.Count >= MAXIMO_PENDIENTES)
                    {
                        desbordado = true;
                        return;
                    }
                    grupo.Pendientes++;
                    pendientes.Add(new Pendiente
                    {
                        Grupo = grupo,
                        Transaccion = transaccion,
                        Ambiente = idAmbiente,
                        TransaccionHecha = transaccion == null,
                        AmbienteHecha = idAmbiente == null
                    });
                    if (idAmbiente != null && ambientesSuscritos.Add(idAmbiente))
                    {
                        suscribir = true;
                    }
                }
                if (suscribir)
                {
                    // Fuera del lock: si la transacción ya hubiera terminado, el evento salta al momento
                    ambiente.TransactionCompleted += (s, e) => AmbienteTerminada(idAmbiente, EstaConfirmada(e?.Transaction));
                }
            }
            catch
            {
                // El detector nunca molesta a la petición
            }
        }

        /// <summary>Un comando que ha fallado (de escritura o no): su mensaje es el error SQL real.</summary>
        public void Fallo(ComandoClasificado comando, string mensaje)
        {
            try
            {
                lock (bloqueo)
                {
                    if (Cerrado)
                    {
                        return;
                    }
                    GrupoEscrituras grupo = Grupo(comando.EsEscritura ? comando : new ComandoClasificado { Tipo = TipoEscritura.Ninguna, Objeto = "(consulta)" });
                    if (grupo != null)
                    {
                        grupo.Fallidas++;
                    }
                    if (mensajesFallo.Count < MAXIMO_MENSAJES_FALLO && !string.IsNullOrWhiteSpace(mensaje))
                    {
                        string nombre = grupo?.Nombre ?? "SQL";
                        mensajesFallo.Add(nombre + " ✗ — " + Recortar(mensaje.Trim(), LONGITUD_MENSAJE_FALLO));
                    }
                }
            }
            catch
            {
            }
        }

        public void TransaccionConfirmada(DbTransaction transaccion)
        {
            Resolver(p => p.Transaccion != null && ReferenceEquals(p.Transaccion, transaccion), true, esAmbiente: false);
        }

        public void TransaccionDescartada(DbTransaction transaccion)
        {
            Resolver(p => p.Transaccion != null && ReferenceEquals(p.Transaccion, transaccion), false, esAmbiente: false);
        }

        public void AmbienteTerminada(string idAmbiente, bool confirmada)
        {
            Resolver(p => p.Ambiente != null && string.Equals(p.Ambiente, idAmbiente, StringComparison.Ordinal), confirmada, esAmbiente: true);
        }

        /// <summary>Lo que tiene pendiente esa transacción de EF (para no seguirla si no tiene nada).</summary>
        public bool TienePendientes(DbTransaction transaccion)
        {
            lock (bloqueo)
            {
                return pendientes.Any(p => ReferenceEquals(p.Transaccion, transaccion));
            }
        }

        private void Resolver(Func<Pendiente, bool> deEsa, bool confirmada, bool esAmbiente)
        {
            try
            {
                lock (bloqueo)
                {
                    if (Cerrado)
                    {
                        return;
                    }
                    for (int k = pendientes.Count - 1; k >= 0; k--)
                    {
                        Pendiente p = pendientes[k];
                        if (!deEsa(p))
                        {
                            continue;
                        }
                        if (!confirmada)
                        {
                            p.Grupo.Pendientes--;
                            p.Grupo.Descartadas++;
                            pendientes.RemoveAt(k);
                            continue;
                        }
                        if (esAmbiente)
                        {
                            p.AmbienteHecha = true;
                        }
                        else
                        {
                            p.TransaccionHecha = true;
                        }
                        if (p.AmbienteHecha && p.TransaccionHecha)
                        {
                            p.Grupo.Pendientes--;
                            p.Grupo.Confirmadas++;
                            pendientes.RemoveAt(k);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        /// <summary>Deja de apuntar: lo que llegue después no cuenta.</summary>
        public void Cerrar()
        {
            lock (bloqueo)
            {
                Cerrado = true;
            }
        }

        public ResumenEscrituras Resumen()
        {
            lock (bloqueo)
            {
                return new ResumenEscrituras
                {
                    Grupos = grupos.Select(g => new GrupoEscrituras
                    {
                        Objeto = g.Objeto,
                        Tipo = g.Tipo,
                        Letra = g.Letra,
                        Cuenta = g.Cuenta,
                        Confirmadas = g.Confirmadas,
                        Pendientes = g.Pendientes,
                        Descartadas = g.Descartadas,
                        Fallidas = g.Fallidas
                    }).ToList(),
                    MensajesFallo = mensajesFallo.ToList(),
                    EscrituraParcialEsperada = EscrituraParcialEsperada,
                    Desbordado = desbordado
                };
            }
        }

        private GrupoEscrituras Grupo(ComandoClasificado comando)
        {
            string objeto = string.IsNullOrWhiteSpace(comando.Objeto) ? "(sin nombre)" : comando.Objeto;
            string clave = comando.Letra + "|" + objeto;
            if (porClave.TryGetValue(clave, out GrupoEscrituras grupo))
            {
                return grupo;
            }
            if (grupos.Count >= MAXIMO_GRUPOS)
            {
                desbordado = true;
                return null;
            }
            grupo = new GrupoEscrituras
            {
                Objeto = objeto,
                Tipo = comando.Tipo,
                Letra = comando.Letra,
                Cuenta = comando.Tipo != TipoEscritura.Ninguna && !ExclusionesEscrituraAMedias.NoCuenta(objeto)
            };
            porClave[clave] = grupo;
            grupos.Add(grupo);
            return grupo;
        }

        internal static string IdAmbiente(Transaction ambiente)
        {
            if (ambiente == null)
            {
                return null;
            }
            try
            {
                return ambiente.TransactionInformation.LocalIdentifier;
            }
            catch
            {
                return null;
            }
        }

        private static bool EstaConfirmada(Transaction transaccion)
        {
            try
            {
                return transaccion != null && transaccion.TransactionInformation.Status == TransactionStatus.Committed;
            }
            catch
            {
                return false;
            }
        }

        internal static string Recortar(string texto, int maximo)
        {
            if (texto == null)
            {
                return null;
            }
            return texto.Length <= maximo ? texto : texto.Substring(0, maximo) + "…";
        }
    }
}
