using NestoAPI.Infraestructure.PedidosCompra.FacturasMeta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // NestoAPI#934 (épica Nesto#660, Carlos 29/12/26): el PDF de una factura de proveedor, unido a la factura de compra y a su asiento. Dos
    // caminos, los dos DESPUÉS de confirmar la factura y sin deshacerla nunca: (1) al crearla, lo que ya estaba guardado con ese proveedor y
    // número (el buzón de Compras, alguien a mano) queda enlazado solo; (2) el PDF que se tiene delante se une a la factura ya creada.
    // Detalle en docs/claude/compras.md.

    /// <summary>La factura de compra ya creada, con lo que hace falta para enlazar su documento.</summary>
    public class FacturaCompraDocumento
    {
        public string Empresa { get; set; }
        /// <summary>CabFacturaCmp.Número.</summary>
        public string Factura { get; set; }
        public string Proveedor { get; set; }
        public string NumeroDocumentoProv { get; set; }
        public int? Asiento { get; set; }
        /// <summary>El pedido de compra si es uno solo.</summary>
        public int? Pedido { get; set; }
    }

    /// <summary>LA REGLA (pura): a qué documento ya guardado se le pone el enlace en vez de guardar otro.</summary>
    public static class ReglaDocumentoFacturaCompra
    {
        /// <summary>El mismo PDF, vivo, de la misma empresa y sin factura o con la misma. Null = hay que guardar uno nuevo.</summary>
        public static FilaDocumentoProveedor ElMismo(IEnumerable<FilaDocumentoProveedor> conEsaHuella, FacturaCompraDocumento factura)
            => (conEsaHuella ?? Enumerable.Empty<FilaDocumentoProveedor>())
                .Where(f => Igual(f.Empresa, factura.Empresa) && (string.IsNullOrWhiteSpace(f.FacturaCmp) || Igual(f.FacturaCmp, factura.Factura)))
                .OrderBy(f => string.IsNullOrWhiteSpace(f.FacturaCmp) ? 1 : 0).ThenBy(f => f.Id).FirstOrDefault();

        private static bool Igual(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public interface IRepositorioDocumentosFacturaCompra
    {
        EstadoTablaDocumentos Estado();
        /// <summary>Null si no existe.</summary>
        FacturaCompraDocumento LeerFactura(string empresa, string factura);
        List<FilaDocumentoProveedor> ListarPorFactura(string empresa, string factura);
        List<FilaDocumentoProveedor> ListarPorAsiento(string empresa, int asiento);
        /// <summary>
        /// En una transacción y con sp_getapplock por la huella: si el mismo PDF ya está (<see cref="ReglaDocumentoFacturaCompra.ElMismo"/>) le
        /// pone la factura, el asiento y el pedido; si no, lo graba con ellos.
        /// </summary>
        (FilaDocumentoProveedor Fila, bool Creada) CrearOEnlazar(AdjuntoPedidoCompraNuevo documento, FacturaCompraDocumento factura);
    }

    public class ServicioDocumentosFacturaCompra
    {
        private readonly IRepositorioDocumentosFacturaCompra repositorio;
        private readonly IAlmacenDocumentosProveedor almacen;
        private readonly ILectorAmbitosDocumentos ambitos;
        private readonly Func<DateTime> ahora;

        public ServicioDocumentosFacturaCompra(IRepositorioDocumentosFacturaCompra repositorio, IAlmacenDocumentosProveedor almacen,
            ILectorAmbitosDocumentos ambitos, Func<DateTime> ahora = null)
        {
            this.repositorio = repositorio;
            this.almacen = almacen;
            this.ambitos = ambitos;
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>
        /// Une UN PDF a una factura de compra que YA existe. El proveedor, su número, el asiento y el pedido los pone la API de la factura, no
        /// quien llama. Repetirlo no duplica nada. 201 si se guarda; 200 si el PDF ya estaba y solo se enlaza; 503 si no se puede guardar ahora
        /// (la factura no se toca: se puede repetir más tarde).
        /// </summary>
        public async Task<ResultadoDocumentos<AdjuntoPedidoCompraDTO>> Adjuntar(UsuarioDocumentos u, string usuario, string empresa, string factura, FicheroDocumento pdf)
        {
            ParametrosAmbitosDocumentos p = ambitos?.Leer() ?? new ParametrosAmbitosDocumentos();
            string ambito = ReglaAmbitoDocumento.PorDefecto(u, p);
            if (ambito == null)
            {
                return ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(403, ServicioDocumentosProveedor.CODIGO_SIN_PERMISO, "Usted no puede subir documentos de proveedor.");
            }
            ResultadoDocumentos<AdjuntoPedidoCompraDTO> falta = SinTabla<AdjuntoPedidoCompraDTO>();
            if (falta != null)
            {
                return falta;
            }
            FacturaCompraDocumento datos = repositorio.LeerFactura(empresa, factura);
            if (datos == null)
            {
                return ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(404, ServicioDocumentosProveedor.CODIGO_NO_EXISTE,
                    $"No existe la factura de compra {factura} en la empresa {empresa}.");
            }
            bool creada = false;
            DocumentoGuardado guardado = await NucleoGuardarDocumento.Guardar(repositorio.Estado(), almacen, ahora(), new AdjuntoPedidoCompraNuevo
            {
                Empresa = datos.Empresa,
                Pedido = datos.Pedido,
                Nombre = pdf.Nombre,
                TipoContenido = pdf.Tipo,
                Contenido = pdf.Contenido,
                Origen = OrigenesAdjuntoPedidoCompra.MANUAL,
                Usuario = usuario,
                Ambito = ambito,
                Proveedor = datos.Proveedor,
                NumeroDocumentoProv = datos.NumeroDocumentoProv,
                Tipo = TiposDocumentoProveedor.FACTURA,
                FacturaCmp = datos.Factura,
                Asiento = datos.Asiento
            }, documento =>
            {
                (FilaDocumentoProveedor fila, bool nueva) = repositorio.CrearOEnlazar(documento, datos);
                creada = nueva;
                return fila;
            }).ConfigureAwait(false);
            if (!guardado.Correcto)
            {
                return ResultadoDocumentos<AdjuntoPedidoCompraDTO>.Error(503, guardado.Codigo, guardado.Mensaje);
            }
            return new ResultadoDocumentos<AdjuntoPedidoCompraDTO> { Http = creada ? 201 : 200, Datos = Dto(u, p, guardado.Fila) };
        }

        public ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> DeFactura(UsuarioDocumentos u, string empresa, string factura)
            => Listar(u, () => repositorio.ListarPorFactura(empresa, factura));

        public ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> DeAsiento(UsuarioDocumentos u, string empresa, int asiento)
            => Listar(u, () => repositorio.ListarPorAsiento(empresa, asiento));

        private ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>> Listar(UsuarioDocumentos u, Func<List<FilaDocumentoProveedor>> leer)
        {
            ParametrosAmbitosDocumentos p = ambitos?.Leer() ?? new ParametrosAmbitosDocumentos();
            if (ReglaAmbitoDocumento.Visibles(u, p).Count == 0)
            {
                return ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>.Error(403, ServicioDocumentosProveedor.CODIGO_SIN_PERMISO, ServicioDocumentosProveedor.MENSAJE_SIN_AMBITO);
            }
            return SinTabla<List<AdjuntoPedidoCompraDTO>>() ?? new ResultadoDocumentos<List<AdjuntoPedidoCompraDTO>>
            {
                Datos = (leer() ?? new List<FilaDocumentoProveedor>()).Select(f => Dto(u, p, f)).Where(d => ReglaAmbitoDocumento.PuedeVer(u, d.Ambito, p)).ToList()
            };
        }

        /// <summary>Sin las columnas de Scripts/DocumentosProveedor_Blob.sql no hay dónde apuntar la factura ni el asiento: 503.</summary>
        private ResultadoDocumentos<T> SinTabla<T>()
        {
            EstadoTablaDocumentos estado = repositorio.Estado();
            return estado == EstadoTablaDocumentos.SinTabla
                ? ResultadoDocumentos<T>.Error(503, ServicioDocumentosProveedor.CODIGO_SIN_TABLA, PreparadorContenidoDocumento.MENSAJE_SIN_TABLA)
                : EstadosTablaDocumentos.ConColumnasNuevas(estado) ? null
                : ResultadoDocumentos<T>.Error(503, ServicioDocumentosProveedor.CODIGO_SIN_SCRIPT, ServicioDocumentosProveedor.MENSAJE_SIN_SCRIPT);
        }

        private static AdjuntoPedidoCompraDTO Dto(UsuarioDocumentos u, ParametrosAmbitosDocumentos p, FilaDocumentoProveedor f)
        {
            AdjuntoPedidoCompraDTO d = AdjuntoPedidoCompraDTO.De(f);
            d.PuedeQuitar = ReglaAmbitoDocumento.PuedeQuitar(u, d.Ambito, d.Usuario, p);
            return d;
        }
    }

    /// <summary>SQL corto y por índice, SIN MEDIR contra la base real (docs/claude/compras.md).</summary>
    public class RepositorioDocumentosFacturaCompraSql : IRepositorioDocumentosFacturaCompra
    {
        internal const string SQL_FACTURA = @"
SELECT RTRIM(f.Empresa) AS Empresa, RTRIM(f.[Número]) AS Factura, RTRIM(f.[NºProveedor]) AS Proveedor, RTRIM(f.[NºDocumentoProv]) AS NumeroDocumentoProv,
       (SELECT TOP 1 e.Asiento FROM dbo.ExtractoProveedor e WITH (NOLOCK)
        WHERE e.Empresa = f.Empresa AND e.[Número] = f.[NºProveedor] AND e.TipoApunte = '1' AND e.[NºDocumento] = f.[Número]) AS Asiento,
       (SELECT CASE WHEN MIN(l.[Número]) = MAX(l.[Número]) THEN CAST(MIN(l.[Número]) AS int) END FROM dbo.LinPedidoCmp l WITH (NOLOCK)
        WHERE l.Empresa = f.Empresa AND l.[NºProveedor] = f.[NºProveedor] AND l.[NºFactura] = f.[Número]) AS Pedido
FROM dbo.CabFacturaCmp f WITH (NOLOCK)
WHERE f.Empresa = @empresa AND f.[Número] = @factura";

        private const string SQL_LISTAR = "SELECT " + RepositorioAdjuntosPedidosCompraSql.COLUMNAS_NUEVAS + " FROM dbo.PedidosCompraAdjuntos WITH (NOLOCK) WHERE Empresa = @empresa AND Borrado = 0 AND ";
        internal const string SQL_POR_FACTURA = SQL_LISTAR + "FacturaCmp = @factura ORDER BY Fecha, Id";
        internal const string SQL_POR_ASIENTO = SQL_LISTAR + "Asiento = @asiento ORDER BY Fecha, Id";

        internal const string SQL_POR_HUELLA = "SELECT " + RepositorioAdjuntosPedidosCompraSql.COLUMNAS_NUEVAS + " FROM dbo.PedidosCompraAdjuntos WHERE Huella = @huella AND Borrado = 0 ORDER BY Id";

        /// <summary>El PDF lo ha confirmado una persona para ESA factura: manda el proveedor y el número de la factura.</summary>
        internal const string SQL_PONER_ENLACE = @"UPDATE dbo.PedidosCompraAdjuntos
SET FacturaCmp = @factura, Asiento = ISNULL(@asiento, Asiento), Pedido = ISNULL(Pedido, @pedido), Proveedor = @proveedor, NumeroDocumentoProv = ISNULL(@numero, NumeroDocumentoProv)
WHERE Id = @id AND Borrado = 0";

        /// <summary>Al crear la factura: lo ya guardado con ese proveedor y número y sin factura. Los albaranes no: no son la factura.</summary>
        internal const string SQL_ENLAZAR = @"UPDATE dbo.PedidosCompraAdjuntos
SET FacturaCmp = @factura, Asiento = ISNULL(Asiento, @asiento), Pedido = ISNULL(Pedido, @pedido)
WHERE Empresa = @empresa AND Proveedor = @proveedor AND NumeroDocumentoProv = @numero AND FacturaCmp IS NULL AND Borrado = 0 AND ISNULL(Tipo, '') <> '" + TiposDocumentoProveedor.ALBARAN + "'";

        private const int SEGUNDOS_ENLAZAR = 10;
        private readonly Func<NVEntities> crearContexto;

        public RepositorioDocumentosFacturaCompraSql() : this(() => new NVEntities())
        {
        }

        internal RepositorioDocumentosFacturaCompraSql(Func<NVEntities> crearContexto) => this.crearContexto = crearContexto;

        public EstadoTablaDocumentos Estado() => new RepositorioAdjuntosPedidosCompraSql().Estado();

        public FacturaCompraDocumento LeerFactura(string empresa, string factura)
        {
            using (var db = crearContexto())
            {
                return db.Database.SqlQuery<FacturaCompraDocumento>(SQL_FACTURA, Texto("@empresa", SqlDbType.Char, 3, empresa),
                    Texto("@factura", SqlDbType.Char, 10, factura)).FirstOrDefault();
            }
        }

        public List<FilaDocumentoProveedor> ListarPorFactura(string empresa, string factura)
        {
            using (var db = crearContexto())
            {
                return db.Database.SqlQuery<FilaDocumentoProveedor>(SQL_POR_FACTURA, Texto("@empresa", SqlDbType.Char, 3, empresa),
                    Texto("@factura", SqlDbType.VarChar, 10, factura)).ToList();
            }
        }

        public List<FilaDocumentoProveedor> ListarPorAsiento(string empresa, int asiento)
        {
            using (var db = crearContexto())
            {
                return db.Database.SqlQuery<FilaDocumentoProveedor>(SQL_POR_ASIENTO, Texto("@empresa", SqlDbType.Char, 3, empresa), Entero("@asiento", asiento)).ToList();
            }
        }

        public (FilaDocumentoProveedor Fila, bool Creada) CrearOEnlazar(AdjuntoPedidoCompraNuevo documento, FacturaCompraDocumento factura)
        {
            string huella = HuellaAdjunto.Calcular(documento.Contenido);
            using (var db = crearContexto())
            {
                return UnidadDeTrabajo.TodoONada(db, $"Unir el PDF a la factura de compra {factura.Factura}", unidad =>
                {
                    // El mismo recurso que las facturas del correo: el job y una persona con el mismo PDF no lo guardan dos veces
                    int bloqueo = db.Database.SqlQuery<int>(RepositorioFacturasMetaSql.SQL_BLOQUEO,
                        new SqlParameter("@recurso", SqlDbType.NVarChar, 255) { Value = "DocumentoProveedor:" + huella }).Single();
                    if (bloqueo < 0)
                    {
                        throw new TimeoutException("Otra persona está guardando el mismo documento.");
                    }
                    FilaDocumentoProveedor ya = ReglaDocumentoFacturaCompra.ElMismo(
                        db.Database.SqlQuery<FilaDocumentoProveedor>(SQL_POR_HUELLA, Texto("@huella", SqlDbType.Char, 64, huella)).ToList(), factura);
                    if (ya == null)
                    {
                        return (RepositorioAdjuntosPedidosCompraSql.Insertar(db, documento), true);
                    }
                    _ = db.Database.ExecuteSqlCommand(SQL_PONER_ENLACE, Enlace(factura).Concat(new object[] { Entero("@id", ya.Id) }).ToArray());
                    FilaDocumentoProveedor despues = db.Database.SqlQuery<FilaDocumentoProveedor>(SQL_POR_HUELLA, Texto("@huella", SqlDbType.Char, 64, huella)).Single(f => f.Id == ya.Id);
                    RepositorioAdjuntosPedidosCompraSql.ApuntarModificacion(db, RepositorioAdjuntosPedidosCompraSql.TABLA_MODIFICACIONES,
                        Descripcion(ya), Descripcion(despues), documento.Usuario);
                    return (despues, false);
                });
            }
        }

        private static string Descripcion(FilaDocumentoProveedor f) => $"Documento {f.Id} «{f.Nombre}»: proveedor {f.Proveedor}, documento {f.NumeroDocumentoProv}, " +
            $"pedido {f.Pedido}, factura de compra {f.FacturaCmp}, asiento {f.Asiento}";

        /// <summary>
        /// Al crear una factura de compra, DESPUÉS de confirmarla: enlaza lo ya guardado con ese proveedor y número. NUNCA lanza ni deshace la
        /// factura: si falla, a ELMAH y se puede volver a unir desde la factura.
        /// </summary>
        public static void EnlazarTrasFacturar(NVEntities db, FacturaCompraDocumento factura)
        {
            if (db == null || string.IsNullOrWhiteSpace(factura?.Proveedor) || string.IsNullOrWhiteSpace(factura.NumeroDocumentoProv) || string.IsNullOrWhiteSpace(factura.Factura))
            {
                return;
            }
            int? espera = db.Database.CommandTimeout;
            try
            {
                if (!EstadosTablaDocumentos.ConColumnasNuevas(RepositorioAdjuntosPedidosCompraSql.Estado(db)))
                {
                    return;
                }
                db.Database.CommandTimeout = SEGUNDOS_ENLAZAR;
                _ = db.Database.ExecuteSqlCommand(SQL_ENLAZAR, Enlace(factura));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Documentos de proveedor] La factura de compra {factura.Factura} está creada, pero sus documentos no se han enlazado: {ex.Message}", ex));
            }
            finally
            {
                db.Database.CommandTimeout = espera;
            }
        }

        private static object[] Enlace(FacturaCompraDocumento f) => new object[]
        {
            Texto("@empresa", SqlDbType.Char, 3, f.Empresa), Texto("@proveedor", SqlDbType.VarChar, 10, f.Proveedor),
            Texto("@numero", SqlDbType.NVarChar, 50, f.NumeroDocumentoProv), Texto("@factura", SqlDbType.VarChar, 10, f.Factura),
            Entero("@asiento", f.Asiento), Entero("@pedido", f.Pedido)
        };

        private static SqlParameter Texto(string nombre, SqlDbType tipo, int largo, string valor)
            => new SqlParameter(nombre, tipo, largo) { Value = string.IsNullOrWhiteSpace(valor) ? (object)DBNull.Value : valor.Trim() };

        private static SqlParameter Entero(string nombre, int? valor) => new SqlParameter(nombre, SqlDbType.Int) { Value = (object)valor ?? DBNull.Value };

        /// <summary>De la respuesta del procedimiento (0 = no se sabe).</summary>
        internal static FacturaCompraDocumento De(string empresa, string proveedor, string numero, int factura, int asiento, int pedido) => new FacturaCompraDocumento
        {
            Empresa = empresa,
            Proveedor = proveedor,
            NumeroDocumentoProv = numero,
            Factura = factura > 0 ? factura.ToString(CultureInfo.InvariantCulture) : null,
            Asiento = asiento > 0 ? asiento : (int?)null,
            Pedido = pedido > 0 ? pedido : (int?)null
        };
    }
}
