using NestoAPI.Infraestructure.PedidosCompra.CorreosSeguimiento;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.PedidosCompra.FacturasCorreo
{
    // NestoAPI#935 (épica Nesto#660, Carlos 29/12/26): la propuesta para una factura de proveedor a partir de un PDF SUELTO, con el mismo lector que
    // el buzón de Compras (ReglaFacturaCorreo). No guarda el PDF ni escribe nada. Detalle en docs/claude/compras.md.

    /// <summary>Lo seguro que es un dato leído.</summary>
    public static class SeguridadDato
    {
        public const string SEGURO = "Seguro";
        /// <summary>Se propone, pero hay que comprobarlo con la factura delante (el motivo dice por qué).</summary>
        public const string DUDOSO = "Dudoso";
        public const string NO_LEIDO = "NoLeido";
    }

    public class DatoLeidoDTO<T>
    {
        /// <summary>Null si no se ha leído.</summary>
        public T Valor { get; set; }
        /// <summary>«Seguro», «Dudoso» o «NoLeido».</summary>
        public string Seguridad { get; set; } = SeguridadDato.NO_LEIDO;
        /// <summary>Por qué es dudoso o no se ha leído (null si es seguro).</summary>
        public string Motivo { get; set; }
    }

    public class PropuestaFacturaPdfDTO
    {
        public const string LEIDA = "Leida";
        public const string NO_ES_FACTURA = "NoEsFactura";
        public const string SIN_LEER = "SinLeer";

        /// <summary>«Leida», «NoEsFactura» (un albarán, un presupuesto…) o «SinLeer» (escaneada, protegida…). Solo «Leida» trae datos.</summary>
        public string Estado { get; set; }
        /// <summary>Lo que hay que decir al usuario, en una frase.</summary>
        public string Mensaje { get; set; }
        /// <summary>La del buzón: Segura, Probable, Dudosa o NoEsFactura.</summary>
        public string Certeza { get; set; }
        /// <summary>Factura, Rectificativa (importes en negativo), Albaran…</summary>
        public string TipoDocumento { get; set; }
        public DatoLeidoDTO<string> Proveedor { get; set; } = new DatoLeidoDTO<string>();
        public string NombreProveedor { get; set; }
        public DatoLeidoDTO<string> NumeroFactura { get; set; } = new DatoLeidoDTO<string>();
        public DatoLeidoDTO<DateTime?> Fecha { get; set; } = new DatoLeidoDTO<DateTime?>();
        /// <summary>El total con IVA. Su seguridad vale para las bases y el IVA.</summary>
        public DatoLeidoDTO<decimal?> Total { get; set; } = new DatoLeidoDTO<decimal?>();
        public decimal? BaseImponible { get; set; }
        public decimal? ImporteIva { get; set; }
        /// <summary>Vacía si no está claro el reparto. Porcentaje en tanto por uno (0,21 = 21 %).</summary>
        public List<ImportePorTipoIvaDTO> ImportesPorTipoIva { get; set; } = new List<ImportePorTipoIvaDTO>();
        /// <summary>La factura de compra ya registrada con ese proveedor y número (null si no la hay).</summary>
        public string FacturaRegistrada { get; set; }
        public string EmpresaFacturaRegistrada { get; set; }
        /// <summary>El pedido de compra al que correspondería (null si ninguno) y si su total cuadra con el de la factura.</summary>
        public int? PedidoCompra { get; set; }
        public bool PedidoCuadra { get; set; }
        /// <summary>Con varios posibles, todos (y ninguno se propone).</summary>
        public List<int> PedidosCandidatos { get; set; } = new List<int>();
        /// <summary>Este mismo PDF ya está entre los documentos de proveedor (lo guardó el buzón o alguien a mano).</summary>
        public bool YaGuardado { get; set; }
        public List<string> Motivos { get; set; } = new List<string>();
    }

    /// <summary>LA REGLA (pura): de la decisión del buzón a la propuesta de la ventana, diciendo lo seguro que es cada dato.</summary>
    public static class ReglaPropuestaFacturaPdf
    {
        internal const string SIN_PROVEEDOR = "En el PDF no sale el NIF de ningún proveedor de la ficha.";

        public static PropuestaFacturaPdfDTO Construir(PropuestaFacturaCorreo p, string texto, DatosFacturasCorreo datos, bool yaGuardado)
        {
            var r = new PropuestaFacturaPdfDTO
            {
                Certeza = p.Certeza.ToString(),
                TipoDocumento = p.TipoDocumento,
                YaGuardado = yaGuardado,
                Motivos = p.Motivos.Select(m => m == ReglaFacturaCorreo.MOTIVO_SIN_PROVEEDOR ? SIN_PROVEEDOR : m).ToList()
            };
            if (p.Leida == null)
            {
                r.Estado = p.Certeza == CertezaFacturaCorreo.NoEsFactura ? PropuestaFacturaPdfDTO.NO_ES_FACTURA : PropuestaFacturaPdfDTO.SIN_LEER;
                r.Mensaje = (r.Estado == PropuestaFacturaPdfDTO.NO_ES_FACTURA ? "El PDF no parece una factura: no se rellena nada. " : "No se ha podido leer la factura del PDF: rellénela usted. ")
                    + string.Join(" ", r.Motivos);
                return r;
            }
            FacturaCorreoLeida leida = p.Leida;
            bool registrada = !string.IsNullOrEmpty(p.FacturaRegistrada);

            r.Estado = PropuestaFacturaPdfDTO.LEIDA;
            r.Proveedor = p.Proveedor == null
                ? new DatoLeidoDTO<string> { Motivo = r.Motivos.FirstOrDefault(m => m == SIN_PROVEEDOR || m.StartsWith("El PDF trae NIF de varios", StringComparison.Ordinal)) ?? SIN_PROVEEDOR }
                : Dato(p.Proveedor, null);
            r.NombreProveedor = p.NombreProveedor?.Trim();
            string razonNumero = p.NumeroFactura == null || registrada ? null : ReglaFacturaCorreo.RazonNumeroNoFiable(p.NumeroFactura, texto, datos);
            r.NumeroFactura = p.NumeroFactura == null
                ? new DatoLeidoDTO<string> { Motivo = "No se lee el número de la factura." }
                : Dato(p.NumeroFactura, razonNumero == null ? null : "Compruebe el número: " + razonNumero);
            r.Fecha = !p.Fecha.HasValue
                ? new DatoLeidoDTO<DateTime?> { Motivo = "No se lee la fecha de la factura." }
                : Dato(p.Fecha, leida.OrigenFecha == ReglaFacturaCorreo.FECHA_SIN_ETIQUETA ? "Compruebe la fecha: en el PDF no dice que sea la de la factura." : null);
            r.Total = Total(p, leida);
            r.BaseImponible = p.BaseImponible;
            r.ImporteIva = p.ImporteIva;
            if (r.Total.Seguridad == SeguridadDato.SEGURO)
            {
                r.ImportesPorTipoIva = leida.ImportesPorTipo.Select(x => new ImportePorTipoIvaDTO
                {
                    PorcentajeIva = x.Tipo / 100m,
                    BaseImponible = x.Base,
                    ImporteIva = x.Cuota,
                    Total = x.Base + x.Cuota
                }).ToList();
            }
            r.FacturaRegistrada = registrada ? p.FacturaRegistrada.Trim() : null;
            r.EmpresaFacturaRegistrada = registrada ? p.Empresa?.Trim() : null;
            r.PedidoCompra = p.PedidoCompra;
            r.PedidoCuadra = p.PedidoCuadra;
            r.PedidosCandidatos = p.Candidatos.ToList();
            r.Mensaje = Mensaje(r);
            return r;
        }

        private static DatoLeidoDTO<T> Dato<T>(T valor, string duda) => new DatoLeidoDTO<T>
        {
            Valor = valor,
            Seguridad = duda == null ? SeguridadDato.SEGURO : SeguridadDato.DUDOSO,
            Motivo = duda
        };

        private static DatoLeidoDTO<decimal?> Total(PropuestaFacturaCorreo p, FacturaCorreoLeida leida)
        {
            if (!p.Total.HasValue)
            {
                return new DatoLeidoDTO<decimal?> { Motivo = "No se lee el total con claridad." };
            }
            if (leida.ImportesNoCuadran)
            {
                return Dato(p.Total, "Compruebe los importes: la base más el IVA no da el total (¿IRPF, recargo o suplidos?).");
            }
            // Sin base ni IVA no hay con qué contrastar el total (una exenta también cae aquí)
            return Dato(p.Total, p.BaseImponible.HasValue && p.ImporteIva.HasValue ? null : "Compruebe el total: no se leen la base y el IVA para contrastarlo.");
        }

        private static string Mensaje(PropuestaFacturaPdfDTO r)
        {
            var partes = new List<string>();
            if (r.FacturaRegistrada != null)
            {
                partes.Add($"Esta factura YA ESTÁ REGISTRADA: factura de compra {r.FacturaRegistrada} de la empresa {r.EmpresaFacturaRegistrada}.");
            }
            else if (r.PedidoCompra.HasValue)
            {
                partes.Add(r.PedidoCuadra
                    ? $"El pedido de compra {r.PedidoCompra} de este proveedor está sin facturar y su total cuadra: factúrelo desde el pedido."
                    : $"Puede corresponder al pedido de compra {r.PedidoCompra}: compruébelo antes de seguir.");
            }
            else if (r.PedidosCandidatos.Any())
            {
                partes.Add($"Puede corresponder a los pedidos de compra {string.Join(", ", r.PedidosCandidatos)}: compruébelo antes de seguir.");
            }
            partes.AddRange(new[] { r.Proveedor.Motivo, r.NumeroFactura.Motivo, r.Fecha.Motivo, r.Total.Motivo }.Where(m => m != null));
            return partes.Any() ? string.Join(" ", partes) : "Factura leída. Compruebe los datos antes de contabilizar.";
        }
    }

    public class ServicioLeerFacturaPdf
    {
        private readonly ILectorTextoPdf lectorPdf;
        private readonly IRepositorioFacturasCorreoSombra repositorio;
        private readonly Func<DateTime> ahora;

        public ServicioLeerFacturaPdf(ILectorTextoPdf lectorPdf, IRepositorioFacturasCorreoSombra repositorio, Func<DateTime> ahora = null)
        {
            this.lectorPdf = lectorPdf ?? throw new ArgumentNullException(nameof(lectorPdf));
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        public static ServicioLeerFacturaPdf Crear() => new ServicioLeerFacturaPdf(new LectorTextoPdfPig(), new RepositorioFacturasCorreoSombraSql());

        /// <summary>Lee el PDF y propone. Solo consulta: ni guarda el PDF ni escribe nada.</summary>
        public PropuestaFacturaPdfDTO Leer(string nombre, byte[] contenido)
        {
            ResultadoTextoPdf texto = lectorPdf.Leer(contenido, LimitesPdfAdjuntos.MAXIMO_PAGINAS);
            // Un «correo» sin remitente ni asunto, recibido ahora: así la fecha de la factura no puede ser futura, igual que en el buzón
            var correo = new CorreoCompras { Recibido = ahora() };
            var adjunto = new AdjuntoFacturaCorreo
            {
                Nombre = nombre,
                Tipo = "application/pdf",
                Tamano = contenido.Length,
                Huella = ServicioFacturasCorreoSombra.Huella(contenido),
                EstadoPdf = texto.Estado,
                TextoPdf = texto.Texto
            };
            var peticion = new PeticionDatosFacturasCorreo { Huellas = new List<string> { adjunto.Huella } };
            if (texto.Estado == EstadoPdfAdjunto.Leido)
            {
                FacturaCorreoLeida leida = ReglaFacturaCorreo.Leer(texto.Texto, null, nombre, correo.Recibido);
                peticion.Nifs.AddRange(leida.Nifs);
                if (leida.NumeroFactura != null)
                {
                    peticion.Numeros.Add(leida.NumeroFactura);
                }
            }
            DatosFacturasCorreo datos = repositorio.LeerDatos(peticion) ?? new DatosFacturasCorreo();
            // Que el buzón ya haya guardado este PDF no quita que haya que contabilizarlo: se dice aparte y se propone igual
            bool yaGuardado = datos.HuellasExistentes.Remove(adjunto.Huella);
            PropuestaFacturaCorreo decision = ReglaFacturaCorreo.DecidirAdjunto(correo, adjunto, datos);
            return ReglaPropuestaFacturaPdf.Construir(decision, texto.Texto, datos, yaGuardado);
        }
    }
}
