using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Clientes.AccesoApp;
using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using Elmah;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>Nesto#259: constancia en ELMAH (informativa, no es un error) de las facturas mandadas a mano por correo.</summary>
    public class FacturasEnviadasPorCorreoInfo : Exception
    {
        public FacturasEnviadasPorCorreoInfo(string mensaje) : base(mensaje) { }
    }

    public class GestorFacturas : IGestorFacturas
    {
        private readonly IServicioFacturas servicio;
        private readonly ILectorParametrosUsuario lectorParametros;

        // Verifactu #35: interruptor de impresión del QR tributario en las facturas PDF.
        // Independiente de Verifacti:Habilitado a propósito: en la fase en sombra se envía al
        // sandbox (Habilitado=true) pero el QR de preproducción NO debe imprimirse todavía.
        // #326: la clave es del proveedor; se pregunta al único punto que lo conoce.
        internal static bool MostrarQrVerifactuEnPdf => Verifactu.ProveedorVerifactu.MostrarQrEnPdf;

        /// <summary>
        /// Verifactu #35 (petición expresa de Carlos, 20/07/26): un QR registrado en el SANDBOX
        /// apunta a la AEAT de preproducción (prewww*.aeat.es) y no debe llegar al papel del
        /// cliente JAMÁS, ni siquiera con MostrarQrEnPdf activado. Es un invariante por factura,
        /// no solo de configuración: una factura registrada durante la fase en sombra conserva su
        /// QR de pruebas para siempre, y al reimprimirla en la era de producción tampoco debe
        /// imprimirlo. Sin URL persistida no se puede garantizar que sea de producción → no se imprime.
        /// </summary>
        internal static bool EsQrDeProduccion(string verifactuUrl)
        {
            return !string.IsNullOrWhiteSpace(verifactuUrl)
                && verifactuUrl.IndexOf("prewww", StringComparison.OrdinalIgnoreCase) < 0;
        }

        /// <summary>
        /// NestoAPI#522: interruptor del justificante provisional. Fecha (yyyy-MM-dd) a partir de la
        /// cual una factura de una serie que tramita Verifactu y que aún NO está registrada se
        /// imprime y se envía como «DOCUMENTO PROVISIONAL» en vez de como factura. Vacío = apagado
        /// (fase en sombra: hoy todo se imprime como siempre). Se pondrá a la fecha de entrada en
        /// producción (01/12/2026) junto con la api-key real (#42); las facturas anteriores a esa
        /// fecha no tenían obligación de registro y siguen imprimiéndose como facturas. Internal
        /// set para tests.
        /// </summary>
        internal static DateTime? JustificanteProvisionalDesde { get; set; } = LeerJustificanteProvisionalDesde();

        internal const string CLAVE_JUSTIFICANTE_PROVISIONAL_DESDE = "Verifactu:JustificanteProvisionalDesde";

        private static DateTime? LeerJustificanteProvisionalDesde()
        {
            string valor = System.Configuration.ConfigurationManager.AppSettings[CLAVE_JUSTIFICANTE_PROVISIONAL_DESDE];
            return DateTime.TryParse(valor?.Trim(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime fecha)
                ? fecha.Date
                : (DateTime?)null;
        }

        /// <summary>
        /// NestoAPI#522: ¿esta factura tiene que salir como justificante provisional? Solo con el
        /// interruptor encendido, con fecha igual o posterior a él, de una serie que tramita
        /// Verifactu y SIN registro: sin UUID, o con un UUID del sandbox (URL de preproducción
        /// prewww*.aeat.es, que no es un registro válido). Una factura registrada sin URL persistida
        /// se da por registrada (el UUID manda; la URL solo sirve para descartar el sandbox).
        /// </summary>
        internal static bool EsDocumentoProvisional(CabFacturaVta cabFactura)
        {
            if (cabFactura == null || JustificanteProvisionalDesde == null
                || cabFactura.Fecha.Date < JustificanteProvisionalDesde.Value)
            {
                return false;
            }
            bool registrada = !string.IsNullOrWhiteSpace(cabFactura.VerifactuUUID)
                && (string.IsNullOrWhiteSpace(cabFactura.VerifactuURL)
                    || cabFactura.VerifactuURL.IndexOf("prewww", StringComparison.OrdinalIgnoreCase) < 0);
            if (registrada)
            {
                return false;
            }
            ISerieFacturaVerifactu serie = RegistroSeriesVerifactu.ObtenerSerie(cabFactura.Serie);
            return serie != null && serie.TramitaVerifactu;
        }

        /// <summary>
        /// NestoAPI#522: nota al pie del justificante provisional. Dice claramente que NO es una
        /// factura e indica cómo obtenerla después (lo que pide la FAQ de Verifacti).
        /// </summary>
        internal static string TextoAvisoDocumentoProvisional(string numeroFactura, System.Net.Mail.MailAddress correoContacto)
        {
            string comoObtenerla = correoContacto != null
                ? $"La recibirá por correo electrónico en cuanto se emita; si no la recibe, puede solicitarla en {correoContacto.Address}."
                : "La recibirá en cuanto se emita; si no la recibe, solicítenosla.";
            return "DOCUMENTO PROVISIONAL: NO ES UNA FACTURA. Por una incidencia técnica en el sistema de " +
                $"registro de facturación (VERI*FACTU), la factura {numeroFactura?.Trim()} todavía no ha podido " +
                $"emitirse. Se emitirá con este mismo número en cuanto se restablezca el servicio. {comoObtenerla}";
        }

        /// <summary>NestoAPI#593 (aviso): la nota del cheque regalo nunca rompe el PDF de la factura.</summary>
        private string LeerNotaChequeRegalo(string empresa, string numeroFactura)
        {
            try
            {
                return servicio.LeerNotaChequeRegalo(empresa?.Trim(), numeroFactura?.Trim());
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Cheques regalo #593] No se pudo leer la nota del cheque de la factura " +
                    $"{numeroFactura?.Trim()}: {ex.Message}", ex));
                return null;
            }
        }

        public GestorFacturas()
        {
            servicio = new ServicioFacturas();
            lectorParametros = new LectorParametrosUsuario();
        }

        public GestorFacturas(IServicioFacturas servicio) : this(servicio, new LectorParametrosUsuario())
        {
        }

        public GestorFacturas(IServicioFacturas servicio, ILectorParametrosUsuario lectorParametros)
        {
            this.servicio = servicio;
            this.lectorParametros = lectorParametros;
        }

        /// <summary>
        /// Sugerencia 1167 (Paloma, 11/11/26): (usuario) → a nombre de quién sale una factura mandada A MANO (EnviarFacturasACorreo).
        /// Null (por defecto, y en el envío diario o la factura de Verifactu, que no lo usan): a nombre de la empresa, como antes.
        /// </summary>
        internal Func<string, EnvioDocumentosCorreo.RemitenteUsuario> RemitenteDelUsuario { get; set; }

        // virtual: costura para que los tests del envío diario (#261) puedan forzar el fallo de
        // una factura concreta sin tocar el stack real de PDF (QuestPDF/RDLC -> SkiaSharp nativo).
        public virtual ByteArrayContent FacturaEnPDF(string empresa, string numeroFactura)
        {
            Factura factura = LeerFactura(empresa, numeroFactura);
            List<Factura> facturas = new List<Factura>
            {
                factura
            };
            return FacturasEnPDF(facturas);
        }

        public ByteArrayContent FacturasEnPDF(List<Factura> facturas, bool papelConMembrete = false, string usuario = null, bool mostrarImagenes = false, bool forzarQuestPdf = false)
        {
            if (mostrarImagenes)
            {
                CargarUrlsImagenProductos(facturas);
            }

            // Determinar qué motor usar según el parámetro del usuario.
            // forzarQuestPdf: los clientes de TiendasNuevaVision no son usuarios de Nesto (no tienen
            // ParametrosUsuario), y para la tienda online se decidió usar siempre QuestPDF (TiendasNuevaVision#15)
            IGeneradorPdfFacturas generador = forzarQuestPdf
                ? new GeneradorPdfFacturasQuestPdf()
                : ObtenerGeneradorPdf(usuario);
            return generador.GenerarPdf(facturas, papelConMembrete, mostrarImagenes);
        }

        /// <summary>
        /// Carga en paralelo las URLs de imagen de todos los productos de las facturas.
        /// Issue #111: Usa ProductoDTO.RutaImagen() para obtener la URL desde el servicio externo.
        /// </summary>
        private void CargarUrlsImagenProductos(List<Factura> facturas)
        {
            // Recopilar todas las líneas con producto
            var lineasConProducto = facturas
                .Where(f => f.Lineas != null)
                .SelectMany(f => f.Lineas)
                .Where(l => !string.IsNullOrWhiteSpace(l.Producto))
                .ToList();

            if (!lineasConProducto.Any()) return;

            // Obtener productos únicos para no duplicar llamadas HTTP
            var productosUnicos = lineasConProducto
                .Select(l => l.Producto.Trim())
                .Distinct()
                .ToList();

            // Cargar URLs en paralelo (Task.Run evita deadlock por SynchronizationContext de ASP.NET)
            var urlsPorProducto = Task.Run(async () =>
            {
                var tareas = productosUnicos.ToDictionary(
                    p => p,
                    p => ProductoDTO.RutaImagen(p)
                );

                try
                {
                    await Task.WhenAll(tareas.Values);
                }
                catch
                {
                    // Si falla alguna, continuar con las que se pudieron cargar
                }

                return tareas.ToDictionary(
                    t => t.Key,
                    t => t.Value.Status == TaskStatus.RanToCompletion ? t.Value.Result : null
                );
            }).GetAwaiter().GetResult();

            foreach (var linea in lineasConProducto)
            {
                string productoKey = linea.Producto.Trim();
                if (urlsPorProducto.TryGetValue(productoKey, out string url) && !string.IsNullOrEmpty(url))
                {
                    linea.UrlImagen = url;
                }
            }

            // Marcar las facturas para que el generador sepa que debe mostrar imágenes
            foreach (var factura in facturas)
            {
                factura.MostrarImagenes = true;
            }
        }

        /// <summary>
        /// Nesto#340 (Fase 2, retirada de flags 20/08/26): el flag MotorPdfFacturas llevaba
        /// semanas al 100% en QuestPDF (el "(defecto)" y TODOS los usuarios de ParametrosUsuario):
        /// el camino RDLC era código muerto. Switch directo. NestoAPI#735: GeneradorPdfFacturasRdlc y los
        /// .rdlc de factura ya se han borrado.
        /// </summary>
        internal IGeneradorPdfFacturas ObtenerGeneradorPdf(string usuario)
        {
            return new GeneradorPdfFacturasQuestPdf();
        }

        public Factura LeerFactura(string empresa, string numeroFactura)
        {

            CabFacturaVta cabFactura = servicio.CargarCabFactura(empresa, numeroFactura);
            if (cabFactura == null)
            {
                // NestoAPI#573: pedir la factura «FDM» (lo que enseña un pedido de fin de mes sin
                // facturar) acababa en una referencia nula. Es un dato que no existe, no un fallo.
                throw new Exceptions.NestoBusinessException($"No existe la factura {numeroFactura?.Trim()}.")
                {
                    StatusCode = System.Net.HttpStatusCode.NotFound
                };
            }
            LinPedidoVta primeraLinea = cabFactura.LinPedidoVtas.FirstOrDefault();
            ISerieFactura serieFactura = LeerSerie(cabFactura.Serie);

            CabPedidoVta cabPedido = primeraLinea != null ? servicio.CargarCabPedido(empresa, primeraLinea.Número) : null;
            // IMPORTANTE: Los clientes siempre están en EMPRESA_POR_DEFECTO ('1'),
            // incluso cuando la factura se crea en empresa espejo ('3') por traspaso.
            Cliente clienteEntrega = servicio.CargarCliente(Constantes.Empresas.EMPRESA_POR_DEFECTO, cabFactura.Nº_Cliente, cabFactura.Contacto);
            Cliente clienteRazonSocial = clienteEntrega;
            if (!clienteRazonSocial.ClientePrincipal)
            {
                clienteRazonSocial = servicio.CargarClientePrincipal(Constantes.Empresas.EMPRESA_POR_DEFECTO, cabFactura.Nº_Cliente);
            }

            Empresa empresaFactura = servicio.CargarEmpresa(empresa);
            DireccionFactura direccionEmpresa = CargarDireccionEmpresa(empresaFactura);
            // Verifactu: usar datos fiscales persistidos en CabFacturaVta si existen,
            // para que la factura muestre la dirección que tenía cuando se emitió.
            // Fallback a datos del cliente para facturas antiguas sin datos persistidos.
            DireccionFactura direccionRazonSocial = TieneDatosFiscalesPersistidos(cabFactura)
                ? CargarDireccionRazonSocialDesdeFactura(cabFactura)
                : CargarDireccionRazonSocial(clienteRazonSocial, conDireccion2: false); // NestoAPI#874: una factura emitida no cambia
            DireccionFactura direccionEntrega = CargarDireccionEntrega(clienteEntrega);

            List<DireccionFactura> direcciones = new List<DireccionFactura>
            {
                direccionEmpresa,
                direccionRazonSocial,
                direccionEntrega
            };

            List<LinPedidoVta> lineasOrigen = cabFactura.LinPedidoVtas?.OrderBy(l => l.Nº_Orden).ToList()
                ?? new List<LinPedidoVta>();
            List<LineaFactura> lineas = new List<LineaFactura>();
            foreach (LinPedidoVta linea in lineasOrigen)
            {
                LineaFactura lineaNueva = new LineaFactura
                {
                    // Hay líneas de factura sin albarán (Nº_Albarán/Fecha_Albarán null): forzar el cast
                    // lanzaba InvalidOperationException ("El objeto que acepta valores Null debe tener un
                    // valor") y tumbaba el envío del día (EnviarFacturasDia). El modelo ya contempla
                    // Albaran == 0 (TextoAlbaran muestra "Pedido N" en vez de "Albarán...").
                    Albaran = linea.Nº_Albarán ?? 0,
                    FechaAlbaran = linea.Fecha_Albarán ?? default(DateTime),
                    Cantidad = linea.Cantidad,
                    Descripcion = linea.Texto?.Trim(),
                    Descuento = linea.SumaDescuentos,
                    Importe = linea.Base_Imponible,
                    PrecioUnitario = linea.Precio,
                    Producto = linea.Producto?.Trim(),
                    Pedido = linea.Número,
                    Estado = linea.Estado,
                    Picking = linea.Picking ?? 0,
                    Contacto = linea.Contacto?.Trim(),
                    DescuentoPP = linea.DescuentoPP // NestoAPI#243
                };

                if (linea.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                {
                    Producto producto = servicio.CargarProducto(linea.Empresa, linea.Producto);
                    lineaNueva.Tamanno = producto.Tamaño;
                    lineaNueva.UnidadMedida = producto.UnidadMedida?.Trim();
                }
                lineas.Add(lineaNueva);
            }

            // NestoAPI#196: en facturas multi-dirección (líneas con contactos distintos) o
            // mono-dirección que difiere de la cabecera, resolvemos la dirección de entrega por
            // línea para que el PDF imprima a qué dirección fue cada albarán.
            AsignarDireccionesEntrega(lineas, lineasOrigen, cabFactura.Nº_Cliente, cabFactura.Contacto);

            decimal importeTotal = 0;

            // Suplidos (23/12/26): las líneas «SUP» sin IVA no van en las bases: van en su bloque y suman en el total, que no cambia.
            // Sin suplidos, ConImpuestos son todas las líneas, en el mismo orden: los totales de siempre.
            LineasSeparadasSuplidos separadas = ReglaSuplidoFactura.Separar(cabFactura.LinPedidoVtas);
            List<TotalFactura> totales = new List<TotalFactura>();
            var gruposTotal = separadas.ConImpuestos.GroupBy(l => new { l.PorcentajeIVA, l.PorcentajeRE });
            foreach (var grupoTotal in gruposTotal)
            {
                IEnumerable<LinPedidoVta> lineasGrupo = separadas.ConImpuestos.Where(l => l.PorcentajeIVA == grupoTotal.Key.PorcentajeIVA && l.PorcentajeRE == grupoTotal.Key.PorcentajeRE);
                TotalFactura total = new TotalFactura
                {
                    BaseImponible = lineasGrupo.Sum(l => l.Base_Imponible),
                    ImporteIVA = Math.Round(lineasGrupo.Sum(l => l.ImporteIVA), 2, MidpointRounding.AwayFromZero),
                    ImporteRecargoEquivalencia = Math.Round(lineasGrupo.Sum(l => l.PorcentajeRE * l.Base_Imponible), 2, MidpointRounding.AwayFromZero),
                    PorcentajeIVA = grupoTotal.Key.PorcentajeIVA / 100M,
                    PorcentajeRecargoEquivalencia = grupoTotal.Key.PorcentajeRE
                };
                totales.Add(total);
                importeTotal += total.BaseImponible + total.ImporteIVA + total.ImporteRecargoEquivalencia;
            }
            List<SuplidoFactura> suplidos = SuplidosFactura(separadas);
            decimal totalSuplidos = suplidos != null ? separadas.TotalSuplidos : 0M;
            importeTotal = Math.Round(importeTotal + totalSuplidos, 2, MidpointRounding.AwayFromZero);


            List<VendedorFactura> vendedores = servicio.CargarVendedoresFactura(empresa, numeroFactura);

            // Issue #96: Detectar impagados pendientes (TipoApunte=4 con ImportePdte!=0)
            List<ImpagadoPendiente> impagadosPendientes = servicio.CargarImpagadosPendientes(
                empresa, clienteRazonSocial.Nº_Cliente, numeroFactura);
            bool impagadosAplicados = false;
            List<VencimientoFactura> vencimientos = null;

            if (impagadosPendientes != null && impagadosPendientes.Any())
            {
                // Cuando hay impagados, usar los efectos originales (del asiento de la factura)
                // para obtener una lista limpia y aplicar los impagados encima
                vencimientos = servicio.CargarVencimientosOriginales(empresa, clienteRazonSocial.Nº_Cliente, numeroFactura);
                if (vencimientos.Sum(v => v.Importe) == importeTotal)
                {
                    AplicarImpagados(vencimientos, impagadosPendientes);
                    impagadosAplicados = true;
                }
            }

            if (!impagadosAplicados)
            {
                // Algoritmo existente: cargar todos los registros de cartera y limpiar
                vencimientos = servicio.CargarVencimientosExtracto(empresa, clienteRazonSocial.Nº_Cliente, numeroFactura);
                if (vencimientos.Count > 1)
                {
                    List<VencimientoFactura> vencimientosPendientes = vencimientos.Where(v => v.ImportePendiente != 0).ToList();
                    if (vencimientosPendientes.Sum(v => v.ImportePendiente) == importeTotal)
                    {
                        vencimientos = vencimientosPendientes;
                    }
                    else
                    {
                        // Issue #96: Buscar los últimos vencimientos válidos desde el final.
                        // Esto maneja múltiples rondas de modificación de plazos de pago.
                        List<VencimientoFactura> ultimosVencimientos = ObtenerUltimosVencimientos(vencimientos, importeTotal);
                        if (ultimosVencimientos != null)
                        {
                            vencimientos = ultimosVencimientos;
                        }
                        else
                        {
                            // Fallback: limpieza lineal para modificaciones parciales
                            decimal totalAcumulado = 0;
                            int i = 0;

                            while (i < vencimientos.Count)
                            {
                                totalAcumulado += vencimientos[i].Importe;
                                if (totalAcumulado == 0)
                                {
                                    vencimientos.RemoveRange(0, i + 1);
                                    i = 0;
                                }
                                else
                                {
                                    if (i > 0 && vencimientos[i].Importe < 0)
                                    {
                                        vencimientos[i - 1].Importe += vencimientos[i].Importe;
                                        vencimientos.RemoveAt(i);
                                    }
                                    i++;
                                }
                            }
                        }
                    }
                }

                if (vencimientos.Sum(v => v.Importe) != importeTotal)
                {
                    vencimientos = servicio.CargarVencimientosOriginales(empresa, clienteRazonSocial.Nº_Cliente, numeroFactura);
                }

                if (vencimientos.Sum(v => v.Importe) != importeTotal)
                {
                    // Diagnóstico detallado para identificar la causa del descuadre
                    var sumaVencimientos = vencimientos.Sum(v => v.Importe);
                    var diferencia = importeTotal - sumaVencimientos;
                    var detalleVencimientos = vencimientos.Count > 0
                        ? string.Join(", ", vencimientos.Select(v => $"{v.Importe:F2}€"))
                        : "SIN VENCIMIENTOS";
                    throw new Exception(
                        $"No cuadran los vencimientos con el total de la factura. " +
                        $"Total calculado: {importeTotal:F2}€, Suma vencimientos: {sumaVencimientos:F2}€, " +
                        $"Diferencia: {diferencia:F2}€, Vencimientos encontrados: {vencimientos.Count} [{detalleVencimientos}], " +
                        $"Empresa búsqueda: {empresa}, Cliente: {clienteRazonSocial.Nº_Cliente?.Trim()}");
                }
            }

            foreach (VencimientoFactura vencimiento in vencimientos)
            {
                if (vencimiento.CCC != null && vencimiento.CCC.Trim() != "")
                {
                    continue;
                }

                vencimiento.Iban = vencimiento.FormaPago == "TRN" || vencimiento.FormaPago == "CNF" ? servicio.CuentaBancoEmpresa(empresa) : "<<< No Procede >>>";
            }

            string tipoDocumento = string.Empty;

            tipoDocumento = totales.Sum(t => t.BaseImponible) + totalSuplidos >= 0
                ? Constantes.Facturas.TiposDocumento.FACTURA
                : Constantes.Facturas.TiposDocumento.FACTURA_RECTIFICATIVA;

            // NestoAPI#522: sin registro en Verifactu (caída del proveedor o de la conexión) el
            // documento NO puede entregarse como factura: sale como justificante provisional, con
            // el mismo detalle, y la factura definitiva (con QR) saldrá por el circuito normal en
            // cuanto se registre. Apagado hasta configurar Verifactu:JustificanteProvisionalDesde.
            bool esDocumentoProvisional = EsDocumentoProvisional(cabFactura);
            List<NotaFactura> notasAlPie = serieFactura.Notas;
            if (esDocumentoProvisional)
            {
                tipoDocumento = Constantes.Facturas.TiposDocumento.DOCUMENTO_PROVISIONAL;
                notasAlPie = new List<NotaFactura>
                {
                    new NotaFactura { Nota = TextoAvisoDocumentoProvisional(cabFactura.Número, serieFactura.CorreoDesdeFactura) }
                };
                if (serieFactura.Notas != null)
                {
                    notasAlPie.AddRange(serieFactura.Notas);
                }
            }

            // NestoAPI#593 (aviso): la factura que generó un cheque regalo lo dice al pie (lista nueva: no se toca
            // la de la serie)
            string notaChequeRegalo = LeerNotaChequeRegalo(cabFactura.Empresa, cabFactura.Número);
            if (!string.IsNullOrWhiteSpace(notaChequeRegalo))
            {
                notasAlPie = new List<NotaFactura>(notasAlPie ?? new List<NotaFactura>())
                {
                    new NotaFactura { Nota = notaChequeRegalo }
                };
            }


            // Verifactu: usar NIF persistido si existe
            string nifFactura = TieneDatosFiscalesPersistidos(cabFactura)
                ? cabFactura.CifNif?.Trim()
                : clienteRazonSocial.CIF_NIF?.Trim();

            Factura factura = new Factura
            {
                Cliente = cabFactura.Nº_Cliente.Trim(),
                Comentarios = cabPedido?.Comentarios?.Trim(),
                CorreoDesde = serieFactura.CorreoDesdeFactura,
                Delegacion = primeraLinea.Delegación?.Trim(),
                Direcciones = direcciones,
                DatosRegistrales = empresaFactura.TextoFactura?.Trim(),
                Fecha = cabFactura.Fecha,
                ImporteTotal = importeTotal,
                Lineas = lineas,
                Nif = nifFactura,
                NotasAlPie = notasAlPie,
                EsDocumentoProvisional = esDocumentoProvisional,
                NumeroFactura = cabFactura.Número?.Trim(),
                Ruta = cabPedido.Ruta?.Trim(),
                Serie = cabFactura.Serie?.Trim(),
                SuPedido = cabFactura.SuPedido?.Trim(),
                TipoDocumento = tipoDocumento,
                // NestoAPI#243: PP del documento = el de las líneas (uniforme; procede de los plazos de
                // pago de la cabecera). Max() solo ignora líneas sin PP (p.ej. portes). Ver el porqué
                // de no contemplar PP mixto en GeneradorPdfFacturasQuestPdf.ComponerDescuentoProntoPago.
                DescuentoPP = lineas.Select(l => l.DescuentoPP).DefaultIfEmpty(0m).Max(),
                Totales = totales,
                Suplidos = suplidos,
                TotalSuplidos = totalSuplidos,
                UrlLogo = serieFactura.UrlLogo,
                UsaFormatoTicket = serieFactura.UsaFormatoTicket,
                // Verifactu #35: el QR persistido solo se imprime si está activado explícitamente
                // Y además la URL registrada es de la AEAT de producción (los QR del sandbox no se
                // imprimen nunca, ver EsQrDeProduccion).
                VerifactuQrBase64 = MostrarQrVerifactuEnPdf && EsQrDeProduccion(cabFactura.VerifactuURL)
                    ? cabFactura.VerifactuQR
                    : null,
                Vencimientos = vencimientos.OrderBy(v => v.Vencimiento).ToList(),
                Vendedores = vendedores
            };

            return factura;
        }

        /// <summary>
        /// Suplidos (23/12/26): el bloque del PDF, una fila por línea «SUP» sin IVA con importe (concepto e importe). Null si no hay
        /// ninguno, para que la factura de siempre no lleve nada nuevo.
        /// </summary>
        internal static List<SuplidoFactura> SuplidosFactura(LineasSeparadasSuplidos separadas)
        {
            if (separadas == null || !separadas.HaySuplidos)
            {
                return null;
            }
            return separadas.SuplidosValidos
                .Where(l => l.Base_Imponible != 0)
                .OrderBy(l => l.Nº_Orden)
                .Select(l => new SuplidoFactura
                {
                    Descripcion = string.IsNullOrWhiteSpace(l.Texto) ? l.Producto?.Trim() : l.Texto.Trim(),
                    Importe = l.Base_Imponible
                })
                .ToList();
        }

        public Factura LeerPedido(string empresa, int pedido) => LeerPedido(empresa, pedido, false);

        /// <summary>
        /// Incidencia 1534 (Carlos 01/12/26): <paramref name="forzarPrecios"/> pone precios aunque la ficha diga «sin valorar». SOLO
        /// lo usa el envío del pedido con precios al correo de facturación (cargo 22, con confirmación): ni la descarga ni ningún
        /// otro camino lo pasan. Ver <see cref="PonerPreciosPedido"/>.
        /// </summary>
        internal Factura LeerPedido(string empresa, int pedido, bool forzarPrecios)
        {
            CabPedidoVta cabPedido = servicio.CargarCabPedido(empresa, pedido);
            if (cabPedido == null)
            {
                throw new Exception($"No existe el pedido {pedido}");
            }
            // NestoAPI#538: hay cabeceras sin ninguna línea (927024, 25/09/26). Imprimirlas daba un
            // NullReferenceException en la Delegación de la primera línea, y el usuario solo veía
            // un error sin explicación.
            if (cabPedido.LinPedidoVtas == null || !cabPedido.LinPedidoVtas.Any())
            {
                throw new Exception($"El pedido {pedido} no tiene ninguna línea, así que no hay nada que imprimir");
            }
            LinPedidoVta primeraLinea = cabPedido.LinPedidoVtas.First();
            ISerieFactura serieFactura = LeerSerie(cabPedido.Serie);

            Cliente clienteEntrega = servicio.CargarCliente(cabPedido.Empresa, cabPedido.Nº_Cliente, cabPedido.Contacto);
            Cliente clienteRazonSocial = clienteEntrega;
            if (!clienteRazonSocial.ClientePrincipal)
            {
                clienteRazonSocial = servicio.CargarClientePrincipal(cabPedido.Empresa, cabPedido.Nº_Cliente);
            }

            Empresa empresaPedido = servicio.CargarEmpresa(empresa);
            DireccionFactura direccionEmpresa = CargarDireccionEmpresa(empresaPedido);
            DireccionFactura direccionRazonSocial = CargarDireccionRazonSocial(clienteRazonSocial);
            DireccionFactura direccionEntrega = CargarDireccionEntrega(clienteEntrega);

            List<DireccionFactura> direcciones = new List<DireccionFactura>
            {
                direccionEmpresa,
                direccionRazonSocial,
                direccionEntrega
            };


            string tipoDocumento = cabPedido.LinPedidoVtas.Any(l => l.Estado == Constantes.EstadosLineaVenta.PRESUPUESTO)
                ? Constantes.Facturas.TiposDocumento.FACTURA_PROFORMA
                : cabPedido.NotaEntrega ? Constantes.Facturas.TiposDocumento.NOTA_ENTREGA : Constantes.Facturas.TiposDocumento.PEDIDO;
            bool ponerPrecios = PonerPreciosPedido(tipoDocumento, cabPedido.NotaEntrega, clienteEntrega.AlbaranValorado, forzarPrecios);

            List<LineaFactura> lineas = new List<LineaFactura>();
            foreach (LinPedidoVta linea in cabPedido.LinPedidoVtas?.OrderBy(l => l.Nº_Orden))
            {
                LineaFactura lineaNueva = new LineaFactura
                {
                    Albaran = linea.Nº_Albarán != null ? (int)linea.Nº_Albarán : 0,
                    FechaAlbaran = linea.Fecha_Albarán != null ? (DateTime)linea.Fecha_Albarán : DateTime.MinValue,
                    Cantidad = linea.Cantidad,
                    Descripcion = linea.Texto?.Trim(),
                    Descuento = ponerPrecios ? linea.SumaDescuentos : 0,
                    Importe = ponerPrecios ? linea.Base_Imponible : 0,
                    PrecioUnitario = ponerPrecios ? linea.Precio : 0,
                    Producto = linea.Producto?.Trim(),
                    Pedido = linea.Número,
                    Estado = linea.Estado,
                    Picking = linea.Picking ?? 0,
                    DescuentoPP = ponerPrecios ? linea.DescuentoPP : 0 // NestoAPI#243
                };

                if (linea.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                {
                    Producto producto = servicio.CargarProducto(linea.Empresa, linea.Producto);
                    lineaNueva.Tamanno = producto.Tamaño;
                    lineaNueva.UnidadMedida = producto.UnidadMedida?.Trim();
                }
                lineas.Add(lineaNueva);
            }

            decimal importeTotal = 0;

            List<TotalFactura> totales = new List<TotalFactura>();
            if (ponerPrecios)
            {
                var gruposTotal = cabPedido.LinPedidoVtas.GroupBy(l => new { l.PorcentajeIVA, l.PorcentajeRE });
                foreach (var grupoTotal in gruposTotal)
                {
                    IEnumerable<LinPedidoVta> lineasGrupo = cabPedido.LinPedidoVtas.Where(l => l.PorcentajeIVA == grupoTotal.Key.PorcentajeIVA && l.PorcentajeRE == grupoTotal.Key.PorcentajeRE);
                    TotalFactura total = new TotalFactura
                    {
                        BaseImponible = lineasGrupo.Sum(l => l.Base_Imponible),
                        ImporteIVA = Math.Round(lineasGrupo.Sum(l => l.ImporteIVA), 2, MidpointRounding.AwayFromZero),
                        ImporteRecargoEquivalencia = Math.Round(lineasGrupo.Sum(l => l.ImporteRE), 2, MidpointRounding.AwayFromZero),
                        PorcentajeIVA = grupoTotal.Key.PorcentajeIVA / 100M,
                        PorcentajeRecargoEquivalencia = grupoTotal.Key.PorcentajeRE
                    };
                    totales.Add(total);
                    importeTotal += total.BaseImponible + total.ImporteIVA + total.ImporteRecargoEquivalencia;
                }
            }

            List<VendedorFactura> vendedores = servicio.CargarVendedoresPedido(empresa, pedido);
            PlazoPago plazoPago = servicio.CargarPlazosPago(empresa, cabPedido.PlazosPago);
            List<EfectoPedidoVenta> efectos = servicio.CargarEfectosPedido(empresa, pedido);
            List<VencimientoFactura> vencimientos = efectos != null && efectos.Any() ?
                CalcularVencimientos(efectos) :
                CalcularVencimientos(importeTotal, plazoPago, cabPedido.Forma_Pago,
                    cabPedido.CCC, (DateTime)cabPedido.Primer_Vencimiento);
            if (vencimientos.Sum(v => v.Importe) != importeTotal)
            {
                throw new Exception("No cuadran los vencimientos con el total de la factura");
            }

            foreach (VencimientoFactura vencimiento in vencimientos)
            {
                // Issue #66: Ocultar estado de pago en pedidos/proformas porque no tienen pagos reales
                vencimiento.OcultarEstadoPago = true;

                if (!string.IsNullOrWhiteSpace(vencimiento.CCC))
                {
                    Iban iban = new Iban(servicio.ComponerIban(cabPedido.Empresa, cabPedido.Nº_Cliente, cabPedido.Contacto, cabPedido.CCC));
                    vencimiento.Iban = iban.Enmascarado;
                    continue;
                }

                vencimiento.Iban = vencimiento.FormaPago == "TRN" || vencimiento.FormaPago == "CNF" ? servicio.CuentaBancoEmpresa(empresa) : "<<< No Procede >>>";
            }
            Factura factura = new Factura
            {
                Cliente = cabPedido.Nº_Cliente.Trim(),
                Comentarios = cabPedido?.Comentarios?.Trim(),
                CorreoDesde = serieFactura.CorreoDesdeFactura,
                Delegacion = primeraLinea.Delegación?.Trim(),
                Direcciones = direcciones,
                DatosRegistrales = empresaPedido.TextoFactura?.Trim(),
                Fecha = (DateTime)cabPedido.Fecha,
                ImporteTotal = importeTotal,
                Lineas = lineas,
                Nif = clienteRazonSocial.CIF_NIF?.Trim(),
                NotasAlPie = serieFactura.Notas,
                NumeroFactura = cabPedido.Número.ToString(),
                Ruta = cabPedido.Ruta?.Trim(),
                Serie = cabPedido.Serie?.Trim(),
                SuPedido = cabPedido.SuPedido?.Trim(),
                TipoDocumento = tipoDocumento,
                // NestoAPI#243: PP del documento = el de las líneas (uniforme; procede de los plazos de
                // pago de la cabecera). Max() solo ignora líneas sin PP (p.ej. portes). Ver el porqué
                // de no contemplar PP mixto en GeneradorPdfFacturasQuestPdf.ComponerDescuentoProntoPago.
                DescuentoPP = lineas.Select(l => l.DescuentoPP).DefaultIfEmpty(0m).Max(),
                Totales = totales,
                UrlLogo = serieFactura.UrlLogo,
                UsaFormatoTicket = serieFactura.UsaFormatoTicket,
                Vencimientos = ponerPrecios ? vencimientos.OrderBy(v => v.Vencimiento).ToList() : new List<VencimientoFactura>(),
                Vendedores = vendedores
            };

            if (!ponerPrecios && !cabPedido.NotaEntrega)
            {
                NotaFactura nota = new NotaFactura
                {
                    Nota = "Este documento se muestra sin valoración económica. Si desea recibir documentos valorados, no dude en comunicárnoslo. Gracias."
                };
                factura.NotasAlPie.Add(nota);
            }

            return factura;
        }

        /// <summary>
        /// ¿El documento del pedido lleva precios? La proforma siempre; la nota de entrega nunca; el pedido, si la ficha del cliente
        /// de entrega tiene «albarán valorado» o si se fuerza (incidencia 1534: solo el envío al correo de facturación, con
        /// confirmación). Sin forzar es exactamente la regla de siempre.
        /// </summary>
        internal static bool PonerPreciosPedido(string tipoDocumento, bool notaEntrega, bool albaranValorado, bool forzarPrecios)
            => tipoDocumento == Constantes.Facturas.TiposDocumento.FACTURA_PROFORMA || (!notaEntrega && (albaranValorado || forzarPrecios));

        public static List<VencimientoFactura> CalcularVencimientos(List<EfectoPedidoVenta> efectos)
        {
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>();
            foreach (EfectoPedidoVenta efecto in efectos)
            {
                VencimientoFactura vencimiento = new VencimientoFactura
                {
                    CCC = efecto.CCC,
                    Importe = efecto.Importe,
                    ImportePendiente = efecto.Importe,
                    FormaPago = efecto.FormaPago,
                    Vencimiento = efecto.FechaVencimiento
                };
                vencimientos.Add(vencimiento);
            }
            return vencimientos;
        }

        public static List<VencimientoFactura> CalcularVencimientos(decimal importe, PlazoPago plazoPago, string formaPago, string ccc, DateTime primerVencimiento)
        {
            if (plazoPago == null || plazoPago.Nº_Plazos < 1)
            {
                throw new ArgumentException("No es posible hacer menos de un plazo");
            }
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>();
            decimal importePorAplicar = importe;
            for (int i = 0; i < plazoPago.Nº_Plazos; i++)
            {
                decimal importeVencimiento = i == plazoPago.Nº_Plazos - 1 ? importePorAplicar : Math.Round(importe / plazoPago.Nº_Plazos, 2, MidpointRounding.AwayFromZero);
                VencimientoFactura vencimiento = new VencimientoFactura
                {
                    CCC = ccc,
                    Importe = importeVencimiento,
                    ImportePendiente = importeVencimiento,
                    FormaPago = formaPago,
                    Vencimiento = primerVencimiento.AddDays(i * plazoPago.DíasEntrePlazos).AddMonths(i * plazoPago.MesesEntrePlazos)
                };
                vencimientos.Add(vencimiento);
                importePorAplicar -= importeVencimiento;
            }

            return vencimientos;
        }

        /// <summary>
        /// Issue #96: Obtiene los últimos vencimientos válidos recorriendo la lista desde el final.
        /// Cuando hay múltiples rondas de modificación de plazos (dividir, reagrupar, volver a dividir),
        /// los últimos registros con el mismo signo que el total representan el estado actual.
        /// </summary>
        /// <returns>Lista de vencimientos válidos, o null si no se encuentra una coincidencia.</returns>
        internal static List<VencimientoFactura> ObtenerUltimosVencimientos(List<VencimientoFactura> vencimientos, decimal importeTotal)
        {
            if (importeTotal == 0 || vencimientos == null || !vencimientos.Any())
            {
                return null;
            }

            bool buscaPositivos = importeTotal > 0;
            decimal suma = 0;
            int indiceInicio = -1;

            for (int j = vencimientos.Count - 1; j >= 0; j--)
            {
                bool mismoSigno = buscaPositivos ? vencimientos[j].Importe > 0 : vencimientos[j].Importe < 0;

                if (mismoSigno)
                {
                    suma += vencimientos[j].Importe;
                    indiceInicio = j;

                    if (suma == importeTotal)
                    {
                        return vencimientos.Skip(indiceInicio)
                            .Where(v => buscaPositivos ? v.Importe > 0 : v.Importe < 0)
                            .ToList();
                    }

                    if (buscaPositivos ? suma > importeTotal : suma < importeTotal)
                    {
                        return null;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Aplica la información de impagados pendientes a los vencimientos de la factura.
        /// Cuando un efecto tiene un impagado pendiente (TipoApunte=4, ImportePdte!=0),
        /// se actualiza el vencimiento para mostrar "Impagado" con el importe de gastos si aplica.
        /// </summary>
        internal static void AplicarImpagados(List<VencimientoFactura> vencimientos, List<ImpagadoPendiente> impagados)
        {
            if (impagados == null || !impagados.Any() || vencimientos == null || !vencimientos.Any())
            {
                return;
            }

            // NestoAPI#572: cada impagado se casa con su vencimiento por el número de EFECTO. Antes
            // se casaba por la fecha de vencimiento, pero el impagado se apunta con la fecha del cargo
            // de la remesa (caso NV2615330: efecto del 18/09, impagado del 22/09) y, al no coincidir,
            // la factura seguía diciendo «Pagado». La fecha queda de respaldo para cuando no hay
            // efecto, y con un solo vencimiento todos los impagados de la factura son suyos.
            var impagadosPorVencimiento = new Dictionary<VencimientoFactura, List<ImpagadoPendiente>>();
            foreach (ImpagadoPendiente impagado in impagados)
            {
                VencimientoFactura suyo = null;
                string efecto = impagado.Efecto?.Trim();
                if (!string.IsNullOrEmpty(efecto))
                {
                    suyo = vencimientos.FirstOrDefault(v => v.Efecto?.Trim() == efecto);
                }
                if (suyo == null)
                {
                    suyo = vencimientos.FirstOrDefault(v => v.Vencimiento == impagado.FechaVto);
                }
                if (suyo == null && vencimientos.Count == 1)
                {
                    suyo = vencimientos[0];
                }
                if (suyo == null)
                {
                    continue;
                }
                if (!impagadosPorVencimiento.TryGetValue(suyo, out List<ImpagadoPendiente> lista))
                {
                    lista = new List<ImpagadoPendiente>();
                    impagadosPorVencimiento[suyo] = lista;
                }
                lista.Add(impagado);
            }

            foreach (var par in impagadosPorVencimiento)
            {
                VencimientoFactura vencimiento = par.Key;
                decimal importePrincipal = par.Value.Where(i => !i.EsGastos).Sum(i => i.ImportePendiente);
                decimal importeGastos = par.Value.Where(i => i.EsGastos).Sum(i => i.ImportePendiente);
                if (importePrincipal == 0 && importeGastos == 0)
                {
                    continue;
                }

                vencimiento.EsImpagado = true;
                vencimiento.GastosImpagado = importeGastos;
                if (importePrincipal == vencimiento.Importe)
                {
                    // Impagado entero: como siempre, el importe pasa a llevar los gastos
                    vencimiento.Importe = importePrincipal + importeGastos;
                    vencimiento.ImportePendiente = importePrincipal + importeGastos;
                }
                else
                {
                    // Compensado en parte (con un abono, por ejemplo): el vencimiento conserva su
                    // importe y lo pendiente es lo que queda del impagado (Carlos, 30/09/26)
                    vencimiento.ImportePendiente = importePrincipal + importeGastos;
                }
            }
        }

        // NestoAPI#196: decide si hay que imprimir la dirección de entrega por línea/albarán.
        // Solo se considera el contacto de las líneas de PRODUCTO (CA-6). Se muestra cuando:
        //  - hay más de un contacto distinto (factura multi-dirección), o
        //  - hay un único contacto pero difiere del de la cabecera (entrega en otra dirección).
        // En el resto de casos (factura estándar) se devuelve false y el PDF no cambia.
        internal static bool DebeMostrarDireccionesEntrega(
            IEnumerable<string> contactosLineasProducto, string contactoCabecera)
        {
            if (contactosLineasProducto == null)
            {
                return false;
            }
            List<string> distintos = contactosLineasProducto
                .Select(c => (c ?? string.Empty).Trim())
                .Where(c => c != string.Empty)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (distintos.Count == 0)
            {
                return false;
            }
            if (distintos.Count > 1)
            {
                return true;
            }
            return !string.Equals(distintos[0], (contactoCabecera ?? string.Empty).Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        // NestoAPI#196: rellena DireccionEntrega en las líneas de producto cuando la factura es
        // multi-dirección (o mono-dirección distinta de la cabecera). lineas y lineasOrigen van
        // alineadas por índice. Los clientes están siempre en EMPRESA_POR_DEFECTO.
        private void AsignarDireccionesEntrega(
            List<LineaFactura> lineas, List<LinPedidoVta> lineasOrigen,
            string numeroCliente, string contactoCabecera)
        {
            IEnumerable<string> contactosProducto = lineasOrigen
                .Where(l => l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                .Select(l => l.Contacto);

            if (!DebeMostrarDireccionesEntrega(contactosProducto, contactoCabecera))
            {
                return;
            }

            Dictionary<string, DireccionFactura> cache =
                new Dictionary<string, DireccionFactura>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < lineas.Count; i++)
            {
                LinPedidoVta origen = lineasOrigen[i];
                if (origen.TipoLinea != Constantes.TiposLineaVenta.PRODUCTO)
                {
                    continue;
                }
                string contacto = (origen.Contacto ?? string.Empty).Trim();
                if (contacto == string.Empty)
                {
                    continue;
                }
                if (!cache.TryGetValue(contacto, out DireccionFactura direccion))
                {
                    Cliente cliente = servicio.CargarCliente(
                        Constantes.Empresas.EMPRESA_POR_DEFECTO, numeroCliente, contacto);
                    direccion = cliente != null ? CargarDireccionEntrega(cliente) : null;
                    cache[contacto] = direccion;
                }
                lineas[i].DireccionEntrega = direccion;
            }
        }

        /// <summary>
        /// La dirección de ENTREGA del documento (factura, albarán, pedido, nota de entrega, ticket). NestoAPI#874: con la Dirección 2 del
        /// contacto (piso, rótulo, nave), como la ve el repartidor. La FISCAL (<see cref="CargarDireccionRazonSocial"/>) NO la lleva:
        /// está pendiente de decidir (Verifactu, 347, mandato).
        /// </summary>
        private DireccionFactura CargarDireccionEntrega(Cliente clienteEntrega)
        {
            string direccion2 = null;
            try
            {
                direccion2 = servicio.LeerDireccion2Cliente(clienteEntrega.Empresa?.Trim(), clienteEntrega.Nº_Cliente?.Trim(), clienteEntrega.Contacto?.Trim());
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Documentos #874] No se ha podido leer la dirección 2 de {clienteEntrega.Nº_Cliente?.Trim()}/{clienteEntrega.Contacto?.Trim()}: {ex.Message}", ex));
            }
            return new DireccionFactura
            {
                Tipo = "Entrega",
                Nombre = clienteEntrega.Nombre?.Trim(),
                CodigoPostal = clienteEntrega.CodPostal?.Trim(),
                Direccion = Clientes.DireccionCompletaCliente.Componer(clienteEntrega.Dirección, direccion2),
                Poblacion = clienteEntrega.Población?.Trim(),
                Provincia = clienteEntrega.Provincia?.Trim(),
                Telefonos = clienteEntrega.Teléfono?.Trim()
            };
        }

        /// <summary>
        /// La dirección FISCAL de la ficha. NestoAPI#874 (bloque 4a): en pedidos, albaranes y proformas (aún no emitidos) con la Dirección 2
        /// (<see cref="Clientes.DireccionCompletaCliente.ParaFiscal"/>); en una FACTURA sin datos fiscales guardados (antigua),
        /// <paramref name="conDireccion2"/> = false: una factura ya emitida no cambia.
        /// </summary>
        private DireccionFactura CargarDireccionRazonSocial(Cliente clienteRazonSocial, bool conDireccion2 = true)
        {
            string direccion2 = null;
            if (conDireccion2)
            {
                try
                {
                    direccion2 = servicio.LeerDireccion2Cliente(clienteRazonSocial.Empresa?.Trim(), clienteRazonSocial.Nº_Cliente?.Trim(), clienteRazonSocial.Contacto?.Trim());
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Documentos #874] No se ha podido leer la dirección 2 fiscal de {clienteRazonSocial.Nº_Cliente?.Trim()}: {ex.Message}", ex));
                }
            }
            return new DireccionFactura
            {
                Tipo = "Fiscal",
                Nombre = clienteRazonSocial.Nombre?.Trim(),
                CodigoPostal = clienteRazonSocial.CodPostal?.Trim(),
                Direccion = Clientes.DireccionCompletaCliente.ParaFiscal(clienteRazonSocial.Dirección, direccion2),
                Poblacion = clienteRazonSocial.Población?.Trim(),
                Provincia = clienteRazonSocial.Provincia?.Trim(),
                Telefonos = clienteRazonSocial.Teléfono?.Trim()
            };
        }

        /// <summary>
        /// Carga la dirección fiscal desde los datos persistidos en CabFacturaVta.
        /// Verifactu requiere que la factura muestre la dirección que tenía cuando se emitió,
        /// no la dirección actual del cliente (que puede haber cambiado).
        /// </summary>
        private static DireccionFactura CargarDireccionRazonSocialDesdeFactura(CabFacturaVta cabFactura)
        {
            return new DireccionFactura
            {
                Tipo = "Fiscal",
                Nombre = cabFactura.NombreFiscal?.Trim(),
                CodigoPostal = cabFactura.CodPostalFiscal?.Trim(),
                Direccion = cabFactura.DireccionFiscal?.Trim(),
                Poblacion = cabFactura.PoblacionFiscal?.Trim(),
                Provincia = cabFactura.ProvinciaFiscal?.Trim(),
                Telefonos = null // No se guarda en CabFacturaVta
            };
        }

        /// <summary>
        /// Indica si CabFacturaVta tiene datos fiscales persistidos.
        /// Las facturas anteriores a Verifactu no tienen estos datos.
        /// </summary>
        private static bool TieneDatosFiscalesPersistidos(CabFacturaVta cabFactura)
        {
            return !string.IsNullOrWhiteSpace(cabFactura.NombreFiscal);
        }

        private static DireccionFactura CargarDireccionEmpresa(Empresa empresaPedido)
        {
            return new DireccionFactura
            {
                Tipo = "Empresa",
                Nombre = empresaPedido.Nombre?.Trim(),
                CodigoPostal = empresaPedido.CodPostal?.Trim(),
                Direccion = empresaPedido.Dirección?.Trim() + "\n" + empresaPedido.Dirección2?.Trim(),
                Comentarios = empresaPedido.Texto?.Trim(),
                Poblacion = empresaPedido.Población?.Trim(),
                Provincia = empresaPedido.Provincia?.Trim(),
                Telefonos = empresaPedido.Teléfono?.Trim()
            };
        }

        public static ISerieFactura LeerSerie(string serie)
        {
            string claseSerie = "NestoAPI.Models.Facturas.SeriesFactura.Serie" + serie.Trim();
            Type elementType = Type.GetType(claseSerie);
            // Verifactu #39 (20/08/26): una serie HISTÓRICA sin clase (DV, que deja de usarse y
            // nunca tuvo clase propia) reventaba aquí con NullReference al reimprimir su
            // factura. El duplicado de una serie retirada sale con la plantilla por defecto:
            // la clase de serie solo gobierna presentación (logo, notas, ruta del informe).
            if (elementType == null)
            {
                return new Models.Facturas.SeriesFactura.SerieNV();
            }
            ISerieFactura serieFactura = (ISerieFactura)Activator.CreateInstance(elementType);
            return serieFactura;
        }

        public List<Factura> LeerFacturas(List<FacturaLookup> numerosFactura)
        {
            List<Factura> facturas = new List<Factura>();

            foreach (FacturaLookup factura in numerosFactura)
            {
                try
                {
                    Factura nuevaFactura = int.TryParse(factura.Factura, out int numeroPedido)
                        ? LeerPedido(factura.Empresa, numeroPedido)
                        : LeerFactura(factura.Empresa, factura.Factura);
                    facturas.Add(nuevaFactura);
                }
                catch (Exceptions.NestoBusinessException)
                {
                    // Un aviso para el usuario (la factura no existe): tal cual, sin envolver
                    throw;
                }
                catch (Exception ex)
                {
                    throw new Exception($"Error al leer la factura/pedido {factura.Factura} de la empresa {factura.Empresa}: {ex.Message}", ex);
                }

            }

            return facturas;
        }

        public List<Factura> LeerAlbaranes(List<FacturaLookup> numerosAlbaran)
        {
            List<Factura> albaranes = new List<Factura>();

            foreach (FacturaLookup albaran in numerosAlbaran)
            {
                if (int.TryParse(albaran.Factura, out int numeroAlbaran))
                {
                    Factura nuevoAlbaran = LeerAlbaran(albaran.Empresa, numeroAlbaran);
                    albaranes.Add(nuevoAlbaran);
                }
            }

            return albaranes;
        }

        public Factura LeerAlbaran(string empresa, int numeroAlbaran)
        {
            // Buscar el pedido que contiene este albarán
            CabPedidoVta cabPedido = servicio.CargarCabPedidoPorAlbaran(empresa, numeroAlbaran);

            if (cabPedido == null)
            {
                throw new Exception($"No se encontró ningún pedido con el albarán {numeroAlbaran} en la empresa {empresa}");
            }

            LinPedidoVta primeraLinea = cabPedido.LinPedidoVtas.FirstOrDefault(l => l.Nº_Albarán == numeroAlbaran);

            if (primeraLinea == null)
            {
                throw new Exception($"No se encontró ninguna línea con el albarán {numeroAlbaran}");
            }

            ISerieFactura serieFactura = LeerSerie(cabPedido.Serie);

            Cliente clienteEntrega = servicio.CargarCliente(cabPedido.Empresa, cabPedido.Nº_Cliente, cabPedido.Contacto);
            Cliente clienteRazonSocial = clienteEntrega;
            if (!clienteRazonSocial.ClientePrincipal)
            {
                clienteRazonSocial = servicio.CargarClientePrincipal(cabPedido.Empresa, cabPedido.Nº_Cliente);
            }

            Empresa empresaAlbaran = servicio.CargarEmpresa(empresa);
            DireccionFactura direccionEmpresa = CargarDireccionEmpresa(empresaAlbaran);
            DireccionFactura direccionRazonSocial = CargarDireccionRazonSocial(clienteRazonSocial);
            DireccionFactura direccionEntrega = CargarDireccionEntrega(clienteEntrega);

            List<DireccionFactura> direcciones = new List<DireccionFactura>
            {
                direccionEmpresa,
                direccionRazonSocial,
                direccionEntrega
            };

            bool ponerPrecios = clienteEntrega.AlbaranValorado;

            // Filtrar solo las líneas del albarán especificado (estado >= 2)
            List<LineaFactura> lineas = new List<LineaFactura>();
            var lineasAlbaranQuery = cabPedido.LinPedidoVtas?.Where(l => l.Nº_Albarán == numeroAlbaran && l.Estado >= Constantes.EstadosLineaVenta.ALBARAN).OrderBy(l => l.Nº_Orden);

            if (lineasAlbaranQuery == null || !lineasAlbaranQuery.Any())
            {
                throw new Exception($"No se encontraron líneas con estado ALBARAN (>= 2) para el albarán {numeroAlbaran}. Pedido: {cabPedido.Número}");
            }

            foreach (LinPedidoVta linea in lineasAlbaranQuery)
            {
                LineaFactura lineaNueva = new LineaFactura
                {
                    // Defensivo (mismo patrón que LeerFactura): aunque aquí Nº_Albarán viene filtrado y no
                    // debería ser null, evitamos el InvalidOperationException si Fecha_Albarán llegara null.
                    Albaran = linea.Nº_Albarán ?? 0,
                    FechaAlbaran = linea.Fecha_Albarán ?? default(DateTime),
                    Cantidad = linea.Cantidad,
                    Descripcion = linea.Texto?.Trim(),
                    Descuento = ponerPrecios ? linea.SumaDescuentos : 0,
                    Importe = ponerPrecios ? linea.Base_Imponible : 0,
                    PrecioUnitario = ponerPrecios ? linea.Precio : 0,
                    Producto = linea.Producto?.Trim(),
                    Pedido = linea.Número,
                    Estado = linea.Estado,
                    Picking = linea.Picking ?? 0
                };

                if (linea.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                {
                    Producto producto = servicio.CargarProducto(linea.Empresa, linea.Producto);
                    lineaNueva.Tamanno = producto.Tamaño;
                    lineaNueva.UnidadMedida = producto.UnidadMedida?.Trim();
                }
                lineas.Add(lineaNueva);
            }

            decimal importeTotal = 0;

            List<TotalFactura> totales = new List<TotalFactura>();
            if (ponerPrecios)
            {
                var lineasAlbaran = cabPedido.LinPedidoVtas.Where(l => l.Nº_Albarán == numeroAlbaran && l.Estado >= Constantes.EstadosLineaVenta.ALBARAN);
                var gruposTotal = lineasAlbaran.GroupBy(l => new { l.PorcentajeIVA, l.PorcentajeRE });
                foreach (var grupoTotal in gruposTotal)
                {
                    IEnumerable<LinPedidoVta> lineasGrupo = lineasAlbaran.Where(l => l.PorcentajeIVA == grupoTotal.Key.PorcentajeIVA && l.PorcentajeRE == grupoTotal.Key.PorcentajeRE);
                    TotalFactura total = new TotalFactura
                    {
                        BaseImponible = lineasGrupo.Sum(l => l.Base_Imponible),
                        ImporteIVA = Math.Round(lineasGrupo.Sum(l => l.ImporteIVA), 2, MidpointRounding.AwayFromZero),
                        ImporteRecargoEquivalencia = Math.Round(lineasGrupo.Sum(l => l.ImporteRE), 2, MidpointRounding.AwayFromZero),
                        PorcentajeIVA = grupoTotal.Key.PorcentajeIVA / 100M,
                        PorcentajeRecargoEquivalencia = grupoTotal.Key.PorcentajeRE
                    };
                    totales.Add(total);
                    importeTotal += total.BaseImponible + total.ImporteIVA + total.ImporteRecargoEquivalencia;
                }
            }

            List<VendedorFactura> vendedores = servicio.CargarVendedoresPedido(empresa, cabPedido.Número);

            // Los albaranes no tienen vencimientos
            List<VencimientoFactura> vencimientos = new List<VencimientoFactura>();

            Factura albaran = new Factura
            {
                Cliente = cabPedido.Nº_Cliente.Trim(),
                Comentarios = cabPedido?.Comentarios?.Trim(),
                CorreoDesde = serieFactura.CorreoDesdeFactura,
                Delegacion = primeraLinea?.Delegación?.Trim(),
                Direcciones = direcciones,
                DatosRegistrales = empresaAlbaran.TextoFactura?.Trim(),
                Fecha = primeraLinea?.Fecha_Albarán ?? DateTime.Today,
                ImporteTotal = importeTotal,
                Lineas = lineas,
                Nif = clienteRazonSocial.CIF_NIF?.Trim(),
                NotasAlPie = serieFactura.Notas,
                NumeroFactura = numeroAlbaran.ToString(),
                Ruta = cabPedido.Ruta?.Trim(),
                Serie = cabPedido.Serie?.Trim(),
                SuPedido = cabPedido.SuPedido?.Trim(),
                TipoDocumento = Constantes.Facturas.TiposDocumento.ALBARAN,
                Totales = totales,
                UrlLogo = serieFactura.UrlLogo,
                UsaFormatoTicket = serieFactura.UsaFormatoTicket,
                Vendedores = vendedores,
                Vencimientos = vencimientos
            };

            return albaran;
        }
        public async Task<IEnumerable<FacturaCorreo>> EnviarFacturasPorCorreo(DateTime dia)
        {
            IEnumerable<FacturaCorreo> facturasCorreo = servicio.LeerFacturasDia(dia);

            // CONTROL DE SEGURIDAD TEMPORAL (QUITAR DESPUÉS DE UNOS DÍAS):
            // Capa extra de protección hard-coded para serie GB
            var facturasGB = facturasCorreo.Where(f => f.Factura.Length >= 2 && f.Factura.Substring(0, 2).ToUpper() == "GB").ToList();
            if (facturasGB.Any())
            {
                string listaFacturasGB = string.Join(", ", facturasGB.Select(f => f.Factura));
                string mensajeError = $"❌ SEGURIDAD: Se detectaron {facturasGB.Count} factura(s) de serie GB en el envío diario: {listaFacturasGB}. Envío de correo CANCELADO.";
                System.Diagnostics.Debug.WriteLine(mensajeError);
                throw new InvalidOperationException(mensajeError);
            }
            // 25/11/26: nada de la empresa espejo sale hacia fuera (ReglaDocumentoNoDescargable)
            facturasCorreo = facturasCorreo.Where(f => !ReglaDocumentoNoDescargable.EsEmpresaEspejo(f.Empresa)).ToList();

            var provisionalesPorCorreo = new Dictionary<MailMessage, List<FacturaCorreo>>();
            List<MailMessage> listaCorreos = await ConstruirCorreosFacturasDia(facturasCorreo, provisionalesPorCorreo);

            foreach (MailMessage correo in listaCorreos)
            {
                // A veces no conecta a la primera: reintento a los 2s y, si sigue fallando, el
                // correo se redirige a administración para que la factura no se pierda. Un correo
                // que falle no impide el envío de los demás.
                if (await EnviarConReintento(correo))
                {
                    MarcarProvisionalesEnviadas(correo, provisionalesPorCorreo);
                    continue;
                }
                // (Redirigido a administración: el justificante NO le ha llegado al cliente y no se marca;
                // administración lo reenvía a mano, #522.)
                correo.To.Clear();
                correo.To.Add(Constantes.Correos.CORREO_ADMON);
                correo.Subject = "[ERROR] " + correo.Subject;
                await Task.Delay(Math.Max(0, EsperaReintentoCorreoMs));
                _ = servicio.EnviarCorreoSMTP(correo);
            }

            return facturasCorreo;
        }

        /// <summary>Espera entre reintentos del SMTP. Internal set para que los tests no esperen.</summary>
        internal static int EsperaReintentoCorreoMs { get; set; } = 2000;

        /// <summary>El SMTP a veces no conecta a la primera: un intento y, si falla, otro a los 2 s.</summary>
        private async Task<bool> EnviarConReintento(MailMessage correo)
        {
            if (servicio.EnviarCorreoSMTP(correo))
            {
                return true;
            }
            await Task.Delay(Math.Max(0, EsperaReintentoCorreoMs));
            return servicio.EnviarCorreoSMTP(correo);
        }

        /// <summary>Nesto#259: cuántas facturas caben en un envío a mano (un solo correo con todas adjuntas).</summary>
        public const int MAXIMO_FACTURAS_POR_CORREO = 20;

        /// <summary>
        /// Nesto#259: los correos que escribe el usuario, separados por «;» o «,» (en una o varias cadenas), sin
        /// espacios ni repetidos. Si alguno no es un correo válido, o no hay ninguno, se rechaza diciendo cuál.
        /// </summary>
        internal static List<string> NormalizarCorreos(IEnumerable<string> correos)
        {
            var resultado = new List<string>();
            var malos = new List<string>();
            foreach (string trozo in (correos ?? Enumerable.Empty<string>())
                .SelectMany(c => (c ?? string.Empty).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(c => c.Trim())
                .Where(c => c.Length > 0))
            {
                if (!EsCorreoValido(trozo))
                {
                    malos.Add(trozo);
                }
                else if (!resultado.Contains(trozo, StringComparer.OrdinalIgnoreCase))
                {
                    resultado.Add(trozo);
                }
            }
            if (malos.Any())
            {
                throw new NestoBusinessException($"No es un correo válido: {string.Join(", ", malos)}.");
            }
            if (!resultado.Any())
            {
                throw new NestoBusinessException("Falta el correo al que se mandan las facturas.");
            }
            return resultado;
        }

        private static bool EsCorreoValido(string correo)
        {
            try
            {
                var direccion = new MailAddress(correo);
                return string.Equals(direccion.Address, correo, StringComparison.OrdinalIgnoreCase) && correo.Contains(".");
            }
            catch (FormatException)
            {
                return false;
            }
        }

        /// <summary>
        /// Nesto#259 (Manuel, 05/10/26): manda las facturas marcadas en la ficha comercial a los correos que escribe el
        /// usuario, en un solo correo con todas adjuntas. Mismo circuito que el envío diario (remitente y firma de la
        /// serie, PDF, justificante provisional de #522, copia oculta), con su propio texto: puede ser una factura
        /// antigua. Si el correo no sale (ni al reintentar), se dice: lo ha pedido alguien que está delante y lo puede
        /// volver a intentar, así que NO se redirige a administración como el envío diario.
        /// </summary>
        /// <exception cref="NestoBusinessException">Lo pedido no vale (sin facturas, demasiadas, de varios clientes,
        /// alguna que no existe, correos mal escritos o ninguna factura que se pueda generar).</exception>
        public async Task<ResultadoEnvioFacturasCorreoDTO> EnviarFacturasACorreo(string empresa, IEnumerable<string> facturas,
            IEnumerable<string> correos, string usuario)
        {
            List<string> numeros = (facturas ?? Enumerable.Empty<string>())
                .Select(f => f?.Trim())
                .Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (!numeros.Any())
            {
                throw new NestoBusinessException("No se ha marcado ninguna factura.");
            }
            if (numeros.Count > MAXIMO_FACTURAS_POR_CORREO)
            {
                throw new NestoBusinessException(
                    $"Se pueden mandar como mucho {MAXIMO_FACTURAS_POR_CORREO} facturas en un correo (has marcado {numeros.Count}).");
            }
            List<string> destinatarios = NormalizarCorreos(correos);
            string empresaLimpia = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();

            var clientes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var inexistentes = new List<string>();
            foreach (string numero in numeros)
            {
                CabFacturaVta cab = servicio.CargarCabFactura(empresaLimpia, numero);
                if (cab == null)
                {
                    inexistentes.Add(numero);
                    continue;
                }
                _ = clientes.Add(cab.Nº_Cliente?.Trim() ?? string.Empty);
            }
            if (inexistentes.Any())
            {
                throw new NestoBusinessException($"No existe la factura {string.Join(", ", inexistentes)}.");
            }
            if (clientes.Count > 1)
            {
                throw new NestoBusinessException("Todas las facturas de un correo tienen que ser del mismo cliente.");
            }

            string paraCorreo = string.Join(",", destinatarios);
            string clienteFacturas = clientes.SingleOrDefault();
            List<FacturaCorreo> lista = numeros.Select(n => new FacturaCorreo { Empresa = empresaLimpia, Factura = n, Correo = paraCorreo, Cliente = clienteFacturas }).ToList();
            var provisionalesPorCorreo = new Dictionary<MailMessage, List<FacturaCorreo>>();
            List<MailMessage> mensajes = await ConstruirCorreosFacturasDia(lista, provisionalesPorCorreo, envioAMano: true,
                remitenteAMano: LeerRemitenteAMano(usuario));
            MailMessage correo = mensajes.SingleOrDefault();
            List<string> adjuntas = correo == null
                ? new List<string>()
                : numeros.Where(n => correo.Attachments.Any(a => a.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase))).ToList();
            if (correo == null || !adjuntas.Any())
            {
                throw new NestoBusinessException(
                    $"No se ha podido preparar ninguna de las facturas ({string.Join(", ", numeros)}): o su serie no se puede mandar por correo o ha fallado su PDF.");
            }

            var resultado = new ResultadoEnvioFacturasCorreoDTO
            {
                Facturas = adjuntas,
                Omitidas = numeros.Except(adjuntas, StringComparer.OrdinalIgnoreCase).ToList(),
                Correos = destinatarios
            };
            using (correo)
            {
                resultado.Enviado = await EnviarConReintento(correo);
                if (resultado.Enviado)
                {
                    MarcarProvisionalesEnviadas(correo, provisionalesPorCorreo);
                }
            }

            string quien = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            if (resultado.Enviado)
            {
                resultado.Mensaje = $"Enviada{(adjuntas.Count == 1 ? "" : "s")} {string.Join(", ", adjuntas)} a {string.Join(", ", destinatarios)}."
                    + (resultado.Omitidas.Any() ? $" No se han podido adjuntar: {string.Join(", ", resultado.Omitidas)}." : string.Empty);
                // Constancia de quién mandó qué y a quién (no hay tabla de envíos de facturas)
                ElmahHelper.Log(new FacturasEnviadasPorCorreoInfo(
                    $"[Nesto#259] {quien} ha enviado {string.Join(", ", adjuntas)} (empresa {empresaLimpia}, cliente {clientes.Single()}) a {string.Join(", ", destinatarios)}."), quien);
            }
            else
            {
                resultado.Mensaje = "El correo no se ha podido enviar (el servidor de correo no responde). Vuelve a intentarlo en un rato.";
            }
            return resultado;
        }

        /// <summary>
        /// NestoAPI#522 (parte 1): el correo con justificantes provisionales ha salido bien → se marcan las
        /// facturas (VerifactuEnviadaProvisional) para que el job de Verifactu le mande al cliente la
        /// definitiva en cuanto se registren. Best-effort: si la marca falla, el correo ya ha salido; se
        /// deja en ELMAH para reenviar la definitiva a mano.
        /// </summary>
        private void MarcarProvisionalesEnviadas(MailMessage correo, Dictionary<MailMessage, List<FacturaCorreo>> provisionalesPorCorreo)
        {
            if (!provisionalesPorCorreo.TryGetValue(correo, out List<FacturaCorreo> provisionales))
            {
                return;
            }
            foreach (FacturaCorreo fra in provisionales)
            {
                try
                {
                    servicio.MarcarEnviadaProvisional(fra.Empresa, fra.Factura);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception(
                        $"No se pudo marcar la factura {fra.Factura} como enviada con justificante provisional: " +
                        "cuando se registre en Verifactu no se le mandará sola la definitiva al cliente (#522).", ex),
                        "Sistema (envío facturas del día)");
                }
            }
        }

        /// <summary>
        /// NestoAPI#522 (parte 1): el cliente recibió por correo el justificante provisional («La recibirá por
        /// correo electrónico en cuanto se emita») y la factura ya está registrada en Verifactu: se le manda la
        /// factura definitiva (con QR) por el mismo circuito que el envío diario (remitente de la serie, correos
        /// de «factura por correo» del cliente). Si el cliente ya no tiene correo de facturas, va a administración
        /// para que se la haga llegar. Devuelve true si el correo ha salido (a quien sea): el job quita entonces
        /// la marca. False = se reintenta en la siguiente pasada del job.
        /// Nota: no mira la marca ni si está registrada (lo hace el job); solo construye y manda el correo.
        /// </summary>
        public async Task<bool> EnviarFacturaDefinitivaTrasProvisional(string empresa, string numeroFactura)
        {
            string numero = numeroFactura?.Trim();
            ISerieFactura serieFactura = LeerSerie(numero.Substring(0, 2));
            MailAddress remitente = serieFactura.CorreoDesdeFactura ?? new MailAddress(Constantes.Correos.CORREO_ADMON);
            string correoCliente = servicio.LeerCorreoFacturas(empresa, numero);

            using (MailMessage mail = new MailMessage())
            {
                mail.From = new MailAddress(remitente.Address);
                string asunto = $"Factura definitiva nº {numero} (sustituye al documento provisional)";
                bool sinCorreo = string.IsNullOrWhiteSpace(correoCliente);
                if (!sinCorreo)
                {
                    try
                    {
                        mail.To.Add(correoCliente);
                    }
                    catch
                    {
                        mail.To.Clear();
                        sinCorreo = true;
                        asunto = $"[ERROR: {correoCliente}] " + asunto;
                    }
                }
                if (sinCorreo)
                {
                    mail.To.Add(new MailAddress(Constantes.Correos.CORREO_ADMON));
                    if (string.IsNullOrWhiteSpace(correoCliente))
                    {
                        asunto = "[SIN CORREO DE FACTURAS: hacédsela llegar al cliente] " + asunto;
                    }
                }
                mail.Subject = asunto;
                mail.Bcc.Add(new MailAddress("carlosadrian@nuevavision.es"));
                mail.Bcc.Add(new MailAddress("lauramagan@nuevavision.es"));
                mail.IsBodyHtml = true;
                mail.Body = GenerarCorreoDefinitivaHTML(numero, serieFactura);

                ByteArrayContent facturaPdf = FacturaEnPDF(empresa, numero);
                mail.Attachments.Add(new Attachment(new MemoryStream(await facturaPdf.ReadAsByteArrayAsync()), numero + ".pdf"));

                return await EnviarConReintento(mail);
            }
        }

        internal static string GenerarCorreoDefinitivaHTML(string numeroFactura, ISerieFactura serieFactura)
        {
            StringBuilder s = new StringBuilder();
            _ = s.AppendLine($"<p>Adjunto le enviamos la factura definitiva nº {WebUtility.HtmlEncode(numeroFactura)}.</p>");
            _ = s.AppendLine("<p>Por una incidencia técnica en el sistema de registro de facturación (VERI*FACTU), " +
                "le enviamos antes un <strong>documento provisional</strong> con este mismo número, que <strong>no era una factura</strong>. " +
                "Ya se ha podido registrar: esta es la factura válida y <strong>sustituye a aquel documento</strong>, " +
                "que puede descartar. El número y el importe no cambian.</p>");
            _ = s.AppendLine("<p>Disculpe las molestias.</p>");
            _ = s.AppendLine("<br/>");
            _ = s.AppendLine(serieFactura?.FirmaCorreo);
            return s.ToString();
        }

        /// <summary>
        /// Los correos de un cliente en una línea: un salto de línea o un tabulador dentro del campo (dos direcciones
        /// pegadas en la ficha) cuenta como separador, sin trozos vacíos ni repetidos. Lo demás no se toca.
        /// </summary>
        internal static string CorreosSinSaltos(string correos)
        {
            if (string.IsNullOrEmpty(correos) || correos.IndexOfAny(new[] { '\r', '\n', '\t' }) < 0)
            {
                return correos;
            }
            IEnumerable<string> trozos = correos
                .Split(new[] { '\r', '\n', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim())
                .Where(t => t.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            return string.Join(", ", trozos);
        }

        /// <summary>
        /// Issue #261: construcción de los correos del envío diario (agrupar facturas por correo
        /// y adjuntar los PDFs), separada del envío SMTP para poder testear la resiliencia:
        /// una factura que falla al generarse se loguea y NO impide el envío del resto.
        /// </summary>
        /// <param name="provisionalesPorCorreo">NestoAPI#522 (parte 1): si se pasa, se rellena con las facturas
        /// que cada correo lleva como justificante provisional (para marcarlas cuando el correo salga bien).</param>
        /// <param name="envioAMano">Nesto#259: lo manda una persona desde la ficha del cliente (no es la facturación del
        /// día): cambia el texto del correo.</param>
        /// <param name="remitenteAMano">Sugerencia 1167: solo con <paramref name="envioAMano"/>: a nombre de quien lo manda, con
        /// respuesta y copia a su correo y su firma.</param>
        internal async Task<List<MailMessage>> ConstruirCorreosFacturasDia(IEnumerable<FacturaCorreo> facturasCorreo,
            IDictionary<MailMessage, List<FacturaCorreo>> provisionalesPorCorreo = null, bool envioAMano = false,
            EnvioDocumentosCorreo.RemitenteUsuario remitenteAMano = null)
        {
            bool aSuNombre = envioAMano && !string.IsNullOrWhiteSpace(remitenteAMano?.Nombre);
            List<MailMessage> listaCorreos = new List<MailMessage>();
            string mailAnterior = string.Empty;
            MailMessage mail = new MailMessage();
            foreach (FacturaCorreo fra in facturasCorreo)
            {
                if (fra.Correo != mailAnterior)
                {
                    if (!string.IsNullOrEmpty(mailAnterior))
                    {
                        // Solo encolamos el correo si tiene alguna factura adjunta: si todas las del
                        // cliente fallaron al generarse, no mandamos un correo vacío (ya se logueó cada fallo).
                        if (mail.Attachments.Count > 0)
                        {
                            mail.Subject = mail.Subject.Trim().TrimEnd(',');
                            listaCorreos.Add(mail);
                        }
                    }
                    mailAnterior = fra.Correo;
                    ISerieFactura serieFactura;
                    try
                    {
                        serieFactura = LeerSerie(fra.Factura.Substring(0, 2));
                    }
                    catch
                    {
                        mail = new MailMessage();
                        mailAnterior = string.Empty;
                        continue;
                    }

                    // Si la serie no permite envío por email (CorreoDesdeFactura == null), omitir esta factura
                    if (serieFactura.CorreoDesdeFactura == null)
                    {
                        System.Diagnostics.Debug.WriteLine($"⚠ Serie {fra.Factura.Substring(0, 2)} no permite envío por correo - factura {fra.Factura} omitida");
                        mail = new MailMessage();
                        mailAnterior = string.Empty;
                        continue;
                    }

                    try
                    {
                        mail = new MailMessage(serieFactura.CorreoDesdeFactura.Address, CorreosSinSaltos(fra.Correo))
                        {
                            Subject = "Facturación nº "
                        };
                    }
                    catch
                    {
                        // 28/12/26 (cliente 14040, facturas del 23/12): mail nuevo, no el del cliente anterior, y el
                        // correo malo sin saltos de línea: un asunto con un salto lanzaba y tumbaba el envío de TODOS.
                        mail = new MailMessage { From = new MailAddress(serieFactura.CorreoDesdeFactura.Address) };
                        mail.To.Add(new MailAddress(Constantes.Correos.CORREO_ADMON));
                        mail.Subject = string.Format("[ERROR: {0}] Facturación nº ", CorreosSinSaltos(fra.Correo));
                    }

                    mail.Bcc.Add(new MailAddress("carlosadrian@nuevavision.es"));
                    mail.Bcc.Add(new MailAddress("lauramagan@nuevavision.es"));

                    string firmaPersonal = null;
                    if (aSuNombre)
                    {
                        // Sugerencia 1167: misma dirección técnica, con su nombre; respuesta y copia a su correo
                        string correoUsuario = remitenteAMano.Correo?.Trim();
                        mail.From = EnvioDocumentosCorreo.GestorEnvioDocumentosCorreo.DeParteDe(mail.From, remitenteAMano.Nombre);
                        EnvioDocumentosCorreo.GestorEnvioDocumentosCorreo.ResponderA(mail, correoUsuario);
                        if (!string.IsNullOrWhiteSpace(correoUsuario))
                        {
                            try
                            {
                                mail.CC.Add(new MailAddress(correoUsuario));
                            }
                            catch (FormatException)
                            {
                                // Mal escrito: sale sin copia
                            }
                        }
                        firmaPersonal = EnvioDocumentosCorreo.GestorEnvioDocumentosCorreo.FirmaPersonal(remitenteAMano.Nombre, correoUsuario, serieFactura.FirmaCorreo);
                    }

                    mail.Body = (await GenerarCorreoHTML(fra, envioAMano, firmaPersonal)).ToString();
                    mail.IsBodyHtml = true;
                }
                try
                {
                    ByteArrayContent facturaPdf = FacturaEnPDF(fra.Empresa, fra.Factura);
                    // NestoAPI#522: una factura sin registrar en Verifactu se adjunta como justificante
                    // provisional (el PDF ya lo dice), y el nombre del adjunto y el asunto también, para
                    // que el cliente no lo archive como factura. Solo se consulta con el interruptor
                    // encendido (en sombra no hay consulta extra ni cambio alguno).
                    bool esProvisional = JustificanteProvisionalDesde != null
                        && EsDocumentoProvisional(servicio.CargarCabFactura(fra.Empresa, fra.Factura));
                    string nombreAdjunto = esProvisional ? fra.Factura + "_PROVISIONAL.pdf" : fra.Factura + ".pdf";
                    Attachment attachment = new Attachment(new MemoryStream(await facturaPdf.ReadAsByteArrayAsync()), nombreAdjunto);
                    mail.Attachments.Add(attachment);
                    // El nº de factura se añade al asunto SOLO si se ha podido adjuntar.
                    mail.Subject += esProvisional ? fra.Factura + " (documento provisional), " : fra.Factura + ", ";
                    if (esProvisional && provisionalesPorCorreo != null)
                    {
                        if (!provisionalesPorCorreo.TryGetValue(mail, out List<FacturaCorreo> provisionales))
                        {
                            provisionales = new List<FacturaCorreo>();
                            provisionalesPorCorreo[mail] = provisionales;
                        }
                        provisionales.Add(fra);
                    }
                }
                catch (Exception ex)
                {
                    // Una factura que no se puede generar (PDF/datos) NO debe impedir el envío del resto
                    // del día: antes una sola factura mala abortaba todo el lote. Se loguea a ELMAH con la
                    // factura concreta y se continúa; administración la reenvía a mano.
                    ElmahHelper.Log(new Exception(
                        $"No se pudo generar la factura {fra.Factura} (empresa {fra.Empresa}) en el envío del día; se omite y se continúa con el resto.", ex),
                        "Sistema (envío facturas del día)");
                }
            }
            // Igual que arriba: no encolar el último correo si se quedó sin adjuntos.
            if (mail.Attachments.Count > 0)
            {
                mail.Subject = mail.Subject.Trim().TrimEnd(',');
                listaCorreos.Add(mail);
            }

            return listaCorreos;
        }

        public List<ClienteCorreoFactura> EnviarFacturasTrimestrePorCorreo(DateTime firstDayOfQuarter, DateTime lastDayOfQuarter)
        {
            List<ClienteCorreoFactura> clientesCorreo = servicio.LeerClientesCorreo(firstDayOfQuarter, lastDayOfQuarter);

            //bool antesDelError = true;
            int contador = 0;

            foreach (ClienteCorreoFactura cliente in clientesCorreo)
            {

                contador++;
                //if (cliente.Cliente.Trim() == "17765" && cliente.Contacto.Trim() == "0")
                //{
                //    antesDelError = false;
                //    continue;
                //}
                //if (antesDelError)
                //{
                //    continue;
                //}

                IEnumerable<FacturaCorreo> facturasCorreo = servicio.LeerFacturasCliente(cliente.Cliente, cliente.Contacto, firstDayOfQuarter, lastDayOfQuarter);

                // CONTROL DE SEGURIDAD TEMPORAL (QUITAR DESPUÉS DE UNOS DÍAS):
                // Capa extra de protección hard-coded para serie GB
                var facturasGB = facturasCorreo.Where(f => f.Factura.Length >= 2 && f.Factura.Substring(0, 2).ToUpper() == "GB").ToList();
                if (facturasGB.Any())
                {
                    string listaFacturasGB = string.Join(", ", facturasGB.Select(f => f.Factura));
                    string mensajeError = $"❌ SEGURIDAD: Cliente {cliente.Cliente}/{cliente.Contacto} tiene {facturasGB.Count} factura(s) de serie GB: {listaFacturasGB}. Envío OMITIDO para este cliente.";
                    System.Diagnostics.Debug.WriteLine(mensajeError);
                    continue; // Saltar este cliente completo
                }
                // 25/11/26: nada de la empresa espejo sale hacia fuera (ReglaDocumentoNoDescargable)
                facturasCorreo = facturasCorreo.Where(f => !ReglaDocumentoNoDescargable.EsEmpresaEspejo(f.Empresa)).ToList();

                // Verificar si alguna factura es de una serie que permite envío por email
                bool todasSeriesBloqueadas = true;
                foreach (FacturaCorreo fra in facturasCorreo)
                {
                    try
                    {
                        ISerieFactura serieTest = LeerSerie(fra.Factura.Substring(0, 2));
                        if (serieTest.CorreoDesdeFactura != null)
                        {
                            todasSeriesBloqueadas = false;
                            break;
                        }
                    }
                    catch
                    {
                        // Ignorar series con errores
                    }
                }

                // Si todas las facturas son de series bloqueadas, saltar este cliente
                if (todasSeriesBloqueadas)
                {
                    System.Diagnostics.Debug.WriteLine($"⚠ Cliente {cliente.Cliente}/{cliente.Contacto} tiene solo facturas de series bloqueadas - omitido del envío trimestral");
                    continue;
                }

                List<Attachment> facturasAdjuntas = new List<Attachment>();
                foreach (FacturaCorreo fra in facturasCorreo)
                {
                    try
                    {
                        // Verificar si esta factura específica es de una serie bloqueada
                        ISerieFactura serieFactura = LeerSerie(fra.Factura.Substring(0, 2));
                        if (serieFactura.CorreoDesdeFactura == null)
                        {
                            System.Diagnostics.Debug.WriteLine($"⚠ Factura {fra.Factura} de serie bloqueada - omitida del envío trimestral");
                            continue;
                        }

                        using (ByteArrayContent facturaPdf = FacturaEnPDF(fra.Empresa, fra.Factura))
                        {
                            byte[] facturaBytes = facturaPdf.ReadAsByteArrayAsync().Result;
                            Attachment attachment = new Attachment(new MemoryStream(facturaBytes), fra.Factura + ".pdf");
                            facturasAdjuntas.Add(attachment);
                        }
                    }
                    catch
                    {
                        continue;
                    }

                }

                using (MailMessage mail = new MailMessage())
                {
                    try
                    {
                        mail.To.Add(cliente.Correo);
                        mail.Subject = string.Format("Facturas del trimestre del {0} al {1} (cliente {2}/{3})",
                            firstDayOfQuarter.ToString("d"), lastDayOfQuarter.ToString("d"), cliente.Cliente.Trim(), cliente.Contacto.Trim());
                        mail.Bcc.Add(new MailAddress(Constantes.Correos.CORREO_ADMON));

                        // Buscar la primera factura de una serie que permita email para obtener el remitente
                        ISerieFactura serieFactura = null;
                        foreach (var fra in facturasCorreo)
                        {
                            try
                            {
                                var serie = LeerSerie(fra.Factura.Substring(0, 2));
                                if (serie.CorreoDesdeFactura != null)
                                {
                                    serieFactura = serie;
                                    break;
                                }
                            }
                            catch { }
                        }

                        if (serieFactura == null || serieFactura.CorreoDesdeFactura == null)
                        {
                            throw new InvalidOperationException("No se encontró ninguna serie válida para envío por correo");
                        }

                        mail.From = new MailAddress(serieFactura.CorreoDesdeFactura.Address);
                        mail.Body = GenerarCorreoTrimestreHTML(serieFactura, cliente);
                        mail.IsBodyHtml = true;
                        foreach (Attachment adjunta in facturasAdjuntas)
                        {
                            mail.Attachments.Add(adjunta);
                        }
                    }
                    catch
                    {
                        mail.To.Add(new MailAddress(Constantes.Correos.CORREO_ADMON));
                        mail.Subject = string.Format("[ERROR: {0}] Facturas del trimestre", cliente.Correo);
                    }

                    bool exito = servicio.EnviarCorreoSMTP(mail);
                    if (!exito)
                    {
                        mail.Subject = "[ERROR] " + mail.Subject;
                        mail.To.Clear();
                        mail.To.Add(Constantes.Correos.CORREO_ADMON);
                        System.Threading.Thread.Sleep(1000);
                        _ = servicio.EnviarCorreoSMTP(mail);
                    }
                    mail.Dispose();
                }
            }

            return clientesCorreo;
        }

        private EnvioDocumentosCorreo.RemitenteUsuario LeerRemitenteAMano(string usuario)
        {
            if (RemitenteDelUsuario == null || string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            try
            {
                return RemitenteDelUsuario(usuario);
            }
            catch (Exception ex)
            {
                // Sin sus datos, la factura sale a nombre de la empresa, como antes
                ElmahHelper.Log(new Exception($"[Sugerencia 1167] No se han podido leer los datos de {usuario} para el correo de facturas: {ex.Message}", ex));
                return null;
            }
        }

        /// <param name="firma">Sugerencia 1167: la firma de quien lo manda a mano (null: la de la serie).</param>
        private async Task<StringBuilder> GenerarCorreoHTML(FacturaCorreo fra, bool envioAMano = false, string firma = null)
        {
            ISerieFactura serieFactura = LeerSerie(fra.Factura.Substring(0, 2));
            StringBuilder s = new StringBuilder();

            if (envioAMano)
            {
                // Nesto#259: la puede pedir el cliente (o su gestoría) de cualquier fecha
                _ = s.AppendLine("<p>Adjunto le enviamos las facturas que nos ha solicitado.</p>");
                _ = s.AppendLine("<br/>");
            }
            else
            {
                _ = s.AppendLine("<p>Adjunto le enviamos su facturación del día.</p>");
                _ = s.AppendLine("<br/>");
                _ = s.AppendLine("<p>La factura se ha generado hoy mismo, por lo que <strong>es lógico que aún no haya recibido los productos</strong>, pero se la adelantamos para que pueda llevar los controles pertinentes.</p>");
                _ = s.AppendLine("<br/>");
            }
            _ = s.AppendLine("<p>¿Qué es la factura electrónica?</p>");
            _ = s.AppendLine("<ul><li>Una factura electrónica es, ante todo, una factura. Es decir, tiene los mismos efectos legales que una factura en papel.</li>");
            _ = s.AppendLine("<li>Recordemos que una factura es un justificante de la entrega de bienes o la prestación de servicios.</li>");
            _ = s.AppendLine("<li>Una factura electrónica es una factura que se expide y recibe en formato electrónico.</li>");
            _ = s.AppendLine("<li>La factura electrónica, por tanto, es una alternativa legal a la factura tradicional en papel.</li></ul>");
            _ = s.AppendLine("<br/>");
            _ = s.AppendLine("<p style=\"color: green;\">Nuestro compromiso con la protección del medio ambiente es firme, por lo que agradecemos que nos ayude a conseguirlo con la eliminación de las facturas en papel.</p>");
            _ = s.AppendLine("<br/>");
            // App de clientes (09/12/26): el bloque único de la app (solo si aún no la tiene; con pase si va a una sola dirección de su
            // ficha; nunca en la que manda una persona a mano, que puede ir a la gestoría)
            _ = s.AppendLine(GenerarSeccionDescargaApp(CorreoConBloqueApp.Factura, fra.Empresa, fra.Cliente, fra.Correo, permitirPase: !envioAMano));
            _ = s.AppendLine(GenerarMensajeModelo347());
            _ = s.AppendLine("<br/>");
            _ = s.AppendLine(firma ?? serieFactura.FirmaCorreo);

            return s;
        }

        private string GenerarCorreoTrimestreHTML(ISerieFactura serieFactura, ClienteCorreoFactura cliente = null)
        {
            StringBuilder s = new StringBuilder();

            _ = s.AppendLine("<p>Estimado cliente:</p>");
            _ = s.AppendLine("<p>Adjunto le enviamos todas sus facturas del trimestre para que se las pueda hacer llegar a su gestoría y facilitarle al máximo el trámite trimestral de impuestos.</p>");
            _ = s.AppendLine("<br/>");
            _ = s.AppendLine("<p>¿Qué es la factura electrónica?</p>");
            _ = s.AppendLine("<ul><li>Una factura electrónica es, ante todo, una factura. Es decir, tiene los mismos efectos legales que una factura en papel.</li>");
            _ = s.AppendLine("<li>Recordemos que una factura es un justificante de la entrega de bienes o la prestación de servicios.</li>");
            _ = s.AppendLine("<li>Una factura electrónica es una factura que se expide y recibe en formato electrónico.</li>");
            _ = s.AppendLine("<li>La factura electrónica, por tanto, es una alternativa legal a la factura tradicional en papel.</li></ul>");
            _ = s.AppendLine("<br/>");
            _ = s.AppendLine("<p style=\"color: green;\">Nuestro compromiso con la protección del medio ambiente es firme, por lo que agradecemos que nos ayude a conseguirlo con la eliminación de las facturas en papel.</p>");
            _ = s.AppendLine("<br/>");
            // App de clientes (09/12/26): el bloque único de la app
            _ = s.AppendLine(GenerarSeccionDescargaApp(CorreoConBloqueApp.FacturasTrimestre, Constantes.Empresas.EMPRESA_POR_DEFECTO, cliente?.Cliente,
                cliente?.Correo));
            _ = s.AppendLine(GenerarMensajeModelo347());
            _ = s.AppendLine("<br/>");
            _ = s.AppendLine(serieFactura.FirmaCorreo);

            return s.ToString();
        }

        /// <summary>
        /// URL de descarga de la app en Google Play Store, con el referrer de instalación del correo de facturas
        /// (NestoAPI#706). Centralizada para facilitar mantenimiento y reutilización.
        /// </summary>
        internal const string UTM_SOURCE_CORREO_FACTURA = "correo_factura";
        internal static readonly string URL_GOOGLE_PLAY = EnlacesTienda.GooglePlay(UTM_SOURCE_CORREO_FACTURA);

        /// <summary>
        /// Genera la sección HTML para promocionar la descarga de la app.
        /// Incluye imagen del badge de Google Play + enlace de texto como fallback
        /// (algunos clientes de correo como Outlook bloquean imágenes externas por defecto).
        /// </summary>
        internal static string GenerarSeccionDescargaApp() => BloqueAppCorreo.SinCliente(CorreoConBloqueApp.Factura);

        /// <summary>App de clientes (09/12/26): el bloque ÚNICO de la app (<see cref="BloqueAppCorreo"/>).</summary>
        internal static string GenerarSeccionDescargaApp(CorreoConBloqueApp correo, string empresa, string cliente, string para, bool permitirPase = true)
            => BloqueAppCorreo.Html(correo, empresa, cliente, para, permitirPase: permitirPase);

        /// <summary>
        /// Genera el mensaje promocional del certificado del Modelo 347.
        /// Solo se muestra en enero y febrero, que es cuando los clientes necesitan el certificado.
        /// </summary>
        /// <returns>HTML del mensaje o cadena vacía si no estamos en enero/febrero</returns>
        internal static string GenerarMensajeModelo347()
        {
            return GenerarMensajeModelo347(DateTime.Today);
        }

        /// <summary>
        /// Genera el mensaje promocional del certificado del Modelo 347.
        /// Versión con fecha inyectable para tests.
        /// </summary>
        /// <param name="fecha">Fecha a evaluar</param>
        /// <returns>HTML del mensaje o cadena vacía si no estamos en enero/febrero</returns>
        internal static string GenerarMensajeModelo347(DateTime fecha)
        {
            if (fecha.Month != 1 && fecha.Month != 2)
            {
                return string.Empty;
            }

            var s = new StringBuilder();
            _ = s.AppendLine("<br/>");
            _ = s.AppendLine("<div style=\"border: 2px solid #007bff; border-radius: 8px; padding: 15px; margin: 15px 0; background-color: #e7f3ff;\">");
            _ = s.AppendLine("<p style=\"font-size: 16px; color: #0056b3; margin: 0 0 10px 0;\"><strong>📋 ¿Necesita su certificado del Modelo 347?</strong></p>");
            _ = s.AppendLine("<p style=\"margin: 0;\">Ahora puede descargarlo directamente desde nuestra aplicación móvil. ");
            _ = s.AppendLine("¡Acceda a su certificado de forma rápida y sencilla!</p>");
            _ = s.AppendLine("</div>");

            return s.ToString();
        }

        public List<DireccionFactura> DireccionesFactura(Factura factura)
        {
            return factura.Direcciones;
        }
        public List<LineaFactura> LineasFactura(Factura factura)
        {
            //esto no vale para mucho, pero es necesario para meter el dataset en el informe
            return factura.Lineas;
        }
        public List<NotaFactura> NotasFactura(Factura factura)
        {
            return factura.NotasAlPie;
        }
        public List<TotalFactura> TotalesFactura(Factura factura)
        {
            return factura.Totales;
        }
        public List<VencimientoFactura> VencimientosFactura(Factura factura)
        {
            return factura.Vencimientos;
        }
        public List<VendedorFactura> VendedoresFactura(Factura factura)
        {
            return factura.Vendedores;
        }

        private static async Task<string> LeerProductosRecomendados()
        {
            // ESTÁ SIN USAR. 
            // TODO: PONER LOS PRODUCTOS RECOMENDADOS EN EL HTML DEL CORREO DE LA FACTURA
            // OJO, SOLO PARA FACTURA DE NV
            using (HttpClient client = new HttpClient())
            {
                var scoreRequest = new
                {

                    Inputs = new Dictionary<string, StringTable>() {
                        {
                            "input1",
                            new StringTable()
                            {
                                ColumnNames = new string[] {"userId", "productoId", "rating"},
                                Values = new string[,] {  { "15191/0", "0", "0" }  }
                            }
                        },
                    },
                    GlobalParameters = new Dictionary<string, string>()
                    {
                    }
                };
                string apiKey = ConfigurationManager.AppSettings["RecomendacionProductosApiKey"]; // Replace this with the API key for the web service
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

                client.BaseAddress = new Uri("https://ussouthcentral.services.azureml.net/workspaces/d77f0a96e7af4f318b1d1b2a3d260851/services/77d259cbcaef42a9aeb146d12e183350/execute?api-version=2.0&details=true");

                // WARNING: The 'await' statement below can result in a deadlock if you are calling this code from the UI thread of an ASP.Net application.
                // One way to address this would be to call ConfigureAwait(false) so that the execution does not attempt to resume on the original context.
                // For instance, replace code such as:
                //      result = await DoSomeTask()
                // with the following:
                //      result = await DoSomeTask().ConfigureAwait(false)


                HttpResponseMessage response = await client.PostAsJsonAsync("", scoreRequest);

                if (response.IsSuccessStatusCode)
                {
                    string result = await response.Content.ReadAsStringAsync();
                    Console.WriteLine("Result: {0}", result);
                    return result;
                }
                else
                {
                    Console.WriteLine(string.Format("The request failed with status code: {0}", response.StatusCode));

                    // Print the headers - they include the requert ID and the timestamp, which are useful for debugging the failure
                    Console.WriteLine(response.Headers.ToString());

                    string responseContent = await response.Content.ReadAsStringAsync();
                    Console.WriteLine(responseContent);
                    return responseContent;
                }
            }
        }

        public async Task<CrearFacturaResponseDTO> CrearFactura(string empresa, int pedido, string usuario, string usuarioAutenticado = null)
        {
            // Delegar directamente al servicio
            // Las excepciones de negocio (FacturacionException) se propagan automáticamente
            return await servicio.CrearFactura(empresa, pedido, usuario, usuarioAutenticado);
        }

        public async Task<CrearFacturaResponseDTO> CrearFactura(string empresa, int pedido, string usuario, string usuarioAutenticado, OpcionesPlazoLegalFactura plazoLegal)
        {
            return await servicio.CrearFactura(empresa, pedido, usuario, usuarioAutenticado, plazoLegal);
        }
    }
}



public class StringTable
{
    public string[] ColumnNames { get; set; }
    public string[,] Values { get; set; }
}
