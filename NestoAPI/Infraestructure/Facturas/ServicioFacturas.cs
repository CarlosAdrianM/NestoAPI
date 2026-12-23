using Elmah;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Facturas.Agrupacion;
using NestoAPI.Infraestructure.Facturas.RestoAlContado;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Web;

namespace NestoAPI.Infraestructure.Facturas
{
    public class ServicioFacturas : IServicioFacturas
    {
        private readonly NVEntities db;
        private readonly bool dbEsExterno;
        /// <summary>NestoAPI#723: (empresa, cliente) → si el cliente exige el P.O. (sustituible en los tests). Solo se consulta sin P.O.</summary>
        internal Func<string, string, bool> ClienteExigeSuPedido { get; set; } = (empresa, cliente) => new Clientes.RepositorioSuPedidoObligatorio().ExigeSincronoSeguro(empresa, cliente);
        /// <summary>
        /// NestoAPI#794 (solo tests): sustituye la llamada a prdCrearFacturaVta (empresa, pedido, usuario → nº de factura).
        /// <c>null</c> (siempre en producción) = el SP de verdad.
        /// </summary>
        internal Func<string, int, string, Task<string>> ProcedimientoCrearFacturaVta { get; set; }
        /// <summary>NestoAPI#794 (solo tests): sustituye el recálculo preventivo de las líneas. <c>null</c> = el de verdad.</summary>
        internal Func<CabPedidoVta, Task<bool>> RecalculoPreventivoLineas { get; set; }
        /// <summary>
        /// Novedad 1659 (solo tests): sustituye la regularización del céntimo del prepago tras crear la factura (empresa, factura, usuario).
        /// <c>null</c> (siempre en producción) = <see cref="ExtractosCliente.ServicioRegularizacionCentimos.RegularizarCentimoPrepago"/> con este contexto.
        /// </summary>
        internal Func<string, string, string, Task> RegularizacionCentimoPrepago { get; set; }

        /// <summary>
        /// NestoAPI#813: el vendedor que prdCrearFacturaVta copia a CabFacturaVta (el de la cabecera; si no hay, el de la ficha
        /// del cliente). <c>null</c> (siempre en producción) = el de verdad con este contexto.
        /// </summary>
        internal PedidosVenta.VendedorParaFacturar GuardiaVendedor { get; set; }
        private readonly Verifactu.IServicioVerifactu servicioVerifactu;
        private readonly ILogService logService;


        /// <summary>
        /// Constructor por defecto. Crea su propio NVEntities interno.
        /// </summary>
        public ServicioFacturas() : this(null)
        {
        }

        /// <summary>
        /// Constructor que permite inyectar un NVEntities externo.
        /// Esto es necesario para evitar conflictos de concurrencia cuando se usa
        /// desde GestorFacturacionRutas, que ya tiene su propio contexto.
        /// </summary>
        /// <param name="dbExterno">NVEntities externo. Si es null, se crea uno interno.</param>
        public ServicioFacturas(NVEntities dbExterno) : this(dbExterno, null)
        {
        }

        /// <summary>
        /// Constructor que además permite inyectar el servicio de Verifactu y el log (para tests).
        /// </summary>
        public ServicioFacturas(NVEntities dbExterno, Verifactu.IServicioVerifactu servicioVerifactu, ILogService logService = null,
            Rectificativas.IAlmacenRectificativasPendientes almacenRectificativasPendientes = null,
            Clientes.IServicioValidacionNif servicioValidacionNif = null,
            Clientes.NotificadorNifIncorrecto notificadorNif = null,
            ChequesRegalo.IGeneradorChequesRegalo generadorChequesRegalo = null,
            ChequesRegalo.IAvisadorChequesRegalo avisadorChequesRegalo = null,
            ChequesRegalo.IAvisadorPushChequesRegalo avisadorPushChequesRegalo = null)
        {
            if (dbExterno != null)
            {
                db = dbExterno;
                dbEsExterno = true;
            }
            else
            {
                db = new NVEntities();
                dbEsExterno = false;
            }
            // #326: el proveedor lo decide ProveedorVerifactu (instancia compartida, un solo HttpClient).
            this.servicioVerifactu = servicioVerifactu ?? Verifactu.ProveedorVerifactu.Actual;
            this.logService = logService ?? new ElmahLogService();
            // Issue #87: vinculaciones de rectificativas facturadas a mano (tabla RectificativaPendiente)
            this.almacenRectificativasPendientes = almacenRectificativasPendientes
                ?? new Rectificativas.AlmacenRectificativasPendientes(db);
            // NestoAPI#327: validación del NIF contra la AEAT al facturar
            this.servicioValidacionNif = servicioValidacionNif ?? new Clientes.ServicioValidacionNif(db);
            this.notificadorNif = notificadorNif ?? new Clientes.NotificadorNifIncorrecto(db);
            // NestoAPI#593: cheque regalo de la primera factura de la campaña (apagado salvo ChequesRegalo:Generar)
            this.generadorChequesRegalo = generadorChequesRegalo
                ?? new ChequesRegalo.GeneradorChequesRegalo(new ChequesRegalo.RepositorioChequesRegalo(db));
            // NestoAPI#593 (aviso): el correo al cliente con su cheque
            this.avisadorChequesRegalo = avisadorChequesRegalo ?? ChequesRegalo.AvisadorChequesRegalo.Crear(db);
            // NestoAPI#593 (TNV): la push a la clienta. Perezosa: el servicio de push arranca Firebase al construirse
            this.avisadorPushChequesRegalo = avisadorPushChequesRegalo != null
                ? new Lazy<ChequesRegalo.IAvisadorPushChequesRegalo>(() => avisadorPushChequesRegalo)
                : new Lazy<ChequesRegalo.IAvisadorPushChequesRegalo>(() => ChequesRegalo.AvisadorPushChequesRegalo.Crear(db));
        }

        private readonly Lazy<ChequesRegalo.IAvisadorPushChequesRegalo> avisadorPushChequesRegalo;

        /// <summary>
        /// NestoAPI#343 (solo diagnóstico): foto de PreContabilidad cuando prdCrearFacturaVta falla por «gasto sin centro
        /// de coste». Internal set para tests.
        /// </summary>
        internal DiagnosticoGastoSinCentroCoste DiagnosticoGastoSinCentroCoste { get; set; } = new DiagnosticoGastoSinCentroCoste();

        private readonly ChequesRegalo.IGeneradorChequesRegalo generadorChequesRegalo;
        private readonly ChequesRegalo.IAvisadorChequesRegalo avisadorChequesRegalo;
        private readonly Rectificativas.IAlmacenRectificativasPendientes almacenRectificativasPendientes;
        private readonly Clientes.IServicioValidacionNif servicioValidacionNif;
        private readonly Clientes.NotificadorNifIncorrecto notificadorNif;

        // NestoAPI#328 → Carlos 16/12/26: el bloqueo por NIF incorrecto ya no es Verifactu:BloquearNifIncorrecto del Web.config, que
        // frenaba la factura de un pedido que YA había salido (paquete sin factura). Ahora es el interruptor de la retención por NIF
        // (Clientes.RetenerNifIncorrecto, en ejecución): el freno va antes (pedido retenido, albarán y etiqueta frenados) y aquí solo
        // se frena si aún no ha salido nada (ReglaRetencionNif.FrenaLaFactura). Sustituible en los tests.
        internal static Func<bool> RetencionNifEncendida { get; set; } = PedidosVenta.Retencion.InterruptorRetencionNif.Encendido;

        public CabFacturaVta CargarCabFactura(string empresa, string numeroFactura)
        {
            // Usar AsNoTracking para forzar lectura fresca desde BD
            // Esto es necesario porque el SP prdCrearFacturaVta actualiza LinPedidoVta.Nº_Factura
            // y EF podría tener datos obsoletos en su caché del contexto
            return db.CabsFacturasVtas
                .AsNoTracking()
                .Include(c => c.LinPedidoVtas)
                .SingleOrDefault(c => c.Empresa == empresa && c.Número == numeroFactura);
        }

        public CabPedidoVta CargarCabPedido(string empresa, int numeroPedido)
        {
            return db.CabPedidoVtas.SingleOrDefault(c => c.Empresa == empresa && c.Número == numeroPedido);
        }

        public CabPedidoVta CargarCabPedidoPorAlbaran(string empresa, int numeroAlbaran)
        {
            return db.CabPedidoVtas.FirstOrDefault(c => c.Empresa == empresa && c.LinPedidoVtas.Any(l => l.Nº_Albarán == numeroAlbaran));
        }

        public Cliente CargarCliente(string empresa, string numeroCliente, string contacto)
        {
            return db.Clientes.Single(c => c.Empresa == empresa && c.Nº_Cliente == numeroCliente && c.Contacto == contacto);
        }

        public string LeerDireccion2Cliente(string empresa, string numeroCliente, string contacto)
            => Clientes.Direccion2ClienteSql.Leer(db, empresa, numeroCliente, contacto);

        public Cliente CargarClientePrincipal(string empresa, string numeroCliente)
        {
            // NestoAPI#500: con dos fichas principales, Single tiraba la factura entera (la razón
            // social se busca cuando el contacto de entrega no es el principal).
            Cliente principal = db.Clientes.BuscarPrincipal(empresa, numeroCliente);
            if (principal == null)
            {
                throw new Exception($"El cliente {numeroCliente} no tiene ficha principal");
            }
            return principal;
        }

        public Empresa CargarEmpresa(string numeroEmpresa)
        {
            return db.Empresas.Single(e => e.Número == numeroEmpresa);
        }

        public Producto CargarProducto(string empresa, string numeroProducto)
        {
            return db.Productos.Single(p => p.Empresa == empresa && p.Número == numeroProducto);
        }

        public List<VencimientoFactura> CargarVencimientosExtracto(string empresa, string cliente, string numeroFactura)
        {
            IOrderedQueryable<ExtractoCliente> vtosExtracto = db.ExtractosCliente.Where(e => e.Empresa == empresa && e.Número == cliente && e.Nº_Documento == numeroFactura && e.TipoApunte == Constantes.Clientes.TiposExtracto.TIPO_CARTERA).OrderBy(e => e.Nº_Orden);
            List<VencimientoFactura> vencimientos = GenerarListaVencimientos(vtosExtracto);

            return vencimientos;
        }

        public List<VencimientoFactura> CargarVencimientosOriginales(string empresa, string cliente, string numeroFactura)
        {
            int asientoOriginal = db.ExtractosCliente.Where(e => e.Empresa == empresa && e.Número == cliente && e.Nº_Documento == numeroFactura && e.TipoApunte == Constantes.Clientes.TiposExtracto.TIPO_FACTURA).First().Asiento;
            IQueryable<ExtractoCliente> vtosExtracto = db.ExtractosCliente.Where(e => e.Empresa == empresa && e.Número == cliente && e.Nº_Documento == numeroFactura && e.TipoApunte == Constantes.Clientes.TiposExtracto.TIPO_CARTERA && e.Asiento == asientoOriginal);
            List<VencimientoFactura> vencimientos = GenerarListaVencimientos(vtosExtracto);

            return vencimientos;
        }

        public List<ImpagadoPendiente> CargarImpagadosPendientes(string empresa, string cliente, string numeroFactura)
        {
            return db.ExtractosCliente
                .Where(e => e.Empresa == empresa
                    && e.Número == cliente
                    && e.Nº_Documento == numeroFactura
                    && e.TipoApunte == Constantes.ExtractosCliente.TiposApunte.IMPAGADO
                    && e.ImportePdte != 0)
                .Select(e => new ImpagadoPendiente
                {
                    FechaVto = e.FechaVto ?? e.Fecha,
                    Efecto = e.Efecto,
                    ImportePendiente = e.ImportePdte,
                    EsGastos = e.Concepto.Contains("Gastos")
                })
                .ToList();
        }

        public List<VendedorFactura> CargarVendedoresFactura(string empresa, string numeroFactura)
        {
            List<VendedorFactura> nombresVendedores = new List<VendedorFactura>();
            IQueryable<IGrouping<string, vstLinPedidoVtaComisione>> vendedores = db.vstLinPedidoVtaComisiones.Where(l => l.Empresa == empresa && l.Nº_Factura == numeroFactura).GroupBy(l => l.Vendedor);
            foreach (IGrouping<string, vstLinPedidoVtaComisione> codigoVendedor in vendedores)
            {
                var vendedorEntity = db.Vendedores.FirstOrDefault(v => v.Empresa == empresa && v.Número == codigoVendedor.Key);
                if (vendedorEntity != null && !string.IsNullOrWhiteSpace(vendedorEntity.Descripción))
                {
                    string vendedor = vendedorEntity.Descripción.Trim();
                    nombresVendedores.Add(new VendedorFactura { Nombre = vendedor });
                }
                else
                {
                    // Si el vendedor no existe o no tiene descripción, agregar un placeholder
                    System.Diagnostics.Debug.WriteLine($"⚠ ADVERTENCIA: Vendedor {codigoVendedor.Key} no encontrado o sin descripción para factura {numeroFactura}");
                    nombresVendedores.Add(new VendedorFactura { Nombre = $"Vendedor {codigoVendedor.Key}" });
                }
            }
            return nombresVendedores;
        }

        public string CuentaBancoEmpresa(string empresa)
        {
            string cuentasEmpresa = "";
            IQueryable<Banco> cuentas = db.Bancos.Where(b => b.Empresa == empresa && b.DC_IBAN != null);
            foreach (Banco cuenta in cuentas)
            {
                Iban iban = new Iban(cuenta.Pais + cuenta.DC_IBAN + cuenta.Entidad + cuenta.Sucursal + cuenta.DC + cuenta.Nº_Cuenta);
                cuentasEmpresa += iban.Formateado + Environment.NewLine;
            }
            cuentasEmpresa = cuentasEmpresa.TrimEnd(Environment.NewLine.ToCharArray());
            return cuentasEmpresa;
        }


        private static List<VencimientoFactura> GenerarListaVencimientos(IQueryable<ExtractoCliente> vtosExtracto)
        {
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>();
            foreach (ExtractoCliente vto in vtosExtracto)
            {
                Iban iban = new Iban(Iban.ComponerIban(vto.CCC1));
                VencimientoFactura vencimiento = new VencimientoFactura
                {
                    CCC = vto.CCC,
                    Efecto = vto.Efecto,
                    FormaPago = vto.FormaPago,
                    Importe = vto.Importe,
                    ImportePendiente = vto.ImportePdte,
                    Vencimiento = vto.FechaVto != null ? (DateTime)vto.FechaVto : vto.Fecha,
                    Iban = iban.Enmascarado
                };
                vencimientos.Add(vencimiento);
            }

            return vencimientos;
        }

        public string ComponerIban(string empresa, string cliente, string contacto, string ccc)
        {
            NVEntities db = new NVEntities();
            return Iban.ComponerIban(db.CCCs.FirstOrDefault(c => c.Empresa == empresa && c.Cliente == cliente && c.Contacto == contacto && c.Número == ccc));
        }

        public IEnumerable<FacturaCorreo> LeerFacturasDia(DateTime dia)
        {
            IOrderedEnumerable<FacturaCorreo> facturas = (from f in db.CabsFacturasVtas
                                                          join c in db.Clientes
                                                          on new { f.Empresa, f.Nº_Cliente, f.Contacto } equals new { c.Empresa, c.Nº_Cliente, c.Contacto }
                                                          where f.Fecha == dia && c.PersonasContactoClientes.Where(c => c.CorreoElectrónico != null).Any(p => p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO)
                                                          select new { Empresa = c.Empresa.Trim(), Factura = f.Número.Trim(), Cliente = c.Nº_Cliente.Trim(), Correos = c.PersonasContactoClientes.Where(p => p.CorreoElectrónico != null) })
                           .ToList()
                           .Select(f => new FacturaCorreo
                           {
                               Empresa = f.Empresa,
                               Factura = f.Factura,
                               Cliente = f.Cliente,
                               Correo = string.Join(", ", f.Correos.Where(p => p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO).Select(c => c.CorreoElectrónico.Trim()))
                           })
                           .OrderBy(p => p.Correo);

            List<FacturaCorreo> facturasSinDeudaVencida = new List<FacturaCorreo>();

            foreach (FacturaCorreo fra in facturas)
            {
                IQueryable<ExtractoCliente> estadoDVD = db.ExtractosCliente.Where(e => e.Empresa == fra.Empresa && e.Nº_Documento == fra.Factura && e.ImportePdte != 0 && e.Estado == Constantes.ExtractosCliente.Estados.DEUDA_VENCIDA);
                if (!estadoDVD.Any())
                {
                    facturasSinDeudaVencida.Add(fra);
                }
            }

            return facturasSinDeudaVencida;
        }

        public List<VendedorFactura> CargarVendedoresPedido(string empresa, int pedido)
        {
            List<VendedorFactura> nombresVendedores = new List<VendedorFactura>();
            CabPedidoVta pedidoCompleto = db.CabPedidoVtas.Single(p => p.Empresa == empresa && p.Número == pedido);
            VendedorPedidoGrupoProducto vendedorPeluqueria = db.VendedoresPedidosGruposProductos.SingleOrDefault(v => v.Empresa == empresa && v.Pedido == pedido);
            string vendedorEstetica = pedidoCompleto.Vendedor;

            // NestoAPI#665: la regla estética/peluquería vive en ComercialesPedido (la comparten los avisos de
            // retenidos y de incidencias). La factura, como siempre: con peluquería y sin vendedor de peluquería, nadie.
            List<string> codigosVendedores = PedidosVenta.ComercialesPedido.CodigosVendedores(
                pedidoCompleto.LinPedidoVtas.Select(l => l.Grupo), vendedorEstetica, vendedorPeluqueria?.Vendedor,
                peluqueriaSinVendedorVaAlDeEstetica: false);

            foreach (string codigoVendedor in codigosVendedores)
            {
                string vendedor = db.Vendedores.Single(v => v.Empresa == empresa && v.Número == codigoVendedor).Descripción.Trim();
                nombresVendedores.Add(new VendedorFactura { Nombre = vendedor });
            }
            return nombresVendedores;
        }

        public PlazoPago CargarPlazosPago(string empresa, string plazosPago)
        {
            return db.PlazosPago.Single(p => p.Empresa == empresa && p.Número == plazosPago);
        }

        public List<ClienteCorreoFactura> LeerClientesCorreo(DateTime firstDayOfQuarter, DateTime lastDayOfQuarter)
        {
            IOrderedEnumerable<ClienteCorreoFactura> clientes = (from f in db.CabsFacturasVtas
                                                                 join c in db.Clientes
                                                                 on new { f.Empresa, f.Nº_Cliente, f.Contacto } equals new { c.Empresa, c.Nº_Cliente, c.Contacto }
                                                                 where f.Fecha >= firstDayOfQuarter && f.Fecha <= lastDayOfQuarter &&
                                                                       c.PersonasContactoClientes.Where(c => c.CorreoElectrónico != null)
                                                                                                 .Any(p => p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO ||
                                                                                                           p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURAS_TRIMESTRE_POR_CORREO)
                                                                 select new { Cliente = c.Nº_Cliente, f.Contacto, Correos = c.PersonasContactoClientes.Where(p => p.CorreoElectrónico != null) })
                            .ToList()
                            .Select(f => new ClienteCorreoFactura
                            {
                                Cliente = f.Cliente,
                                Contacto = f.Contacto,
                                Correo = string.Join(", ", f.Correos
                                    // Primero intentamos obtener el correo del cargo trimestral
                                    .Where(p => p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURAS_TRIMESTRE_POR_CORREO)
                                    .Select(c => c.CorreoElectrónico.Trim())
                                    // Si no hay correos del cargo trimestral, usamos el correo del cargo regular
                                    .DefaultIfEmpty(f.Correos.FirstOrDefault(p => p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO)?.CorreoElectrónico?.Trim())
                                )
                            })
                            .OrderBy(p => p.Correo);


            IEnumerable<ClienteCorreoFactura> filteredList = clientes.Distinct();

            return filteredList.ToList();
        }

        public IEnumerable<FacturaCorreo> LeerFacturasCliente(string cliente, string contacto, DateTime firstDayOfQuarter, DateTime lastDayOfQuarter)
        {
            IOrderedEnumerable<FacturaCorreo> facturas = (from f in db.CabsFacturasVtas
                                                          join c in db.Clientes
                                                          on new { f.Empresa, f.Nº_Cliente, f.Contacto } equals new { c.Empresa, c.Nº_Cliente, c.Contacto }
                                                          where c.Nº_Cliente == cliente && c.Contacto == contacto && f.Fecha >= firstDayOfQuarter && f.Fecha <= lastDayOfQuarter && c.PersonasContactoClientes.Where(c => c.CorreoElectrónico != null).Any(p => p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO)
                                                          select new { Empresa = c.Empresa.Trim(), Factura = f.Número.Trim(), Cliente = c.Nº_Cliente.Trim(), Correos = c.PersonasContactoClientes.Where(p => p.CorreoElectrónico != null) })
                           .ToList()
                           .Select(f => new FacturaCorreo
                           {
                               Empresa = f.Empresa,
                               Factura = f.Factura,
                               Cliente = f.Cliente,
                               Correo = string.Join(", ", f.Correos.Where(p => p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO).Select(c => c.CorreoElectrónico.Trim()))
                           })
                           .OrderBy(p => p.Correo);

            List<FacturaCorreo> facturasSinDeudaVencida = new List<FacturaCorreo>();

            foreach (FacturaCorreo fra in facturas)
            {
                IQueryable<ExtractoCliente> estadoDVD = db.ExtractosCliente.Where(e => e.Empresa == fra.Empresa && e.Nº_Documento == fra.Factura && e.ImportePdte != 0 && e.Estado == Constantes.ExtractosCliente.Estados.DEUDA_VENCIDA);
                if (!estadoDVD.Any())
                {
                    facturasSinDeudaVencida.Add(fra);
                }
            }

            return facturasSinDeudaVencida;
        }

