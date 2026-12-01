using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.EnvioDocumentosCorreo
{
    /// <summary>
    /// NestoAPI#724: implementación real (BD + generadores de PDF). El PDF del pedido es la proforma que ya sale en
    /// «Descargar PDF» del detalle del pedido (GestorFacturas.LeerPedido + QuestPDF); el del mandato, el de
    /// api/Clientes/MandatoPDF.
    /// </summary>
    public class ProveedorDocumentosCorreo : IProveedorDocumentosCorreo
    {
        public Task<DocumentoParaCorreo> PdfPedido(string empresa, int numero, string usuario)
            => PdfPedido(empresa, numero, usuario, false);

        // Incidencia 1534: con precios aunque la ficha diga «sin valorar» (solo el envío al correo de facturación)
        public Task<DocumentoParaCorreo> PdfPedidoValorado(string empresa, int numero, string usuario)
            => PdfPedido(empresa, numero, usuario, true);

        public async Task<DatosValoradoFacturacion> DatosValoradoFacturacion(string empresa, int numero)
        {
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                var cab = await db.CabPedidoVtas
                    .Where(c => c.Empresa == empresa && c.Número == numero)
                    .Select(c => new { c.Nº_Cliente, c.Contacto, c.IVA, c.NotaEntrega })
                    .FirstOrDefaultAsync().ConfigureAwait(false);
                if (cab == null)
                {
                    return null;
                }
                bool albaranValorado = await db.Clientes
                    .Where(c => c.Empresa == empresa && c.Nº_Cliente == cab.Nº_Cliente && c.Contacto == cab.Contacto)
                    .Select(c => c.AlbaranValorado)
                    .FirstOrDefaultAsync().ConfigureAwait(false);
                List<PersonaCorreoFacturacion> personas = await db.PersonasContactoClientes
                    .Where(p => p.Empresa == empresa && p.NºCliente == cab.Nº_Cliente && p.Contacto == cab.Contacto
                        && p.CorreoElectrónico != null)
                    .OrderBy(p => p.Número)
                    .Select(p => new PersonaCorreoFacturacion { Nombre = p.Nombre, Correo = p.CorreoElectrónico, Cargo = p.Cargo, Estado = p.Estado })
                    .ToListAsync().ConfigureAwait(false);
                return new DatosValoradoFacturacion
                {
                    Cliente = cab.Nº_Cliente?.Trim(),
                    Contacto = cab.Contacto?.Trim(),
                    NoSeSirve = ReglaDocumentoNoDescargable.NoSeSirvePedido(empresa, cab.IVA),
                    NotaEntrega = cab.NotaEntrega,
                    AlbaranValorado = albaranValorado,
                    Personas = personas
                };
            }
        }

        private async Task<DocumentoParaCorreo> PdfPedido(string empresa, int numero, string usuario, bool forzarPrecios)
        {
            string serie;
            string cliente;
            string contacto;
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                var cab = await db.CabPedidoVtas
                    .Where(c => c.Empresa == empresa && c.Número == numero)
                    .Select(c => new { c.Serie, c.Nº_Cliente, c.Contacto, c.IVA })
                    .FirstOrDefaultAsync().ConfigureAwait(false);
                if (cab == null)
                {
                    return null;
                }
                // 25/11/26: el PDF de un pedido que va a la empresa espejo (IVA NULL), o de la espejo, no sale por correo
                if (ReglaDocumentoNoDescargable.NoSeSirvePedido(empresa, cab.IVA))
                {
                    throw ReglaDocumentoNoDescargable.Excepcion(numero.ToString());
                }
                serie = cab.Serie;
                cliente = cab.Nº_Cliente?.Trim();
                contacto = cab.Contacto?.Trim();
            }

            var gestor = new GestorFacturas();
            Factura pedido = gestor.LeerPedido(empresa, numero, forzarPrecios);
            byte[] pdf = await gestor.FacturasEnPDF(new List<Factura> { pedido }, false, usuario)
                .ReadAsByteArrayAsync().ConfigureAwait(false);
            ISerieFactura serieFactura = GestorFacturas.LeerSerie(serie?.Trim());
            return new DocumentoParaCorreo
            {
                Pdf = pdf,
                NombreFichero = $"Pedido_{numero}.pdf",
                Cliente = cliente,
                Contacto = contacto,
                Remitente = serieFactura?.CorreoDesdeFactura ?? new MailAddress(Constantes.Correos.CORREO_ADMON),
                Firma = serieFactura?.FirmaCorreo
            };
        }

        public async Task<DocumentoParaCorreo> PdfMandato(string empresa, string cliente, string contacto, string ccc)
        {
            var servicio = new ServicioGestorClientes();
            Cliente ficha = await servicio.BuscarCliente(empresa, cliente, contacto).ConfigureAwait(false);
            if (ficha == null)
            {
                return null;
            }
            string cuenta = string.IsNullOrWhiteSpace(ccc) ? ficha.CCC?.Trim() : ccc.Trim();
            if (string.IsNullOrEmpty(cuenta) || await servicio.BuscarCCC(empresa, cliente, contacto, cuenta).ConfigureAwait(false) == null)
            {
                return null;
            }

            // Solo usa el servicio de BD: ni agencias ni sincronización
            var gestorClientes = new GestorClientes(servicio, null, null);
            Mandato mandato = await gestorClientes.LeerMandato(empresa, cliente, contacto, cuenta).ConfigureAwait(false);
            if (!mandato.Iban.EsValido)
            {
                throw new Exceptions.NestoBusinessException($"El IBAN {mandato.Iban.Formateado} no es válido");
            }
            byte[] pdf = await gestorClientes.MandatoEnPDF(new List<Mandato> { mandato })
                .ReadAsByteArrayAsync().ConfigureAwait(false);
            ISerieFactura serieNV = GestorFacturas.LeerSerie("NV");
            return new DocumentoParaCorreo
            {
                Pdf = pdf,
                NombreFichero = $"MandatoSEPA_{cliente}_{cuenta}.pdf",
                Cliente = cliente,
                Contacto = contacto,
                Remitente = new MailAddress(Constantes.Correos.CORREO_ADMON),
                Firma = serieNV?.FirmaCorreo
            };
        }

        public async Task<List<string>> CorreosContacto(string empresa, string cliente, string contacto)
        {
            using (var db = new NVEntities())
            {
                List<string> correos = await db.PersonasContactoClientes
                    .Where(p => p.Empresa == empresa && p.NºCliente == cliente && p.Contacto == contacto
                        && p.Estado >= Constantes.Clientes.PersonasContacto.ESTADO_POR_DEFECTO
                        && p.CorreoElectrónico != null)
                    .OrderBy(p => p.Número)
                    .Select(p => p.CorreoElectrónico)
                    .ToListAsync().ConfigureAwait(false);
                return GestorEnvioDocumentosCorreo.CorreosValidosSinRepetir(correos);
            }
        }

        public string CorreoUsuario(string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            string sinDominio = usuario.Substring(usuario.IndexOf('\\') + 1).Trim();
            using (var db = new NVEntities())
            {
                string valor = db.ParametrosUsuario
                    .Where(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Usuario == sinDominio
                        && p.Clave == Parametros.Claves.CorreoDefecto)
                    .Select(p => p.Valor)
                    .FirstOrDefault();
                return string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
            }
        }

        /// <summary>Sugerencia 1167: el parámetro de usuario con su vendedor (el mismo que usa Nesto).</summary>
        internal const string PARAMETRO_VENDEDOR = "Vendedor";

        public RemitenteUsuario DatosRemitenteUsuario(string usuario, string vendedorDelToken)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            string sinDominio = usuario.Substring(usuario.IndexOf('\\') + 1).Trim();
            string nombre = NombreVendedorDelUsuario(usuario, vendedorDelToken);
            return new RemitenteUsuario
            {
                Nombre = string.IsNullOrWhiteSpace(nombre) ? sinDominio : nombre,
                Correo = CorreoUsuario(usuario)
            };
        }

        /// <summary>
        /// La regla de la sugerencia 1167 para el NOMBRE de quien manda algo: <c>Vendedores.Descripción</c> del vendedor del
        /// token (claim «Vendedor») o, si no lo trae, del parámetro de usuario «Vendedor». Null si no se conoce (aquí NO se
        /// cae al nombre de usuario: lo usa la firma del WhatsApp, NestoApp#272, que sin nombre firma solo «Nueva Visión»).
        /// </summary>
        public static string NombreVendedorDelUsuario(string usuario, string vendedorDelToken)
        {
            if (string.IsNullOrWhiteSpace(usuario) && string.IsNullOrWhiteSpace(vendedorDelToken))
            {
                return null;
            }
            string sinDominio = (usuario ?? string.Empty).Substring((usuario ?? string.Empty).IndexOf('\\') + 1).Trim();
            string nombre = null;
            try
            {
                using (var db = new NVEntities())
                {
                    string vendedor = vendedorDelToken?.Trim();
                    if (string.IsNullOrEmpty(vendedor))
                    {
                        vendedor = sinDominio.Length == 0 ? null : db.ParametrosUsuario
                            .Where(p => p.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Usuario == sinDominio && p.Clave == PARAMETRO_VENDEDOR)
                            .Select(p => p.Valor)
                            .FirstOrDefault()?.Trim();
                    }
                    if (!string.IsNullOrEmpty(vendedor))
                    {
                        nombre = db.Vendedores
                            .Where(v => v.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && v.Número == vendedor)
                            .Select(v => v.Descripción)
                            .FirstOrDefault()?.Trim();
                    }
                }
            }
            catch (Exception ex)
            {
                // Sin el nombre, el correo sale igual (con el usuario)
                ElmahHelper.Log(new Exception($"[Sugerencia 1167] No se ha podido leer el vendedor de {sinDominio}: {ex.Message}", ex));
            }
            return string.IsNullOrWhiteSpace(nombre) ? null : nombre;
        }

        public async Task RegistrarEnvio(string tabla, string documento, string descripcion, string usuario)
        {
            using (var db = new NVEntities())
            {
                _ = db.Modificaciones.Add(new Modificacion
                {
                    Tabla = tabla,
                    Anterior = documento,
                    Nuevo = descripcion,
                    Usuario = usuario
                });
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
            }
        }
    }
}
