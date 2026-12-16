using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta.Retencion
{
    /// <summary>
    /// Retención por NIF incorrecto (16/12/26): el estado del NIF del CLIENTE PRINCIPAL (el que se declara en la factura), con LA regla
    /// de <see cref="ServicioValidacionNif.EstadoDe"/>. Sin llamar a la AEAT salvo que se pida (<c>validarSiHaceFalta</c>).
    /// </summary>
    public interface ILectorEstadoNifClientes
    {
        /// <summary>El estado de un cliente. Con <paramref name="validarSiHaceFalta"/>, si está sin validar se pregunta a la AEAT.</summary>
        Task<ResultadoValidacionNif> Leer(string cliente, bool validarSiHaceFalta = false);

        /// <summary>Lo mismo sin async, solo de lo cacheado (para los caminos síncronos: cobro de la señal en Cajas).</summary>
        ResultadoValidacionNif LeerSincrono(string cliente);

        /// <summary>De esos clientes, los que tienen el NIF INCORRECTO, con su estado. UNA consulta (por tandas de 500). Sin AEAT.</summary>
        Dictionary<string, ResultadoValidacionNif> LeerIncorrectos(IEnumerable<string> clientes);
    }

    /// <summary>Una fila: la ficha principal y lo último que se validó de ella (LEFT JOIN: sin fila de ValidacionesNif, todo null).</summary>
    public class FilaEstadoNifCliente
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nif { get; set; }
        public string Nombre { get; set; }
        public string Pais { get; set; }
        public string NifValidado { get; set; }
        public string NombreValidado { get; set; }
        public string EstadoValidado { get; set; }
        public string ResultadoAeat { get; set; }
        public string TipoIdentificacion { get; set; }
        public string PaisValidado { get; set; }

        /// <summary>El estado con LA regla.</summary>
        public ResultadoValidacionNif Estado()
        {
            ValidacionNifRegistro registro = string.IsNullOrWhiteSpace(EstadoValidado) ? null : new ValidacionNifRegistro
            {
                Cliente = Cliente,
                Contacto = Contacto,
                Nif = NifValidado,
                Nombre = NombreValidado,
                Estado = EstadoValidado?.Trim(),
                ResultadoAeat = ResultadoAeat,
                TipoIdentificacion = TipoIdentificacion,
                Pais = PaisValidado
            };
            return ServicioValidacionNif.EstadoDe(Cliente, Nif, Nombre, Pais, registro);
        }
    }

    public class LectorEstadoNifClientes : ILectorEstadoNifClientes
    {
        internal const int TANDA = 500;

        internal const string SQL_BASE = @"SELECT RTRIM(c.[Nº Cliente]) AS Cliente, RTRIM(c.Contacto) AS Contacto, RTRIM(c.[CIF/NIF]) AS Nif,
       RTRIM(c.Nombre) AS Nombre, RTRIM(c.Pais) AS Pais, RTRIM(v.Nif) AS NifValidado, RTRIM(v.Nombre) AS NombreValidado,
       RTRIM(v.Estado) AS EstadoValidado, v.ResultadoAeat, RTRIM(v.TipoIdentificacion) AS TipoIdentificacion, RTRIM(v.Pais) AS PaisValidado
FROM dbo.Clientes c WITH (NOLOCK)
LEFT JOIN dbo.ValidacionesNif v WITH (NOLOCK) ON v.Empresa = c.Empresa AND v.Cliente = c.[Nº Cliente] AND v.Contacto = c.Contacto
WHERE c.Empresa = @empresa AND c.ClientePrincipal = 1 AND c.[Nº Cliente] IN ({0})";

        /// <summary>Solo las fichas con un INCORRECTO guardado: lo demás nunca puede salir Incorrecto (LA regla decide el resto).</summary>
        internal const string SQL_INCORRECTOS = SQL_BASE + " AND v.Estado = 'INCORRECTO'";

        private readonly Func<NVEntities> crearContexto;

        /// <summary>Consulta de solo aviso: ver <see cref="ServicioValidacionNif.SinGuardarIncorrecto"/>.</summary>
        public bool SinGuardarIncorrecto { get; set; }

        public LectorEstadoNifClientes(Func<NVEntities> crearContexto = null)
        {
            this.crearContexto = crearContexto ?? (() =>
            {
                var db = new NVEntities();
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                return db;
            });
        }

        public async Task<ResultadoValidacionNif> Leer(string cliente, bool validarSiHaceFalta = false)
        {
            string limpio = cliente?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return new ResultadoValidacionNif { Estado = EstadoValidacionNif.SinValidar };
            }
            if (validarSiHaceFalta)
            {
                using (NVEntities db = crearContexto())
                {
                    return await new ServicioValidacionNif(db) { SinGuardarIncorrecto = SinGuardarIncorrecto }.ValidarPrincipal(limpio, ReglaRetencionNif.USUARIO).ConfigureAwait(false);
                }
            }
            return await Task.Run(() => LeerSincrono(limpio)).ConfigureAwait(false);
        }

        public ResultadoValidacionNif LeerSincrono(string cliente)
        {
            string limpio = cliente?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return new ResultadoValidacionNif { Estado = EstadoValidacionNif.SinValidar };
            }
            FilaEstadoNifCliente fila = Consultar(SQL_BASE, new List<string> { limpio }).FirstOrDefault();
            return fila?.Estado() ?? new ResultadoValidacionNif { Estado = EstadoValidacionNif.SinValidar };
        }

        public Dictionary<string, ResultadoValidacionNif> LeerIncorrectos(IEnumerable<string> clientes)
        {
            var resultado = new Dictionary<string, ResultadoValidacionNif>(StringComparer.OrdinalIgnoreCase);
            List<string> lista = (clientes ?? Enumerable.Empty<string>())
                .Select(c => c?.Trim()).Where(c => !string.IsNullOrEmpty(c) && !Constantes.ClientesEspeciales.EsClienteFacturaSimplificada(c))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (FilaEstadoNifCliente fila in Consultar(SQL_INCORRECTOS, lista))
            {
                ResultadoValidacionNif estado = fila.Estado();
                if (estado.Estado == EstadoValidacionNif.Incorrecto && !resultado.ContainsKey(fila.Cliente))
                {
                    resultado[fila.Cliente] = estado;
                }
            }
            return resultado;
        }

        private List<FilaEstadoNifCliente> Consultar(string plantilla, List<string> clientes)
        {
            var filas = new List<FilaEstadoNifCliente>();
            for (int inicio = 0; inicio < clientes.Count; inicio += TANDA)
            {
                List<string> tanda = clientes.Skip(inicio).Take(TANDA).ToList();
                var parametros = new List<object>
                {
                    new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = Constantes.Empresas.EMPRESA_POR_DEFECTO }
                };
                var marcadores = new List<string>();
                for (int i = 0; i < tanda.Count; i++)
                {
                    marcadores.Add("@c" + i);
                    parametros.Add(new SqlParameter("@c" + i, SqlDbType.Char, 10) { Value = tanda[i] });
                }
                using (NVEntities db = crearContexto())
                {
                    filas.AddRange(db.Database.SqlQuery<FilaEstadoNifCliente>(string.Format(plantilla, string.Join(", ", marcadores)), parametros.ToArray()).ToList());
                }
            }
            return filas;
        }
    }
}