        /// <summary>
        /// NestoAPI#522 (parte 1): el justificante provisional le ha llegado al cliente por correo. Cuando la
        /// factura se registre en Verifactu, el job le manda la definitiva y vuelve a poner la marca a 0.
        /// </summary>
        public void MarcarEnviadaProvisional(string empresa, string numeroFactura)
        {
            string codigoEmpresa = empresa?.Trim();
            string numero = numeroFactura?.Trim();
            CabFacturaVta factura = db.CabsFacturasVtas
                .FirstOrDefault(f => f.Empresa == codigoEmpresa && f.Número == numero);
            if (factura == null || factura.VerifactuEnviadaProvisional == true)
            {
                return;
            }
            factura.VerifactuEnviadaProvisional = true;
            _ = db.SaveChanges();
        }

        /// <summary>
        /// NestoAPI#522 (parte 1): a dónde mandar la factura definitiva. Los mismos correos que el envío
        /// diario (personas de contacto del cliente/contacto de la factura con el cargo «factura por correo»).
        /// </summary>
        public string LeerCorreoFacturas(string empresa, string numeroFactura)
        {
            string codigoEmpresa = empresa?.Trim();
            string numero = numeroFactura?.Trim();
            var factura = db.CabsFacturasVtas
                .Where(f => f.Empresa == codigoEmpresa && f.Número == numero)
                .Select(f => new { f.Empresa, f.Nº_Cliente, f.Contacto })
                .FirstOrDefault();
            if (factura == null)
            {
                return null;
            }
            List<string> correos = db.PersonasContactoClientes
                .Where(p => p.Empresa == factura.Empresa && p.NºCliente == factura.Nº_Cliente
                    && p.Contacto == factura.Contacto
                    && p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO
                    && p.CorreoElectrónico != null)
                .Select(p => p.CorreoElectrónico)
                .ToList()
                .Select(c => c.Trim())
                .Where(c => c != string.Empty)
                .ToList();
            return correos.Any() ? string.Join(", ", correos) : null;
        }

