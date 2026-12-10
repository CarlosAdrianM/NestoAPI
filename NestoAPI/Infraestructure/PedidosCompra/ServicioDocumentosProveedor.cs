using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    /// <summary>Lo que Nesto necesita para saber si enseñar los adjuntos y qué ofrecer al subir.</summary>
    public class PermisosDocumentosProveedorDTO
    {
        /// <summary>Ve algún ámbito: si no, Nesto no enseña la sección.</summary>
        public bool PuedeVer { get; set; }
        /// <summary>Los ámbitos que ve (y en los que puede subir), en orden.</summary>
        public List<string> Ambitos { get; set; } = new List<string>();
        /// <summary>El que se usa si no elige (null si no puede subir).</summary>
        public string AmbitoPorDefecto { get; set; }
        public bool PuedeSubir { get; set; }
        /// <summary>Puede quitar alguno (el de cada documento lo dice su PuedeQuitar).</summary>
        public bool PuedeQuitar { get; set; }
        /// <summary>SinTabla, Original, ConBlob o SinContenido (diagnóstico).</summary>
        public string Estado { get; set; }
    }

    /// <summary>Resultado de una operación: el código HTTP, el error (si lo hay) y los datos.</summary>
    public class ResultadoDocumentos<T>
    {
        public int Http { get; set; } = 200;
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public T Datos { get; set; }

        public static ResultadoDocumentos<T> Error(int http, string codigo, string mensaje) =>
            new ResultadoDocumentos<T> { Http = http, Codigo = codigo, Mensaje = mensaje };
    }

    /// <summary>Un fichero ya validado (tipo y tamaño) para subir.</summary>
    public class FicheroDocumento
    {
        public string Nombre { get; set; }
        public string Tipo { get; set; }
        public byte[] Contenido { get; set; }
    }

    /// <summary>La descarga: el fichero y sus datos.</summary>
    public class DescargaDocumento
    {
        public string Nombre { get; set; }
        public string TipoContenido { get; set; }
        public byte[] Contenido { get; set; }
    }

    public class DocumentoMigradoDTO
    {
        public int Id { get; set; }
        public string Ruta { get; set; }
        public int Bytes { get; set; }
    }

    public class MigracionDocumentosProveedorDTO
    {
        public bool Aplicar { get; set; }
        public string Estado { get; set; }
        public bool AlmacenConfigurado { get; set; }
        public string Contenedor { get; set; }
        public bool? ContenedorExiste { get; set; }
        public ResumenDocumentosPendientes PendientesAntes { get; set; }
        public ResumenDocumentosPendientes PendientesDespues { get; set; }
        public List<DocumentoMigradoDTO> Migrados { get; set; } = new List<DocumentoMigradoDTO>();
        public List<string> Errores { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// Documentos de proveedor (Carlos 10/12/26): permisos por ámbito, dónde va el contenido (columna o blob), borrado lógico y la migración
    /// de la columna al blob. Todo lo que el controlador hace pasa por aquí.
    /// </summary>
    public class ServicioDocumentosProveedor
    {
        public const string CODIGO_SIN_TABLA = PreparadorContenidoDocumento.CODIGO_SIN_TABLA;
        public const string CODIGO_SIN_SCRIPT = "SIN_SCRIPT";
        public const string CODIGO_SIN_BLOB = PreparadorContenidoDocumento.CODIGO_SIN_BLOB;
        public const string CODIGO_SIN_PERMISO = "SIN_PERMISO";
        public const string CODIGO_NO_EXISTE = "NO_EXISTE";
        public const string CODIGO_DATOS = "DATOS_NO_VALIDOS";

        public const string SCRIPT_A = "Scripts/DocumentosProveedor_Blob.sql";
        public const string MENSAJE_SIN_SCRIPT = "Falta lanzar " + SCRIPT_A + ".";
        public const string MENSAJE_SIN_AMBITO = "Usted no puede ver los documentos de proveedor.";
        public const int MIGRAR_POR_DEFECTO = 25;
        public const int MIGRAR_MAXIMO = 200;

        private readonly IRepositorioAdjuntosPedidosCompra repositorio;
        private readonly IAlmacenDocumentosProveedor almacen;
        private readonly ILectorAmbitosDocumentos ambitos;
        private readonly Func<DateTime> ahora;

        public ServicioDocumentosProveedor(IRepositorioAdjuntosPedidosCompra repositorio, IAlmacenDocumentosProveedor almacen,
            ILectorAmbitosDocumentos ambitos, Func<DateTime> ahora = null)
        {
            this.repositorio = repositorio;
            this.almacen = almacen;
            this.ambitos = ambitos;
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        private ParametrosAmbitosDocumentos Parametros() => ambitos?.Leer() ?? new ParametrosAmbitosDocumentos();

        // ------------------------------------------------------------------ permisos

        public PermisosDocumentosProveedorDTO Permisos(UsuarioDocumentos u)
        {
            ParametrosAmbitosDocumentos p = Parametros();
            List<string> visibles = ReglaAmbitoDocumento.Visibles(u, p);
            EstadoTablaDocumentos estado = repositorio.Estado();
            return new PermisosDocumentosProveedorDTO
            {
                PuedeVer = visibles.Count > 0,
                Ambitos = visibles,
                AmbitoPorDefecto = ReglaAmbitoDocumento.PorDefecto(u, p),
                PuedeSubir = visibles.Count > 0 && estado != EstadoTablaDocumentos.SinTabla,
                PuedeQuitar = visibles.Count > 0 && ReglaAmbitoDocumento.PuedeQuitarAlguno(u, p),
                Estado = estado.ToString()
            };
        }

        // ------------------------------------------------------------------ listados

        /// <summary>Los de un pedido que el usuario puede ver; nada dice de los demás. 403 solo si no ve ningún ámbito.</summary>
        public ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> Listar(UsuarioDocumentos u, string empresa, int pedido)
        {
            ParametrosAmbitosDocumentos p = Parametros();
            if (ReglaAmbitoDocumento.Visibles(u, p).Count == 0)
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(403, CODIGO_SIN_PERMISO, MENSAJE_SIN_AMBITO);
            }
            if (repositorio.Estado() == EstadoTablaDocumentos.SinTabla)
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(503, CODIGO_SIN_TABLA, PreparadorContenidoDocumento.MENSAJE_SIN_TABLA);
            }
            return new ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> { Datos = Filtrar(u, p, repositorio.Listar(empresa, pedido)) };
        }

        /// <summary>Por la clave de anclaje (empresa + proveedor y, si viene, el número entero del documento). Solo con el script A.</summary>
        public ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> Buscar(UsuarioDocumentos u, string empresa, string proveedor, string numero)
        {
            ParametrosAmbitosDocumentos p = Parametros();
            if (ReglaAmbitoDocumento.Visibles(u, p).Count == 0)
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(403, CODIGO_SIN_PERMISO, MENSAJE_SIN_AMBITO);
            }
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(proveedor))
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(400, CODIGO_DATOS, "Indique la empresa y el proveedor.");
            }
            EstadoTablaDocumentos estado = repositorio.Estado();
            if (estado == EstadoTablaDocumentos.SinTabla)
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(503, CODIGO_SIN_TABLA, PreparadorContenidoDocumento.MENSAJE_SIN_TABLA);
            }
            if (!EstadosTablaDocumentos.ConColumnasNuevas(estado))
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(503, CODIGO_SIN_SCRIPT,
                    MENSAJE_SIN_SCRIPT + " Sin él los documentos no tienen el proveedor y no se pueden buscar así.");
            }
            return new ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>
            {
                Datos = Filtrar(u, p, repositorio.BuscarPorDocumento(empresa.Trim(), proveedor.Trim(), string.IsNullOrWhiteSpace(numero) ? null : numero.Trim()))
            };
        }

        private static List<AdjuntoPedidoCompraDTO> Filtrar(UsuarioDocumentos u, ParametrosAmbitosDocumentos p, IEnumerable<FilaDocumentoProveedor> filas) =>
            (filas ?? Enumerable.Empty<FilaDocumentoProveedor>())
                .Select(AdjuntoPedidoCompraDTO.De)
                .Where(d => d != null && ReglaAmbitoDocumento.PuedeVer(u, d.Ambito, p))
                .Select(d =>
                {
                    d.PuedeQuitar = ReglaAmbitoDocumento.PuedeQuitar(u, d.Ambito, d.Usuario, p);
                    return d;
                })
                .ToList();

        // ------------------------------------------------------------------ descarga

        /// <summary>
        /// El fichero, si existe, es de esa empresa (y de ese pedido o ese proveedor, si se dicen) y el usuario ve su ámbito. Si no lo ve, 404
        /// (como si no existiera). Lo del blob lo baja la API: nunca se da un enlace hacia fuera.
        /// </summary>
        public async Task<ResultadoDocumentos<DescargaDocumento>> Descargar(UsuarioDocumentos u, string empresa, int? pedido, string proveedor, int id)
        {
            ParametrosAmbitosDocumentos p = Parametros();
            if (ReglaAmbitoDocumento.Visibles(u, p).Count == 0)
            {
                return ResultadoDocumentos<DescargaDocumento>.Error(403, CODIGO_SIN_PERMISO, MENSAJE_SIN_AMBITO);
            }
            if (repositorio.Estado() == EstadoTablaDocumentos.SinTabla)
            {
                return ResultadoDocumentos<DescargaDocumento>.Error(503, CODIGO_SIN_TABLA, PreparadorContenidoDocumento.MENSAJE_SIN_TABLA);
            }
            AdjuntoPedidoCompraContenido fila = repositorio.Leer(id);
            if (!EsDe(fila, empresa, pedido, proveedor) || !ReglaAmbitoDocumento.PuedeVer(u, AmbitoDe(fila), p))
            {
                return ResultadoDocumentos<DescargaDocumento>.Error(404, CODIGO_NO_EXISTE, "No existe ese documento.");
            }
            byte[] contenido = fila.Contenido;
            if (contenido == null)
            {
                if (string.IsNullOrWhiteSpace(fila.RutaBlob))
                {
                    return ResultadoDocumentos<DescargaDocumento>.Error(404, CODIGO_NO_EXISTE, "El documento no tiene contenido.");
                }
                if (almacen == null || !almacen.Configurado)
                {
                    return ResultadoDocumentos<DescargaDocumento>.Error(503, CODIGO_SIN_BLOB, PreparadorContenidoDocumento.MensajeSinBlob(almacen));
                }
                if (!string.IsNullOrWhiteSpace(fila.Contenedor) && !string.Equals(fila.Contenedor.Trim(), almacen.Contenedor, StringComparison.OrdinalIgnoreCase))
                {
                    return ResultadoDocumentos<DescargaDocumento>.Error(500, CODIGO_SIN_BLOB,
                        $"El documento {fila.Id} está en el contenedor «{fila.Contenedor.Trim()}», que esta API no sabe leer.");
                }
                contenido = await almacen.Descargar(fila.RutaBlob.Trim()).ConfigureAwait(false);
                if (contenido == null)
                {
                    return ResultadoDocumentos<DescargaDocumento>.Error(404, CODIGO_NO_EXISTE,
                        $"El documento {fila.Id} no está en el almacenamiento ({fila.RutaBlob.Trim()}). Avise a Informática.");
                }
            }
            return new ResultadoDocumentos<DescargaDocumento>
            {
                Datos = new DescargaDocumento
                {
                    Nombre = string.IsNullOrWhiteSpace(fila.Nombre) ? "documento" : fila.Nombre.Trim(),
                    TipoContenido = string.IsNullOrWhiteSpace(fila.TipoContenido) ? "application/octet-stream" : fila.TipoContenido.Trim(),
                    Contenido = contenido
                }
            };
        }

        private static string AmbitoDe(FilaDocumentoProveedor f) =>
            string.IsNullOrWhiteSpace(f?.Ambito) ? AmbitosDocumento.DE_LAS_FILAS_SIN_AMBITO : f.Ambito.Trim();

        private static bool EsDe(FilaDocumentoProveedor f, string empresa, int? pedido, string proveedor) =>
            f != null
            && string.Equals(f.Empresa?.Trim(), empresa?.Trim(), StringComparison.OrdinalIgnoreCase)
            && (!pedido.HasValue || f.Pedido == pedido)
            && (string.IsNullOrWhiteSpace(proveedor) || string.Equals(f.Proveedor?.Trim(), proveedor.Trim(), StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------------------------ subir

        /// <summary>
        /// Sube los ficheros (ya validados) a un pedido. Ámbito: el pedido (normalizado) o el de su grupo; solo uno que vea. Con el script A, el
        /// contenido va al blob ANTES de grabar la fila; antes del script A, a la columna, como siempre (y solo en «Administracion», el único
        /// ámbito que esas filas pueden tener).
        /// </summary>
        public async Task<ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>> Subir(UsuarioDocumentos u, string usuarioAuditoria, string empresa, int pedido,
            IReadOnlyList<FicheroDocumento> ficheros, string ambito, string numeroDocumento, string tipo)
        {
            ParametrosAmbitosDocumentos p = Parametros();
            string elegido = string.IsNullOrWhiteSpace(ambito) ? ReglaAmbitoDocumento.PorDefecto(u, p) : AmbitosDocumento.Normalizar(ambito, p.Ambitos());
            if (elegido == null)
            {
                return string.IsNullOrWhiteSpace(ambito)
                    ? ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(403, CODIGO_SIN_PERMISO, "Usted no puede subir documentos de proveedor.")
                    : ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(400, CODIGO_DATOS, $"El ámbito no es válido (como mucho {AmbitosDocumento.LONGITUD_MAXIMA} caracteres).");
            }
            if (!ReglaAmbitoDocumento.PuedeVer(u, elegido, p))
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(403, CODIGO_SIN_PERMISO,
                    $"Usted no puede guardar documentos en el ámbito «{elegido}»: elija uno de los que puede ver.");
            }
            if (numeroDocumento != null && numeroDocumento.Trim().Length > 50)
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(400, CODIGO_DATOS, "El número del documento del proveedor tiene como mucho 50 caracteres.");
            }
            EstadoTablaDocumentos estado = repositorio.Estado();
            if (estado == EstadoTablaDocumentos.SinTabla)
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(503, CODIGO_SIN_TABLA, PreparadorContenidoDocumento.MENSAJE_SIN_TABLA);
            }
            if (estado == EstadoTablaDocumentos.Original && !AmbitosDocumento.Iguales(elegido, AmbitosDocumento.DE_LAS_FILAS_SIN_AMBITO))
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(503, CODIGO_SIN_SCRIPT,
                    $"{MENSAJE_SIN_SCRIPT} Hasta entonces solo se pueden guardar documentos del ámbito «{AmbitosDocumento.DE_LAS_FILAS_SIN_AMBITO}».");
            }
            if (!repositorio.ExistePedido(empresa, pedido))
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(404, CODIGO_NO_EXISTE, $"No existe el pedido de compra {pedido}.");
            }
            ContenidoDocumentoPreparado comprobado = await PreparadorContenidoDocumento.Comprobar(estado, almacen).ConfigureAwait(false);
            if (!comprobado.Correcto)
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(503, comprobado.Codigo, comprobado.Mensaje);
            }
            string tipoDocumento = TiposDocumentoProveedor.Normalizar(tipo);
            DateTime momento = ahora();
            var creados = new List<AdjuntoPedidoCompraDTO>();
            foreach (FicheroDocumento f in ficheros ?? new List<FicheroDocumento>())
            {
                ContenidoDocumentoPreparado preparado = await PreparadorContenidoDocumento.Preparar(estado, almacen, empresa, momento, f.Contenido, f.Tipo, f.Nombre)
                    .ConfigureAwait(false);
                if (!preparado.Correcto)
                {
                    return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(503, preparado.Codigo, preparado.Mensaje);
                }
                FilaDocumentoProveedor fila = repositorio.Crear(new AdjuntoPedidoCompraNuevo
                {
                    Empresa = empresa,
                    Pedido = pedido,
                    Nombre = f.Nombre,
                    TipoContenido = f.Tipo,
                    Contenido = f.Contenido,
                    Origen = OrigenesAdjuntoPedidoCompra.MANUAL,
                    Usuario = usuarioAuditoria,
                    Ambito = elegido,
                    NumeroDocumentoProv = string.IsNullOrWhiteSpace(numeroDocumento) ? null : numeroDocumento.Trim(),
                    Tipo = tipoDocumento,
                    Contenedor = preparado.EnColumna ? null : preparado.Contenedor,
                    RutaBlob = preparado.EnColumna ? null : preparado.RutaBlob
                });
                AdjuntoPedidoCompraDTO dto = AdjuntoPedidoCompraDTO.De(fila);
                if (dto != null)
                {
                    dto.PuedeQuitar = ReglaAmbitoDocumento.PuedeQuitar(u, dto.Ambito, dto.Usuario, p);
                    creados.Add(dto);
                }
            }
            return new ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> { Http = 201, Datos = creados };
        }

        // ------------------------------------------------------------------ quitar (borrado lógico)

        public ResultadoDocumentos<AdjuntoPedidoCompraDTO> Quitar(UsuarioDocumentos u, string usuarioAuditoria, string empresa, int? pedido, int id, string motivo)
        {
            ParametrosAmbitosDocumentos p = Parametros();
            if (!ReglaAmbitoDocumento.PuedeQuitarAlguno(u, p) || ReglaAmbitoDocumento.Visibles(u, p).Count == 0)
            {
                return ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(403, CODIGO_SIN_PERMISO,
                    "Los documentos de proveedor los quitan Administración, Dirección, Informática y Compras (los del ámbito Compras).");
            }
            if (string.IsNullOrWhiteSpace(motivo))
            {
                return ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(400, CODIGO_DATOS, "Escriba el motivo para quitar el documento (se conserva y queda el rastro).");
            }
            EstadoTablaDocumentos estado = repositorio.Estado();
            if (estado == EstadoTablaDocumentos.SinTabla)
            {
                return ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(503, CODIGO_SIN_TABLA, PreparadorContenidoDocumento.MENSAJE_SIN_TABLA);
            }
            if (!EstadosTablaDocumentos.ConColumnasNuevas(estado))
            {
                return ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(503, CODIGO_SIN_SCRIPT,
                    MENSAJE_SIN_SCRIPT + " Los documentos de proveedor no se borran nunca: hasta entonces no se pueden quitar.");
            }
            AdjuntoPedidoCompraContenido fila = repositorio.Leer(id);
            if (!EsDe(fila, empresa, pedido, null) || !ReglaAmbitoDocumento.PuedeVer(u, AmbitoDe(fila), p))
            {
                return ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(404, CODIGO_NO_EXISTE, "No existe ese documento.");
            }
            if (!ReglaAmbitoDocumento.PuedeQuitar(u, AmbitoDe(fila), fila.Usuario, p))
            {
                return ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(403, CODIGO_SIN_PERMISO, "Usted puede quitar los documentos del ámbito Compras y, de los demás, solo los que subió.");
            }
            FilaDocumentoProveedor quitado = repositorio.Quitar(id, usuarioAuditoria, motivo.Trim());
            return quitado == null
                ? ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(404, CODIGO_NO_EXISTE, "No existe ese documento (o ya estaba quitado).")
                : new ResultadoDocumentos<AdjuntoPedidoCompraDTO> { Http = 204, Datos = AdjuntoPedidoCompraDTO.De(quitado) };
        }

        // ------------------------------------------------------------------ migración de la columna al blob

        public static int PorPasada(int? maximo) =>
            !maximo.HasValue || maximo.Value <= 0 ? MIGRAR_POR_DEFECTO : Math.Min(maximo.Value, MIGRAR_MAXIMO);

        /// <summary>
        /// Pasa el contenido de la columna al blob, de uno en uno: sube a su ruta por contenido, lo vuelve a bajar, lo compara byte a byte y
        /// solo entonces (UPDLOCK/HOLDLOCK) fija la ruta y vacía la columna. Idempotente. Sin aplicar, solo mira.
        /// </summary>
        public async Task<MigracionDocumentosProveedorDTO> Migrar(bool aplicar, int? maximo)
        {
            EstadoTablaDocumentos estado = repositorio.Estado();
            var r = new MigracionDocumentosProveedorDTO
            {
                Aplicar = aplicar,
                Estado = estado.ToString(),
                AlmacenConfigurado = almacen != null && almacen.Configurado,
                Contenedor = almacen?.Contenedor ?? AlmacenDocumentosProveedorAzure.CONTENEDOR
            };
            if (estado == EstadoTablaDocumentos.SinTabla)
            {
                r.Mensaje = PreparadorContenidoDocumento.MENSAJE_SIN_TABLA;
                return r;
            }
            if (estado == EstadoTablaDocumentos.Original)
            {
                r.Mensaje = MENSAJE_SIN_SCRIPT;
                return r;
            }
            if (estado == EstadoTablaDocumentos.SinContenido)
            {
                r.PendientesAntes = new ResumenDocumentosPendientes();
                r.Mensaje = "La tabla ya no tiene la columna Contenido: no queda nada que migrar.";
                return r;
            }
            r.PendientesAntes = repositorio.ContarPendientes();
            if (r.AlmacenConfigurado)
            {
                try
                {
                    r.ContenedorExiste = await almacen.ExisteContenedor().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    r.Errores.Add(ex.Message);
                }
            }
            if (!r.AlmacenConfigurado || r.ContenedorExiste != true)
            {
                r.Mensaje = PreparadorContenidoDocumento.MensajeSinBlob(almacen) + (r.ContenedorExiste == null && r.AlmacenConfigurado ? " (o no se ha podido comprobar)" : string.Empty);
                return r;
            }
            if (!aplicar)
            {
                r.Mensaje = $"Modo mirar: no se ha tocado nada. Quedan {r.PendientesAntes?.Documentos ?? 0} documentos en la columna. Repita con aplicar=true para migrar.";
                return r;
            }
            foreach (AdjuntoPedidoCompraContenido doc in repositorio.LeerPendientes(PorPasada(maximo)) ?? new List<AdjuntoPedidoCompraContenido>())
            {
                string referencia = $"Documento {doc.Id}";
                try
                {
                    if (doc.Contenido == null)
                    {
                        continue;
                    }
                    string huella = HuellaAdjunto.Calcular(doc.Contenido);
                    if (!string.Equals(huella, doc.Huella?.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        r.Errores.Add($"{referencia}: la huella guardada no coincide con su contenido; no se migra.");
                        continue;
                    }
                    string ruta = ReglaRutaDocumento.Ruta(doc.Empresa, doc.Fecha, huella, doc.TipoContenido, doc.Nombre);
                    await almacen.Subir(ruta, doc.Contenido, string.IsNullOrWhiteSpace(doc.TipoContenido) ? "application/octet-stream" : doc.TipoContenido.Trim())
                        .ConfigureAwait(false);
                    // Primero el blob, comprobado byte a byte; solo entonces se vacía la columna
                    byte[] comprobacion = await almacen.Descargar(ruta).ConfigureAwait(false);
                    if (comprobacion == null || !comprobacion.SequenceEqual(doc.Contenido))
                    {
                        r.Errores.Add($"{referencia}: lo leído del blob no coincide con lo subido; no se vacía la columna.");
                        continue;
                    }
                    if (repositorio.RegistrarMigrado(doc.Id, huella, almacen.Contenedor, ruta))
                    {
                        r.Migrados.Add(new DocumentoMigradoDTO { Id = doc.Id, Ruta = ruta, Bytes = doc.Contenido.Length });
                    }
                }
                catch (Exception ex)
                {
                    r.Errores.Add($"{referencia}: {ex.Message}");
                }
            }
            r.PendientesDespues = repositorio.ContarPendientes();
            r.Mensaje = $"Migrados {r.Migrados.Count}; quedan {r.PendientesDespues?.Documentos ?? 0}." +
                (r.PendientesDespues?.Documentos == 0 ? " Ya se puede lanzar Scripts/DocumentosProveedor_QuitarContenido.sql." : string.Empty);
            return r;
        }
    }
}
