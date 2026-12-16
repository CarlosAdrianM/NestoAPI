using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.ValidadoresPedido
{
    public class ValidadorOfertasPermitidas : IValidadorDenegacion
    {
        public RespuestaValidacion EsPedidoValido(PedidoVentaDTO pedido, IServicioPrecios servicio)
        {
            RespuestaValidacion respuesta = new RespuestaValidacion
            {
                ValidacionSuperada = true
            };

            List<ErrorValidacion> erroresEncontrados = new List<ErrorValidacion>();

            // Obtener productos únicos para evitar validar el mismo producto varias veces
            var productosUnicos = pedido.Lineas
                .Where(l => l.tipoLinea == 1)
                .Select(l => l.Producto)
                .Distinct();

            foreach (string numeroProducto in productosUnicos)
            {
                Producto producto = servicio.BuscarProducto(numeroProducto);

                if (producto == null)
                {
                    erroresEncontrados.Add(new ErrorValidacion
                    {
                        Motivo = "No existe el producto " + numeroProducto,
                        ProductoId = numeroProducto,
                        AutorizadaDenegadaExpresamente = false
                    });
                    continue;
                }

                if (producto.Ficticio && producto.Familia != null && producto.Familia.Trim() == Constantes.Productos.FAMILIA_BONIFICACION)
                {
                    continue;
                }

                RespuestaValidacion respuestaProducto = EsOfertaPermitida(producto, pedido, servicio);

                if (!respuestaProducto.ValidacionSuperada)
                {
                    erroresEncontrados.Add(new ErrorValidacion
                    {
                        Motivo = respuestaProducto.Motivo,
                        ProductoId = respuestaProducto.ProductoId,
                        AutorizadaDenegadaExpresamente = respuestaProducto.AutorizadaDenegadaExpresamente
                    });
                }
                else if (!string.IsNullOrEmpty(respuestaProducto.Motivo))
                {
                    // Guardamos el último mensaje exitoso para compatibilidad con tests
                    respuesta.Motivo = respuestaProducto.Motivo;
                }
            }

            // Si hay errores, consolidamos
            if (erroresEncontrados.Any())
            {
                respuesta.ValidacionSuperada = false;
                respuesta.Errores = erroresEncontrados;
                respuesta.Motivos = erroresEncontrados.Select(e => e.Motivo).ToList();
                // Para compatibilidad: si solo hay un error, lo ponemos en Motivo también
                if (erroresEncontrados.Count == 1)
                {
                    respuesta.ProductoId = erroresEncontrados[0].ProductoId;
                    respuesta.AutorizadaDenegadaExpresamente = erroresEncontrados[0].AutorizadaDenegadaExpresamente;
                }
            }

            return respuesta;
        }

        /// <summary>
        /// La validación del N+M de un producto. Ofertas para profesionales (Carlos 16/12/26): si se rechaza a un cliente de público final y
        /// a un profesional se le habría aceptado, el motivo dice que la oferta es solo para profesionales. No es una denegación expresa: se
        /// pide autorización como con cualquier otra oferta no permitida.
        /// </summary>
        internal static RespuestaValidacion EsOfertaPermitida(Producto producto, PedidoVentaDTO pedido, IServicioPrecios servicio)
        {
            RespuestaValidacion respuesta = EsOfertaPermitidaParaElCliente(producto, pedido, servicio);
            if (respuesta.ValidacionSuperada || respuesta.AutorizadaDenegadaExpresamente || producto == null || pedido == null || servicio == null)
            {
                return respuesta;
            }
            List<OfertaPermitida> delCliente = DelClienteYContacto(servicio.BuscarOfertasPermitidas(producto.Número), pedido);
            List<OfertaPermitida> quitadas = delCliente.Except(ReglaDestinatariosOferta.ParaElPedido(delCliente, pedido, servicio)).ToList();
            if (!quitadas.Any())
            {
                return respuesta;
            }
            RespuestaValidacion comoProfesional = EsOfertaPermitidaParaElCliente(producto, pedido, new ServicioPreciosComoProfesional(servicio));
            if (comoProfesional.ValidacionSuperada)
            {
                OfertaPermitida laQueAplica = quitadas.FirstOrDefault(o => o.Número?.Trim() == producto.Número.Trim()
                    && ReglasOfertasPermitidas.CumpleFiltro(o, producto))
                    ?? quitadas.FirstOrDefault(o => ReglasOfertasPermitidas.CumpleFiltro(o, producto))
                    ?? quitadas.First();
                respuesta.Motivo = ReglaDestinatariosOferta.MotivoSoloProfesionales(laQueAplica, producto.Número);
                respuesta.ProductoId = producto.Número.Trim();
            }
            return respuesta;
        }

        /// <summary>Las reglas de siempre por cliente y contacto: las generales y las del cliente (y su contacto).</summary>
        internal static List<OfertaPermitida> DelClienteYContacto(IEnumerable<OfertaPermitida> ofertas, PedidoVentaDTO pedido)
            => (ofertas ?? Enumerable.Empty<OfertaPermitida>()).Where(o =>
                (o.Cliente == null || o.Cliente == pedido.cliente) &&
                (o.Contacto == null || (o.Cliente == pedido.cliente && o.Contacto == pedido.contacto))).ToList();

        private static RespuestaValidacion EsOfertaPermitidaParaElCliente(Producto producto, PedidoVentaDTO pedido, IServicioPrecios servicio)
        {
            /*
            *  Validaciones a la hora de insertar una oferta permitida:
            *  - No puede tener contacto si no tiene cliente (sí al revés)
            *  - No puede tener familia y producto en blanco. Al menos hay que poner una.
            *  - Hay que crear "Filtro nombre", para poder buscar productos que tengan
            *    un texto ("Esmalte F ", por ejemplo)
            *  - No tiene sentido un precio fijo para toda la familia (son productos diferentes)
            */


            if (producto == null || pedido == null)
            {
                return new RespuestaValidacion
                {
                    ValidacionSuperada = false,
                    Motivo = "El producto o el pedido no existen"
                };
            }

            PrecioDescuentoProducto oferta = GestorOfertasPedido.MontarOfertaPedido(producto.Número, pedido, servicio);

            if (oferta == null)
                return new RespuestaValidacion { ValidacionSuperada = true };

            List<OfertaPermitida> ofertas = servicio.BuscarOfertasPermitidas(producto.Número);

            // Ofertas para profesionales (Carlos 16/12/26): a un cliente de público final no le valen las autorizaciones generales solo
            // para profesionales (las denegaciones y las del propio cliente, siempre). El estado solo se lee si alguna lleva la marca.
            // NestoAPI#564: las denegaciones no autorizan nada (antes una fila «Denegar» que coincidía se tomaba como
            // autorización expresa) y además anulan la autorización del mismo N+M para los productos a los que aplican.
            List<OfertaPermitida> reglasDelCliente = ReglaDestinatariosOferta.ParaElPedido(DelClienteYContacto(ofertas, pedido), pedido, servicio);
            IEnumerable<OfertaPermitida> ofertasFiltradas = ReglasOfertasPermitidas.AutorizacionesEfectivas(reglasDelCliente, producto);

            OfertaPermitida ofertaCombinada = ofertasFiltradas.FirstOrDefault(o =>
                o.FiltroProducto != null && o.FiltroProducto.Trim() != "" && producto.Nombre.StartsWith(o.FiltroProducto)
            );

            // Lógica clave de separación entre ofertas y descuentos:
            // Solo validamos como OFERTA si hay cantidadOferta > 0 Y (cantidad > 0 O ofertaCombinada)
            // Si solo hay líneas de regalo sin cantidad cobrada y sin oferta combinada, debe validarse como descuento
            if (!(oferta.cantidadOferta > 0 && (oferta.cantidad > 0 || ofertaCombinada != null)))
            {
                // No entra en validación de ofertas, devolvemos true para que pase al ValidadorDescuentosPermitidos
                return new RespuestaValidacion
                {
                    ValidacionSuperada = true
                };
            }

            // Si no tiene ninguna oferta ni descuento, está siempre permitido
            if ((oferta.cantidadOferta == 0 && oferta.descuentoReal == 0) || oferta.descuentoReal < 0)
            {
                return new RespuestaValidacion
                {
                    ValidacionSuperada = true,
                    Motivo = "El producto " + producto.Número.Trim() + " no lleva oferta ni descuento"
                };
            }

            // Validaciones específicas de ofertas
            // Novedades 1263 (13/11/26): si la oferta propia del producto está marcada como «admite además el precio
            // especial», el suelo del precio es ese precio especial en vez del de ficha. Solo se leen los descuentos
            // cuando alguna oferta del producto lleva la marca.
            decimal? precioEspecialAdmitido = null;
            List<OfertaPermitida> autorizaciones = ofertasFiltradas.ToList();
            if (autorizaciones.Any(OfertasQueAcumulanPrecioEspecial.LaAcumula))
            {
                precioEspecialAdmitido = ReglasOfertasPermitidas.PrecioEspecialAdmitido(autorizaciones, producto,
                    oferta.cantidad, oferta.cantidadOferta,
                    servicio.BuscarDescuentosPermitidos(producto.Número, pedido.cliente, pedido.contacto),
                    OfertasQueAcumulanPrecioEspecial.LaAcumula);
            }
            string fueraDeTarifa = ReglasOfertasPermitidas.MotivoCobradoFueraDeTarifa(oferta, producto, precioEspecialAdmitido);
            if (fueraDeTarifa != null)
            {
                return new RespuestaValidacion
                {
                    ValidacionSuperada = false,
                    Motivo = fueraDeTarifa,
                    ProductoId = producto.Número.Trim()
                };
            }

            // NestoAPI#564: una denegación del N+M (o de un múltiplo) es la última palabra
            OfertaPermitida denegacion = ReglasOfertasPermitidas.DenegacionQueLaProhibe(reglasDelCliente, producto, oferta.cantidad, oferta.cantidadOferta);
            if (denegacion != null)
            {
                return new RespuestaValidacion
                {
                    ValidacionSuperada = false,
                    Motivo = $"La oferta {denegacion.CantidadConPrecio}+{denegacion.CantidadRegalo} (y sus múltiplos) está denegada para el producto {producto.Número.Trim()}",
                    AutorizadaDenegadaExpresamente = true,
                    ProductoId = producto.Número.Trim()
                };
            }

            // Si hay oferta específica para el producto, la cogemos
            IEnumerable<OfertaPermitida> ofertasEspecificasProducto = ofertasFiltradas.Where(o => o.Número?.Trim() == producto.Número.Trim());

            if (ofertasEspecificasProducto != null && ofertasEspecificasProducto.Count() > 0)
            {
                ofertasFiltradas = ofertasEspecificasProducto;
            }

            OfertaPermitida ofertaEncontrada = ofertasFiltradas.FirstOrDefault(o =>
                (
                ((double)oferta.cantidad / o.CantidadConPrecio == (double)oferta.cantidadOferta / o.CantidadRegalo &&
                (double)oferta.cantidadOferta / o.CantidadRegalo >= 1)
                || // para que acepte el 3+1 si está aceptado el 2+1, por ejemplo
                ((double)oferta.cantidad / oferta.cantidadOferta / o.CantidadRegalo > (double)o.CantidadConPrecio / oferta.cantidadOferta / o.CantidadRegalo)
                )
                && (o.FiltroProducto == null || o.FiltroProducto.Trim() == "" || producto.Nombre.StartsWith(o.FiltroProducto))
            );

            // Validación de ofertas (ya sabemos que cantidad > 0 o hay oferta combinada por el if de arriba)
            if (oferta.cantidad > 0 || ofertaCombinada != null)
            {
                if (ofertaEncontrada != null)
                {
                    return new RespuestaValidacion
                    {
                        ValidacionSuperada = true,
                        Motivo = "Existe una oferta autorizada expresa de " + oferta.cantidad.ToString()
                        + "+" + oferta.cantidadOferta.ToString() + " del producto " + producto.Número.Trim(),
                        AutorizadaDenegadaExpresamente = true,
                        ProductoId = producto.Número.Trim()
                    };
                }

                if (ofertasEspecificasProducto != null && ofertasEspecificasProducto.Count() > 0)
                {
                    OfertaPermitida ofertaEspecifica = ofertasEspecificasProducto.FirstOrDefault();
                    return ProbarOfertaMezclada(producto, pedido, servicio, new RespuestaValidacion
                    {
                        ValidacionSuperada = false,
                        Motivo = "La oferta máxima para el producto " + producto.Número.Trim() +
                    " es el " + ofertaEspecifica.CantidadConPrecio.ToString() + "+" + ofertaEspecifica.CantidadRegalo.ToString(),
                        ProductoId = producto.Número.Trim()
                    });
                }

                if (ofertaCombinada != null)
                {
                    var lineas = servicio.FiltrarLineas(pedido, ofertaCombinada.FiltroProducto, ofertaCombinada.Familia);
                    int cantidadCobrada = 0;
                    int cantidadOferta = 0;
                    foreach (LineaPedidoVentaDTO linea in lineas)
                    {
                        if (linea.BaseImponible == 0)
                        {
                            cantidadOferta += linea.Cantidad;
                        }
                        else
                        {
                            cantidadCobrada += linea.Cantidad;
                        }
                    }
                    if (cantidadCobrada >= ofertaCombinada.CantidadConPrecio &&
                        cantidadOferta <= ofertaCombinada.CantidadRegalo * cantidadCobrada / ofertaCombinada.CantidadConPrecio)
                    {
                        return new RespuestaValidacion
                        {
                            ValidacionSuperada = true,
                            Motivo = "Se permite el " + cantidadCobrada.ToString()
                        + "+" + cantidadOferta.ToString() + " para el filtro de producto " + ofertaCombinada.FiltroProducto,
                            AutorizadaDenegadaExpresamente = true,
                            ProductoId = producto.Número.Trim()
                        };
                    }
                }
            }

            return ProbarOfertaMezclada(producto, pedido, servicio, new RespuestaValidacion
            {
                ValidacionSuperada = false,
                Motivo = "No se encuentra autorización para la oferta del producto " + producto.Número.Trim(),
                ProductoId = producto.Número.Trim()
            });
        }

        /// <summary>
        /// NestoAPI#904: el producto a producto no autoriza la oferta; se prueba el N+M mezclado con otros productos de la
        /// misma familia y la misma oferta (<see cref="ReglaOfertaMezclada"/>). Si tampoco, el rechazo de siempre, salvo que
        /// la mezcla solo falle por regalar el producto caro: entonces ese motivo, que es el que hay que corregir.
        /// </summary>
        internal static RespuestaValidacion ProbarOfertaMezclada(Producto producto, PedidoVentaDTO pedido, IServicioPrecios servicio, RespuestaValidacion rechazo)
        {
            ResultadoOfertaMezclada mezcla = OfertaMezcladaPedido.Evaluar(producto, pedido, servicio);
            if (mezcla.Admitida)
            {
                return new RespuestaValidacion
                {
                    ValidacionSuperada = true,
                    Motivo = mezcla.Motivo,
                    AutorizadaDenegadaExpresamente = true,
                    ProductoId = producto.Número.Trim()
                };
            }
            if (mezcla.MotivoEspecifico && !string.IsNullOrEmpty(mezcla.Motivo))
            {
                rechazo.Motivo = mezcla.Motivo;
            }
            return rechazo;
        }
    }
}