        public bool EnviarCorreoSMTP(MailMessage mail)
        {
            using (SmtpClient client = new SmtpClient())
            {
                client.Port = 587;
                client.EnableSsl = true;
                client.DeliveryMethod = SmtpDeliveryMethod.Network;
                client.UseDefaultCredentials = false;
                string contrasenna = ConfigurationManager.AppSettings["office365password"];
                client.Credentials = new System.Net.NetworkCredential("nesto@nuevavision.es", contrasenna);
                client.Host = "smtp.office365.com";
                client.TargetName = "STARTTLS/smtp.office365.com"; // Añadir esta línea para especificar el nombre del objetivo para STARTTLS
                // Configurar TLS 1.2 explícitamente

                try
                {
                    client.Send(mail);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        public List<EfectoPedidoVenta> CargarEfectosPedido(string empresa, int pedido)
        {
            List<EfectoPedidoVenta> efectos = db.EfectosPedidosVentas.Where(e => e.Empresa == empresa && e.Pedido == pedido).OrderBy(e => e.FechaVencimiento).ToList();
            return efectos;
        }

        public Task<CrearFacturaResponseDTO> CrearFactura(string empresa, int pedido, string usuario, string usuarioAutenticado = null)
            => CrearFactura(empresa, pedido, usuario, usuarioAutenticado, OpcionesPlazoLegalFactura.PorDefecto());

        /// <summary>Carlos 01/12/26: lectura de plazos, días de pago y efectos para el plazo legal. Sustituible en los tests.</summary>
        internal ILectorPlazoLegalPedido LectorPlazoLegal
        {
            get => lectorPlazoLegal ?? (lectorPlazoLegal = new LectorPlazoLegalPedidoEf(db));
            set => lectorPlazoLegal = value;
        }
        private ILectorPlazoLegalPedido lectorPlazoLegal;

        /// <summary>
        /// Carlos 01/12/26: apunta una factura por encima del plazo legal para el resumen del día a Administración (Modificaciones,
        /// <see cref="RegistroPlazoLegalFacturasSql"/>). Sustituible en los tests.
        /// </summary>
        internal Action<FilaAvisoPlazoLegal, string> ApuntarPlazoLegal { get; set; } =
            (fila, usuario) => RegistroPlazoLegalFacturasSql.DesdeConfiguracion().Apuntar(fila, usuario);

        /// <summary>Carlos 01/12/26: la fecha de la factura (se pasa DateTime.Today al procedimiento). Sustituible en los tests.</summary>
        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        public async Task<CrearFacturaResponseDTO> CrearFactura(string empresa, int pedido, string usuario, string usuarioAutenticado,
            OpcionesPlazoLegalFactura opcionesPlazoLegal)
        {
            opcionesPlazoLegal = opcionesPlazoLegal ?? OpcionesPlazoLegalFactura.PorDefecto();
            // Usar el db de la clase (puede ser externo o interno según el constructor)
            // Esto evita conflictos de concurrencia cuando se llama desde GestorFacturacionRutas
            string empresaOriginal = empresa;
            CabPedidoVta cabPedido = db.CabPedidoVtas
                .Include(p => p.LinPedidoVtas)
                .SingleOrDefault(p => p.Empresa == empresa && p.Número == pedido);
            // NestoAPI#813 (Paloma 03/11/26 ×6): con la cabecera sin vendedor el SP mete NULL en CabFacturaVta.Vendedor. Antes
            // de llamarlo, 400 «El pedido X del cliente Y no tiene vendedor…» (Carlos 04/11/26: solo avisar, sin tocar el pedido).
            if (cabPedido != null && !string.IsNullOrWhiteSpace(cabPedido.Nº_Cliente) && string.IsNullOrWhiteSpace(cabPedido.Vendedor))
            {
                _ = await (GuardiaVendedor ?? PedidosVenta.VendedorParaFacturar.ConContexto(db)).Asegurar(empresa, pedido);
            }
            // NestoAPI#794: el SP no valida la cabecera y con una vacía (sin cliente ni vendedor) revienta con «No se puede
            // insertar el valor NULL en la columna 'Vendedor'» y el recuento de transacciones descuadrado (Paloma, 03/11/26).
            ValidarCabeceraParaFacturar(cabPedido, empresa, pedido, usuario);
            // NestoAPI#723: el cliente exige el P.O. y el pedido no lo tiene: ninguna factura por ningún camino
            if (Clientes.ReglaSuPedidoObligatorio.Activa && !Clientes.ReglaSuPedidoObligatorio.TieneSuPedido(cabPedido.SuPedido)
                && ClienteExigeSuPedido(cabPedido.Empresa, cabPedido.Nº_Cliente))
            {
                throw new Exceptions.NestoBusinessException(Clientes.ReglaSuPedidoObligatorio.MotivoAlFacturar(cabPedido.Nº_Cliente, pedido, cabPedido.SuPedido, true))
                {
                    StatusCode = System.Net.HttpStatusCode.Conflict
                };
            }

            if (cabPedido.Periodo_Facturacion == Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES && !cabPedido.Agrupada)
            {
                // Caso especial: cliente de fin de mes
                return new CrearFacturaResponseDTO
                {
                    NumeroFactura = cabPedido.Periodo_Facturacion,
                    Empresa = empresa,
                    NumeroPedido = pedido
                };
            }

            // NestoAPI#898 (Carlos 26/11/26): una P.O. va en una sola factura. La misma regla que prdCrearFacturaVta, aquí con
            // mensaje propio y ANTES de traspasar a la espejo (que no quede nada a medias). Si no se puede leer, sigue: el
            // procedimiento es la última barrera.
            await ComprobarPOEntera(cabPedido, empresa, pedido, usuario);

            // Factura CV2600877 (Carlos 21/12/26): la ficha principal tiene que tener nombre fiscal (y ser una sola) ANTES de crear
            // nada; y NIF si la factura es completa (22/12/26); sin NIF una rectificativa o un abono se factura y se avisa. Ver
            // ReglaDatosFiscalesParaFacturar.
            string avisoSinNif = await ComprobarDatosFiscales(cabPedido, empresa, pedido, usuario);

            // Carlos 15/12/26: el resto al contado de un pedido «Por entregas» con plazos partidos, SOLO con la aceptación guardada. Se decide
            // aquí, sin escribir nada y antes del plazo legal (que se calcula con los plazos con los que va a salir la factura). Nunca lanza.
            DecisionRestoAlContado restoAlContado = ServicioDelRestoAlContado().DecidirAlFacturar(cabPedido, empresa, pedido);
            bool facturaAlContado = restoAlContado?.AlContado == true;

            // Carlos 01/12/26 (Ley 3/2004): el plazo legal de pago (60 días desde la entrega) también en un pedido suelto. ANTES de
            // escribir nada (traspaso, serie, visto bueno…): con PlazoLegalAceptado = false y por encima, 409 sin tocar el pedido.
            PlazoLegalPago plazoLegal = ComprobarPlazoLegal(cabPedido, empresa, pedido, usuarioAutenticado ?? usuario, opcionesPlazoLegal,
                facturaAlContado ? Constantes.PlazosPago.CONTADO : null);

            // Verificar si hay que traspasar a empresa espejo
            // NOTA: Solo traspasar si NO estamos usando db externo (para evitar doble traspaso
            // cuando se llama desde GestorFacturacionRutas que ya maneja el traspaso)
            var avisosTraspaso = new List<string>();
            if (!dbEsExterno)
            {
                var servicioTraspaso = new Infraestructure.Traspasos.ServicioTraspasoEmpresa(db);
                if (servicioTraspaso.HayQueTraspasar(cabPedido))
                {
                    var resultadoTraspaso = await servicioTraspaso.TraspasarPedidoAEmpresa(
                        cabPedido,
                        Constantes.Empresas.EMPRESA_POR_DEFECTO,
                        Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO,
                        usuario);
                    // Carlos 01/12/26: el prepago sin facturar que se queda en el pedido de origen, dicho a quien factura.
                    avisosTraspaso.AddRange((resultadoTraspaso?.Avisos ?? new List<string>()).Where(a => !string.IsNullOrWhiteSpace(a)));

                    // Actualizar empresa para el stored procedure
                    empresa = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;

                    // IMPORTANTE: Después del traspaso, el objeto cabPedido queda Detached
                    // Debemos recargar el pedido desde la BD para tener los datos actualizados
                    // (especialmente el campo IVA que se actualiza durante el traspaso)
                    cabPedido = db.CabPedidoVtas
                        .Include(p => p.LinPedidoVtas)
                        .Single(p => p.Empresa == empresa && p.Número == pedido);
                }
            }

            // NestoAPI#794: prdCrearFacturaVta solo factura las líneas en albarán (estado 2).
            ValidarLineasParaFacturar(cabPedido, empresa, pedido, usuario);

            if (string.IsNullOrEmpty(cabPedido.IVA))
            {
                throw new FacturacionException(
                    $"El pedido {pedido} no se puede facturar porque falta configurar el campo IVA en la cabecera del pedido",
                    "FACTURACION_IVA_FALTANTE",
                    empresa: empresa,
                    pedido: pedido,
                    usuario: usuario);
            }

            // Nesto#658 (03/12/26): «Al completar el pedido» con líneas sin albarán lo rechaza el procedimiento, pero hasta ahora lo
            // hacía DESPUÉS de que aquí se escribiera en el pedido (serie, CCC, visto bueno, recálculo de líneas): la RowVersion de las
            // líneas cambiaba sin cambiar quién ni cuándo, y Nesto decía luego «modificado por <el último que lo editó>» y daba 409 al
            // guardar. Se mira lo mismo que el procedimiento, en la BD y sin escribir, ANTES de tocar nada.
            ComprobarBloqueoAlCompletarSinEscribir(cabPedido, empresa, pedido, usuario, usuarioAutenticado);

            // Verifactu #39 (Fase C, gate server-side 20/08/26): un ABONO PURO (todas las líneas
            // pendientes en negativo, sin ningún suministro positivo) facturado por una serie
            // normal saldría como F1 negativo sin vinculaciones — con Verifactu operativo no se
            // puede declarar. Como prdCrearFacturaVta solo se llama desde aquí (único call site),
            // el cierre cubre a TODOS los clientes (Nesto viejo incluido) y también el flujo
            // AnadirAPedidoOriginal. Decisión 20/08 (opción b del comentario 18/08 en #39):
            // CORRECCIÓN AUTOMÁTICA — el pedido pasa a su serie rectificativa asociada (NV→RV,
            // CV→RC) y el LIFO de #38 genera las vinculaciones al facturar. La factura MIXTA
            // (devolución + venta nueva, art. 15.2 RD 1619/2012) es F1 lícita CON INDEPENDENCIA
            // del signo del total: no se toca.
            string avisoSerieRectificativa = null;
            // NestoAPI#343 (diagnóstico): qué serie traía y si el gate la corrigió en esta llamada, y a qué hora.
            string serieAlEmpezar = cabPedido.Serie;
            string serieAntesCorreccion = null;
            DateTime? horaCorreccionSerie = null;
            DateTime? horaInicioProcedimiento = null;
            string serieAbono = SerieRectificativaParaAbono(cabPedido.Serie, cabPedido.LinPedidoVtas);

            // NestoAPI#570 (parte 2, decisión de Carlos 30/09/26): la devolución de una venta que
            // sigue en albarán no se factura. Saldría una rectificativa que no puede decir qué
            // factura rectifica y que, una vez emitida, es firme (caso RV2600067: venta de fin de
            // mes en albarán, devolución facturada aparte). Va ANTES del cambio de serie para no
            // dejar nada tocado si no se factura.
            // 16/11/26 (RV2600152/153, Carlos): y tampoco la devolución de lo que el cliente no ha comprado (o ya ha devuelto
            // entero): la rectificativa no tendría factura que rectificar. Misma salida de emergencia.
            if ((serieAbono != null || RegistroSeriesVerifactu.EsSerieRectificativa(cabPedido.Serie))
                && !PermitirDevolucionDeVentaSinFacturar())
            {
                DevolucionNoFacturable devolucion = await DevolucionQueNoSePuedeFacturar(empresa, cabPedido);
                if (devolucion?.Venta != null)
                {
                    throw new FacturacionException(
                        MensajeDevolucionDeVentaSinFacturar(pedido, devolucion.Venta),
                        "FACTURACION_DEVOLUCION_DE_VENTA_SIN_FACTURAR",
                        empresa: empresa,
                        pedido: pedido,
                        usuario: usuario);
                }
                if (devolucion != null)
                {
                    throw new FacturacionException(
                        MensajeDevolucionSinCompra(pedido, cabPedido.Nº_Cliente, devolucion),
                        "FACTURACION_DEVOLUCION_SIN_COMPRA",
                        empresa: empresa,
                        pedido: pedido,
                        usuario: usuario);
                }
            }

            if (serieAbono != null)
            {
                // La serie tiene que existir en la tabla Series de ESTA empresa (RV/RC solo
                // están dadas de alta en la 1): en la espejo no se corrige, se avisa en ELMAH
                // para verlo en la sombra y decidir si se dan de alta allí también.
                int existeSerie = (await db.Database.SqlQuery<int>(
                    "SELECT COUNT(*) FROM Series WHERE Empresa = @p0 AND [Número] = @p1",
                    new SqlParameter("@p0", empresa), new SqlParameter("@p1", serieAbono)).ToListAsync()).Single();
                if (existeSerie > 0)
                {
                    string serieOriginal = cabPedido.Serie?.Trim();
                    _ = db.Modificaciones.Add(new Modificacion
                    {
                        Tabla = "CabPedidoVta",
                        Anterior = $"Pedido {pedido} Serie={serieOriginal}",
                        Nuevo = $"Serie={serieAbono} (abono puro → serie rectificativa, gate Verifactu #39)",
                        Usuario = usuarioAutenticado ?? usuario
                    });
                    cabPedido.Serie = serieAbono;
                    _ = await db.SaveChangesAsync();
                    serieAntesCorreccion = serieOriginal;
                    horaCorreccionSerie = DateTime.Now;
                    avisoSerieRectificativa = $"El pedido {pedido} es un abono puro: se ha facturado por la " +
                        $"serie rectificativa {serieAbono} (antes {serieOriginal}) para declararse a Verifactu " +
                        "como rectificativa con sus vinculaciones.";
                }
                else
                {
                    logService.LogError($"Verifactu #39: el pedido {pedido} (empresa {empresa.Trim()}) es un " +
                        $"abono puro en serie {cabPedido.Serie?.Trim()} pero la serie rectificativa {serieAbono} " +
                        "no está dada de alta en Series para esa empresa: se factura SIN corregir. " +
                        "Valorar dar de alta la serie o revisar el caso.");
                }
            }

            // PREVENTIVO (NestoAPI#276): la ruta del pedido debe existir en Rutas. Si no, el SP
            // prdCrearFacturaVta falla al insertar el apunte en ExtractoCliente (FK_ExtractoCliente_Rutas)
            // y encima deja el @@TRANCOUNT descuadrado (ROLLBACK sin BEGIN), lo que corrompe el estado de
            // la conexión. Cortamos antes con un mensaje accionable en vez del error críptico del SP.
            if (!string.IsNullOrWhiteSpace(cabPedido.Ruta)
                && !await db.Rutas.AnyAsync(r => r.Empresa == empresa && r.Número == cabPedido.Ruta))
            {
                throw new FacturacionException(
                    $"El pedido {pedido} no se puede facturar porque su ruta '{cabPedido.Ruta.Trim()}' no existe en la tabla de Rutas. " +
                    "Corrija la ruta del cliente/pedido antes de facturar.",
                    "FACTURACION_RUTA_INEXISTENTE",
                    empresa: empresa,
                    pedido: pedido,
                    usuario: usuario);
            }

            // AUTO-FIX (pedido 929031, 22/10/26): una CCC en blanco («   ») no es «sin cuenta». El SP la copia tal cual a
            // CabFacturaVta y revienta con FK_CabFacturaVta_CCC, y la comprobación de abajo no la ve (IsNullOrWhiteSpace).
            // Sin cuenta es NULL: se deja así antes de facturar y se apunta.
            if (cabPedido.CCC != null && string.IsNullOrWhiteSpace(cabPedido.CCC))
            {
                cabPedido.CCC = null;
                _ = await db.SaveChangesAsync();
                logService.LogError($"Pedido {pedido} (empresa {empresa.Trim()}): tenía la CCC en blanco y se ha dejado a NULL " +
                    "antes de facturar (FK_CabFacturaVta_CCC).");
            }

            // PREVENTIVO (NestoAPI#304): si la cabecera lleva CCC, debe existir en la tabla CCC
            // para (empresa, cliente, contacto) — el SP copia esos campos tal cual a CabFacturaVta
            // y si la cuenta se borró/renumeró después de crear el pedido revienta con
            // FK_CabFacturaVta_CCC ("No se ha podido crear la cabecera de factura" + ruido de
            // transacciones, familia #291/#296). Cortamos antes con un mensaje accionable.
            // NestoAPI#373: el SP inserta los apuntes de factura con el CONTACTO del pedido y los
            // EFECTOS de cartera con el contacto de COBRO (líneas @ContactoCobro+@CCC de
            // prdCrearFacturaVta), así que el CCC tiene que existir para AMBOS contactos o
            // revienta con FK_ExtractoCliente_CCC a mitad de transacción.
            if (!string.IsNullOrWhiteSpace(cabPedido.CCC))
            {
                string contactoCobro = string.IsNullOrWhiteSpace(cabPedido.ContactoCobro)
                    ? cabPedido.Contacto
                    : cabPedido.ContactoCobro;
                foreach (string contactoValidar in new[] { cabPedido.Contacto, contactoCobro }
                    .Select(c => c?.Trim()).Distinct().ToList())
                {
                    if (!await db.CCCs.AnyAsync(c => c.Empresa == empresa && c.Cliente == cabPedido.Nº_Cliente
                        && c.Contacto.Trim() == contactoValidar && c.Número == cabPedido.CCC))
                    {
                        throw new FacturacionException(
                            $"El pedido {pedido} no se puede facturar porque su cuenta bancaria (CCC '{cabPedido.CCC.Trim()}') " +
                            $"ya no existe para el cliente {cabPedido.Nº_Cliente?.Trim()}/{contactoValidar}. " +
                            "Corrija la cuenta de cobro del pedido antes de facturar.",
                            "FACTURACION_CCC_INEXISTENTE",
                            empresa: empresa,
                            pedido: pedido,
                            usuario: usuario);
                    }
                }
            }

            // PREVENTIVO (NestoAPI#338): el SP rechaza el pedido entero si alguna línea viva no
            // tiene el visto bueno ("Hay lineas que no tienen el visto bueno dado"), lo que
            // bloqueaba ventas de mostrador (caso 922687: el POST fuerza vistoBueno=true desde
            // #45 pero el PUT no, y una ampliación grabó líneas a false). Criterio de Carlos:
            // al facturar, todas las líneas llevan visto bueno. Solo se tocan líneas aún sin
            // albarán (las posteriores no se pueden modificar y además ya facturaron).
            // La facturación de rutas no cambia: su selección ya exige VistoBueno=true.
            List<LinPedidoVta> lineasSinVistoBueno = cabPedido.LinPedidoVtas
                .Where(l => !l.VtoBueno
                    && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE
                    && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                .ToList();
            if (lineasSinVistoBueno.Count > 0)
            {
                foreach (LinPedidoVta lineaSinVistoBueno in lineasSinVistoBueno)
                {
                    lineaSinVistoBueno.VtoBueno = true;
                }
                _ = await db.SaveChangesAsync();
            }

            // NestoAPI#327/#328: validar el NIF que se declarará en la factura (el del cliente
            // PRINCIPAL) contra el censo de la AEAT. Best-effort: un fallo aquí nunca impide
            // facturar durante el periodo de gracia. Con el flag de #328 encendido (a partir
            // del 01/12/2026), un NIF incorrecto BLOQUEA la factura antes de crearla.
            // Solo aplica en la empresa por defecto (caso cliente 9093, 22/07/26): la espejo
            // factura en serie GB, que no tramita Verifactu — ni aviso ni gate.
            Clientes.ResultadoValidacionNif validacionNif = null;
            if (empresa?.Trim() == Constantes.Empresas.EMPRESA_POR_DEFECTO)
            {
                try
                {
                    validacionNif = await servicioValidacionNif.ValidarPrincipal(cabPedido.Nº_Cliente, usuario);
                }
                catch (Exception exValidacionNif)
                {
                    ElmahHelper.Log(new Exception(
                        $"ValidacionNif: fallo al validar el NIF del cliente {cabPedido.Nº_Cliente?.Trim()} " +
                        $"al facturar el pedido {pedido}: {exValidacionNif.Message}", exValidacionNif));
                }
            }
            // 16/12/26: con algo ya albaranado el paquete ha salido: se factura y se avisa (más abajo). Solo se frena sin nada albaranado.
            if (validacionNif?.Estado == Clientes.EstadoValidacionNif.Incorrecto
                && PedidosVenta.Retencion.ReglaRetencionNif.FrenaLaFactura(RetencionNifEncendida(), validacionNif.Estado,
                    cabPedido.LinPedidoVtas.Any(l => l.Estado == Constantes.EstadosLineaVenta.ALBARAN)))
            {
                throw new FacturacionException(
                    $"El pedido {pedido} no se puede facturar: el NIF '{validacionNif.Nif}' del cliente " +
                    $"{cabPedido.Nº_Cliente?.Trim()} no está registrado en el censo de la AEAT " +
                    $"({validacionNif.ResultadoAeat ?? "NO IDENTIFICADO"}). Corrija el NIF en la ficha " +
                    "del cliente (se revalida sola) y vuelva a facturar.",
                    "FACTURACION_NIF_INCORRECTO",
                    empresa: empresa,
                    pedido: pedido,
                    usuario: usuario);
            }

            // PREVENTIVO: Recalcular líneas ANTES de llamar al stored procedure
            // Esto evita errores de descuadre por diferencias de redondeo entre C# y SQL.
            // El recálculo se hace antes porque después del SP (incluso con rollback),
            // las líneas pueden estar temporalmente en estado 4 y el trigger no permite modificarlas.
            bool seAplicoAutoFix = RecalculoPreventivoLineas != null
                ? await RecalculoPreventivoLineas(cabPedido)
                : await RecalcularLineasPedido(db, cabPedido, usuario, usuarioAutenticado);
            if (seAplicoAutoFix)
            {
                System.Diagnostics.Debug.WriteLine($"  → AUTO-FIX PREVENTIVO aplicado para pedido {pedido}");
            }

            // Carlos 15/12/26: lo que hay que decir del resto al contado si no se han podido poner o devolver los plazos.
            string avisoRestoAlContadoNoPuesto = null;
            string avisoRestoAlContadoNoRestaurado = null;
            try
            {
                System.Diagnostics.Debug.WriteLine($"  → Ejecutando prdCrearFacturaVta para pedido {pedido}");

                // Carlos 15/12/26: el resto al contado. prdCrearFacturaVta lee los plazos de la CABECERA, así que se le ponen CONTADO solo
                // para esta factura y se le devuelven los suyos justo después (también si falla): el pedido conserva sus plazos.
                bool plazosCambiados = facturaAlContado && PonerPlazosDeLaFactura(empresa, pedido, restoAlContado, out avisoRestoAlContadoNoPuesto);

                // NestoAPI#364: reintento ante deadlock (1205). prdCrearFacturaVta abre su propia
                // transacción, así que la víctima se revierte ENTERA y reejecutar es seguro. Los
                // SqlParameter se crean DENTRO del intento: no se pueden reutilizar entre comandos.
                string resultadoProcedimiento;
                try
                {
                resultadoProcedimiento = ProcedimientoCrearFacturaVta != null
                    ? await ProcedimientoCrearFacturaVta(empresa, pedido, usuario)
                    : await ReintentosSql.ReintentarSiDeadlockAsync(async () =>
                {
                    SqlParameter empresaParam = new SqlParameter("@Empresa", System.Data.SqlDbType.Char) { Value = empresa };
                    SqlParameter pedidoParam = new SqlParameter("@Pedido", System.Data.SqlDbType.Int) { Value = pedido };
                    SqlParameter fechaEntregaParam = new SqlParameter("@Fecha", System.Data.SqlDbType.DateTime) { Value = DateTime.Today };
                    SqlParameter usuarioParam = new SqlParameter("@Usuario", System.Data.SqlDbType.Char) { Value = usuario };
                    SqlParameter numFactura = new SqlParameter("@NumFactura", SqlDbType.Char, 10) { Direction = ParameterDirection.Output };

                    horaInicioProcedimiento = DateTime.Now;
                    _ = await db.Database.ExecuteSqlCommandAsync(
                        "EXEC prdCrearFacturaVta @Empresa, @Pedido, @Fecha, @NumFactura OUTPUT, @Usuario",
                        empresaParam, pedidoParam, fechaEntregaParam, numFactura, usuarioParam
                    );

                    return numFactura.Value.ToString().Trim();
                });
                }
                finally
                {
                    if (plazosCambiados)
                    {
                        avisoRestoAlContadoNoRestaurado = DevolverPlazosDelPedido(empresa, pedido, restoAlContado);
                    }
                }

                if (seAplicoAutoFix)
                {
                    System.Diagnostics.Debug.WriteLine($"  ✓ AUTO-FIX PREVENTIVO EXITOSO: Factura {resultadoProcedimiento} creada tras recalcular líneas");
                }

                // Novedad 1659 (Carlos 11/12/26): el céntimo entre la factura y lo cobrado por prepagos (#860 liquida el prepago por SU
                // importe) se regulariza como redondeo en la misma operación de facturar. Nunca lanza: si falla, la factura queda como hoy.
                if (!string.IsNullOrWhiteSpace(resultadoProcedimiento))
                {
                    await (RegularizacionCentimoPrepago ?? RegularizarCentimoPrepago)(empresa, resultadoProcedimiento, usuarioAutenticado ?? usuario);
                }

                // Persistir datos fiscales del cliente principal en la factura (Verifactu)
                await PersistirDatosFiscalesFactura(empresa, resultadoProcedimiento, cabPedido);

                // Issue #87: si el pedido era una rectificativa copiada SIN facturar automáticamente,
                // sus vinculaciones esperan en RectificativaPendiente: poblarlas ahora y enviar a
                // Verifactu. Best-effort: nunca rompe la facturación.
                await VincularRectificativaPendiente(empresa, resultadoProcedimiento, pedido);

                // Verifactu #38: rectificativa facturada A MANO en serie RV/RC (pedido negativo
                // creado directamente, sin CopiarFactura ni metadata): la búsqueda LIFO de #37
                // genera las vinculaciones y la deja declarable. Best-effort.
                // NestoAPI#760: si el pedido es el abono de una nota de recogida con factura original, esa factura va primero.
                await VincularRectificativaFacturadaAMano(empresa, resultadoProcedimiento,
                    cabPedido.Serie, cabPedido.Nº_Cliente, pedido);

                // Verifactu (#34): enviar la factura recién creada a la AEAT vía Verifacti.
                // Best-effort: si Verifacti falla, la factura sigue creada y el error queda en ELMAH.
                await EnviarFacturaAVerifactu(empresa, resultadoProcedimiento);

                var respuestaFactura = new CrearFacturaResponseDTO
                {
                    NumeroFactura = resultadoProcedimiento,
                    Empresa = empresa,
                    NumeroPedido = pedido
                };

                respuestaFactura.Avisos.AddRange(avisosTraspaso);
                if (avisoSinNif != null)
                {
                    respuestaFactura.Avisos.Add($"Factura {resultadoProcedimiento}: {avisoSinNif}");
                }

                // Carlos 15/12/26: el resto al contado, dicho a quien factura (y en la respuesta, aditivo).
                AnotarRestoAlContado(respuestaFactura, restoAlContado, plazosCambiados, avisoRestoAlContadoNoPuesto, avisoRestoAlContadoNoRestaurado);

                // Gate Verifactu #39: el que factura tiene que enterarse del cambio de serie.
                if (avisoSerieRectificativa != null)
                {
                    respuestaFactura.Avisos.Add(avisoSerieRectificativa);
                }

                // NestoAPI#327 (periodo de gracia hasta 01/12/2026): la factura SE HA creado,
                // pero el que factura tiene que enterarse de que con Verifactu obligatorio no
                // podría, y el vendedor (CC administración) recibe el correo pidiendo el NIF.
                if (validacionNif?.Estado == Clientes.EstadoValidacionNif.Incorrecto)
                {
                    respuestaFactura.Avisos.Add(
                        $"La factura {resultadoProcedimiento} se ha creado, PERO el NIF '{validacionNif.Nif}' " +
                        $"del cliente {cabPedido.Nº_Cliente?.Trim()} no está registrado en la AEAT " +
                        $"({validacionNif.ResultadoAeat ?? "NO IDENTIFICADO"}). Con este NIF " +
                        "no se puede declarar bien a Verifactu. Se ha enviado un correo al " +
                        "vendedor (con copia a Administración) para pedir el NIF correcto.");
                    try
                    {
                        await notificadorNif.Enviar(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                            cabPedido.Nº_Cliente, $"la factura {resultadoProcedimiento}", esFactura: true,
                            nif: validacionNif.Nif, nombre: validacionNif.Nombre,
                            resultadoAeat: validacionNif.ResultadoAeat,
                            usuario: usuarioAutenticado ?? usuario);
                    }
                    catch (Exception exCorreoNif)
                    {
                        ElmahHelper.Log(new Exception(
                            $"ValidacionNif: no se pudo enviar el correo de NIF incorrecto del cliente " +
                            $"{cabPedido.Nº_Cliente?.Trim()} (factura {resultadoProcedimiento}): {exCorreoNif.Message}", exCorreoNif));
                    }
                }

                // NestoAPI#593: la primera factura de venta normal de la campaña genera el cheque regalo. Best-effort:
                // la factura ya está creada y nunca se tumba por esto.
                await AnadirChequeRegalo(generadorChequesRegalo, respuestaFactura, cabPedido.Nº_Cliente, DateTime.Today,
                    usuarioAutenticado ?? usuario, avisadorChequesRegalo, avisadorPushChequesRegalo);

                // NestoAPI#613: si el pedido llevaba un cupón de evento, queda apuntada la factura donde se usó. Best-effort.
                await ApuntarFacturaDeUsoCupon(empresaOriginal, empresa, pedido, resultadoProcedimiento);

                // Carlos 01/12/26: por encima del plazo legal, el bloque en la respuesta y apuntada para el resumen del día. Best-effort.
                AnotarPlazoLegal(respuestaFactura, cabPedido, plazoLegal, opcionesPlazoLegal, usuarioAutenticado ?? usuario);

                return respuestaFactura;
            }
            catch (SqlException sqlEx)
            {
                // NestoAPI#343 (solo diagnóstico): si es el «gasto sin centro de coste», foto de PreContabilidad por una
                // conexión aparte y un error informativo en ELMAH. No lanza nunca ni cambia lo que sigue.
                await RegistrarDiagnosticoGastoSinCentroCoste(sqlEx, new ContextoFalloGastoSinCentroCoste
                {
                    Empresa = empresa,
                    Pedido = pedido,
                    Usuario = usuarioAutenticado ?? usuario,
                    SerieAlEmpezar = serieAlEmpezar,
                    HuboCorreccionSerie = horaCorreccionSerie.HasValue,
                    SerieAntesCorreccion = serieAntesCorreccion,
                    SerieDespuesCorreccion = horaCorreccionSerie.HasValue ? serieAbono : null,
                    HoraCorreccionSerie = horaCorreccionSerie,
                    HoraInicioProcedimiento = horaInicioProcedimiento,
                    HoraFallo = DateTime.Now
                }).ConfigureAwait(false);

                // NestoAPI#915: el procedimiento dice «tiene marcado el servir junto», pero lo que bloquea es el modo de
                // facturación «Al completar el pedido». Se traduce, con cuántas líneas quedan sin albarán (las de cabPedido,
                // ya cargadas: el procedimiento sale antes de tocar nada). Sin el SqlException dentro, para que Facturar rutas
                // (que encadena los mensajes internos) no vuelva a enseñar el texto engañoso; el original va en los datos.
                if (ReglaBloqueoModoFacturacion.EsBloqueoAlCompletar(sqlEx.Message))
                {
                    throw new FacturacionException(
                        MensajeBloqueoAlCompletar(cabPedido, usuarioAutenticado ?? usuario),
                        ReglaBloqueoModoFacturacion.CODIGO,
                        empresa: empresa,
                        pedido: pedido,
                        usuario: usuario)
                        .WithData("SqlErrorNumber", sqlEx.Number)
                        .WithData("StoredProcedure", "prdCrearFacturaVta")
                        .WithData("MensajeProcedimiento", sqlEx.Message)
                        .AsWarning()
                        .ConRegistroEnLog();
                }

                throw new FacturacionException(
                    // NestoAPI#794: el pedido en el mensaje (es lo que se ve en ELMAH; el cuerpo de la petición no queda).
                    $"Error al ejecutar el procedimiento almacenado de facturación del pedido {pedido} (empresa {empresa?.Trim()}): {sqlEx.Message}",
                    "FACTURACION_STORED_PROCEDURE_ERROR",
                    sqlEx,
                    empresa: empresa,
                    pedido: pedido,
                    usuario: usuario)
                    .WithData("SqlErrorNumber", sqlEx.Number)
                    .WithData("StoredProcedure", "prdCrearFacturaVta")
                    .WithData("SeAplicoAutoFixPreventivo", seAplicoAutoFix)
                    // 28/09/26 (Carlos): un pedido que no se deja facturar tiene que verse en ELMAH aunque sea un 400
                    // de negocio; hasta hoy solo lo veía quien facturaba y había que reenviarlo a mano.
                    .ConRegistroEnLog();
            }
            catch (Exception ex)
            {
                throw new FacturacionException(
                    $"Error inesperado al crear la factura del pedido {pedido}: {ex.Message}",
                    "FACTURACION_ERROR_INESPERADO",
                    ex,
                    empresa: empresa,
                    pedido: pedido,
                    usuario: usuario)
                    .WithData("SeAplicoAutoFixPreventivo", seAplicoAutoFix);
            }
        }

        /// <summary>
        /// Novedad 1659: el céntimo del prepago, con EL núcleo de los redondeos del extracto, en un contexto APARTE (no graba nada pendiente
        /// del de la facturación ni lo descarta si falla). Si este contexto o el ambiente tienen una transacción abierta, no se toca (un
        /// prdContabilizar que falla deshace la transacción entera y se llevaría la factura). Nunca lanza.
        /// </summary>
        private async Task RegularizarCentimoPrepago(string empresa, string factura, string usuario)
        {
            try
            {
                bool hayTransaccion = db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null;
                using (var dbCentimo = new NVEntities())
                {
                    var repositorio = new ExtractosCliente.RepositorioRegularizacionCentimosSql(dbCentimo) { TransaccionDeFuera = () => hayTransaccion };
                    _ = await new ExtractosCliente.ServicioRegularizacionCentimos(repositorio)
                        .RegularizarCentimoPrepago(empresa, factura, usuario).ConfigureAwait(true);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ExtractosCliente.ServicioRegularizacionCentimos.PREFIJO} Factura {factura}: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// Carlos 01/12/26: el plazo legal de la factura que va a salir (las líneas en albarán; null si no se comprueba, no hay nada, es un
        /// abono o el pedido está «al completar» con líneas sin albarán, que el procedimiento va a rechazar). Si supera y el usuario dijo
        /// que NO lo acepta (PlazoLegalAceptado = false), 409 PLAZO_LEGAL_SIN_ACEPTAR con el bloque. Lo demás nunca lanza.
        /// </summary>
        /// <param name="plazosPagoFactura">Carlos 15/12/26: los plazos con los que va a salir la factura si no son los del pedido (el resto al
        /// contado); null = los del pedido.</param>
        internal PlazoLegalPago ComprobarPlazoLegal(CabPedidoVta cabPedido, string empresa, int pedido, string usuario, OpcionesPlazoLegalFactura opciones,
            string plazosPagoFactura = null)
        {
            if (opciones?.Comprobar != true || cabPedido == null
                || (cabPedido.MantenerJunto && ReglaBloqueoModoFacturacion.LineasSinAlbaran(cabPedido.LinPedidoVtas) > 0))
            {
                return null;
            }
            PlazoLegalPago plazoLegal = CalculoPlazoLegalPedido.CalcularParaPedido(LectorPlazoLegal, empresa,
                plazosPagoFactura == null ? cabPedido : CopiaConPlazos(cabPedido, plazosPagoFactura),
                CalculoPlazoLegalPedido.LineasEnAlbaran(cabPedido.LinPedidoVtas), Hoy());
            if (plazoLegal?.Supera == true && opciones.Aceptado == false)
            {
                throw ReglaPlazoLegalPago.SinAceptar(plazoLegal, empresa, pedido, usuario);
            }
            return plazoLegal;
        }

        /// <summary>Carlos 15/12/26: el resto al contado (lecturas y cambio de plazos). Sustituible en los tests; null = el de verdad con este contexto.</summary>
        internal ServicioRestoAlContado ServicioRestoAlContado { get; set; }

        private ServicioRestoAlContado ServicioDelRestoAlContado() => ServicioRestoAlContado ?? new ServicioRestoAlContado(new RepositorioRestoAlContadoSql(db));

        /// <summary>Lo que el plazo legal necesita de la cabecera, con otros plazos (no se toca la cabecera, que está en el contexto).</summary>
        internal static CabPedidoVta CopiaConPlazos(CabPedidoVta cabPedido, string plazosPago) => new CabPedidoVta
        {
            Empresa = cabPedido.Empresa,
            Número = cabPedido.Número,
            Nº_Cliente = cabPedido.Nº_Cliente,
            Contacto = cabPedido.Contacto,
            ContactoCobro = cabPedido.ContactoCobro,
            Forma_Pago = cabPedido.Forma_Pago,
            PlazosPago = plazosPago,
            FijarPrimerVto = cabPedido.FijarPrimerVto,
            Primer_Vencimiento = cabPedido.Primer_Vencimiento,
            MantenerJunto = cabPedido.MantenerJunto,
            ModoFacturacion = cabPedido.ModoFacturacion
        };

        /// <summary>
        /// Carlos 15/12/26: CONTADO en la cabecera, solo para la factura que va a salir. Si no se puede, ELMAH y la factura sale con los
        /// plazos del pedido, como hoy (aviso para quien factura).
        /// </summary>
        private bool PonerPlazosDeLaFactura(string empresa, int pedido, DecisionRestoAlContado decision, out string aviso)
        {
            aviso = null;
            try
            {
                ServicioDelRestoAlContado().CambiarPlazos(empresa, pedido, Constantes.PlazosPago.CONTADO);
                return true;
            }
            catch (Exception ex)
            {
                aviso = $"Lo que le quedaba por facturar al pedido {pedido} ({ReglaRestoAlContado.Euros(decision?.ImporteQueQuedaba ?? 0)}) no llega al " +
                    $"mínimo de los plazos {decision?.PlazosPedido}, pero no se han podido poner al contado y se ha facturado con esos plazos.";
                ElmahHelper.Log(new Exception($"[Resto al contado] Pedido {pedido} (empresa {empresa?.Trim()}): no se han podido poner los plazos " +
                    $"{Constantes.PlazosPago.CONTADO} para facturar; sale con {decision?.PlazosPedido}: {ex.Message}", ex));
                return false;
            }
        }

        /// <summary>Carlos 15/12/26: devuelve al pedido sus plazos tras la factura (también si ha fallado). Nunca lanza: devuelve el aviso si no puede.</summary>
        private string DevolverPlazosDelPedido(string empresa, int pedido, DecisionRestoAlContado decision)
        {
            try
            {
                ServicioDelRestoAlContado().CambiarPlazos(empresa, pedido, decision.PlazosPedido);
                return null;
            }
            catch (Exception ex)
            {
                string aviso = $"Al pedido {pedido} se le pusieron los plazos {Constantes.PlazosPago.CONTADO} para facturar el resto y no se le han " +
                    $"podido devolver los suyos ({decision.PlazosPedido}): póngaselos a mano.";
                ElmahHelper.Log(new Exception($"[Resto al contado] {aviso} (empresa {empresa?.Trim()}): {ex.Message}", ex));
                return aviso;
            }
        }

        /// <summary>Carlos 15/12/26: el aviso y el bloque del resto al contado en la respuesta de la factura. Nunca lanza.</summary>
        internal static void AnotarRestoAlContado(CrearFacturaResponseDTO respuesta, DecisionRestoAlContado decision, bool facturadaAlContado,
            string avisoNoPuesto, string avisoNoRestaurado)
        {
            if (respuesta == null || decision == null)
            {
                return;
            }
            if (facturadaAlContado)
            {
                string texto = ReglaRestoAlContado.TextoFactura(respuesta.NumeroFactura, respuesta.NumeroPedido, decision);
                respuesta.RestoAlContado = new RestoAlContadoFactura
                {
                    Pedido = respuesta.NumeroPedido,
                    PlazosPedido = decision.PlazosPedido,
                    PlazosFactura = Constantes.PlazosPago.CONTADO,
                    ImporteMinimo = decision.ImporteMinimo,
                    ImporteQueQuedaba = decision.ImporteQueQuedaba,
                    AceptadoPor = decision.Aceptacion?.Usuario,
                    AceptadoEl = decision.Aceptacion?.Fecha ?? DateTime.MinValue,
                    Texto = texto
                };
                respuesta.Avisos.Add(texto);
                respuesta.AvisosRestoAlContado.Add(texto);
            }
            foreach (string aviso in new[] { decision.AvisoNoSePuede, avisoNoPuesto, avisoNoRestaurado })
            {
                if (!string.IsNullOrWhiteSpace(aviso))
                {
                    string conFactura = $"Factura {respuesta.NumeroFactura?.Trim()}: {aviso}";
                    respuesta.Avisos.Add(conFactura);
                    respuesta.AvisosRestoAlContado.Add(conFactura);
                }
            }
        }

        /// <summary>
        /// Carlos 01/12/26: la factura ya está hecha. Si supera el plazo legal: el bloque en la respuesta, un aviso para quien factura y
        /// apuntada para el resumen del día a Administración (con su origen y si se aceptó). Nunca lanza.
        /// </summary>
        internal void AnotarPlazoLegal(CrearFacturaResponseDTO respuesta, CabPedidoVta cabPedido, PlazoLegalPago plazoLegal,
            OpcionesPlazoLegalFactura opciones, string usuario)
        {
            if (plazoLegal?.Supera != true || respuesta == null)
            {
                return;
            }
            respuesta.PlazoLegal = plazoLegal;
            bool aceptado = opciones?.Aceptado == true;
            respuesta.Avisos.Add($"Factura {respuesta.NumeroFactura}: {plazoLegal.Texto} " + (aceptado
                ? "Lo ha aceptado usted: Administración lo verá en el resumen del día."
                : "Facturado sin confirmación: Administración lo verá en el resumen del día."));
            try
            {
                var fila = new FilaAvisoPlazoLegal
                {
                    Origen = opciones?.Origen ?? OrigenesPlazoLegal.PEDIDO_SUELTO,
                    Pedido = respuesta.NumeroPedido,
                    Empresa = respuesta.Empresa?.Trim(),
                    Cliente = cabPedido?.Nº_Cliente?.Trim(),
                    Contacto = cabPedido?.Contacto?.Trim(),
                    Factura = respuesta.NumeroFactura?.Trim(),
                    AlbaranMasAntiguo = plazoLegal.AlbaranMasAntiguo,
                    FechaEntregaMasAntigua = plazoLegal.FechaEntregaMasAntigua,
                    UltimoVencimiento = plazoLegal.UltimoVencimiento,
                    Dias = plazoLegal.Dias,
                    DiasDeExceso = plazoLegal.DiasDeExceso,
                    PlazosPago = plazoLegal.PlazosPago,
                    FormaPago = plazoLegal.FormaPago,
                    Confirmado = aceptado,
                    AceptadoPor = usuario,
                    AceptadoEl = DateTime.Now,
                    Vendedor = cabPedido?.Vendedor?.Trim()
                };
                try
                {
                    fila.Nombre = CargarCliente(cabPedido.Empresa, cabPedido.Nº_Cliente, cabPedido.Contacto)?.Nombre?.Trim();
                }
                catch (Exception exNombre)
                {
                    ElmahHelper.Log(new Exception($"[Plazo legal] No se ha podido leer el nombre del cliente {fila.Cliente}/{fila.Contacto}: {exNombre.Message}", exNombre));
                }
                ApuntarPlazoLegal(fila, usuario);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Plazo legal] La factura {respuesta.NumeroFactura} supera el plazo legal de pago ({plazoLegal.Dias} días) y no se ha podido apuntar para el resumen del día a Administración: {ex.Message}", ex));
            }
        }

        /// <summary>Carlos 01/12/26: el permiso de «Facturar lo servido» de quien factura (para el mensaje de #915). Sustituible en los tests.</summary>
        internal Func<string, bool> PermisoFacturarLoServido { get; set; } =
            usuario => FacturarLoServido.PermisoFacturarLoServido.Tiene(Constantes.Empresas.EMPRESA_POR_DEFECTO, usuario);

        /// <summary>
        /// Carlos 01/12/26: ¿los plazos del pedido son de la ficha (CondPagoClientes del contacto de cobro)? Para saber si «Por entregas»
        /// está permitido. Null (siempre en producción) = una consulta con este contexto. Devolver null = no se sabe.
        /// </summary>
        internal Func<CabPedidoVta, bool?> PlazosSonDeLaFicha { get; set; }

        /// <summary>
        /// NestoAPI#915 y Carlos 01/12/26: el mensaje del bloqueo «Al completar el pedido» con el camino real: «Facturar lo servido» si
        /// quien factura tiene el permiso (si no, que se lo pida a Facturación) y «Por entregas» solo si está permitido para el pedido.
        /// Solo en el camino del error (una lectura del permiso y otra de CondPagoClientes). Nunca lanza.
        /// </summary>
        internal string MensajeBloqueoAlCompletar(CabPedidoVta cabPedido, string usuario)
        {
            int lineas = ReglaBloqueoModoFacturacion.LineasSinAlbaran(cabPedido?.LinPedidoVtas);
            bool permiso = false;
            try
            {
                permiso = PermisoFacturarLoServido(usuario);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[#915] No se ha podido leer el permiso {FacturarLoServido.PermisoFacturarLoServido.CLAVE} de {usuario}: {ex.Message}", ex));
            }
            bool? plazosDeLaFicha = null;
            try
            {
                plazosDeLaFicha = PlazosSonDeLaFicha != null ? PlazosSonDeLaFicha(cabPedido) : LeerPlazosSonDeLaFicha(cabPedido);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[#915] No se ha podido saber si los plazos del pedido {cabPedido?.Número} son de la ficha: {ex.Message}", ex));
            }
            return ReglaBloqueoModoFacturacion.Mensaje(lineas, permiso, ReglaBloqueoModoFacturacion.PorEntregasPermitido(cabPedido, plazosDeLaFicha));
        }

        /// <summary>
        /// Nesto#658: ¿rechazará prdCrearFacturaVta el pedido por «Al completar el pedido»? La misma condición que el procedimiento
        /// (<c>MantenerJunto = 1</c> y alguna línea con <c>Estado &lt; 2</c>), leída de la BD: con el contexto compartido (rutas, copia de
        /// pedidos) lo que hay en memoria puede ser de antes de albaranar. Sustituible en los tests.
        /// </summary>
        internal Func<string, int, bool> BloqueoAlCompletarEnBd { get; set; }

        /// <summary>
        /// Nesto#658: si el procedimiento va a rechazar el pedido por «Al completar el pedido», el mismo error que daría (#915, con el
        /// camino real) ANTES de escribir nada en el pedido. Si no se puede leer, sigue: el procedimiento es la última barrera.
        /// </summary>
        internal void ComprobarBloqueoAlCompletarSinEscribir(CabPedidoVta cabPedido, string empresa, int pedido, string usuario, string usuarioAutenticado)
        {
            bool bloquea;
            try
            {
                bloquea = (BloqueoAlCompletarEnBd ?? LeerBloqueoAlCompletar)(empresa, pedido);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Nesto#658] No se ha podido comprobar antes de facturar si el pedido {pedido} está «Al completar» con " +
                    $"líneas sin albarán (lo dirá el procedimiento): {ex.Message}", ex));
                return;
            }
            if (!bloquea)
            {
                return;
            }
            throw new FacturacionException(
                MensajeBloqueoAlCompletar(cabPedido, usuarioAutenticado ?? usuario),
                ReglaBloqueoModoFacturacion.CODIGO,
                empresa: empresa,
                pedido: pedido,
                usuario: usuario)
                .WithData("StoredProcedure", "prdCrearFacturaVta")
                .WithData("Comprobacion", "Antes de escribir en el pedido (Nesto#658)")
                .AsWarning()
                .ConRegistroEnLog();
        }

        private bool LeerBloqueoAlCompletar(string empresa, int pedido)
        {
            short albaran = Constantes.EstadosLineaVenta.ALBARAN;
            bool mantenerJunto = db.CabPedidoVtas.Where(c => c.Empresa == empresa && c.Número == pedido)
                .Select(c => c.MantenerJunto).FirstOrDefault();
            return mantenerJunto && db.LinPedidoVtas.Any(l => l.Empresa == empresa && l.Número == pedido && l.Estado < albaran);
        }

        private bool? LeerPlazosSonDeLaFicha(CabPedidoVta pedido)
        {
            if (pedido == null)
            {
                return null;
            }
            string contactoCobro = string.IsNullOrWhiteSpace(pedido.ContactoCobro) ? pedido.Contacto : pedido.ContactoCobro;
            return db.CondPagoClientes.Any(c => c.Empresa == pedido.Empresa && c.Nº_Cliente == pedido.Nº_Cliente
                && c.Contacto == contactoCobro && c.PlazosPago == pedido.PlazosPago);
        }

        /// <summary>
        /// NestoAPI#898 (solo tests): sustituye la lectura de la regla de la P.O. entera (empresa, pedido → datos o null).
        /// <c>null</c> (siempre en producción) = <see cref="LectorPOEnteraSql"/> con este contexto.
        /// </summary>
        internal Func<string, int, Task<DatosPOEnteraPedido>> LectorPOEntera { get; set; }

        /// <summary>
        /// Factura CV2600877 (solo tests): sustituye la lectura de las fichas principales del cliente. <c>null</c> (siempre en producción)
        /// = <see cref="ReglaDatosFiscalesParaFacturar.LeerAsync"/> con este contexto.
        /// </summary>
        internal Func<string, Task<List<FichaFiscalPrincipal>>> LectorFichasPrincipales { get; set; }

        /// <summary>
        /// Factura CV2600877 (21/12/26): 400 si la ficha principal no tiene nombre fiscal, o no hay ninguna o hay varias (los dos últimos con
        /// el código y el mensaje que ya daba <see cref="PersistirDatosFiscalesFactura"/>, ahora antes de crear la factura). Sin NIF (22/12/26),
        /// 400 si la factura es completa (<see cref="ReglaDatosFiscalesParaFacturar.ExigeNif"/>); si es una rectificativa o un abono puro, o va
        /// a la espejo, devuelve el aviso (y lo apunta en ELMAH). Si no se puede leer, sigue: después de crearla,
        /// PersistirDatosFiscalesFactura sigue mirando lo de las fichas principales.
        /// </summary>
        internal async Task<string> ComprobarDatosFiscales(CabPedidoVta cabPedido, string empresa, int pedido, string usuario)
        {
            List<FichaFiscalPrincipal> fichas;
            try
            {
                fichas = LectorFichasPrincipales != null
                    ? await LectorFichasPrincipales(cabPedido.Nº_Cliente)
                    : await ReglaDatosFiscalesParaFacturar.LeerAsync(db, cabPedido.Nº_Cliente);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Datos fiscales al facturar] No se ha podido leer la ficha principal del cliente {cabPedido.Nº_Cliente?.Trim()} " +
                    $"del pedido {pedido}: se comprueba después de facturar. {ex.Message}", ex));
                return null;
            }
            // Antes del cambio de serie del abono puro (#39), que viene después: el abono puro también cuenta como rectificativa.
            bool esRectificativa = RegistroSeriesVerifactu.EsSerieRectificativa(cabPedido.Serie)
                || SerieRectificativaParaAbono(cabPedido.Serie, cabPedido.LinPedidoVtas) != null;
            bool exigeNif = ReglaDatosFiscalesParaFacturar.ExigeNif(empresa, cabPedido.IVA, esRectificativa);
            DecisionDatosFiscalesFactura decision = ReglaDatosFiscalesParaFacturar.Decidir(cabPedido.Nº_Cliente, fichas, exigeNif);
            if (!decision.SePuedeFacturar)
            {
                throw new FacturacionException(decision.Motivo, decision.Codigo, empresa: empresa, pedido: pedido, usuario: usuario);
            }
            if (decision.AvisoSinNif != null)
            {
                ElmahHelper.Log(new Exception($"[Factura sin NIF] Pedido {pedido} (empresa {empresa?.Trim()}): {decision.AvisoSinNif}"));
            }
            return decision.AvisoSinNif;
        }

        /// <summary>NestoAPI#898: 400 con el motivo si la P.O. del pedido no se puede facturar entera (ver <see cref="ReglaPOEntera"/>).</summary>
        internal async Task ComprobarPOEntera(CabPedidoVta cabPedido, string empresa, int pedido, string usuario)
        {
            if (cabPedido == null || !ReglaPOEntera.Aplica(cabPedido.SuPedido) || !InterruptorPOSoloEntera.Activo)
            {
                return;
            }
            DatosPOEnteraPedido datos;
            try
            {
                datos = LectorPOEntera != null
                    ? await LectorPOEntera(empresa, pedido)
                    : (await LectorPOEnteraSql.LeerAsync(db, empresa, new[] { pedido })).TryGetValue(pedido, out DatosPOEnteraPedido leido) ? leido : null;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[P.O. entera #898] No se ha podido comprobar la P.O. del pedido {pedido}: lo comprueba el procedimiento. {ex.Message}", ex));
                return;
            }
            string motivo = ReglaPOEntera.MotivoNoSePuedeFacturar(datos);
            if (motivo != null)
            {
                throw new FacturacionException(motivo, ReglaPOEntera.CODIGO, empresa: empresa, pedido: pedido, usuario: usuario);
            }
        }

        /// <summary>
        /// NestoAPI#794: el pedido existe y su cabecera tiene cliente y vendedor (prdCrearFacturaVta los copia tal cual a
        /// CabFacturaVta). Si no, 400 con un mensaje que diga qué falta.
        /// </summary>
        internal static void ValidarCabeceraParaFacturar(CabPedidoVta cabPedido, string empresa, int pedido, string usuario)
        {
            if (cabPedido == null)
            {
                throw new FacturacionException(
                    $"El pedido {pedido} no existe en la empresa {empresa?.Trim()}",
                    "FACTURACION_PEDIDO_INEXISTENTE",
                    empresa: empresa,
                    pedido: pedido,
                    usuario: usuario);
            }
            if (string.IsNullOrWhiteSpace(cabPedido.Nº_Cliente))
            {
                throw new FacturacionException(
                    $"El pedido {pedido} no tiene cliente",
                    "FACTURACION_PEDIDO_SIN_CLIENTE",
                    empresa: empresa,
                    pedido: pedido,
                    usuario: usuario);
            }
            if (string.IsNullOrWhiteSpace(cabPedido.Vendedor))
            {
                throw new FacturacionException(
                    $"El pedido {pedido} no tiene vendedor",
                    "FACTURACION_PEDIDO_SIN_VENDEDOR",
                    empresa: empresa,
                    pedido: pedido,
                    usuario: usuario);
            }
        }

        /// <summary>
        /// NestoAPI#794: el pedido tiene alguna línea en albarán (estado 2), que es lo único que factura prdCrearFacturaVta
        /// (las que están en curso las albaranea antes quien llama: rutas, Amazon, copia de pedidos, eventos…). Si en memoria
        /// no hay ninguna se pregunta a la BD: con el contexto compartido las líneas pueden estar cargadas de antes de que
        /// prdCrearAlbaránVta las pasara a albarán (EF no refresca lo que ya sigue), y el Any va siempre a la BD.
        /// </summary>
        internal void ValidarLineasParaFacturar(CabPedidoVta cabPedido, string empresa, int pedido, string usuario)
        {
            short albaran = Constantes.EstadosLineaVenta.ALBARAN;
            bool enMemoria = cabPedido?.LinPedidoVtas != null && cabPedido.LinPedidoVtas.Any(l => l.Estado == albaran);
            if (!enMemoria && !db.LinPedidoVtas.Any(l => l.Empresa == empresa && l.Número == pedido && l.Estado == albaran))
            {
                throw new FacturacionException(
                    $"El pedido {pedido} no tiene líneas que facturar",
                    "FACTURACION_PEDIDO_SIN_LINEAS",
                    empresa: empresa,
                    pedido: pedido,
                    usuario: usuario);
            }
        }

        /// <summary>
        /// NestoAPI#343 (solo diagnóstico): delega en <see cref="DiagnosticoGastoSinCentroCoste"/>, que ya filtra por
        /// el mensaje y nunca lanza; el try es la segunda red para que el error original llegue siempre intacto.
        /// </summary>
        internal async Task RegistrarDiagnosticoGastoSinCentroCoste(Exception error, ContextoFalloGastoSinCentroCoste contexto)
        {
            try
            {
                if (DiagnosticoGastoSinCentroCoste != null)
                {
                    _ = await DiagnosticoGastoSinCentroCoste.RegistrarSiProcede(error, contexto).ConfigureAwait(false);
                }
            }
            catch
            {
                // Diagnóstico: jamás tumba ni cambia la facturación.
            }
        }

        /// <summary>
        /// NestoAPI#593: si la factura genera el cheque regalo de la campaña, el aviso va a quien factura y el correo
        /// al cliente (diciendo a quien factura si le ha llegado). Un fallo (tablas sin crear, red, SMTP…) va a ELMAH
        /// y la factura sigue adelante: ya está creada. El correo que no salga lo manda la reconciliación de la noche.
        /// </summary>
        /// <summary>
        /// NestoAPI#613: apunta en Cupones la factura del pedido donde se usó el cupón. Solo si el pedido lleva la línea del cupón
        /// (si no, ni una consulta). Un fallo va a ELMAH y la factura sigue: ya está creada.
        /// </summary>
        private async Task ApuntarFacturaDeUsoCupon(string empresaPedido, string empresaFactura, int pedido, string factura)
        {
            try
            {
                string productoCupon = Cupones.ReglasCupon.ProductoCupon;
                bool llevaCupon = await db.LinPedidoVtas.AnyAsync(l => l.Número == pedido && l.Producto == productoCupon).ConfigureAwait(false);
                if (llevaCupon)
                {
                    _ = await new Cupones.RepositorioCupones(db, productoCupon)
                        .ApuntarFacturaDeUso(empresaPedido?.Trim(), pedido, empresaFactura?.Trim(), factura?.Trim()).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cupones #613] La factura {factura} está creada, pero no se ha podido apuntar en el cupón del pedido {pedido}: {ex.Message}", ex));
            }
        }

        internal static async Task AnadirChequeRegalo(ChequesRegalo.IGeneradorChequesRegalo generador,
            CrearFacturaResponseDTO respuesta, string cliente, DateTime fechaFactura, string usuario,
            ChequesRegalo.IAvisadorChequesRegalo avisador = null,
            Lazy<ChequesRegalo.IAvisadorPushChequesRegalo> avisadorPush = null,
            ChequesRegalo.IGeneradorCartaChequeRegalo generadorCarta = null)
        {
            if (generador == null || respuesta == null)
            {
                return;
            }
            List<string> avisos;
            try
            {
                avisos = await generador.GenerarPorFactura(respuesta.Empresa?.Trim(), respuesta.NumeroFactura?.Trim(),
                    cliente?.Trim(), fechaFactura, usuario).ConfigureAwait(false) ?? new List<string>();
                respuesta.Avisos.AddRange(avisos);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cheques regalo #593] No se pudo generar el cheque de la factura " +
                    $"{respuesta.NumeroFactura?.Trim()} (cliente {cliente?.Trim()}): {ex.Message}", ex));
                return;
            }
            if (!avisos.Any())
            {
                return;
            }
            List<ChequesRegalo.AvisoChequeRegalo> avisosCorreo = await AvisarChequeRegaloPorCorreo(avisador, respuesta, cliente).ConfigureAwait(false);
            // NestoAPI#838: la carta en papel de cada cheque de esta factura (como el correo); la imprime quien imprime la factura
            AnadirCartasChequeRegalo(respuesta, cliente, avisosCorreo, generadorCarta ?? new ChequesRegalo.GeneradorPdfCartaChequeRegalo());
            // NestoAPI#593 (TNV): justo después del correo, la push a la app de la clienta (si la tiene)
            await AvisarChequeRegaloPorPush(avisadorPush, respuesta, cliente).ConfigureAwait(false);
        }

        private static async Task AvisarChequeRegaloPorPush(Lazy<ChequesRegalo.IAvisadorPushChequesRegalo> avisadorPush,
            CrearFacturaResponseDTO respuesta, string cliente)
        {
            if (avisadorPush == null)
            {
                return;
            }
            try
            {
                if (await avisadorPush.Value.AvisarCliente(cliente?.Trim()).ConfigureAwait(false) > 0)
                {
                    respuesta.Avisos.Add("Le ha llegado también un aviso del cheque a la app de la tienda.");
                }
            }
            catch (Exception ex)
            {
                // Sin aviso a quien factura: lo vuelve a intentar el job de la mañana
                ElmahHelper.Log(new Exception($"[Cheques regalo #593] No se pudo mandar la push del cheque de la factura " +
                    $"{respuesta.NumeroFactura?.Trim()} (cliente {cliente?.Trim()}): {ex.Message}", ex));
            }
        }

        /// <summary>Los avisos del correo (con lo que necesita la carta, NestoAPI#838); vacía si no hay avisador o ha fallado.</summary>
        private static async Task<List<ChequesRegalo.AvisoChequeRegalo>> AvisarChequeRegaloPorCorreo(ChequesRegalo.IAvisadorChequesRegalo avisador,
            CrearFacturaResponseDTO respuesta, string cliente)
        {
            var avisos = new List<ChequesRegalo.AvisoChequeRegalo>();
            if (avisador == null)
            {
                return avisos;
            }
            try
            {
                foreach (ChequesRegalo.AvisoChequeRegalo aviso in await avisador.AvisarCliente(cliente?.Trim()).ConfigureAwait(false)
                    ?? new List<ChequesRegalo.AvisoChequeRegalo>())
                {
                    if (aviso == null)
                    {
                        continue;
                    }
                    avisos.Add(aviso);
                    if (!string.IsNullOrEmpty(aviso.TextoParaQuienFactura))
                    {
                        respuesta.Avisos.Add(aviso.TextoParaQuienFactura);
                    }
                }
            }
            catch (Exception ex)
            {
                respuesta.Avisos.Add("No se ha podido mandar el correo del cheque (se vuelve a intentar esta noche): si puedes, avísale tú.");
                ElmahHelper.Log(new Exception($"[Cheques regalo #593] No se pudo mandar el correo del cheque de la factura " +
                    $"{respuesta.NumeroFactura?.Trim()} (cliente {cliente?.Trim()}): {ex.Message}", ex));
            }
            return avisos;
        }

        /// <summary>
        /// NestoAPI#838: las cartas en papel de los cheques de esta factura, en CartasChequeRegalo de la respuesta. Si una no se
        /// puede generar, ELMAH y la factura sigue (sin carta).
        /// </summary>
        private static void AnadirCartasChequeRegalo(CrearFacturaResponseDTO respuesta, string cliente,
            List<ChequesRegalo.AvisoChequeRegalo> avisos, ChequesRegalo.IGeneradorCartaChequeRegalo generadorCarta)
        {
            try
            {
                List<CartaChequeRegaloDTO> cartas = ChequesRegalo.CartasChequeRegalo.Crear(avisos, respuesta, cliente, generadorCarta, ElmahHelper.Log);
                if (!cartas.Any())
                {
                    return;
                }
                if (respuesta.CartasChequeRegalo == null)
                {
                    respuesta.CartasChequeRegalo = new List<CartaChequeRegaloDTO>();
                }
                respuesta.CartasChequeRegalo.AddRange(cartas);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cheques regalo #838] No se han podido preparar las cartas del cheque de la factura " +
                    $"{respuesta.NumeroFactura?.Trim()}: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// NestoAPI#593 (aviso): la nota al pie de la factura que generó un cheque regalo (aún sin canjear y en plazo).
        /// Null si no generó ninguno. Nunca rompe el PDF: un fallo es como no tener cheque.
        /// </summary>
        public string LeerNotaChequeRegalo(string empresa, string numeroFactura)
        {
            try
            {
                ChequesRegalo.ChequeRegaloDeFactura cheque = new ChequesRegalo.RepositorioAvisoChequesRegalo(db)
                    .LeerChequeDeFactura(empresa, numeroFactura);
                return cheque == null ? null : ChequesRegalo.PlantillaCorreoChequeRegalo.NotaAlPie(cheque);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cheques regalo #593] No se pudo leer el cheque de la factura " +
                    $"{numeroFactura?.Trim()} para su nota al pie: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// Persiste los datos fiscales del cliente principal en la factura.
        /// Esto es necesario para Verifactu: los datos fiscales deben quedar grabados
        /// en el momento de la facturación, independientemente de cambios posteriores en el cliente.
        /// </summary>
        /// <param name="empresaFactura">Empresa de la factura (puede ser empresa espejo por traspaso)</param>
        /// <param name="numeroFactura">Número de la factura recién creada</param>
        /// <param name="cabPedido">Cabecera del pedido con TipoRectificativa</param>
        private async Task PersistirDatosFiscalesFactura(string empresaFactura, string numeroFactura, CabPedidoVta cabPedido)
        {
            // IMPORTANTE: Detach el pedido y sus líneas antes de guardar datos fiscales
            // El SP prdCrearFacturaVta modificó las líneas en la BD pero EF tiene datos obsoletos en memoria.
            // Si no hacemos detach, SaveChanges intentará guardar las líneas con datos incorrectos.
            if (cabPedido != null)
            {
                if (cabPedido.LinPedidoVtas != null)
                {
                    foreach (var linea in cabPedido.LinPedidoVtas.ToList())
                    {
                        var entry = db.Entry(linea);
                        if (entry.State != EntityState.Detached)
                        {
                            entry.State = EntityState.Detached;
                        }
                    }
                }
                var cabEntry = db.Entry(cabPedido);
                if (cabEntry.State != EntityState.Detached)
                {
                    cabEntry.State = EntityState.Detached;
                }
            }

            // Obtener la factura recién creada
            var factura = await db.CabsFacturasVtas
                .FirstOrDefaultAsync(f => f.Empresa == empresaFactura && f.Número == numeroFactura);

            if (factura == null)
            {
                throw new FacturacionException(
                    $"No se encontró la factura {numeroFactura} recién creada para guardar los datos fiscales",
                    "FACTURACION_FACTURA_NO_ENCONTRADA",
                    empresa: empresaFactura,
                    pedido: cabPedido.Número,
                    usuario: cabPedido.Usuario);
            }

            // Buscar el cliente principal (datos fiscales)
            // IMPORTANTE: Los clientes siempre están en EMPRESA_POR_DEFECTO ('1'),
            // incluso cuando la factura se crea en empresa espejo ('3') por traspaso.
            // Por eso buscamos el cliente en la empresa por defecto, no en la empresa de la factura.
            var clientesPrincipales = await db.Clientes
                .Where(c => c.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO
                    && c.Nº_Cliente == factura.Nº_Cliente
                    && c.ClientePrincipal)
                .ToListAsync();

            if (clientesPrincipales.Count == 0)
            {
                throw new FacturacionException(
                    $"No se encontró el cliente principal para el cliente {factura.Nº_Cliente}. " +
                    "Debe existir un contacto con ClientePrincipal = true para poder facturar.",
                    "FACTURACION_CLIENTE_PRINCIPAL_NO_ENCONTRADO",
                    empresa: empresaFactura,
                    pedido: cabPedido.Número,
                    usuario: cabPedido.Usuario);
            }

            if (clientesPrincipales.Count > 1)
            {
                var contactos = string.Join(", ", clientesPrincipales.Select(c => c.Contacto?.Trim()));
                throw new FacturacionException(
                    $"El cliente {factura.Nº_Cliente} tiene {clientesPrincipales.Count} contactos marcados como ClientePrincipal. " +
                    $"Solo debe haber uno. Contactos: {contactos}",
                    "FACTURACION_MULTIPLES_CLIENTES_PRINCIPALES",
                    empresa: empresaFactura,
                    pedido: cabPedido.Número,
                    usuario: cabPedido.Usuario);
            }

            var clientePrincipal = clientesPrincipales.Single();

            // Guardar datos fiscales en la factura
            factura.NombreFiscal = clientePrincipal.Nombre?.Trim();
            factura.CifNif = clientePrincipal.CIF_NIF?.Trim();
            // NestoAPI#874 (bloque 4a): solo las facturas que se emiten desde hoy llevan la Dirección 2 (si cabe entera en los 200);
            // lo ya guardado en facturas emitidas no se toca nunca.
            factura.DireccionFiscal = DireccionCompletaCliente.ParaFiscal(clientePrincipal.Dirección,
                Direccion2ClienteSql.Leer(db, clientePrincipal.Empresa, clientePrincipal.Nº_Cliente, clientePrincipal.Contacto));
            factura.CodPostalFiscal = clientePrincipal.CodPostal?.Trim();
            factura.PoblacionFiscal = clientePrincipal.Población?.Trim();
            factura.ProvinciaFiscal = clientePrincipal.Provincia?.Trim();

            // Copiar tipo rectificativa del pedido
            factura.TipoRectificativa = cabPedido.TipoRectificativa;

            // Copiar referencia de compra del cliente (PO) del pedido a la factura (congelado)
            factura.SuPedido = cabPedido.SuPedido;

            await db.SaveChangesAsync();
        }

        /// <summary>
        /// Envía la factura recién creada a Verifactu si su serie tramita (issue #34).
        /// Best-effort: NUNCA lanza. Si el envío falla, la factura queda creada con los campos
        /// Verifactu a null (así un proceso posterior puede reintentar buscando VerifactuUUID null)
        /// y el error se loguea a ELMAH.
        /// Las rectificativas (series RV/RC) NO se envían desde aquí: en el momento de CrearFactura
        /// las vinculaciones de LinFacturaVtaRectificacion aún no están guardadas (GestorCopiaPedidos
        /// las guarda después) y se enviarían sin facturas rectificadas. Se envían con
        /// <see cref="EnviarRectificativaAVerifactu"/> tras guardar las vinculaciones (issue #36).
        /// </summary>
        /// <param name="empresa">Empresa de la factura (puede ser la espejo por traspaso)</param>
        /// <param name="numeroFactura">Número de la factura recién creada</param>
        // NestoAPI#329: devuelve la respuesta del proveedor (null si no procedía enviar), para
        // que el job de reintentos pueda reaccionar al motivo (p. ej. rechazo por NIF).
        internal async Task<Verifactu.VerifactuResponse> EnviarFacturaAVerifactu(string empresa, string numeroFactura)
        {
            return await EnviarAVerifactu(empresa, numeroFactura, permitirRectificativas: false);
        }

        /// <summary>
        /// Issue #36: envía una factura RECTIFICATIVA a Verifactu, con las facturas originales
        /// identificadas desde LinFacturaVtaRectificacion. Debe llamarse DESPUÉS de guardar las
        /// vinculaciones (GestorCopiaPedidos). Mismo best-effort e idempotencia que el envío normal.
        /// </summary>
        public async Task<Verifactu.VerifactuResponse> EnviarRectificativaAVerifactu(string empresa, string numeroFactura)
        {
            return await EnviarAVerifactu(empresa, numeroFactura, permitirRectificativas: true);
        }

        /// <summary>
        /// NestoAPI#522: reenvío a mano (ventana de administración) de una factura que la AEAT marcó como
        /// INCORRECTA o RECHAZADA después de declararla (tiene UUID, pero el registro no vale). Una vez
        /// corregido el motivo (NIF, nombre...), se vuelve a declarar como SUBSANACIÓN (PUT modify) con
        /// rechazo_previo = X: el alta nunca llegó a aceptarse. Mantiene la fecha y el número. Si la
        /// factura no está en un estado de rechazo, no hace nada (devuelve null).
        /// </summary>
        internal async Task<Verifactu.VerifactuResponse> SubsanarFacturaRechazadaEnVerifactu(string empresa, string numeroFactura)
        {
            return await EnviarAVerifactu(empresa, numeroFactura, permitirRectificativas: true, subsanarRechazada: true);
        }

        /// <summary>NestoAPI#346: rechazo_previo=X — el alta inicial fue rechazada (cuadro
        /// operativo AEAT para reenviar como subsanación un registro que nunca se aceptó).</summary>
        private const string RECHAZO_PREVIO_ALTA_RECHAZADA = "X";

        /// <summary>NestoAPI#385: rechazo de Verifacti cuando la factura ya está registrada
        /// (doble alta por carrera, o respuesta perdida de un envío anterior).</summary>
        internal const string ERROR_FACTURA_YA_REGISTRADA = "Ya existe una factura con la misma serie";

        /// <summary>NestoAPI#522: código (nuestro, no del proveedor) de la respuesta que devuelve el
        /// envío cuando una factura pendiente por incidencia es anterior a ayer y NO se puede reenviar:
        /// Verifacti solo admite el create con fecha de expedición de hoy o de ayer, y el modify no vale
        /// para un alta que nunca llegó (respuesta de Verifacti, 28/09/26). Se revisa a mano.</summary>
        internal const string CODIGO_INCIDENCIA_OTRO_DIA = "INCIDENCIA_OTRO_DIA";

        // NestoAPI#385: el job horario de Verifactu y el envío al facturar corren en el MISMO
        // proceso (Hangfire in-process, un único servidor): un candado por factura elimina la
        // doble alta cuando la factura se crea en la ventana de la pasada del job (caso real
        // NV2613897, 17/08/26). Stripes fijos: una colisión de hash solo serializa brevemente
        // dos envíos de facturas distintas.
        private static readonly System.Threading.SemaphoreSlim[] CandadosEnvioVerifactu =
            Enumerable.Range(0, 32).Select(_ => new System.Threading.SemaphoreSlim(1, 1)).ToArray();

        private static System.Threading.SemaphoreSlim CandadoEnvioVerifactu(string empresa, string numeroFactura)
        {
            uint hash = (uint)$"{empresa?.Trim()}|{numeroFactura?.Trim()}".GetHashCode();
            return CandadosEnvioVerifactu[hash % (uint)CandadosEnvioVerifactu.Length];
        }

        /// <summary>NestoAPI#347: valor de ParámetrosIVA.Pais que marca un código nacional.</summary>
        private const string PAIS_NACIONAL = "ES";

        private static string Truncar(string texto, int maximo)
        {
            return texto != null && texto.Length > maximo ? texto.Substring(0, maximo) : texto;
        }

        private async Task<Verifactu.VerifactuResponse> EnviarAVerifactu(string empresa, string numeroFactura, bool permitirRectificativas,
            bool subsanarRechazada = false)
        {
            try
            {
                if (!servicioVerifactu.EstaHabilitado)
                {
                    return null;
                }

                // NestoAPI#385: serializar los envíos de la MISMA factura (job vs facturación);
                // el segundo emisor entra después, ve el UUID persistido y no envía.
                System.Threading.SemaphoreSlim candado = CandadoEnvioVerifactu(empresa, numeroFactura);
                await candado.WaitAsync();
                try
                {
                    return await EnviarAVerifactuSerializado(empresa, numeroFactura, permitirRectificativas, subsanarRechazada);
                }
                finally
                {
                    _ = candado.Release();
                }
            }
            catch (Exception ex)
            {
                logService.LogError($"Verifactu: error inesperado al enviar la factura {numeroFactura}", ex);
                return null;
            }
        }

        private async Task<Verifactu.VerifactuResponse> EnviarAVerifactuSerializado(string empresa, string numeroFactura, bool permitirRectificativas,
            bool subsanarRechazada)
        {
            try
            {
                CabFacturaVta factura = await db.CabsFacturasVtas
                    .Include(f => f.LinPedidoVtas)
                    .FirstOrDefaultAsync(f => f.Empresa == empresa && f.Número == numeroFactura);
                if (factura == null)
                {
                    return null;
                }

                ISerieFacturaVerifactu serie = RegistroSeriesVerifactu.ObtenerSerie(factura.Serie);
                if (serie == null || !serie.TramitaVerifactu)
                {
                    return null;
                }

                if (serie.EsRectificativa && !permitirRectificativas)
                {
                    return null; // desde CrearFactura las vinculaciones aún no existen (#36)
                }

                // NestoAPI#522: la única excepción a la idempotencia es el reenvío a mano de una factura
                // declarada que la AEAT dio por incorrecta o rechazada (su registro no vale).
                bool esSubsanacionDeRechazada = subsanarRechazada
                    && !string.IsNullOrWhiteSpace(factura.VerifactuUUID)
                    && Verifactu.VerifactuJobsService.EsEstadoDeRechazo(factura.VerifactuEstado);
                if (!string.IsNullOrWhiteSpace(factura.VerifactuUUID) && !esSubsanacionDeRechazada)
                {
                    return null; // ya se envió (idempotencia)
                }

                List<Verifactu.VerifactuFacturaRectificada> facturasRectificadas = null;
                if (serie.EsRectificativa)
                {
                    facturasRectificadas = await CargarFacturasRectificadas(empresa, numeroFactura);
                    if (!facturasRectificadas.Any())
                    {
                        // AUTO-CURADO (20/08/26, caso real RV2600001): la rectificativa puede
                        // haberse quedado SIN vinculaciones (el guardado de la copia falló, p. ej.
                        // por el GRANT de LinFacturaVtaRectificacion). Antes de rendirse, el
                        // reintento del job las regenera por el LIFO de #38 (idempotente: si ya
                        // existen no toca nada) y recarga. Best-effort: si el LIFO falla, el
                        // motivo queda en ELMAH y se sigue al aviso de siempre.
                        try
                        {
                            // NestoAPI#892: si no tiene líneas negativas (el LIFO no hace nada), puede ser la rectificativa en
                            // positivo de otra rectificativa (RV2600189 deshacía la RV2600186 dentro del mismo pedido).
                            if (!await GenerarVinculacionesLifo(empresa, numeroFactura, factura.Nº_Cliente))
                            {
                                _ = await GenerarVinculacionesRectificativaDeRectificativa(factura);
                            }
                        }
                        catch (Exception exLifo)
                        {
                            // NestoAPI#570: el job reintenta cada hora; el mismo fallo, una sola ficha
                            // (RV2600067 dejó 34 en 17 horas)
                            // (#346, 06/11/26: y tras un reciclaje del pool, tampoco si ELMAH ya lo tiene de esta semana)
                            string mensajeLifo = $"Verifactu #38: auto-curado de vinculaciones fallido " +
                                $"para la rectificativa {numeroFactura?.Trim()}: {exLifo.Message}";
                            if (Verifactu.DeduplicadorErroresVerifactu.EsNovedadEnElmah($"lifo|{numeroFactura?.Trim()}", mensajeLifo))
                            {
                                logService.LogError(mensajeLifo, exLifo);
                            }
                        }
                        facturasRectificadas = await CargarFacturasRectificadas(empresa, numeroFactura);
                    }
                    if (!facturasRectificadas.Any())
                    {
                        // Sin vinculaciones no se puede identificar qué se rectifica: no se envía
                        // (queda con VerifactuUUID null, reintentable). El alta manual de
                        // vinculaciones para rectificativas creadas fuera de CopiarFactura es #38/#87.
                        string mensajeSinVinculos = $"Verifactu: la rectificativa {numeroFactura} no tiene " +
                            "vinculaciones en LinFacturaVtaRectificacion; no se envía (pendiente #38/#87)";
                        if (Verifactu.DeduplicadorErroresVerifactu.EsNovedadEnElmah($"sinvinculos|{numeroFactura?.Trim()}", mensajeSinVinculos))
                        {
                            logService.LogError(mensajeSinVinculos);
                        }
                        return null;
                    }
                }

                // Suplidos (23/12/26): una factura SOLO de suplidos no tiene desglose de impuestos y la AEAT exige al menos uno. No se
                // inventa: se queda sin declarar con el motivo en la factura (ventana de pendientes y, una vez, el correo del job) hasta
                // que el asesor decida (ReglaSuplidosVerifactu). No impide facturar: aquí la factura ya está hecha.
                string motivoSuplidos = Verifactu.ReglaSuplidosVerifactu.MotivoNoSeEnvia(factura.LinPedidoVtas);
                if (motivoSuplidos != null)
                {
                    if (factura.VerifactuUltimoError?.Trim() != motivoSuplidos)
                    {
                        factura.VerifactuUltimoError = Truncar(motivoSuplidos, 500);
                        factura.VerifactuUltimoIntento = DateTime.Now;
                        _ = await db.SaveChangesAsync();
                    }
                    string mensajeSuplidos = $"Verifactu: la factura {numeroFactura?.Trim()} no se envía. {motivoSuplidos}";
                    if (Verifactu.DeduplicadorErroresVerifactu.EsNovedadEnElmah($"solosuplidos|{numeroFactura?.Trim()}", mensajeSuplidos))
                    {
                        logService.LogError(mensajeSuplidos);
                    }
                    return null;
                }

                // NestoAPI#347: si ParámetrosIVA tiene país para el código de IVA de la factura,
                // ese dato MANDA sobre la heurística (B21 Bélgica y G21 España comparten el 21%:
                // solo el país persistido los distingue con certeza). Sin país (NULL, pendiente de
                // confirmar en BD) el mapeador cae a la lista blanca de códigos nacionales + tipo.
                bool? esOssPorPais = null;
                string codigoIvaFactura = factura.IVA?.Trim();
                if (!string.IsNullOrEmpty(codigoIvaFactura))
                {
                    string paisIva = await db.ParametrosIVA
                        .Where(p => p.Empresa == empresa && p.IVA_Cliente_Prov == codigoIvaFactura && p.Pais != null)
                        .Select(p => p.Pais)
                        .FirstOrDefaultAsync();
                    if (!string.IsNullOrWhiteSpace(paisIva))
                    {
                        esOssPorPais = paisIva.Trim() != PAIS_NACIONAL;
                    }
                }

                Verifactu.VerifactuFacturaRequest request = Verifactu.MapeadorFacturaVerifactu.Mapear(factura, facturasRectificadas, esOssPorPais);

                // NestoAPI#339: destinatario con identificación EXTRANJERA marcada (pasaporte,
                // doc. del país...) → se declara con IDOtro (tipo L7 + país) en vez de NIF: la
                // AEAT no valida IDOtro contra el censo, así que deja de rechazarse. Best-effort:
                // sin marca (o si la consulta falla) va como NIF normal, comportamiento de siempre.
                if (request.NifDestinatario != null)
                {
                    try
                    {
                        Clientes.ResultadoValidacionNif marca = await servicioValidacionNif
                            .ValidarPrincipal(factura.Nº_Cliente, "Verifactu");
                        if (marca.Estado == Clientes.EstadoValidacionNif.Extranjero
                            && !string.IsNullOrWhiteSpace(marca.TipoIdentificacion)
                            && !string.IsNullOrWhiteSpace(marca.Pais))
                        {
                            // NestoAPI#375: la AEAT valida el tipo 02 (NIF-IVA) contra el censo
                            // VIES. En una venta OSS el cliente NO está en VIES por definición
                            // (por eso se le cobra el IVA de su país y se declara N2/17): con 02
                            // el rechazo es estructural, así que va como 04 (documento oficial
                            // del país), que no pasa por VIES. La exenta intracomunitaria (sin
                            // desglose OSS) mantiene el 02 de siempre.
                            string tipoIdentificacion = marca.TipoIdentificacion.Trim();
                            bool esFacturaOss = request.DesgloseIva.Any(d =>
                                d.CalificacionOperacion == Verifactu.MapeadorFacturaVerifactu.CALIFICACION_NO_SUJETA_LOCALIZACION);
                            if (esFacturaOss && tipoIdentificacion == Clientes.ServicioValidacionNif.TIPO_NIF_IVA)
                            {
                                tipoIdentificacion = Clientes.ServicioValidacionNif.TIPO_DOC_OFICIAL_PAIS;
                            }
                            // Fallo 20/08/26 (#391, cliente 9093): la AEAT exige que el ID del tipo
                            // 07 (no censado) tenga FORMATO de NIF. Con un relleno ("1000000") el
                            // alta es ESTRUCTURALMENTE imposible: se excluye del job (mismo
                            // mecanismo que "sin datos fiscales") en vez de fallar cada pasada.
                            // Corregir el NIF real por el circuito de la pantalla de NIF la reabre.
                            if (tipoIdentificacion == Clientes.ServicioValidacionNif.TIPO_NO_CENSADO
                                && !Clientes.ServicioValidacionNif.TieneFormatoNif(request.NifDestinatario))
                            {
                                factura.VerifactuEstado = Verifactu.VerifactuJobsService.ESTADO_SIN_DATOS_FISCALES;
                                // El mensaje DEBE llevar el marcador de formato: es lo que hace que el
                                // cliente siga saliendo en la ventana de NIF incorrectos para poder
                                // meter el DNI real cuando se consiga (fallo 20/08/26: sin él, 9093
                                // desapareció de la ventana y no había dónde corregirlo).
                                factura.VerifactuUltimoError = Truncar("Marcada como NO CENSADO (07) pero el NIF " +
                                    $"'{request.NifDestinatario?.Trim()}' {Clientes.ServicioValidacionNif.MARCADOR_ERROR_FORMATO_NIF} " +
                                    "de NIF: la AEAT lo rechaza. Conseguir el NIF real del cliente y corregirlo (la reabre). " +
                                    "Excluida de los reintentos.", 500);
                                factura.VerifactuUltimoIntento = DateTime.Now;
                                string claveRuidoNif = $"{empresa}|{numeroFactura?.Trim()}";
                                string mensajeNif = $"Verifactu: la factura {numeroFactura} está marcada como NO CENSADO (07) " +
                                    $"pero su NIF '{request.NifDestinatario?.Trim()}' no tiene formato de NIF válido: la AEAT " +
                                    "exige un NIF real (aunque no censado). Se excluye de los reintentos hasta corregir el NIF.";
                                if (Verifactu.DeduplicadorErroresVerifactu.EsNovedadEnElmah(claveRuidoNif, mensajeNif))
                                {
                                    logService.LogError(mensajeNif);
                                }
                                _ = await db.SaveChangesAsync();
                                return null;
                            }
                            // NestoAPI#599 (NV2616366, cliente PT con NIF «311482473»): el tipo 02
                            // (NIF-IVA) lleva SIEMPRE el prefijo del país; si la ficha lo trae pelado se
                            // le añade, y si no parece un NIF-IVA va como 04. Los demás tipos, tal cual.
                            request.IdOtro = Verifactu.IdentificacionDestinatarioVerifactu.Construir(
                                tipoIdentificacion, marca.Pais, request.NifDestinatario);
                            request.NifDestinatario = null;
                        }
                    }
                    catch
                    {
                        // Sin veredicto de la marca: se declara con NIF, como siempre
                    }
                }

                // Issue #325: una factura simplificada (F2) por encima del límite legal no puede
                // documentarse como tal. No se bloquea la facturación (el importe ya está emitido),
                // pero tiene que saltar el aviso para revisarla.
                // NestoAPI#392: también la rectificativa de una simplificada (R5).
                if ((request.TipoFactura == Verifactu.MapeadorFacturaVerifactu.TIPO_FACTURA_SIMPLIFICADA
                        || request.TipoFactura == Verifactu.MapeadorFacturaVerifactu.TIPO_RECTIFICATIVA_SIMPLIFICADA) &&
                    Math.Abs(request.ImporteTotal) > Verifactu.MapeadorFacturaVerifactu.LIMITE_FACTURA_SIMPLIFICADA)
                {
                    logService.LogError($"Verifactu: la factura {numeroFactura} se declara como SIMPLIFICADA (F2) " +
                        $"pero su importe ({request.ImporteTotal:C}) supera el límite legal de " +
                        $"{Verifactu.MapeadorFacturaVerifactu.LIMITE_FACTURA_SIMPLIFICADA:C}: hay que revisarla.");
                }

                // NestoAPI#522: la factura quedó «pendiente por incidencia» (fallo TÉCNICO al
                // enviarla: sin conexión, timeout, 5xx). La normativa exige remitirla al recuperarse
                // marcando la incidencia (Verifacti: incidencia = "S"). La fecha de la factura NO se
                // cambia (decisión de Carlos, 24/09/26). Respuesta de Verifacti (28/09/26): el alta que
                // no se pudo enviar va SIEMPRE por create (el modify es solo para subsanar registros),
                // y su create admite la fecha de expedición del día anterior precisamente para estos
                // casos. Así que se reenvía la del mismo día y la de ayer; las más antiguas quedan
                // marcadas y visibles en el correo del job para revisarlas a mano.
                // (La subsanación de una rechazada no es el alta pendiente por la incidencia: no la lleva.)
                if (factura.VerifactuIncidencia == true && !esSubsanacionDeRechazada)
                {
                    request.Incidencia = true;
                    if (factura.Fecha.Date < DateTime.Today.AddDays(-1))
                    {
                        return new Verifactu.VerifactuResponse
                        {
                            Exitoso = false,
                            CodigoError = CODIGO_INCIDENCIA_OTRO_DIA,
                            MensajeError = $"Pendiente por incidencia técnica desde el {factura.Fecha:dd/MM/yyyy}: " +
                                "solo se puede reenviar hasta el día siguiente a su fecha; hay que revisarla a mano. " +
                                $"Último error: {factura.VerifactuUltimoError?.Trim()}"
                        };
                    }
                }

                // NestoAPI#346: el create de Verifacti solo admite fecha_expedicion de hoy (con
                // tolerancia observada de ayer). Una factura más antigua sin declarar (NIF
                // corregido días después, caída del proveedor...) va por el camino legal de la
                // SUBSANACIÓN (PUT modify, admite fechas pasadas): rechazo_previo=X porque el alta
                // nunca llegó a aceptarse. Pendiente confirmar con soporte de Verifacti que el
                // modify vale cuando el create ni siquiera pasó su filtro previo; si no, el error
                // quedará en ELMAH (una sola vez, deduplicado) y lo veremos en la sombra.
                // NestoAPI#522: la rechazada por la AEAT después de declararla va SIEMPRE por la subsanación
                // (el alta nunca se aceptó: rechazo_previo = X), sea de la fecha que sea.
                bool fueraDeVentanaCreate = factura.Fecha.Date < DateTime.Today.AddDays(-1) || esSubsanacionDeRechazada;
                Verifactu.VerifactuResponse respuesta = fueraDeVentanaCreate
                    ? await servicioVerifactu.ModificarFacturaAsync(request, RECHAZO_PREVIO_ALTA_RECHAZADA)
                    : await servicioVerifactu.EnviarFacturaAsync(request);

                // NestoAPI#346/#347: rastro persistente de cada intento — el motivo del atasco
                // queda consultable en la factura (VerifactuUltimoError/UltimoIntento) y cada
                // registro declarado queda auditado en VerifactuRegistros con su payload.
                bool exitoso = respuesta != null && respuesta.Exitoso;

                // NestoAPI#385: "ya existe" = Verifacti ya tiene la factura registrada. Si su
                // UUID está persistido (otro emisor ganó la carrera — p. ej. otro proceso), el
                // rechazo es BENIGNO: ni error ni ELMAH. Si no hay UUID, es una huérfana (la
                // respuesta de un envío anterior se perdió tras registrar Verifacti): reintentar
                // el alta no lleva a nada y el rastro debe decir cómo salir.
                // (En la subsanación de una rechazada el UUID persistido es el del registro que no vale:
                // un «ya existe» ahí no es la huérfana de #385, es un error más a enseñar.)
                bool esDuplicado = !exitoso && !esSubsanacionDeRechazada && respuesta?.MensajeError != null
                    && respuesta.MensajeError.IndexOf(ERROR_FACTURA_YA_REGISTRADA, StringComparison.OrdinalIgnoreCase) >= 0;
                bool duplicadoBenigno = false;
                if (esDuplicado)
                {
                    string uuidPersistido = await db.CabsFacturasVtas.AsNoTracking()
                        .Where(f => f.Empresa == empresa && f.Número == numeroFactura)
                        .Select(f => f.VerifactuUUID)
                        .FirstOrDefaultAsync();
                    duplicadoBenigno = !string.IsNullOrWhiteSpace(uuidPersistido)
                        || !string.IsNullOrWhiteSpace(factura.VerifactuUUID);
                }

                // NestoAPI#522: fallo TÉCNICO (el registro no se ha tramitado) → la factura queda
                // «pendiente por incidencia». La marca se conserva al registrarla después: es el
                // rastro de que se declaró con incidencia = S (el payload queda en VerifactuRegistros).
                bool falloTecnico = !exitoso && respuesta != null && respuesta.EsFalloTecnico;
                if (falloTecnico && !esSubsanacionDeRechazada)
                {
                    factura.VerifactuIncidencia = true;
                }

                factura.VerifactuUltimoIntento = DateTime.Now;
                factura.VerifactuUltimoError =
                    exitoso || duplicadoBenigno ? null
                    : esDuplicado ? Truncar("Registrada en Verifacti pero sin UUID local (la " +
                        "respuesta de un envío anterior se perdió): recuperar el UUID desde el " +
                        "panel de Verifacti (o POST /verifactu/list) y grabarlo en VerifactuUUID (#385).", 500)
                    : Truncar($"({respuesta?.CodigoError}) {respuesta?.MensajeError}", 500);
                db.VerifactuRegistros.Add(new VerifactuRegistro
                {
                    Empresa = empresa?.Trim(),
                    NumeroFactura = numeroFactura?.Trim(),
                    TipoRegistro = fueraDeVentanaCreate ? "Subsanacion" : "Alta",
                    RechazoPrevio = fueraDeVentanaCreate ? RECHAZO_PREVIO_ALTA_RECHAZADA : null,
                    Payload = Newtonsoft.Json.JsonConvert.SerializeObject(request),
                    RespuestaUuid = respuesta?.Uuid,
                    RespuestaEstado = Truncar(respuesta?.Estado, 50),
                    RespuestaError = exitoso ? null : Truncar(respuesta?.MensajeError, 500),
                    Exitoso = exitoso,
                    FechaEnvio = DateTime.Now,
                    Usuario = Truncar(UsuarioAuditoriaHelper.Resolver(
                        System.Web.HttpContext.Current?.User, "NestoAPI"), 30)
                });

                string claveRuido = $"{empresa}|{numeroFactura?.Trim()}";
                if (exitoso)
                {
                    factura.VerifactuUUID = respuesta.Uuid;
                    factura.VerifactuHuella = respuesta.Huella;
                    factura.VerifactuQR = respuesta.QrBase64;
                    factura.VerifactuURL = respuesta.Url;
                    factura.VerifactuEstado = respuesta.Estado;
                    Verifactu.DeduplicadorErroresVerifactu.Limpiar(claveRuido);
                }
                else if (duplicadoBenigno)
                {
                    // NestoAPI#385: registrada y con UUID — nada que hacer ni que loguear
                    Verifactu.DeduplicadorErroresVerifactu.Limpiar(claveRuido);
                }
                else
                {
                    // NestoAPI#346: el mismo error de la misma factura solo se loguea la primera
                    // vez (el job reintenta cada pasada y repetirlo inundaba ELMAH).
                    string mensaje = esDuplicado
                        ? $"Verifactu: la factura {numeroFactura} ya está registrada en Verifacti " +
                          "pero no tenemos su UUID (la respuesta de un envío anterior se perdió): " +
                          "hay que recuperar el UUID (panel de Verifacti o POST /verifactu/list) " +
                          "y grabarlo en VerifactuUUID (#385)."
                        : falloTecnico
                        ? $"Verifactu: fallo técnico al enviar la factura {numeroFactura} " +
                          $"({respuesta.CodigoError}): {respuesta.MensajeError}. Queda PENDIENTE POR " +
                          "INCIDENCIA: se reenviará con incidencia=S el mismo día (#522)."
                        : $"Verifactu: error al enviar la factura {numeroFactura} " +
                          $"({respuesta?.CodigoError}): {respuesta?.MensajeError}";
                    // (06/11/26: y tras un reciclaje del pool, tampoco si ELMAH ya tiene ese mismo mensaje de esta semana)
                    if (Verifactu.DeduplicadorErroresVerifactu.EsNovedadEnElmah(claveRuido, mensaje))
                    {
                        logService.LogError(mensaje);
                    }
                }
                _ = await db.SaveChangesAsync();
                return respuesta;
            }
            catch (Exception ex)
            {
                logService.LogError($"Verifactu: error inesperado al enviar la factura {numeroFactura}", ex);
                return null;
            }
        }

        /// <summary>
        /// Issue #87: convierte la metadata de RectificativaPendiente (copia hecha sin facturar
        /// automáticamente) en filas de LinFacturaVtaRectificacion al facturar el pedido, y envía la
        /// rectificativa a Verifactu. Solo vincula las líneas que realmente entraron en ESTA factura
        /// (una facturación parcial dejaría el resto pendiente). Best-effort: nunca lanza.
        /// </summary>
        internal async Task VincularRectificativaPendiente(string empresa, string numeroFactura, int numeroPedido)
        {
            try
            {
                List<Models.Rectificativas.RectificativaPendienteDTO> pendientes =
                    await almacenRectificativasPendientes.LeerPendientes(empresa, numeroPedido);
                if (!pendientes.Any())
                {
                    return;
                }

                string numeroFacturaLimpio = numeroFactura?.Trim();
                List<int> numerosLinea = pendientes.Select(p => p.NumeroLinea).ToList();
                List<int> lineasFacturadas = await db.LinPedidoVtas
                    .Where(l => l.Empresa == empresa && l.Número == numeroPedido &&
                        numerosLinea.Contains(l.Nº_Orden) && l.Nº_Factura.Trim() == numeroFacturaLimpio)
                    .Select(l => l.Nº_Orden)
                    .ToListAsync();
                if (!lineasFacturadas.Any())
                {
                    return;
                }

                foreach (Models.Rectificativas.RectificativaPendienteDTO pendiente in
                    pendientes.Where(p => lineasFacturadas.Contains(p.NumeroLinea)))
                {
                    _ = db.LinFacturaVtaRectificaciones.Add(new LinFacturaVtaRectificacion
                    {
                        Empresa = empresa,
                        NumeroFactura = numeroFactura,
                        NumeroLinea = pendiente.NumeroLinea,
                        FacturaOriginalNumero = pendiente.FacturaOriginalNumero,
                        FacturaOriginalLinea = pendiente.FacturaOriginalLinea,
                        CantidadRectificada = pendiente.CantidadRectificada
                    });
                }
                _ = await db.SaveChangesAsync();
                await almacenRectificativasPendientes.BorrarPendientes(empresa, numeroPedido, lineasFacturadas);

                // Con las vinculaciones ya en su sitio, la rectificativa puede declararse (#36)
                await EnviarRectificativaAVerifactu(empresa, numeroFactura);
            }
            catch (Exception ex)
            {
                logService.LogError($"Verifactu: error al vincular la rectificativa pendiente del pedido {numeroPedido} (factura {numeroFactura})", ex);
            }
        }

        /// <summary>
        /// Verifactu #38: una rectificativa facturada A MANO (pedido negativo creado directamente
        /// en una serie rectificativa, sin pasar por CopiarFactura) no tiene metadata en
        /// RectificativaPendiente ni vinculaciones: la búsqueda LIFO de #37 (cliente + producto +
        /// cantidad, sin pasarse de lo comprado ni de lo ya rectificado) las genera, se guardan en
        /// LinFacturaVtaRectificacion y la rectificativa se envía a Verifactu. Solo actúa en
        /// series rectificativas y si NO hay vinculaciones todavía (las de CopiarFactura y las de
        /// RectificativaPendiente son EXACTAS y tienen prioridad). Best-effort: si el LIFO no
        /// encuentra origen suficiente, el motivo queda en ELMAH y la factura sigue creada y
        /// reintentable (VerifactuUUID null); jamás rompe la facturación.
        /// </summary>
        /// <summary>
        /// Verifactu #39 (Fase C): ¿el pedido es un ABONO PURO? = tiene líneas pendientes de
        /// facturar (PENDIENTE..ALBARAN) con importe, y TODAS son negativas. Cualquier línea
        /// positiva lo convierte en factura mixta (F1 lícita por el art. 15.2 RD 1619/2012,
        /// con independencia del signo del total) y NO se toca. Pura y testeable.
        /// </summary>
        internal static bool EsAbonoPuro(IEnumerable<LinPedidoVta> lineas)
        {
            List<LinPedidoVta> pendientes = (lineas ?? Enumerable.Empty<LinPedidoVta>())
                .Where(l => l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE
                    && l.Estado <= Constantes.EstadosLineaVenta.ALBARAN
                    && l.Base_Imponible != 0)
                .ToList();
            return pendientes.Any() && pendientes.All(l => l.Base_Imponible < 0);
        }

        /// <summary>
        /// Verifactu #39 (Fase C): serie rectificativa por la que debe facturarse el pedido si
        /// es un abono puro en una serie normal con rectificativa asociada (NV→RV, CV→RC,
        /// EV/UL→RV), o null si no procede corregir (mixta, ya rectificativa, GB sin asociada,
        /// serie fuera del registro). Pura y testeable.
        /// </summary>
        internal static string SerieRectificativaParaAbono(string serie, IEnumerable<LinPedidoVta> lineas)
        {
            if (RegistroSeriesVerifactu.EsSerieRectificativa(serie))
            {
                return null;
            }
            string asociada = RegistroSeriesVerifactu.ObtenerSerieRectificativa(serie);
            if (string.IsNullOrWhiteSpace(asociada))
            {
                return null;
            }
            return EsAbonoPuro(lineas) ? asociada.Trim() : null;
        }

        /// <summary>Una venta en albarán, sin facturar, de un producto que se está devolviendo.</summary>
        internal class VentaSinFacturar
        {
            public string Producto { get; set; }
            public int Pedido { get; set; }
            public int? Albaran { get; set; }
        }

        /// <summary>
        /// Salida de emergencia de NestoAPI#570: con "true" en el appSettings, la devolución de una
        /// venta sin facturar se factura como antes. Por defecto (sin la clave) no se deja.
        /// </summary>
        internal const string CLAVE_PERMITIR_DEVOLUCION_SIN_FACTURAR = "Verifactu:PermitirDevolucionDeVentaSinFacturar";

        private static bool PermitirDevolucionDeVentaSinFacturar()
        {
            return string.Equals(
                System.Configuration.ConfigurationManager.AppSettings[CLAVE_PERMITIR_DEVOLUCION_SIN_FACTURAR]?.Trim(),
                "true", StringComparison.OrdinalIgnoreCase);
        }

        internal static string MensajeDevolucionDeVentaSinFacturar(int pedidoDevolucion, VentaSinFacturar venta)
        {
            return $"El pedido {pedidoDevolucion} es la devolución de una venta que todavía no está facturada " +
                $"(producto {venta.Producto?.Trim()}, pedido {venta.Pedido}" +
                (venta.Albaran.HasValue ? $", albarán {venta.Albaran}" : string.Empty) +
                "). No se puede facturar antes que la venta: déjelo en albarán y factúrelo después de facturar " +
                "esa venta (si es de fin de mes, con ella a fin de mes).";
        }

        /// <summary>16/11/26: un producto devuelto que no se puede facturar, y la venta en albarán que hay que facturar antes (si la hay).</summary>
        internal class DevolucionNoFacturable
        {
            public string Producto { get; set; }
            public decimal Cantidad { get; set; }
            /// <summary>La venta sigue en albarán (#570): facturarla antes. Null = el cliente no lo ha comprado (o ya lo ha devuelto).</summary>
            public VentaSinFacturar Venta { get; set; }
        }

        internal static string MensajeDevolucionSinCompra(int pedidoDevolucion, string cliente, DevolucionNoFacturable devolucion)
        {
            string cantidad = devolucion.Cantidad.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("es-ES"));
            return $"El pedido {pedidoDevolucion} devuelve {cantidad} de {devolucion.Producto?.Trim()}, pero no hay ninguna factura del " +
                $"cliente {cliente?.Trim()} con esas unidades sin devolver (no lo ha comprado, o ya lo ha devuelto). No se puede facturar: " +
                "un abono tiene que corresponder a una venta facturada. Revise el cliente y las cantidades; si es correcto, avise a Informática.";
        }

        /// <summary>
        /// NestoAPI#570 y 16/11/26: la parte con reglas, separada de la base de datos para poder probarla.
        /// Por cada producto devuelto (sumando sus líneas) que no tenga ya su factura de origen indicada, mira si hay facturas de
        /// venta suficientes (sin pasarse de lo ya devuelto). Si no las hay, devuelve ese producto: con la venta en albarán si
        /// existe (#570: facturarla antes) o sin ella (no lo ha comprado o ya lo ha devuelto). Las ventas en albarán se buscan
        /// primero en todos los productos, porque su mensaje dice qué hacer.
        /// </summary>
        internal static async Task<DevolucionNoFacturable> BuscarDevolucionNoFacturable(
            IEnumerable<LinPedidoVta> lineas, ICollection<int> lineasConFacturaDeOrigen,
            Func<string, decimal, Task<bool>> hayFacturasDeOrigen,
            Func<string, Task<VentaSinFacturar>> ventaEnAlbaran)
        {
            DevolucionNoFacturable sinCompra = null;
            foreach (var devuelto in ProductosDevueltosSinOrigen(lineas, lineasConFacturaDeOrigen))
            {
                if (await hayFacturasDeOrigen(devuelto.Producto, devuelto.Cantidad))
                {
                    continue;
                }
                VentaSinFacturar venta = await ventaEnAlbaran(devuelto.Producto);
                if (venta != null)
                {
                    return new DevolucionNoFacturable { Producto = devuelto.Producto, Cantidad = devuelto.Cantidad, Venta = venta };
                }
                sinCompra = sinCompra ?? new DevolucionNoFacturable { Producto = devuelto.Producto, Cantidad = devuelto.Cantidad };
            }
            return sinCompra;
        }

        private static IEnumerable<(string Producto, decimal Cantidad)> ProductosDevueltosSinOrigen(
            IEnumerable<LinPedidoVta> lineas, ICollection<int> lineasConFacturaDeOrigen)
        {
            return (lineas ?? Enumerable.Empty<LinPedidoVta>())
                .Where(l => l.Cantidad < 0
                    && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE
                    && l.Estado <= Constantes.EstadosLineaVenta.ALBARAN
                    && !string.IsNullOrWhiteSpace(l.Producto)
                    && (lineasConFacturaDeOrigen == null || !lineasConFacturaDeOrigen.Contains(l.Nº_Orden)))
                .GroupBy(l => l.Producto)
                .Select(g => (g.Key, -g.Sum(l => (decimal)(l.Cantidad ?? 0))))
                .ToList();
        }

        /// <summary>NestoAPI#570: solo la venta en albarán que hay que facturar antes (null si no hay ninguna).</summary>
        internal static async Task<VentaSinFacturar> BuscarVentaSinFacturar(
            IEnumerable<LinPedidoVta> lineas, ICollection<int> lineasConFacturaDeOrigen,
            Func<string, decimal, Task<bool>> hayFacturasDeOrigen,
            Func<string, Task<VentaSinFacturar>> ventaEnAlbaran)
        {
            return (await BuscarDevolucionNoFacturable(lineas, lineasConFacturaDeOrigen, hayFacturasDeOrigen, ventaEnAlbaran))?.Venta;
        }

        /// <summary>NestoAPI#570: la venta en albarán que impide facturar la devolución (null si no hay o si no es ese el motivo).</summary>
        internal async Task<VentaSinFacturar> VentaSinFacturarQueImpideLaDevolucion(string empresa, CabPedidoVta cabPedido)
        {
            return (await DevolucionQueNoSePuedeFacturar(empresa, cabPedido))?.Venta;
        }

        /// <summary>
        /// NestoAPI#570 y 16/11/26: el producto devuelto que impide facturar la devolución (con su venta en albarán, si es por
        /// eso), o null. Si la comprobación falla, null: se factura como antes.
        /// </summary>
        internal async Task<DevolucionNoFacturable> DevolucionQueNoSePuedeFacturar(string empresa, CabPedidoVta cabPedido)
        {
            try
            {
                string cliente = cabPedido.Nº_Cliente;
                int numeroPedido = cabPedido.Número;
                // Las líneas de una copia de factura ya saben qué factura rectifican (#87)
                List<int> conOrigen = (await almacenRectificativasPendientes.LeerPendientes(empresa, numeroPedido))
                    .Select(p => p.NumeroLinea).ToList();
                var gestor = new Rectificativas.GestorFacturasRectificativas(db);

                return await BuscarDevolucionNoFacturable(cabPedido.LinPedidoVtas, conOrigen,
                    async (producto, cantidad) =>
                    {
                        try
                        {
                            _ = await gestor.BuscarFacturasOriginales(empresa?.Trim(), cliente?.Trim(), producto, cantidad);
                            return true;
                        }
                        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No se encontraron facturas suficientes"))
                        {
                            return false;
                        }
                    },
                    async producto =>
                    {
                        var venta = await db.LinPedidoVtas
                            .Where(l => l.Empresa == empresa && l.Nº_Cliente == cliente && l.Producto == producto
                                && l.Número != numeroPedido
                                && l.Estado == Constantes.EstadosLineaVenta.ALBARAN && l.Cantidad > 0)
                            .OrderByDescending(l => l.Fecha_Albarán)
                            .Select(l => new { l.Producto, Pedido = l.Número, Albaran = l.Nº_Albarán })
                            .FirstOrDefaultAsync();
                        return venta == null
                            ? null
                            : new VentaSinFacturar { Producto = venta.Producto, Pedido = venta.Pedido, Albaran = venta.Albaran };
                    });
            }
            catch (Exception ex)
            {
                // Si la comprobación falla, no es motivo para dejar de facturar: se factura como antes
                logService.LogError($"Verifactu #570: no se pudo comprobar si el pedido {cabPedido.Número} devuelve " +
                    $"una venta sin facturar: {ex.Message}", ex);
                return null;
            }
        }

        internal async Task VincularRectificativaFacturadaAMano(string empresa, string numeroFactura,
            string serieFactura, string cliente, int? pedido = null)
        {
            try
            {
                ISerieFacturaVerifactu serie = RegistroSeriesVerifactu.ObtenerSerie(serieFactura);
                if (serie == null || !serie.EsRectificativa)
                {
                    return;
                }

                string facturaPreferida = pedido.HasValue ? await FacturaOriginalDeAbonoSinFallar(empresa, pedido.Value) : null;
                if (await GenerarVinculacionesLifo(empresa, numeroFactura, cliente, facturaPreferida))
                {
                    // Con las vinculaciones ya en su sitio, la rectificativa puede declararse (#36)
                    await EnviarRectificativaAVerifactu(empresa, numeroFactura);
                }
            }
            catch (Exception ex)
            {
                // NestoAPI#346 (06/11/26): «No se encontraron facturas suficientes para rectificar…» se repetía cada día: deduplicado
                // por rectificativa, en memoria y contra ELMAH de los últimos 7 días.
                string mensaje = $"Verifactu #38: no se pudieron generar las vinculaciones LIFO " +
                    $"de la rectificativa {numeroFactura?.Trim()} (cliente {cliente?.Trim()}): {ex.Message}";
                if (Verifactu.DeduplicadorErroresVerifactu.EsNovedadEnElmah($"vinculacioneslifo|{numeroFactura?.Trim()}", mensaje))
                {
                    logService.LogError(mensaje, ex);
                }
            }
        }

        /// <summary>
        /// NestoAPI#760: la FacturaOriginal de la nota de recogida cuyo abono es este pedido (sustituible en los tests). Por defecto,
        /// NotasEntregaCabecera por SQL.
        /// </summary>
        internal Func<string, int, Task<string>> FacturaOriginalDeAbono { get; set; }

        private async Task<string> FacturaOriginalDeAbonoSinFallar(string empresa, int pedido)
        {
            try
            {
                Func<string, int, Task<string>> leer = FacturaOriginalDeAbono
                    ?? new NotasEntrega.RepositorioAbonosRecogida(db).LeerFacturaOriginalDelAbono;
                return await leer(empresa?.Trim(), pedido);
            }
            catch (Exception ex)
            {
                // Sin la factura original se vincula todo por el LIFO, como cualquier rectificativa hecha a mano.
                logService.LogError($"Abono por recogida #760: no se pudo leer la factura original del pedido {pedido}: {ex.Message}", ex);
                return null;
            }
        }

        /// <summary>
        /// Verifactu #38: genera las vinculaciones LIFO de una rectificativa que no las tiene
        /// (pedido negativo creado a mano, o copia cuyo guardado falló — caso RV2600001 del
        /// 20/08/26, GRANT de LinFacturaVtaRectificacion). Idempotente: si ya está vinculada
        /// no toca nada. Devuelve true si las ha CREADO ahora (el llamante decide si declara).
        /// </summary>
        internal async Task<bool> GenerarVinculacionesLifo(string empresa, string numeroFactura, string cliente, string facturaPreferida = null)
        {
            // ELMAH 20-21/08/26: el job llama con factura.Empresa TAL CUAL sale de la BD, y
            // CabFacturaVta.Empresa es char(3) → "1  ". LinFacturaVtaRectificacion.Empresa es
            // char(1), así que EF lanzaba DbEntityValidationException (MaxLength) en CADA
            // ejecución: RV2600001 se quedó sin declarar y el auto-curado metía 2 errores por
            // hora indefinidamente. Se normaliza aquí, que es donde se construye la entidad.
            string empresaLimpia = empresa?.Trim();
            string numeroLimpio = numeroFactura?.Trim();
            bool yaVinculada = await db.LinFacturaVtaRectificaciones
                .AnyAsync(r => r.Empresa == empresaLimpia && r.NumeroFactura.Trim() == numeroLimpio);
            if (yaVinculada)
            {
                return false;
            }

            List<LinPedidoVta> lineasRectificativas = await db.LinPedidoVtas
                .Where(l => l.Empresa == empresaLimpia && l.Nº_Factura.Trim() == numeroLimpio && l.Cantidad < 0)
                .ToListAsync();
            if (!lineasRectificativas.Any())
            {
                return false;
            }

            // Primero se resuelven TODAS las líneas y luego se añaden: si el LIFO de una
            // línea lanza, no queda ninguna vinculación a medias en el contexto.
            var gestor = new Rectificativas.GestorFacturasRectificativas(db);
            var nuevas = new List<LinFacturaVtaRectificacion>();
            foreach (LinPedidoVta linea in lineasRectificativas)
            {
                List<Models.Rectificativas.VinculacionRectificativa> vinculaciones =
                    await gestor.BuscarFacturasOriginales(empresaLimpia, cliente?.Trim(), linea.Producto,
                        -(linea.Cantidad ?? 0), facturaPreferida, Math.Abs(linea.Base_Imponible));
                nuevas.AddRange(vinculaciones.Select(v => new LinFacturaVtaRectificacion
                {
                    Empresa = empresaLimpia,
                    NumeroFactura = numeroLimpio,
                    NumeroLinea = linea.Nº_Orden,
                    FacturaOriginalNumero = v.FacturaOriginalNumero,
                    FacturaOriginalLinea = v.FacturaOriginalLinea,
                    CantidadRectificada = v.CantidadRectificada
                }));
            }
            foreach (LinFacturaVtaRectificacion nueva in nuevas)
            {
                _ = db.LinFacturaVtaRectificaciones.Add(nueva);
            }
            _ = await db.SaveChangesAsync();
            return nuevas.Any();
        }

        /// <summary>
        /// NestoAPI#892 (RV2600189, 24/11/26): auto-curado de una factura de serie rectificativa con líneas POSITIVAS, sin ninguna
        /// negativa y sin vinculaciones: es la rectificativa de otra rectificativa (deshace un abono) y se vincula a la rectificativa
        /// anterior del mismo cliente con esos productos en negativo (<see cref="Rectificativas.ReglaRectificativaDeRectificativa.Casar"/>:
        /// todas las líneas, cantidad exactamente contraria, una sola rectificativa, la del mismo pedido o la más reciente; si hay
        /// duda, no se cura). Lo ya corregido por otro documento (vinculaciones o copias pendientes) no cuenta. Devuelve true si las
        /// ha CREADO ahora. Las de la copia (GestorCopiaPedidos) son exactas y van antes: aquí solo se llega sin vinculaciones.
        /// </summary>
        internal async Task<bool> GenerarVinculacionesRectificativaDeRectificativa(CabFacturaVta factura)
        {
            if (factura == null || !RegistroSeriesVerifactu.EsSerieRectificativa(factura.Serie))
            {
                return false;
            }
            string empresaLimpia = factura.Empresa?.Trim();
            string numeroLimpio = factura.Número?.Trim();
            string clienteLimpio = factura.Nº_Cliente?.Trim();
            if (string.IsNullOrEmpty(clienteLimpio))
            {
                return false;
            }
            bool yaVinculada = await db.LinFacturaVtaRectificaciones
                .AnyAsync(r => r.Empresa == empresaLimpia && r.NumeroFactura.Trim() == numeroLimpio);
            if (yaVinculada)
            {
                return false;
            }

            List<LinPedidoVta> lineas = (factura.LinPedidoVtas ?? new List<LinPedidoVta>()).ToList();
            if (lineas.Any(l => (l.Cantidad ?? 0) < 0))
            {
                return false; // con alguna negativa no es deshacer un abono (la negativa la vincula el LIFO de #38)
            }
            List<Rectificativas.ReglaRectificativaDeRectificativa.LineaPositiva> positivas = lineas
                .Where(l => (l.Cantidad ?? 0) > 0 && !string.IsNullOrWhiteSpace(l.Producto))
                .Select(l => new Rectificativas.ReglaRectificativaDeRectificativa.LineaPositiva
                {
                    NumeroLinea = l.Nº_Orden,
                    Producto = l.Producto.Trim(),
                    Cantidad = l.Cantidad ?? 0
                })
                .ToList();
            if (!positivas.Any() || positivas.Count != lineas.Count(l => (l.Cantidad ?? 0) > 0))
            {
                return false; // una positiva sin producto no se sabe a qué corresponde
            }

            List<string> productos = positivas.Select(p => p.Producto).Distinct().ToList();
            var candidatas = (await db.LinPedidoVtas
                    .Where(l => l.Empresa == empresaLimpia && l.Nº_Cliente == clienteLimpio && productos.Contains(l.Producto)
                        && l.Cantidad < 0 && l.Estado == Constantes.EstadosLineaVenta.FACTURA && l.Nº_Factura != null)
                    .Select(l => new { l.Nº_Factura, l.Número, l.Nº_Orden, l.Producto, l.Cantidad })
                    .ToListAsync())
                .Where(l => !string.Equals(l.Nº_Factura.Trim(), numeroLimpio, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (!candidatas.Any())
            {
                return false;
            }

            // Solo rectificativas (no una venta con una línea negativa) y anteriores o del mismo día
            List<string> numeros = candidatas.Select(c => c.Nº_Factura.Trim()).Distinct().ToList();
            var cabeceras = (await db.CabsFacturasVtas
                    .Where(f => f.Empresa == empresaLimpia && numeros.Contains(f.Número))
                    .Select(f => new { f.Número, f.Serie, f.Fecha })
                    .ToListAsync())
                .Where(f => RegistroSeriesVerifactu.EsSerieRectificativa(f.Serie) && f.Fecha.Date <= factura.Fecha.Date)
                .GroupBy(f => f.Número.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Fecha, StringComparer.OrdinalIgnoreCase);
            if (!cabeceras.Any())
            {
                return false;
            }
            List<string> rectificativas = cabeceras.Keys.ToList();

            // Lo que ya corrige otro documento no se vuelve a corregir
            var yaCorregidas = new HashSet<string>(
                (await db.LinFacturaVtaRectificaciones
                    .Where(r => r.Empresa == empresaLimpia && rectificativas.Contains(r.FacturaOriginalNumero))
                    .Select(r => new { r.FacturaOriginalNumero, r.FacturaOriginalLinea })
                    .ToListAsync())
                .Select(r => Rectificativas.ReglaRectificativaDeRectificativa.Clave(r.FacturaOriginalNumero, r.FacturaOriginalLinea)));
            List<Models.Rectificativas.RectificativaPendienteDTO> pendientes =
                await almacenRectificativasPendientes.LeerPorFacturasOriginales(empresaLimpia, rectificativas)
                ?? new List<Models.Rectificativas.RectificativaPendienteDTO>();
            foreach (Models.Rectificativas.RectificativaPendienteDTO pendiente in pendientes)
            {
                _ = yaCorregidas.Add(Rectificativas.ReglaRectificativaDeRectificativa.Clave(pendiente.FacturaOriginalNumero, pendiente.FacturaOriginalLinea));
            }

            List<Rectificativas.ReglaRectificativaDeRectificativa.Vinculacion> vinculaciones =
                Rectificativas.ReglaRectificativaDeRectificativa.Casar(positivas,
                    candidatas
                        .Where(c => cabeceras.ContainsKey(c.Nº_Factura.Trim()))
                        .Select(c => new Rectificativas.ReglaRectificativaDeRectificativa.LineaAbonoAnterior
                        {
                            Factura = c.Nº_Factura.Trim(),
                            Fecha = cabeceras[c.Nº_Factura.Trim()],
                            Pedido = c.Número,
                            Linea = c.Nº_Orden,
                            Producto = c.Producto,
                            Cantidad = c.Cantidad ?? 0
                        }),
                    lineas.Select(l => (int?)l.Número).FirstOrDefault(),
                    yaCorregidas);
            if (vinculaciones == null || !vinculaciones.Any())
            {
                return false;
            }

            foreach (Rectificativas.ReglaRectificativaDeRectificativa.Vinculacion vinculacion in vinculaciones)
            {
                _ = db.LinFacturaVtaRectificaciones.Add(new LinFacturaVtaRectificacion
                {
                    Empresa = empresaLimpia,
                    NumeroFactura = numeroLimpio,
                    NumeroLinea = vinculacion.NumeroLinea,
                    FacturaOriginalNumero = vinculacion.FacturaOriginal,
                    FacturaOriginalLinea = vinculacion.LineaOriginal,
                    CantidadRectificada = vinculacion.Cantidad
                });
            }
            _ = await db.SaveChangesAsync();
            return true;
        }

        /// <summary>
        /// Issue #36: facturas originales que rectifica una rectificativa, leídas de las
        /// vinculaciones por línea de LinFacturaVtaRectificacion (una entrada por factura original
        /// distinta, con su serie/número/fecha reales de CabFacturaVta).
        /// </summary>
        internal async Task<List<Verifactu.VerifactuFacturaRectificada>> CargarFacturasRectificadas(string empresa, string numeroFacturaRectificativa)
        {
            string numeroRectificativa = numeroFacturaRectificativa?.Trim();
            List<string> numerosOriginales = await db.LinFacturaVtaRectificaciones
                .Where(r => r.Empresa == empresa && r.NumeroFactura.Trim() == numeroRectificativa)
                .Select(r => r.FacturaOriginalNumero)
                .Distinct()
                .ToListAsync();

            var facturasRectificadas = new List<Verifactu.VerifactuFacturaRectificada>();
            foreach (string numeroOriginal in numerosOriginales)
            {
                string numero = numeroOriginal?.Trim();
                CabFacturaVta original = await db.CabsFacturasVtas
                    .FirstOrDefaultAsync(f => f.Empresa == empresa && f.Número.Trim() == numero);
                if (original == null)
                {
                    logService.LogError($"Verifactu: no se encuentra la factura original {numero} " +
                        $"vinculada a la rectificativa {numeroFacturaRectificativa}");
                    continue;
                }
                facturasRectificadas.Add(new Verifactu.VerifactuFacturaRectificada
                {
                    Serie = original.Serie?.Trim(),
                    Numero = Verifactu.MapeadorFacturaVerifactu.NumeroSinSerie(original.Número, original.Serie),
                    FechaExpedicion = original.Fecha,
                    // NestoAPI#392: la rectificativa hereda la marca «declarar como simplificada» (→ R5)
                    DeclaradaSimplificada = original.VerifactuDeclararSimplificada == true
                });
            }
            return facturasRectificadas;
        }

        /// <summary>
        /// Recalcula los importes de las líneas de un pedido usando SQL directo.
        /// Esto garantiza que el redondeo sea exactamente el mismo que usa el procedimiento almacenado.
        /// Issue #242/#243: Unificar redondeo entre NestoAPI y procedimientos almacenados.
        /// </summary>
        /// <param name="db">Contexto de Entity Framework</param>
        /// <param name="pedido">Pedido a recalcular</param>
        /// <returns>True si se realizaron cambios, False si no hubo cambios</returns>
        private async Task<bool> RecalcularLineasPedido(NVEntities db, CabPedidoVta pedido, string usuario = null, string usuarioAutenticado = null)
        {
            if (pedido == null)
            {
                return false;
            }

            // Capturar totales ANTES del recálculo
            decimal baseImponibleAntes = pedido.LinPedidoVtas?
                .Where(l => l.Estado >= -1 && l.Estado <= 2)
                .Sum(l => l.Base_Imponible) ?? 0;
            decimal totalAntes = pedido.LinPedidoVtas?
                .Where(l => l.Estado >= -1 && l.Estado <= 2)
                .Sum(l => l.Total) ?? 0;

            var infoRecalculo = new StringBuilder();
            infoRecalculo.AppendLine($"Recálculo de líneas del pedido {pedido.Empresa}/{pedido.Número} antes de facturar");
            infoRecalculo.AppendLine($"Fecha/Hora: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            if (!string.IsNullOrWhiteSpace(usuario))
            {
                infoRecalculo.AppendLine($"Usuario:    {usuario}");
            }
            infoRecalculo.AppendLine();

            // NestoAPI#171: antes del UPDATE, capturar qué líneas y qué columna van a
            // cambiar, para poder documentarlo en ELMAH. Antes el log solo mostraba
            // agregados y podía salir "Dif: 0,00" si había compensación interlínea, lo
            // que generaba confusión en diagnóstico.
            //
            // Tras analizar prdCrearFacturaVta (29/04/26): el SP NO usa ImporteDto ni
            // ImporteIVA de las líneas (los recalcula desde Bruto y BaseImponible),
            // pero SÍ lee Total para el check de cuadre (tolerancia 0,02). Por eso el
            // UPDATE conserva las cuatro columnas en el WHERE y el diagnóstico imprime
            // solo aquellas con drift real, omitiendo el ruido de "Dif 0,0000".
            //
            // Carlos 02/12/26: la foto trae TODAS las líneas que se facturan (cambien o no) y ReglaDesvioLineasFactura
            // clasifica el desvío: COSMÉTICO (solo decimales del Total/IVA/RE de línea sin mover la suma redondeada de ningún
            // tipo de IVA; varios al día, el Total guardado con 2 decimales) va solo a la traza; REAL, a ELMAH.
            var lineasRecalculadas = await LeerLineasRecalculadasAsync(db, pedido.Empresa, pedido.Número).ConfigureAwait(false);
            var desvio = ReglaDesvioLineasFactura.Clasificar(lineasRecalculadas);
            if (desvio.LineasQueCambian.Any())
            {
                infoRecalculo.AppendLine(desvio.Tipo == TipoDesvioLineasFactura.Real
                    ? "  Por qué se apunta: " + string.Join("; ", desvio.Motivos)
                    : "  Solo decimales del total, el IVA o el RE de alguna línea: no cambia nada de lo que se factura.");
                infoRecalculo.AppendLine("  LÍNEAS QUE CAMBIAN:");
                foreach (var detalle in ReglaDesvioLineasFactura.DetallePorLinea(desvio))
                {
                    infoRecalculo.AppendLine("    " + detalle);
                }
                infoRecalculo.AppendLine();
            }

            // Ejecutar UPDATE SQL directo - misma fórmula que C# en GestorPedidosVenta.CalcularImportesLinea
            // IMPORTANTE: Solo Base Imponible se redondea a 2 decimales.
            // ImporteIVA, ImporteRE y Total NO se redondean (se guardan con más precisión).
            // El redondeo final a 2 decimales se hace al sumar en la factura, no línea a línea.
            //
            // Carlos 01/12/25: El SP prdCrearFacturaVta calcula los descuentos redondeando cada uno por separado:
            //   @ImpDtoProducto = sum(round(Bruto*DescuentoProducto,2))
            //   @ImpDtoCliente = sum(round(bruto*(1-(1-descuentoProducto)*(1-descuentoCliente)),2)) - @ImpDtoProducto
            //   etc.
            //
            // Carlos 02/12/25: IMPORTANTE - NO podemos modificar Bruto porque existe la restricción:
            //   CK_LinPedidoVta_5: ([bruto]=[precio]*[cantidad] OR [tipolinea]<>(1))
            //
            // Carlos 02/12/25: CLAVE PARA EL ASIENTO CONTABLE
            // El SP construye el asiento usando:
            //   - HABER Ventas (700): SUM(ROUND(Bruto, 2))
            //   - DEBE Descuentos (665): SUM(ROUND(Bruto * Dto, 2))
            //   - La diferencia (Ventas - Descuentos) debe ser igual a SUM(BaseImponible)
            //
            // Por tanto, BaseImponible debe calcularse como:
            //   BaseImponible = ROUND(Bruto, 2) - ROUND(Bruto * SumaDescuentos, 2)
            // Y NO como:
            //   BaseImponible = Bruto - ROUND(Bruto * SumaDescuentos, 2)  <-- INCORRECTO, causa descuadre
            //
            // La diferencia (ej: 67.4325 vs 67.43) se acumula en múltiples líneas y descuadra el asiento.
            //
            // Fórmulas CORRECTAS (coherentes con el asiento contable del SP):
            //   importeDto = ROUND(Bruto * sumaDescuentos, 2)
            //   baseImponible = ROUND(Bruto, 2) - importeDto   <-- Usar ROUND(Bruto, 2)!
            //   importeIVA = baseImponible * PorcentajeIVA / 100
            //   importeRE = baseImponible * PorcentajeRE
            //   total = baseImponible + importeIVA + importeRE
            // Estados de línea: -1=Pendiente, 1=En curso, 2=Albarán (las que se facturan)
            // No incluimos estado 4 (Facturado) porque el trigger no permite modificarlas
            //
            // NestoAPI#342 (pedido 921468): una línea puede llegar con PorcentajeIVA/PorcentajeRE
            // incoherentes con su código de IVA (ej: IVA='G21' pero PorcentajeIVA=0). La línea es
            // internamente coherente (Total = BI + BI*0), así que el auto-fix original no la tocaba,
            // pero el SP recalcula el IVA desde ParametrosIVA (código producto x código cliente) y
            // descuadra. Por eso el porcentaje canónico se toma de ParametrosIVA cuando existe la
            // combinación; si no existe (línea sin IVA, cliente exento...), se respeta el de la línea.
            // OJO unidades: [% IVA] va en porcentaje en ambos sitios, pero [% RE] va en porcentaje en
            // ParametrosIVA (5.20) y en fracción en LinPedidoVta.PorcentajeRE (0.0520) → dividir /100.
            string sql = @"
                ;WITH BaseCalculada AS (
                    SELECT
                        l.[Nº Orden],
                        l.Bruto,
                        ROUND(l.Bruto, 2) AS BrutoRedondeado,
                        ROUND(l.Bruto *
                            CASE WHEN l.[Aplicar Dto] = 1
                                THEN 1 - (1-l.DescuentoCliente)*(1-l.DescuentoProducto)*(1-l.Descuento)*(1-l.DescuentoPP)
                                ELSE 1 - (1-l.Descuento)*(1-l.DescuentoPP)
                            END
                        , 2) AS NuevoImporteDto,
                        -- CLAVE: Usar ROUND(Bruto, 2) para que cuadre con el asiento contable del SP
                        ROUND(l.Bruto, 2) - ROUND(l.Bruto *
                            CASE WHEN l.[Aplicar Dto] = 1
                                THEN 1 - (1-l.DescuentoCliente)*(1-l.DescuentoProducto)*(1-l.Descuento)*(1-l.DescuentoPP)
                                ELSE 1 - (1-l.Descuento)*(1-l.DescuentoPP)
                            END
                        , 2) AS NuevaBI,
                        COALESCE(pi.[% IVA], l.PorcentajeIVA) AS NuevoPorcentajeIVA,
                        COALESCE(pi.[% RE] / 100.0, l.PorcentajeRE) AS NuevoPorcentajeRE
                    FROM LinPedidoVta l
                    INNER JOIN CabPedidoVta c ON c.Empresa = l.Empresa AND c.Número = l.Número
                    LEFT JOIN ParametrosIVA pi ON pi.Empresa = l.Empresa
                        AND pi.[IVA Producto] = l.IVA
                        AND pi.[IVA Cliente/Prov] = c.IVA
                    WHERE l.Empresa = @empresa
                      AND l.Número = @numero
                      AND l.Estado BETWEEN -1 AND 2
                )
                UPDATE l
                SET
                    [Base Imponible] = bc.NuevaBI,
                    ImporteDto = bc.NuevoImporteDto,
                    PorcentajeIVA = bc.NuevoPorcentajeIVA,
                    PorcentajeRE = bc.NuevoPorcentajeRE,
                    ImporteIVA = bc.NuevaBI * bc.NuevoPorcentajeIVA / 100.0,
                    ImporteRE = bc.NuevaBI * bc.NuevoPorcentajeRE,
                    Total = bc.NuevaBI + (bc.NuevaBI * bc.NuevoPorcentajeIVA / 100.0) + (bc.NuevaBI * bc.NuevoPorcentajeRE)
                FROM LinPedidoVta l
                INNER JOIN BaseCalculada bc ON l.[Nº Orden] = bc.[Nº Orden]
                WHERE l.Empresa = @empresa
                  AND l.Número = @numero
                  AND l.Estado BETWEEN -1 AND 2
                  AND (
                      -- Detectar diferencia en Base Imponible o ImporteDto (coherencia con SP)
                      -- Tolerancia 0.0001 para detectar diferencias pequeñas que acumuladas causan descuadres
                      ABS(l.[Base Imponible] - bc.NuevaBI) > 0.0001
                      OR
                      ABS(l.ImporteDto - bc.NuevoImporteDto) > 0.0001
                      OR
                      -- NestoAPI#342: porcentajes incoherentes con ParametrosIVA
                      ABS(l.PorcentajeIVA - bc.NuevoPorcentajeIVA) > 0.0001
                      OR
                      ABS(l.PorcentajeRE - bc.NuevoPorcentajeRE) > 0.0001
                      OR
                      -- Detectar diferencia en ImporteIVA
                      ABS(l.ImporteIVA - (bc.NuevaBI * bc.NuevoPorcentajeIVA / 100.0)) > 0.0001
                      OR
                      -- Detectar diferencia en Total
                      ABS(l.Total - (bc.NuevaBI + (bc.NuevaBI * bc.NuevoPorcentajeIVA / 100.0) + (bc.NuevaBI * bc.NuevoPorcentajeRE))) > 0.0001
                  )";

            var empresaParam = new SqlParameter("@empresa", pedido.Empresa);
            var numeroParam = new SqlParameter("@numero", pedido.Número);

            int filasAfectadas = await db.Database.ExecuteSqlCommandAsync(sql, empresaParam, numeroParam);

            bool huboCambios = filasAfectadas > 0;

            if (huboCambios)
            {
                infoRecalculo.AppendLine($"  Líneas actualizadas: {filasAfectadas}");
                infoRecalculo.AppendLine($"  ✓ Cambios guardados correctamente via SQL directo");

                // Recargar las líneas desde la BD para que EF tenga los valores actualizados
                infoRecalculo.AppendLine($"  Recargando líneas desde BD...");
                if (pedido.LinPedidoVtas != null)
                {
                    foreach (var linea in pedido.LinPedidoVtas)
                    {
                        await db.Entry(linea).ReloadAsync();
                    }
                }
                infoRecalculo.AppendLine($"  ✓ Líneas recargadas correctamente");

                // Capturar totales DESPUÉS del recálculo
                decimal baseImponibleDespues = pedido.LinPedidoVtas?
                    .Where(l => l.Estado >= -1 && l.Estado <= 2)
                    .Sum(l => l.Base_Imponible) ?? 0;
                decimal totalDespues = pedido.LinPedidoVtas?
                    .Where(l => l.Estado >= -1 && l.Estado <= 2)
                    .Sum(l => l.Total) ?? 0;

                // Mostrar diferencias de importes
                infoRecalculo.AppendLine();
                infoRecalculo.AppendLine($"  IMPORTES:");
                infoRecalculo.AppendLine($"    Base Imponible: {baseImponibleAntes:N2} → {baseImponibleDespues:N2} (Dif: {baseImponibleDespues - baseImponibleAntes:+0.00;-0.00;0.00})");
                infoRecalculo.AppendLine($"    Total:          {totalAntes:N2} → {totalDespues:N2} (Dif: {totalDespues - totalAntes:+0.00;-0.00;0.00})");

                System.Diagnostics.Debug.WriteLine(infoRecalculo.ToString());

                // Carlos 02/12/26: a ELMAH solo el desvío REAL; el cosmético se queda en la traza.
                if (desvio.Tipo == TipoDesvioLineasFactura.Real)
                {
                    RegistrarRecalculoEnElmah(pedido, desvio, infoRecalculo.ToString(), usuario, usuarioAutenticado);
                }
                else
                {
                    System.Diagnostics.Trace.WriteLine($"[Recálculo de líneas] Pedido {pedido.Empresa?.Trim()}/{pedido.Número}: {filasAfectadas} línea(s) con solo decimales del total, el IVA o el RE; no se apunta en ELMAH.");
                }
            }
            else
            {
                System.Diagnostics.Debug.WriteLine($"  No se detectaron diferencias en las líneas del pedido {pedido.Número}");
            }

            return huboCambios;
        }

        private async Task<List<LineaRecalculadaFactura>> LeerLineasRecalculadasAsync(NVEntities db, string empresa, int numero)
        {
            // Misma fórmula que el UPDATE de RecalcularLineasPedido. Se duplica a
            // propósito en modo SELECT para no interferir con la transacción: solo
            // queremos una foto de lo que va a cambiar, no modificar nada todavía.
            // Carlos 02/12/26: TODAS las líneas que se facturan, no solo las que cambian: ReglaDesvioLineasFactura
            // necesita la suma de los Total por (%IVA, %RE) para saber si el desvío es solo cosmético.
            const string sql = @"
                ;WITH BaseCalculada AS (
                    SELECT
                        l.[Nº Orden],
                        ROUND(l.Bruto *
                            CASE WHEN l.[Aplicar Dto] = 1
                                THEN 1 - (1-l.DescuentoCliente)*(1-l.DescuentoProducto)*(1-l.Descuento)*(1-l.DescuentoPP)
                                ELSE 1 - (1-l.Descuento)*(1-l.DescuentoPP)
                            END
                        , 2) AS NuevoImporteDto,
                        ROUND(l.Bruto, 2) - ROUND(l.Bruto *
                            CASE WHEN l.[Aplicar Dto] = 1
                                THEN 1 - (1-l.DescuentoCliente)*(1-l.DescuentoProducto)*(1-l.Descuento)*(1-l.DescuentoPP)
                                ELSE 1 - (1-l.Descuento)*(1-l.DescuentoPP)
                            END
                        , 2) AS NuevaBI,
                        COALESCE(pi.[% IVA], l.PorcentajeIVA) AS NuevoPorcentajeIVA,
                        COALESCE(pi.[% RE] / 100.0, l.PorcentajeRE) AS NuevoPorcentajeRE
                    FROM LinPedidoVta l
                    INNER JOIN CabPedidoVta c ON c.Empresa = l.Empresa AND c.Número = l.Número
                    LEFT JOIN ParametrosIVA pi ON pi.Empresa = l.Empresa
                        AND pi.[IVA Producto] = l.IVA
                        AND pi.[IVA Cliente/Prov] = c.IVA
                    WHERE l.Empresa = @empresa
                      AND l.Número = @numero
                      AND l.Estado BETWEEN -1 AND 2
                )
                SELECT
                    l.[Nº Orden] AS NumeroOrden,
                    l.Producto AS Producto,
                    CAST(l.[Base Imponible] AS decimal(18,4)) AS BaseImponibleActual,
                    CAST(bc.NuevaBI AS decimal(18,4)) AS BaseImponibleNueva,
                    CAST(l.ImporteDto AS decimal(18,4)) AS ImporteDtoActual,
                    CAST(bc.NuevoImporteDto AS decimal(18,4)) AS ImporteDtoNuevo,
                    CAST(l.PorcentajeIVA AS decimal(18,4)) AS PorcentajeIVAActual,
                    CAST(bc.NuevoPorcentajeIVA AS decimal(18,4)) AS PorcentajeIVANuevo,
                    CAST(l.PorcentajeRE AS decimal(18,4)) AS PorcentajeREActual,
                    CAST(bc.NuevoPorcentajeRE AS decimal(18,4)) AS PorcentajeRENuevo,
                    CAST(l.ImporteIVA AS decimal(18,4)) AS ImporteIVAActual,
                    CAST(bc.NuevaBI * bc.NuevoPorcentajeIVA / 100.0 AS decimal(18,4)) AS ImporteIVANuevo,
                    CAST(l.ImporteRE AS decimal(18,4)) AS ImporteREActual,
                    CAST(bc.NuevaBI * bc.NuevoPorcentajeRE AS decimal(18,4)) AS ImporteRENuevo,
                    CAST(l.Total AS decimal(18,4)) AS TotalActual,
                    CAST(bc.NuevaBI + (bc.NuevaBI * bc.NuevoPorcentajeIVA / 100.0) + (bc.NuevaBI * bc.NuevoPorcentajeRE) AS decimal(18,4)) AS TotalNuevo
                FROM LinPedidoVta l
                INNER JOIN BaseCalculada bc ON l.[Nº Orden] = bc.[Nº Orden]
                WHERE l.Empresa = @empresa
                  AND l.Número = @numero
                  AND l.Estado BETWEEN -1 AND 2
                ORDER BY l.[Nº Orden]";

            return await db.Database
                .SqlQuery<LineaRecalculadaFactura>(sql,
                    new SqlParameter("@empresa", empresa),
                    new SqlParameter("@numero", numero))
                .ToListAsync()
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Apunta en ELMAH un recálculo de líneas antes de facturar con desvío REAL (<see cref="ReglaDesvioLineasFactura"/>).
        /// Es informativo para trazabilidad: no hubo error ni reintento (el recálculo es preventivo, antes del SP).
        /// Carlos 02/12/26: antes decía «Se detectó un error de descuadre… se reintentó la factura», que era falso.
        /// </summary>
        /// <param name="usuario">Usuario que se mandó al SP (parámetro de negocio, puede venir del cuerpo del request).</param>
        /// <param name="usuarioAutenticado">Identidad autenticada del request. Si se proporciona, se usa para el campo User
        /// del registro de ELMAH (no es spoofeable). Si es null, se cae a HttpContext.Current.User?.Identity?.Name.</param>
        private void RegistrarRecalculoEnElmah(CabPedidoVta pedido, DesvioLineasFactura desvio, string detallesRecalculo, string usuario = null, string usuarioAutenticado = null)
        {
            try
            {
                var mensajeCompleto = new StringBuilder();
                mensajeCompleto.AppendLine(ReglaDesvioLineasFactura.Titulo(pedido.Empresa, pedido.Número, desvio));
                if (!string.IsNullOrWhiteSpace(usuario))
                {
                    mensajeCompleto.AppendLine($"Usuario: {usuario}");
                }
                mensajeCompleto.AppendLine();
                mensajeCompleto.AppendLine("Antes de crear la factura se recalculan las líneas del pedido con la misma fórmula que el procedimiento de facturar y se guardan así; la factura sale con ellas.");
                mensajeCompleto.AppendLine();
                mensajeCompleto.AppendLine(detallesRecalculo);

                var excepcionInfo = new System.ApplicationException(mensajeCompleto.ToString());
                excepcionInfo.Data["Pedido"] = pedido.Número;
                excepcionInfo.Data["Empresa"] = pedido.Empresa;
                excepcionInfo.Data["Cliente"] = pedido.Nº_Cliente;
                excepcionInfo.Data["Usuario"] = usuario ?? "(desconocido)";
                excepcionInfo.Data["TipoError"] = "AUTO_FIX_DESCUADRE"; // el mismo de siempre, para las búsquedas en ELMAH
                excepcionInfo.Data["Desvio"] = desvio?.Tipo.ToString();
                excepcionInfo.Data["ModoRedondeo"] = RoundingHelper.UsarAwayFromZero ? "AwayFromZero" : "ToEven";

                // Construimos el Error a mano para poder forzar User con la identidad
                // autenticada cuando esté disponible. No usamos ErrorSignal.Raise porque
                // ELMAH lee User de HttpContext.Current.User y, tras los await con
                // ConfigureAwait(false), ese principal se pierde con frecuencia y el
                // registro queda anónimo aunque el JWT viniera correcto.
                var httpContext = HttpContext.Current;
                var error = httpContext != null
                    ? new Error(excepcionInfo, httpContext)
                    : new Error(excepcionInfo);
                if (!string.IsNullOrWhiteSpace(usuarioAutenticado))
                {
                    error.User = usuarioAutenticado;
                }
                // NestoAPI#182: el auto-fix se registra en plena facturación, dentro de la
                // transacción: sin Suppress, la conexión de ELMAH se alista en ella y el log se
                // pierde (o revienta) justo en el diagnóstico que más falta hace.
                ElmahHelper.SinTransaccion(() => ErrorLog.GetDefault(httpContext)?.Log(error));

                System.Diagnostics.Debug.WriteLine($"[ELMAH] Registrado recálculo de líneas para pedido {pedido.Número}");
            }
            catch (Exception ex)
            {
                // Si falla el registro en ELMAH, no interrumpir el flujo
                System.Diagnostics.Debug.WriteLine($"[ELMAH] Error al registrar el recálculo de líneas: {ex.Message}");
            }
        }
    }
}