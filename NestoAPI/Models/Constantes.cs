using System;
using System.Collections.Generic;

namespace NestoAPI.Models
{
    public class Constantes
    {
        public static class Aplicaciones
        {
            public const string NESTO_APP = "NestoApp";
            public const string NESTO_TIENDAS = "NestoTiendas";
            /// <summary>Nesto#477: el escritorio no recibe push; solo buzón (campana en la barra).</summary>
            public const string NESTO = "Nesto";
            /// <summary>
            /// NestoAPI#575: la app de almacén. Buzón (api/Notificaciones/Buzon?aplicacion=Ariadna) y, desde la fase 3,
            /// push SOLO de datos (proyecto Firebase NestoTiendas) a las PDA donde ha entrado el mozo: el token de una PDA
            /// lo comparten varios mozos y la app decide si enseña el aviso o se lo guarda al que no está dentro.
            /// </summary>
            public const string ARIADNA = "Ariadna";
        }

        public class Agencias
        {
            public const int AGENCIA_GLS = 1;
            // NestoAPI#595 (20/10/26): GLS/ASM de la empresa espejo (AgenciasTransporte con Numero=5, Empresa=3, Nombre=ASM).
            public const int AGENCIA_GLS_EMPRESA_ESPEJO = 5;
            public const int AGENCIA_GLOVO = 7;
            public const int AGENCIA_CORREOS_EXPRESS = 8;
            public const int AGENCIA_SENDING = 10;
            // NestoAPI#204: Canteras (Numero=11) cubre los envíos a Canarias. Operativa manual
            // por correo (no hay integración) y no admite contra reembolso. Mínimo del pedido
            // 400€ o línea de portes de 100€ (constantes IMPORTE_MINIMO_CANARIAS y Portes.CANARIAS).
            public const int AGENCIA_CANTERAS = 11;
            // Innovatrans (DataTrans DTX). Primera agencia con gestión remota server-side (insertar
            // envío + etiqueta ZPL vía SOAP). Alta en AgenciasTransporte con Numero=12.
            public const int AGENCIA_INNOVATRANS = 12;
            // CTT Express. Alta en AgenciasTransporte con Numero=13 y EsSombra=1 (agencia sombra:
            // compite en el comparador para medir cuántos envíos ganaría, pero nunca se auto-selecciona).
            public const int AGENCIA_CTT = 13;
            // NestoAPI#739: nuestro reparto propio (rutas AT y 16) como una agencia más. Alta en AgenciasTransporte con
            // Numero=14 (Scripts/Issue739_RepartoPropio.sql). Sin webservice: tramitar = numerar los bultos (RP{envío}-{N}).
            // Se propone y se tramita solo con Agencias:RepartoPropio=true en el Web.config.
            public const int AGENCIA_REPARTO_PROPIO = 14;
            // Ciclo de vida del envío (EnviosAgencia.Estado). Numeración canónica unificada (#247),
            // común a todas las agencias y clientes: Pendiente (-1) → En curso (0, etiqueta creada) →
            // Tramitado (1, cerrado el día/entregado a la agencia) → Entregado (2) / Incidentado (3).
            // Entregado e Incidentado los rellena el poll de seguimiento por agencia (#248).
            public const int ESTADO_PENDIENTE = -1;
            public const int ESTADO_EN_CURSO = 0;
            public const short ESTADO_TRAMITADO = 1;
            public const short ESTADO_ENTREGADO = 2;
            public const short ESTADO_INCIDENTADO = 3;
            public const short ESTADO_DEVUELTO = 4; // devuelto a origen (fallo terminal de entrega)
            // NestoAPI#676: una persona lo dio por cerrado (era un incidentado que la agencia nunca cerró). Terminal,
            // sin confirmación de la agencia: a efectos de cobro y de «vivo» cuenta como entregado, pero NO es
            // Entregado. OJO con los filtros por rango: queda por encima de DEVUELTO (ver CierreManualEnvio).
            public const short ESTADO_CERRADO_A_MANO = 5;
            public const decimal REEMBOLSO_NO_COBRAR = -1M;
        }

        public static class Almacenes
        {
            public const string ALCOBENDAS = "ALC";
            public const string ALGETE = "ALG";
            public const string REINA = "REI";
        }

        /// <summary>
        /// Series de facturación.
        /// Carlos 09/12/25: Issue #245
        /// </summary>
        public static class Series
        {
            // Verifactu #39 (20/08/26): VC y DV eliminadas del código (VC nunca existió en la
            // BD; DV deja de usarse — sus abonos van por RV). Los datos históricos DV siguen
            // en la BD y se imprimen con la plantilla por defecto (fallback de LeerSerie).
            public const string SERIE_POR_DEFECTO = "NV";
            public const string SERIE_CURSOS = "CV";
            public const string SERIE_UNION_LASER = "UL";
            /// <summary>Nesto#520: pedidos de la tienda de Eva Visnú (evavisnu.com).</summary>
            public const string SERIE_EVA_VISNU = "EV";
        }

        public static class Clientes
        {
            public const char SEPARADOR_TELEFONOS = '/';
            public const short ESTADO_DISTRIBUIDORES = 6;
            /// <summary>Nesto#436: ruta de los clientes con dirección extranjera ("00", Fuera de
            /// Madrid): sus CPs no están en nuestra tabla y no llevan ruta de reparto propia.</summary>
            public const string RUTA_CLIENTES_EXTRANJEROS = "00";
            /// <summary>
            /// NestoAPI#424: el catálogo COMPLETO de estados de la ficha de cliente, que hasta
            /// ahora era conocimiento tácito. Regla general: cualquier valor NEGATIVO es una ficha
            /// ANULADA (por eso las consultas de fichas vivas filtran Estado &gt;= 0). Este catálogo
            /// lo comparten TiendasNuevaVision (EstadoClienteNoProfesional) y el módulo de login de
            /// PrestaShop: si se añade un estado, avisar a los tres.
            /// </summary>
            public static class Estados
            {
                /// <summary>Ficha anulada (cualquier negativo lo es; -1 es el habitual).</summary>
                public const short NULO = -1;
                /// <summary>Cliente normal, con visita presencial del vendedor.</summary>
                public const short VISITA_PRESENCIAL = 0;
                /// <summary>Cliente atendido por el equipo telefónico (mismo número que el estado
                /// 9 de VENDEDOR telefónico, pero son catálogos DISTINTOS: no confundirlos).</summary>
                public const short VISITA_TELEFONICA = 9;
                /// <summary>Alta reciente, pendiente de primera visita; al completar el NIF pasa a
                /// su estado definitivo.</summary>
                public const short PRIMERA_VISITA = 5;
                public const short DISTRIBUIDOR = 6;
                /// <summary>Contacto de distribuidor que no se llama (va con el DISTRIBUIDOR: no es cartera del vendedor).</summary>
                public const short CONTACTO_DE_DISTRIBUIDOR = 67;
                /// <summary>Comisiona al vendedor aunque no se le visite.</summary>
                public const short COMISIONA_SIN_VISITA = 7;
                /// <summary>NestoAPI#424: cliente NO profesional, compra a precio de público final.
                /// Los clientes extranjeros se dan de alta así (Nesto: CrearClienteViewModel).
                /// TiendasNuevaVision lo usa para EsProfesional y el picking y los pedidos de
                /// canales externos para EsPrecioPublicoFinal.</summary>
                public const short PUBLICO_FINAL = 8;
                /// <summary>Nesto#555 (Paloma, sugerencia 770): alumna de cursos y eventos. Se da de alta desde el
                /// asistente con este estado y vendedor NV (decisión de Carlos 23/10/26); no es cartera de nadie.</summary>
                public const short ALUMNA = 10;
                public const short SIN_ACCION_COMERCIAL_SOLO_ESTETICA = 93;
                public const short SIN_ACCION_COMERCIAL_SOLO_PELUQUERIA = 11;
                public const short SIN_ACCION_COMERCIAL_ESTETICA_Y_PELUQUERIA = 22;
                /// <summary>Una sola compra, por Amazon: no es cartera del vendedor y no se le sugiere llamar
                /// (motor de sugerencias de contacto, NestoAPI#603).</summary>
                public const short UNA_SOLA_COMPRA_AMAZON = 95;
            }

            public static class EstadosMandatos
            {
                public const int EN_PODER_DEL_CLIENTE = 2;
            }
            public const short CARGO_POR_DEFECTO = 14;
            public const string DIAS_EN_SERVIR_POR_DEFECTO = "11111";
            public const string GRUPO_POR_DEFECTO = "0";
            public const string SECUENCIA_POR_DEFECTO = "FRST";

            public static class PersonasContacto
            {
                public const short ESTADO_POR_DEFECTO = 0;
                public const short CARGO_FACTURA_POR_CORREO = 22;
                public const short CARGO_FACTURAS_TRIMESTRE_POR_CORREO = 28;
                public const short CARGO_COBROS = 1;

                /// <summary>
                /// NestoAPI#446: la persona puede hacer pedidos desde la app de clientes pero SIN
                /// ver los precios a los que compra (un empleado del cliente, por ejemplo). Se
                /// asigna desde la ficha de cliente de Nesto; el servidor tapa los importes y la
                /// app no ofrece ni tarjeta ni elección de forma de pago.
                /// </summary>
                public const short CARGO_PEDIDOS_SIN_PRECIOS = 30;

                /// <summary>
                /// NestoAPI#446: nivel intermedio. Ve la tarifa profesional (la de la web para
                /// profesionales) pero no el precio al que compra su empresa: ni "tu precio", ni
                /// descuentos, ni importes del pedido; tampoco paga con tarjeta. Si un mismo
                /// correo tiene varios cargos (22, 30, 31), manda el más restrictivo.
                /// </summary>
                public const short CARGO_PEDIDOS_SIN_DESCUENTOS = 31;
            }

            public static class TiposExtracto
            {
                public const string TIPO_FACTURA = "1";
                public const string TIPO_CARTERA = "2";
            }
        }

        public static class Comisiones
        {
            // NestoAPI#185: valor centinela para FaltaParaSalto y FinalTramo cuando el
            // vendedor está en el último tramo (sin límite superior). No se puede usar
            // decimal.MaxValue porque Newtonsoft.Json lo parsea vía double y pierde
            // precisión, haciendo que el cliente no pueda convertirlo de vuelta a
            // decimal (OverflowException). -1 es inequívoco: un importe/diferencia
            // negativo no tiene sentido semántico en estos campos.
            public const decimal SIN_LIMITE_TRAMO = -1m;
        }

        public static class Correos
        {
            public const string COMPRAS = "compras@nuevavision.es";
            public const string CORREO_ADMON = "administracion@nuevavision.es";
            public const string CORREO_DIRECCION = "direccion@nuevavision.es";
            public const string TIENDA_ALCOBENDAS = "alcobendas@nuevavision.es";
            public const string INFORMATICA = "carlosadrian@nuevavision.es";
            public const string LOGISTICA = "logistica@nuevavision.es";
            /// <summary>NestoAPI#361: avisos del picking automatico de las 11h.</summary>
            public const string ALMACEN = "almacen@nuevavision.es";
            public const string TIENDA_ONLINE = "tiendaonline@nuevavision.es";
            public const string TIENDA_REINA = "tienda@nuevavision.es";
            /// <summary>Alfredo, jefe de almacén: pedidos por debajo del margen y, desde el 28/10/26, copia del correo del pedido nuevo cuando el IVA viene en blanco.</summary>
            public const string JEFE_ALMACEN = "alfredo@nuevavision.es";
        }

        public static class Cuentas
        {
            public const string COMISIONES_BANCO_COBRO_TPV = "62600008";
            // Issue #159: cuenta específica para comisión contra reembolso. Antes era 75900000
            // (Ingresos por servicios diversos), ahora 62400000 para tratarla como minoración
            // de gasto de transporte, en coherencia con las cuentas 624xxx de las agencias.
            public const string CUENTA_PORTES_VENTA_GENERAL = "62400000";
            public const string CUENTA_PORTES_GLOVO = "62400017";
            public const string CUENTA_PORTES_CEX = "62400005";
            public const string CUENTA_PORTES_ONTIME = "62400002";
            /// <summary>NestoAPI#802: caja pendiente de recibir de las tiendas (y de los repartidores), igual que en Nesto.</summary>
            public const string CAJA_PENDIENTE_RECIBIR_TIENDAS = "57000016";
            /// <summary>
            /// NestoAPI#824 (929852, 05/11/26): «Regularización saldo», la cuenta en la que Administración (diario _DiarioReg)
            /// regulariza a mano los céntimos que quedan en los clientes. Aquí va la diferencia de redondeo al liquidar un efecto
            /// entero con un cobro con tarjeta que se queda a céntimos (<see cref="Infraestructure.Pagos.ToleranciaRedondeoCobro"/>).
            /// </summary>
            public const string REGULARIZACION_SALDO = "65900004";
            /// <summary>
            /// NestoAPI#824 (Carlos 05/11/26): «Regularización de Saldo» (ingreso), la pareja de <see cref="REGULARIZACION_SALDO"/>
            /// (gasto). La diferencia de redondeo va al Debe de 65900004 cuando el cliente paga DE MENOS y al Haber de 75900004
            /// cuando paga DE MÁS. (77800001 «Ajustes» no es para esto.)
            /// </summary>
            public const string REGULARIZACION_SALDO_INGRESO = "75900004";
            public const short ESTADO_ACTIVA = 0;
            public const short NIVEL_MAXIMO = 8;
        }

        public static class DiariosContables
        {
            public const string COMISIONES_BANCO = "_ComisBanc";
            /// <summary>El de los pagos a proveedor del cuadre de banco de Nesto y de NestoAPI#939 (ReglaApuntePagoProveedor).</summary>
            public const string CONCILIACION_BANCO = "_ConcBanco";
        }

        public static class DiariosProducto
        {
            public const string MONTAR_KIT = "_MontarKit";
            public const string ENTREGA_FACTURADA = "_EntregFac";
        }

        public static class Dominios
        {
            public const string PRINCIPAL = "NUEVAVISION";
        }

        public static class Empresas
        {
            // Imputación por defecto de una línea de GASTO (620-639) cuando no hay vendedor del que
            // sacarla: la fórmula de CamposNecesarios exige centro de coste, delegación y
            // departamento para contabilizarla. Mismo valor que Constantes.Empresas.CENTRO_COSTE_DEFECTO
            // en Nesto (Cajas, Nesto#382) y que las comisiones de TPV de ContabilidadService.
            public const string CENTRO_COSTE_POR_DEFECTO = "CA";
            public const string DELEGACION_POR_DEFECTO = "ALG";
            public const string EMPRESA_ESPEJO_POR_DEFECTO = "3";
            public const string EMPRESA_POR_DEFECTO = "1";
            public const string FORMA_VENTA_POR_DEFECTO = "VAR";
            public const string IVA_POR_DEFECTO = "G21";
            public const string IVA_REDUCIDO = "R10";
            /// <summary>
            /// Tipo de IVA de LÍNEA de un suplido (Carlos 22/12/26): lo pagado en nombre y por cuenta del cliente (art. 78.Tres.3º LIVA), fuera de
            /// la base imponible. Se marca línea a línea por su tipo de IVA (normalmente el de la cuenta puente 555 en PlanCuentas.IVA).
            /// Ver ReglaSuplidoFactura y Scripts/Suplidos_TipoIvaSUP.sql.
            /// </summary>
            public const string IVA_SUPLIDO = "SUP";
        }


        public static class EstadosLineaVenta
        {
            public const int PRESUPUESTO = -3;
            public const int NOTA_ENTREGA = -2;
            public const int PENDIENTE = -1;
            public const int EN_CURSO = 1;
            public const int ALBARAN = 2;
            public const int FACTURA = 4;
        }

        public static class ExtractosCliente
        {
            public static class Estados
            {
                // El apunte vivo y corriente. Ojo: en la BD conviven "NRM" y NULL para lo mismo,
                // así que los filtros de apuntes normales tienen que aceptar los dos.
                public const string NORMAL = "NRM";
                public const string DEUDA_VENCIDA = "DVD";
                public const string RETENIDO = "RTN";
            }
            public static class TiposApunte
            {
                public const string FACTURA = "1";
                // NestoAPI#332: la CARTERA es el tipo que entra en las remesas de cobro
                // (criterio de Carlos 20/07/26: el 2, NO el 1).
                public const string CARTERA = "2";
                public const string PAGO = "3";
                public const string IMPAGADO = "4";
            }
        }

        public static class Facturas
        {
            public static class TiposDocumento
            {
                public const string FACTURA = "FACTURA";
                public const string FACTURA_RECTIFICATIVA = "FACTURA RECTIFICATIVA";
                public const string FACTURA_PROFORMA = "FACTURA PROFORMA";
                public const string PEDIDO = "PEDIDO";
                public const string NOTA_ENTREGA = "NOTA DE ENTREGA";
                public const string ALBARAN = "ALBARÁN";
                /// <summary>
                /// NestoAPI#522: justificante provisional de venta. Una factura de una serie que tramita
                /// Verifactu y que aún NO está registrada (caída del proveedor o de la conexión) no
                /// puede entregarse como factura: se imprime y se envía como documento provisional que
                /// dice claramente que no es una factura y cómo obtenerla después (FAQ de Verifacti
                /// «¿Qué pasa si se cae Internet o la API?», respuesta de Xabier Vicuña del 23/09/26).
                /// </summary>
                public const string DOCUMENTO_PROVISIONAL = "DOCUMENTO PROVISIONAL";
            }
        }

        public static class FormasPago
        {
            public const string EFECTIVO = "EFC";
            public const string RECIBO_BANCARIO = "RCB";
            public const string TRANSFERENCIA = "TRN";
            public const string TARJETA = "TAR";

            // Formas de pago seguras para clientes con deuda (cobro garantizado antes de entregar)
            public static readonly string[] FORMAS_PAGO_SEGURAS = { EFECTIVO, TRANSFERENCIA, TARJETA };
        }

        public static class FormasVenta
        {
            public const string AMAZON = "STK";
            public const string TIENDA_ONLINE = "WEB";
            public const string PERFUMES_CLUB = "QRU";
            public const string MIRAVIA = "BLT";

            /// <summary>
            /// NestoAPI#435: pedidos que crea el propio cliente desde la app movil
            /// (TiendasNuevaVision). La forma de venta "Aplicacion Moviles" ya estaba dada de alta
            /// en la tabla FormasVenta de la empresa 1, con VisiblePorComerciales = false.
            /// OJO: NO es un canal externo y no debe entrar en CANALES_EXTERNOS. Los canales
            /// externos traen sus portes ya calculados por la plataforma de origen y por eso se
            /// respetan; detras de APP no hay ninguna plataforma que los calcule, y no queremos
            /// que sea el cliente quien diga cuanto cuesta el envio (igual que no dice el precio):
            /// los portes los calcula el servidor con GestorPortes, como en cualquier otro pedido.
            /// </summary>
            public const string APP = "APP";

            /// <summary>
            /// Los mismos cuatro codigos, pero en array y publicos, para poder usarlos DENTRO de
            /// una consulta de Entity Framework: EsCanalExterno es un metodo de C# y EF6 no sabe
            /// traducirlo a SQL, mientras que un Contains sobre esta coleccion se convierte en un
            /// IN (...) — y ahi la comparacion la hace SQL Server, que ignora el relleno de los
            /// char. Fuente unica: el HashSet de abajo se construye a partir de este array.
            /// </summary>
            public static readonly string[] CANALES_EXTERNOS = { AMAZON, TIENDA_ONLINE, PERFUMES_CLUB, MIRAVIA };

            private static readonly HashSet<string> _canalesExternos = new HashSet<string>(CANALES_EXTERNOS);

            public static bool EsCanalExterno(string formaVenta)
            {
                return !string.IsNullOrWhiteSpace(formaVenta) && _canalesExternos.Contains(formaVenta.Trim());
            }

            /// <summary>
            /// NestoAPI#435: formas de venta que el almacen prepara y envia como un pedido de
            /// tienda online. La app (APP) SI entra: un pedido suyo se prepara y se envia igual
            /// que uno de la web, aunque no sea un canal externo a efectos de portes ni de
            /// validaciones. Array (no HashSet) para poder usarlo DENTRO de una consulta de
            /// Entity Framework, igual que CANALES_EXTERNOS.
            /// </summary>
            public static readonly string[] PREPARACION_TIENDA_ONLINE = { AMAZON, TIENDA_ONLINE, PERFUMES_CLUB, MIRAVIA, APP };

            /// <summary>
            /// NestoAPI#435: formas de venta cuyo albaran se imprime a precio de publico final
            /// (cuando ademas el cliente esta en estado 8 y el vendedor es NV). APP se queda
            /// FUERA a proposito: los clientes de la app son mayoritariamente profesionales y su
            /// albaran debe salir a su precio, no al de publico final.
            /// </summary>
            public static readonly string[] PRECIO_PUBLICO_FINAL = { AMAZON, TIENDA_ONLINE, PERFUMES_CLUB };

            private static readonly HashSet<string> _preparacionTiendaOnline = new HashSet<string>(PREPARACION_TIENDA_ONLINE);

            /// <summary>
            /// NestoAPI#435: ¿el almacen prepara este pedido como uno de tienda online?
            /// </summary>
            public static bool EsPreparacionTiendaOnline(string formaVenta)
            {
                return !string.IsNullOrWhiteSpace(formaVenta) && _preparacionTiendaOnline.Contains(formaVenta.Trim());
            }
        }

        public class GruposSeguridad
        {
            public const string ADMINISTRACION = "Administración";
            public const string ALMACEN = "Almacén";
            public const string COMPRAS = "Compras";
            public const string DIRECCION = "Dirección";
            public const string FACTURACION = "Facturación";
            public const string INFORMATICA = "Informática";
            public const string TIENDA_ON_LINE = "TiendaOnline";
            public const string TIENDAS = "Tiendas";
            /// <summary>NestoAPI#623: el grupo de los vendedores (como en ReglasPerfilesNovedades.VENDEDORES).</summary>
            public const string VENDEDORES = "Vendedores";
        }

        public static class TiposPagoTPV
        {
            /// <summary>Enlace de pago de siempre: contabiliza un cobro contra el extracto del cliente.</summary>
            public const string TPV_VIRTUAL = "TPVVirtual";

            /// <summary>
            /// NestoAPI#436: cobro con tarjeta de un pedido que ha creado el propio cliente desde la
            /// app. NO contabiliza como el enlace de pago: cuando Redsys confirma, el cobro entra
            /// como Prepago del pedido (igual que hace CanalesExternos con PrestaShop), y se aplica
            /// al facturarlo. El numero de pedido viaja en la columna Documento del PagoTPV.
            /// </summary>
            public const string PEDIDO_APP = "PedidoApp";

            /// <summary>
            /// NestoAPI#178: autorización de 0 EUR SOLO para tokenizar la tarjeta (alta sin cobro).
            /// No mueve dinero: ni contabiliza, ni crea prepago, ni manda correos. Su único fruto
            /// es la fila en TarjetasClientes, y con ella se cobran los pedidos (incluido el
            /// primero) con el flujo cobrar-primero.
            /// </summary>
            public const string ALTA_TARJETA = "AltaTarjeta";

            /// <summary>
            /// TNV#68: cobro del CARRITO, antes de que el pedido exista. Es el mismo cobro que
            /// <see cref="PEDIDO_APP"/> —tarjeta guardada, autenticado por EMV 3DS 2— pero al
            /// revés: primero se cobra y solo si el banco autoriza se crea el pedido. Mientras no
            /// hay pedido, el PagoTPV no lleva Documento; al crearse, AplicarCobroAlPedido se lo
            /// pone y a partir de ahí es un cobro de pedido a todos los efectos (prepago incluido).
            ///
            /// <para>Nace del pedido 925607 (07/09/26): el cliente canceló el pago en Redsys, el
            /// pedido ya estaba creado y hubo que borrarlo a mano.</para>
            /// </summary>
            public const string CARRITO_APP = "CarritoApp";

            /// <summary>
            /// NestoAPI#663: el carrito de la app pagado con Aplázame (financiación). Mismo orden que
            /// <see cref="CARRITO_APP"/> —primero el cobro y, solo si Aplázame lo aprueba, el pedido—, pero el
            /// pedido entra como los de PrestaShop pagados con Aplázame: TRN / PRE con Prepago en la 57200013.
            /// NumeroOrden es el <c>mid</c> de Aplázame (APP-{Id}) y ReferenciaExterna, el id del checkout.
            /// Estados: Pendiente → Autorizado (Aplázame lo aprueba y nosotros lo confirmamos) → con pedido; o
            /// Denegado (Aplázame lo rechaza) / Cancelado (lo cancelamos nosotros porque no llegó a ser pedido).
            /// </summary>
            public const string CARRITO_APLAZAME = "CarritoAplazame";
        }

        public static class Prepagos
        {
            /// <summary>
            /// Cuenta de Redsys, donde esta el dinero de los cobros con tarjeta hasta que se
            /// factura el pedido. Es la que usa PrestaShop para sus prepagos.
            /// </summary>
            public const string CUENTA_REDSYS = "57200013";

            /// <summary>
            /// NestoAPI#663: la de los prepagos de Aplázame. Es la MISMA que pone CanalesExternos a los pedidos de
            /// PrestaShop pagados con Aplázame (CanalExternoPedidosPrestashop, FORMA_PAGO_APLAZAME), y con la que
            /// cuenta la conciliación de Bancos (ReglaAplazame): los de la app tienen que quedar igual.
            /// </summary>
            public const string CUENTA_APLAZAME = "57200013";
        }

        public static class EstadosPagoTPV
        {
            public const string PENDIENTE = "Pendiente";
            public const string AUTORIZADO = "Autorizado";
            public const string DENEGADO = "Denegado";

            /// <summary>
            /// NestoAPI#178: cobro con tarjeta guardada devuelto porque el pedido no se llegó a
            /// crear (red de seguridad del flujo cobrar-primero).
            /// </summary>
            public const string DEVUELTO = "Devuelto";

            /// <summary>
            /// NestoAPI#663: cobro de Aplázame cancelado por nosotros antes de capturarlo (el pedido no se llegó a
            /// crear o el cobro se quedó sin pedido). Al cliente no se le cobra nada.
            /// </summary>
            public const string CANCELADO = "Cancelado";
        }

        public static class NivelRiesgoPagos
        {
            public const short NO_TIENE_DEUDA = 1;
            public const short TIENE_DEUDA_NO_VENCIDA = 2;
            public const short TIENE_DEUDA_VENCIDA = 3;
            public const short TIENE_IMPAGADOS_PENDIENTES = 4;
            public const short CONTADO_RIGUROSO = 5;
        }

        public static class Pedidos
        {
            public const string PERIODO_FACTURACION_FIN_DE_MES = "FDM";
            public const string PERIODO_FACTURACION_NORMAL = "NRM";
            public const string RUTA_GLOVO = "GLV";

            // Rutas para facturación masiva
            public const string RUTA_PROPIA_16 = "16";
            public const string RUTA_PROPIA_AT = "AT";
            public const string RUTA_AGENCIA_FW = "FW";
            public const string RUTA_AGENCIA_00 = "00";

            // Issue #159: a partir de esta fecha el flag NoCobrarComisionReembolso se ignora
            // y siempre se aplica la comisión cuando procede.
            public static readonly DateTime FECHA_CORTE_NO_COBRAR_COMISION_REEMBOLSO = new DateTime(2026, 9, 1);

            /// <summary>
            /// NestoAPI#684: ninguna línea de pedido de venta puede tener fecha de entrega anterior a esta (la misma
            /// que el CHECK CK_LinPedidoVta_FechaEntregaDesde2000). Pedido 928623: 19/10/2027 se grabó como 19/10/1926 y
            /// se sirvió al día siguiente. Las fechas futuras (2099...) sí valen: se usan para retener líneas.
            /// La comprobación vive en <see cref="Infraestructure.PedidosVenta.ValidadorFechaEntrega"/>.
            /// </summary>
            public static readonly DateTime FECHA_ENTREGA_MINIMA = new DateTime(2000, 1, 1);

            /// <summary>
            /// NestoAPI#712: al grabar un pedido con alguna línea a más de estos días se pregunta si la fecha es correcta (aviso,
            /// no bloqueo). Pedido 929057: 27/10/2027 en vez de 2026. La comprobación vive en
            /// <see cref="Infraestructure.PedidosVenta.AvisoFechaEntregaLejana"/>.
            /// </summary>
            public const int DIAS_AVISO_FECHA_ENTREGA_LEJANA = 60;

            /// <summary>
            /// NestoAPI#482: modo de servicio del pedido (CabPedidoVta.ModoServicio). ServirJunto (bit)
            /// se queda corto; se mantiene como columna coherente (modo 1 ⇔ true) durante la transición.
            /// <para>NULL en BD = "no informado": manda ServirJunto (true → 1, false → 2). Así los
            /// escritores que no conocen la columna (SPs, Nesto viejo, la app) no cambian de
            /// comportamiento, y no hace falta backfill.</para>
            /// </summary>
            public static class ModosServicio
            {
                /// <summary>No sale nada hasta que hay stock de todo el pedido (ServirJunto = true).</summary>
                public const byte TODO_JUNTO = 1;
                /// <summary>Sale lo que haya en cada pasada; tantas entregas como haga falta (ServirJunto = false).</summary>
                public const byte SEGUN_VAYA_ENTRANDO = 2;
                /// <summary>Se espera a que las reposiciones habituales (prdRellenarReposicionStock) traigan el
                /// stock de las tiendas que le corresponda al pedido; cuando no queda nada que traer, sale lo
                /// que hay y sigue como 2. Lo decide GestorReposicionTiendas en el picking (slice 2, 16/09/26).</summary>
                public const byte TRAS_REPONER_DE_TIENDAS = 3;
                /// <summary>Sale ya lo que hay; lo que falta se entrega en UNA sola entrega más, cuando esté
                /// todo (tras la primera entrega el pedido se comporta como 1 para el resto).</summary>
                public const byte AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ = 4;
                /// <summary>
                /// NestoAPI#698 (Carlos, 23/10/26): «Retenido hasta nuevo aviso». Nunca sale en el picking, sin fechas falsas
                /// (antes se ponía la entrega al año que viene). NO se elige en el selector: lo pone «Retener» y lo quita
                /// «Liberar» (ServicioRetencionPedidos), que guardan el porqué, quién y hasta cuándo en PedidosRetenidos y
                /// devuelven el pedido a su modo anterior. Manda sobre ServirJunto en <see cref="Efectivo"/>.
                /// </summary>
                public const byte RETENIDO = 5;
                /// <summary>
                /// Sugerencia 1340 (Carlos, 18/11/26): «Junto con lo pendiente del cliente». Es un «todo junto» (ServirJunto = true:
                /// el pedido sale entero) que además no sale hasta que pueda salir lo que el MISMO cliente y contacto tiene pendiente
                /// (notas de entrega y pedidos con líneas por servir en Algete; ver <c>ReglaJuntoConPendiente</c>): ese día salen en
                /// la misma pasada y van en un solo envío. Sin nada pendiente, se comporta como «Todo junto». Solo se OFRECE cuando
                /// el contacto tiene algo con lo que juntarse y la restricción CK_CabPedidoVta_ModoServicio admite el 6
                /// (Scripts/Sugerencia1340_ModoJuntoConLoPendiente.sql). Nunca se sugiere ni vale como ModoServicioPorDefecto.
                /// </summary>
                public const byte JUNTO_CON_LO_PENDIENTE = 6;

                /// <summary>
                /// Modo con el que nace un pedido cuando el cliente (NestoApp, TNV, Nesto sin selector)
                /// no dice nada (Carlos, 16/09/26): «tras reponer de tiendas», y NO el ServirJunto de la
                /// ficha del cliente, que dejaba pedidos sin servir nunca por una referencia agotada o
                /// anulada. El parámetro de usuario ModoServicioPorDefecto permite excepciones.
                /// </summary>
                public const byte POR_DEFECTO = TRAS_REPONER_DE_TIENDAS;

                /// <summary>Nombre que ve el usuario (contrato con ModosServicio.Lista de Nesto y NestoApp#174).</summary>
                public static string Nombre(byte modo)
                {
                    switch (modo)
                    {
                        case TODO_JUNTO: return "Todo junto";
                        case SEGUN_VAYA_ENTRANDO: return "Según vaya entrando";
                        case TRAS_REPONER_DE_TIENDAS: return "Tras reponer de tiendas";
                        case AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ: return "Ahora lo que hay, el resto de una vez";
                        case RETENIDO: return "Retenido";
                        case JUNTO_CON_LO_PENDIENTE: return "Junto con lo pendiente del cliente";
                        default: return $"Modo {modo}";
                    }
                }

                /// <summary>
                /// NestoAPI#220/#470: el modo al que se quiere pasar el pedido, para los mensajes de
                /// denegación (Nesto ya no tiene casilla «Servir junto», tiene un selector). Un cliente
                /// que solo manda el bool (NestoApp) no informa el modo: se asume «Según vaya entrando».
                /// </summary>
                public static string NombreDestino(byte? modoServicio)
                {
                    return modoServicio.HasValue && EsValido(modoServicio.Value) && !EsTodoJunto(modoServicio.Value)
                        ? Nombre(modoServicio.Value)
                        : Nombre(SEGUN_VAYA_ENTRANDO);
                }

                /// <summary>
                /// NestoAPI#491: ¿hay que comprobar que los bonificados y las muestras tienen stock antes
                /// de pasar el pedido a este modo? Solo en «Según vaya entrando» (Carlos, 17/09/26): es el
                /// único modo en el que un regalo sin stock saldría después él solo o se quedaría pendiente
                /// para siempre. En 3 el pedido espera a la reposición y en 4 el resto sale de una vez, como
                /// en «Todo junto» para la segunda entrega. Sin modo (NestoApp solo manda el bool) se asume
                /// «Según vaya entrando», igual que <see cref="NombreDestino"/>.
                /// </summary>
                public static bool ValidaBonificadosSinStock(byte? modoServicio)
                {
                    return !modoServicio.HasValue || modoServicio.Value == SEGUN_VAYA_ENTRANDO;
                }

                /// <summary>Los modos que se pueden elegir cuando la validación de #491 deniega «Según vaya entrando».</summary>
                public static string AlternativasSinValidacion()
                {
                    return $"«{Nombre(TODO_JUNTO)}», «{Nombre(TRAS_REPONER_DE_TIENDAS)}» o «{Nombre(AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ)}»";
                }

                /// <summary>El valor del parámetro ModoServicioPorDefecto, o POR_DEFECTO si falta o no es un modo válido.</summary>
                public static byte ParsearPorDefecto(string valorParametro)
                {
                    return byte.TryParse(valorParametro?.Trim(), out byte modo) && EsValido(modo) ? modo : POR_DEFECTO;
                }

                /// <summary>
                /// NestoAPI#506: valor del parámetro ModoServicioPorDefecto que significa «según el stock del
                /// pedido» (la regla de <c>SugeridorModoServicio</c>). Es el nuevo defecto; un 1..4 en el
                /// parámetro es una excepción explícita del usuario y manda sobre la regla.
                /// </summary>
                public const string PARAMETRO_SEGUN_STOCK = "0";

                /// <summary>
                /// NestoAPI#506: el modo FORZADO por el parámetro (1..4) o null si el parámetro falta, es "0"
                /// o no es un modo válido: entonces decide el stock. Contrato común con Nesto y NestoApp.
                /// </summary>
                public static byte? ParsearModoForzado(string valorParametro)
                {
                    return byte.TryParse(valorParametro?.Trim(), out byte modo) && EsValido(modo) ? modo : (byte?)null;
                }

                /// <summary>
                /// Normalización al CREAR: sin modo informado, el pedido nace en <paramref name="modoPorDefecto"/>
                /// (no se arrastra el ServirJunto de la ficha); con modo, servirJunto pasa a ser su derivado.
                /// </summary>
                public static string NormalizarAlCrear(NestoAPI.Models.PedidosVenta.PedidoVentaDTO pedido, byte modoPorDefecto)
                {
                    if (pedido == null)
                    {
                        return null;
                    }
                    if (!pedido.modoServicio.HasValue)
                    {
                        pedido.modoServicio = EsValido(modoPorDefecto) ? modoPorDefecto : POR_DEFECTO;
                    }
                    return Normalizar(pedido);
                }

                /// <summary>Los modos GENERALES (1..4): los que valen para el parámetro ModoServicioPorDefecto y para cualquier pedido. El 5
                /// (<see cref="RETENIDO"/>) no: lo ponen Retener/Liberar. El 6 tampoco: depende de lo pendiente del cliente (<see cref="EsElegible"/>).</summary>
                public static bool EsValido(byte modo) => modo >= TODO_JUNTO && modo <= AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ;

                /// <summary>Sugerencia 1340: los que se pueden mandar en el pedido (1..4 y el 6, que se valida aparte contra lo pendiente).</summary>
                public static bool EsElegible(byte modo) => EsValido(modo) || modo == JUNTO_CON_LO_PENDIENTE;

                /// <summary>Sugerencia 1340: ¿espera a lo pendiente del cliente?</summary>
                public static bool EsJuntoConLoPendiente(byte? modo) => modo.HasValue && modo.Value == JUNTO_CON_LO_PENDIENTE;

                /// <summary>NestoAPI#698: ¿está retenido hasta nuevo aviso?</summary>
                public static bool EsRetenido(byte? modo) => modo.HasValue && modo.Value == RETENIDO;

                /// <summary>NestoAPI#698: lo que se contesta a quien intenta cambiar el modo de un pedido retenido.</summary>
                public const string MENSAJE_RETENIDO_NO_SE_CAMBIA = "El pedido está retenido hasta nuevo aviso. Libérelo con «Liberar» antes de cambiar el modo de servicio.";
                /// <summary>NestoAPI#698: lo que se contesta a quien manda el 5 desde el selector.</summary>
                public const string MENSAJE_RETENIDO_SOLO_CON_RETENER = "El modo «Retenido» no se elige en el selector: use «Retener pedido», que guarda el motivo y hasta cuándo.";

                /// <summary>
                /// El modo que rige de verdad. Regla (Carlos, 16/09/26): <b>ServirJunto marcado SIEMPRE es
                /// «todo junto» (1)</b>; desmarcado, rige el modo parcial guardado (3 o 4) o, si no hay, el 2.
                /// El bool es la autoridad de «todo junto» porque es lo único que saben decir NestoApp y el
                /// Nesto viejo (VB6), que escribe ServirJunto directamente en CabPedidoVta sin conocer el
                /// modo: un pedido en modo 1 que el Nesto viejo desmarca pasa a servirse según entre, y uno
                /// en modo 4 que marca pasa a todo junto. El modo solo REFINA el «no todo junto».
                /// </summary>
                public static byte Efectivo(byte? modoServicio, bool servirJunto)
                {
                    // NestoAPI#698: retenido manda sobre todo. ServirJunto se deja como estaba para que «Liberar» lo devuelva igual.
                    if (EsRetenido(modoServicio))
                    {
                        return RETENIDO;
                    }
                    if (servirJunto)
                    {
                        // Sugerencia 1340: el 6 refina el «todo junto» (con ServirJunto desmarcado deja de serlo y cae en el 2, como un 1).
                        return EsJuntoConLoPendiente(modoServicio) ? JUNTO_CON_LO_PENDIENTE : TODO_JUNTO;
                    }
                    return EsModoParcialGuardable(modoServicio) ? modoServicio.Value : SEGUN_VAYA_ENTRANDO;
                }

                /// <summary>3 o 4: los únicos modos que dicen algo que el bool ServirJunto no puede decir.</summary>
                private static bool EsModoParcialGuardable(byte? modo)
                    => modo.HasValue && (modo.Value == TRAS_REPONER_DE_TIENDAS || modo.Value == AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ);

                /// <summary>Solo el modo 1 (y el 6, que es un «todo junto» que además espera a lo pendiente del cliente) es "servir
                /// junto" en el sentido de la columna y de las validaciones de #220/#470: cualquier otro modo puede servir
                /// parcialmente en la primera pasada.</summary>
                public static bool EsTodoJunto(byte modo) => modo == TODO_JUNTO || modo == JUNTO_CON_LO_PENDIENTE;

                /// <summary>A efectos de portes (Nesto#211/#365, "1 entrega → todo cuenta"): 1, 4 y 6 acaban en
                /// una entrega única del resto; 2 y 3 son por entrega.</summary>
                public static bool EsEntregaUnica(byte modo) => modo == TODO_JUNTO || modo == AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ
                    || modo == JUNTO_CON_LO_PENDIENTE;

                /// <summary>
                /// Para el aviso del correo de pedido (Carlos, 17/09/26): con stock de todo pero algo por traer de
                /// una tienda, el pedido va a salir en más de una entrega SOLO en 2 (sale lo que hay y el resto
                /// después) y en 4 (ahora lo que hay y el resto de una vez). En 1 espera a todo y en 3 espera a
                /// la reposición de la tienda y sale junto: no hay nada que avisar.
                /// </summary>
                public static bool SaleEnVariasEntregasSiHayQueReponer(byte modo)
                    => modo == SEGUN_VAYA_ENTRANDO || modo == AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ;

                /// <summary>
                /// Deja el DTO coherente antes de validar o grabar. Sin modo (NestoApp, Nesto viejo, TNV):
                /// se deriva con la regla de <see cref="Efectivo"/> sobre el modo YA GUARDADO del pedido
                /// (<paramref name="modoAlmacenado"/>): así un PUT de la app sobre un pedido que Nesto puso
                /// en modo 4 no lo pisa con un 2 (Carlos, 16/09/26); con servirJunto marcado pasa a 1, que
                /// es lo que el usuario ha pedido. Con modo informado → servirJunto pasa a ser su derivado,
                /// para que todo el código que sigue leyendo servirJunto (validadores, portes, picking) vea
                /// lo correcto. Devuelve el mensaje de error si el modo no se puede aceptar, o null.
                /// </summary>
                public static string Normalizar(NestoAPI.Models.PedidosVenta.PedidoVentaDTO pedido, byte? modoAlmacenado = null)
                {
                    if (pedido == null)
                    {
                        return null;
                    }
                    if (!pedido.modoServicio.HasValue)
                    {
                        pedido.modoServicio = Efectivo(modoAlmacenado, pedido.servirJunto);
                        return null;
                    }
                    byte modo = pedido.modoServicio.Value;
                    // NestoAPI#698: un pedido retenido se queda retenido (el cliente devuelve el 5 que leyó); el 5 solo lo pone
                    // «Retener», y mientras dure nadie cambia el modo desde el selector: primero «Liberar».
                    if (EsRetenido(modoAlmacenado))
                    {
                        return modo == RETENIDO ? null : MENSAJE_RETENIDO_NO_SE_CAMBIA; // servirJunto se deja tal cual: lo recupera «Liberar»
                    }
                    if (modo == RETENIDO)
                    {
                        return MENSAJE_RETENIDO_SOLO_CON_RETENER;
                    }
                    if (!EsElegible(modo))
                    {
                        return $"El modo de servicio {modo} no existe (1 todo junto, 2 según vaya entrando, 3 tras reponer de tiendas, 4 ahora lo que hay y el resto de una vez, 6 junto con lo pendiente del cliente)";
                    }
                    pedido.servirJunto = EsTodoJunto(modo);
                    return null;
                }
            }

            /// <summary>
            /// NestoAPI#542: modo de facturación del pedido (CabPedidoVta.ModoFacturacion). MantenerJunto (bit)
            /// se queda corto: además de «cada albarán su factura» y «una factura al final», hace falta «todo
            /// ahora y lo pendiente después», que factura el pedido entero con el primer albarán y deja lo que
            /// no hay en una nota de entrega. Es un eje distinto del modo de SERVICIO (cómo se entrega lo que
            /// falta); se combinan.
            /// <para>NULL en BD = "no informado": manda MantenerJunto (true → 2, false → 1). Mismo patrón que
            /// <see cref="ModosServicio"/>: sin backfill, y los escritores que no conocen la columna (SPs,
            /// Nesto viejo, NestoApp) no cambian de comportamiento. El trigger trgCabPedidoVtaModoFacturacion
            /// mantiene las dos columnas coherentes cuando alguien cambia solo el bit.</para>
            /// </summary>
            public static class ModosFacturacion
            {
                /// <summary>Cada albarán lleva su factura (MantenerJunto = false).</summary>
                public const byte POR_ENTREGAS = 1;
                /// <summary>Una sola factura cuando esté todo el pedido servido (MantenerJunto = true).</summary>
                public const byte AL_COMPLETAR = 2;
                /// <summary>Se factura el pedido entero con el primer albarán; lo que no se entrega queda en
                /// LinPedidoVta.Recoger y pasa a una nota de entrega (YaFacturado) que hereda el modo de servicio.
                /// Actúa en el PICKING: GestorFacturarTodoAhora pasa a Recoger lo que no hay, prdCrearAlbaránVta factura la
                /// cantidad completa y marca YaFacturado, y CreadorNotaEntregaPendiente crea la nota al hacer el albarán (con el
                /// interruptor NotaEntregaAutomatica). Elegido en un pedido que ya tiene albarán, lo pendiente se factura cuando
                /// pase por el picking (aviso en OpcionesModos, Carlos 01/12/26).</summary>
                public const byte TODO_AHORA_Y_LO_PENDIENTE_DESPUES = 3;

                /// <summary>Nombre que ve el usuario (contrato con Nesto y NestoApp).</summary>
                public static string Nombre(byte modo)
                {
                    switch (modo)
                    {
                        case POR_ENTREGAS: return "Por entregas";
                        case AL_COMPLETAR: return "Al completar el pedido";
                        case TODO_AHORA_Y_LO_PENDIENTE_DESPUES: return "Todo ahora, lo pendiente se entrega después";
                        default: return $"Modo {modo}";
                    }
                }

                public static bool EsValido(byte modo) => modo >= POR_ENTREGAS && modo <= TODO_AHORA_Y_LO_PENDIENTE_DESPUES;

                /// <summary>
                /// El modo que rige de verdad. <b>MantenerJunto marcado SIEMPRE es «al completar» (2)</b>: el bit es
                /// lo único que saben decir el Nesto viejo, NestoApp y los triggers de plazos, y quien lo marca
                /// quiere una sola factura. Desmarcado, rige el 3 si está guardado (es lo único que el bit no
                /// puede decir) o, si no, el 1.
                /// </summary>
                public static byte Efectivo(byte? modoFacturacion, bool mantenerJunto)
                {
                    if (mantenerJunto)
                    {
                        return AL_COMPLETAR;
                    }
                    return modoFacturacion == TODO_AHORA_Y_LO_PENDIENTE_DESPUES ? TODO_AHORA_Y_LO_PENDIENTE_DESPUES : POR_ENTREGAS;
                }

                /// <summary>Solo el 2 es «mantener junto» en el sentido de la columna y de PuedeFacturarPedido.</summary>
                public static bool EsAlCompletar(byte modo) => modo == AL_COMPLETAR;

                public static bool EsTodoAhora(byte modo) => modo == TODO_AHORA_Y_LO_PENDIENTE_DESPUES;

                /// <summary>
                /// Deja el DTO coherente antes de validar o grabar, como <see cref="ModosServicio.Normalizar"/>.
                /// Sin modo (Nesto hasta el corte 3, NestoApp, TNV): se deriva con <see cref="Efectivo"/> sobre el
                /// modo YA GUARDADO, para que un PUT que solo manda el bit no pise un 3. Con modo informado,
                /// mantenerJunto pasa a ser su derivado, que es lo que siguen leyendo los SPs y la facturación.
                /// Devuelve el mensaje de error si el modo no existe, o null.
                /// </summary>
                public static string Normalizar(NestoAPI.Models.PedidosVenta.PedidoVentaDTO pedido, byte? modoAlmacenado = null)
                {
                    if (pedido == null)
                    {
                        return null;
                    }
                    if (!pedido.modoFacturacion.HasValue)
                    {
                        pedido.modoFacturacion = Efectivo(modoAlmacenado, pedido.mantenerJunto);
                        return null;
                    }
                    byte modo = pedido.modoFacturacion.Value;
                    if (!EsValido(modo))
                    {
                        return $"El modo de facturación {modo} no existe (1 por entregas, 2 al completar el pedido, 3 todo ahora y lo pendiente después)";
                    }
                    pedido.mantenerJunto = EsAlCompletar(modo);
                    return null;
                }
            }
        }
        /// <summary>NestoAPI#513: valores de ExtractoCliente.TipoApunte tal y como los escribe el SP de facturación.</summary>
        public static class TiposApunteExtracto
        {
            public const string PASO_A_CARTERA = "0";
            public const string FACTURA = "1";
            public const string EFECTO = "2";
            public const string PAGO = "3";
        }

        public static class ParametrosUsuario
        {
            // #256: almacenes cuyo stock se muestra en la plantilla de venta (CSV, p. ej.
            // "ALG,ALC,REI" o "ALG"). El contrato de la clave es común a Nesto y NestoApp.
            public const string ALMACENES_PLANTILLA_VENTA = "AlmacenesPlantillaVenta";

            /// <summary>NestoAPI#482: modo de servicio con el que nacen los pedidos que no lo informan
            /// (1..4). Sin fila, ModosServicio.POR_DEFECTO (3). Contrato común con Nesto y NestoApp.</summary>
            public const string MODO_SERVICIO_POR_DEFECTO = "ModoServicioPorDefecto";

            /// <summary>
            /// NestoAPI#499: interruptor del guardarraíl de altas de clientes. Con Valor "1" bajo
            /// «(defecto)», el POST de clientes rechaza las altas cuya dirección no venga verificada por
            /// Google (<c>ClienteCrear.DireccionVerificada</c>). Nace apagado: los Nesto y NestoApp que
            /// aún no mandan el flag lo mandarían a false y se romperían todas las altas. Encender solo
            /// cuando Nesto#480 y NestoApp#180 estén desplegados y no queden versiones viejas.
            /// </summary>
            public const string EXIGIR_DIRECCION_VERIFICADA_ALTA = "ExigirDireccionVerificadaAlta";

            /// <summary>
            /// NestoAPI#874: con "1" bajo «(defecto)», el alta de un cliente con dirección exige «¿Qué es?» (ClienteCrear.TipoLugar y
            /// sus datos: Clientes.Direccion2). Nace a "0" (Scripts/Issue874_ClientesDireccion2.sql): NestoApp no lo manda hasta su
            /// gemela (NestoApp#286). Con el tipo mandado se valida siempre, esté como esté.
            /// </summary>
            public const string EXIGIR_DIRECCION2_ALTA = "ExigirDireccion2Alta";

            /// <summary>
            /// NestoAPI#517: interruptor de POST api/PedidosVenta/OfertasSugeridas (aviso de ofertas no
            /// aplicadas en Nesto y NestoApp). Bajo «(defecto)»: "0" lo apaga sin publicar (se nota en
            /// menos de un minuto); sin fila o cualquier otro valor, encendido.
            /// </summary>
            public const string OFERTAS_SUGERIDAS_ACTIVAS = "OfertasSugeridasActivas";

            /// <summary>
            /// NestoAPI#671 (corte 2c): interruptor del modelo de sugerencias de productos en POST
            /// api/SugerenciasProductos/Calcular. Bajo «(defecto)» de la empresa por defecto: "0" lo apaga sin
            /// publicar (vuelven las reglas, «reglas-1»; se nota en menos de un minuto); sin fila o cualquier otro
            /// valor, ENCENDIDO (con el último modelo que pasó la puerta).
            /// </summary>
            public const string MODELO_SUGERENCIAS_ACTIVO = "ModeloSugerenciasActivo";

            /// <summary>
            /// NestoAPI#534: interruptor del aviso automático de facturas vencidas por transferencia
            /// (job diario de Hangfire). Bajo «(defecto)». Sin fila, "0" o cualquier valor que no se
            /// reconozca: APAGADO (no hace nada). "Sombra": calcula la lista y la manda SOLO a
            /// administración, sin escribir a ningún cliente ni registrar nada. "Activo" (NestoAPI#544):
            /// escribe a los clientes, registra cada aviso en AvisosFacturasVencidas y manda el resumen
            /// a administración.
            /// </summary>
            public const string AVISO_FACTURAS_VENCIDAS = "AvisoFacturasVencidas";

            /// <summary>
            /// NestoAPI#764: interruptor del picking automático de las rutas internas a las 9:00 (job de Hangfire
            /// «picking-rutas-internas»). Bajo «(defecto)» de la empresa por defecto: "1" lo enciende; sin fila, "0" o
            /// cualquier otro valor, APAGADO (no hace nada). Se lee en cada ejecución: se enciende y apaga sin publicar.
            /// </summary>
            public const string PICKING_AUTOMATICO_RUTAS_INTERNAS = "PickingAutomaticoRutasInternas";

            /// <summary>
            /// Carlos, 28/09/26: a quién se avisa de TODA la actividad de los usuarios en Novedades
            /// (comentarios, votos y sugerencias), para llevar el control. Bajo «(defecto)»: sin fila =
            /// Carlos (NovedadesController.SUPERVISOR_ACTIVIDAD_POR_DEFECTO); "0" o vacío = nadie; otro
            /// valor = ese usuario (sin dominio). Se lee en cada aviso: apagarlo no necesita publicar.
            /// </summary>
            public const string AVISAR_ACTIVIDAD_NOVEDADES_A = "AvisarActividadNovedadesA";

            /// <summary>
            /// NestoAPI#603 (corte 5): vendedores (Vendedores.Número separados por comas) a los que el job
            /// «recordatorio-sugerencias-contacto» avisa en la campana de Nesto si en 7 días laborables no han atendido
            /// ninguna sugerencia. Bajo «(defecto)»: sin fila, vacío o "0" = a nadie. Se lee en cada ejecución.
            /// </summary>
            public const string SUGERENCIAS_CONTACTO_AVISAR_A = "SugerenciasContactoAvisarA";


            /// <summary>
            /// NestoAPI#542: interruptor de la nota de entrega automática con lo pendiente de un albarán
            /// facturado entero (líneas con Recoger). Bajo «(defecto)»: sin fila o "0" = apagado; "Sombra" =
            /// solo deja en ELMAH la nota que habría creado; "1" = la crea. Nace apagado: también actúa
            /// sobre los Recoger que ponen a mano desde el Nesto viejo, y hay que avisar a almacén antes
            /// de encenderlo para que no hagan la suya a mano (duplicado).
            /// </summary>
            public const string NOTA_ENTREGA_AUTOMATICA = "NotaEntregaAutomatica";

            /// <summary>
            /// NestoAPI#544 (a): con "1", al crear o modificar un cliente cuya forma de pago sea
            /// transferencia a plazo (TRN y plazos distintos de PRE, CONTADO y CR) se exige una persona
            /// de contacto activa con correo y cargo Cobros o Factura por correo (400 si no). Sin fila
            /// o con otro valor: no se exige (los clientes que aún no mandan persona de contacto en el
            /// alta seguirían funcionando).
            /// </summary>
            public const string EXIGIR_CORREO_COBROS_TRANSFERENCIA = "ExigirCorreoCobrosTransferencia";

            /// <summary>
            /// NestoAPI#534: días que tienen que haber pasado desde el vencimiento para avisar (entero
            /// &gt; 0). Sin fila o con un valor no válido, 5 (criterio de Carlos y Laura, 24/09/26).
            /// </summary>
            public const string AVISO_FACTURAS_VENCIDAS_DIAS = "AvisoFacturasVencidasDias";

            /// <summary>
            /// NestoAPI#549: días sin avisar a un cliente después de un pago suyo (entero; 0 = sin
            /// espera). Sin fila o con un valor no válido, 7 (Carlos, 29/09/26 y 06/10/26).
            /// </summary>
            public const string AVISO_FACTURAS_VENCIDAS_DIAS_TRAS_PAGO = "AvisoFacturasVencidasDiasTrasPago";

            /// <summary>
            /// NestoAPI#550: días laborables que la remesa retiene un recibo después de recibir el
            /// retorno de su envío, por si hay rectificativa. Sin fila o no válido: 3.
            /// </summary>
            public const string REMESA_RETORNO_DIAS_LABORABLES = "RemesaRetornoDiasLaborables";

            /// <summary>
            /// NestoAPI#550: tope de la retención por retorno, en días desde el vencimiento (sale
            /// aunque el retorno no haya llegado). Sin fila o no válido: 15.
            /// </summary>
            public const string REMESA_RETORNO_DIAS_TOPE = "RemesaRetornoDiasTope";

            /// <summary>
            /// NestoAPI#532: interruptor del recordatorio de reposición (job semanal de Hangfire, jueves
            /// 09:00). Bajo «(defecto)». Sin fila, "0" o cualquier valor que no se reconozca: APAGADO.
            /// "Sombra": calcula a quién se le recordaría reponer qué y lo manda SOLO a Informática, sin
            /// escribir a ningún cliente. "Activo": escribe a los clientes de los vendedores de
            /// <see cref="RECORDATORIO_REPOSICION_VENDEDORES"/>, lo registra y manda el resumen a Informática.
            /// </summary>
            public const string RECORDATORIO_REPOSICION = "RecordatorioReposicion";

            /// <summary>
            /// NestoAPI#532: vendedores (CSV) a cuyos clientes se les escribe en modo Activo. «(NULL)» = cliente
            /// sin vendedor. Sin fila o vacío: NINGUNO (para que no se escape a todos).
            /// </summary>
            public const string RECORDATORIO_REPOSICION_VENDEDORES = "RecordatorioReposicionVendedores";

            /// <summary>
            /// NestoAPI#532 (Carlos 29/10/26): vendedores de PELUQUERÍA (CSV, VendedoresClienteGrupoProducto con grupo PEL
            /// del contacto principal) cuyos clientes NO reciben el CORREO del recordatorio de reposición (la push de #662
            /// no se toca: sigue llegando a todo el que tiene la app), aunque su vendedor de estética esté en <see cref="RECORDATORIO_REPOSICION_VENDEDORES"/>. Sin fila (o si
            /// falla la lectura): «IF». Con la fila vacía: no se excluye a nadie.
            /// </summary>
            public const string RECORDATORIO_REPOSICION_EXCLUIR_VENDEDORES_PELUQUERIA = "RecordatorioReposicionExcluirVendedoresPeluqueria";

            /// <summary>
            /// NestoAPI#532: lista blanca de grupos/subgrupos consumibles del recordatorio de reposición
            /// (formato en ConsumiblesReposicion: "COS, -COS/MMP, PEL/TIN"...). Sin fila, la de por defecto.
            /// </summary>
            public const string RECORDATORIO_REPOSICION_CONSUMIBLES = "RecordatorioReposicionConsumibles";

            /// <summary>
            /// NestoAPI#662: interruptor PROPIO del canal push del recordatorio de reposición (job diario de Hangfire,
            /// lunes a jueves a las 9:30), independiente de <see cref="RECORDATORIO_REPOSICION"/> (el correo semanal).
            /// Bajo «(defecto)». Sin fila o cualquier valor no reconocido: APAGADO. "Sombra": manda a
            /// Correos.INFORMATICA a quién le habría llegado la push hoy y con qué texto, sin enviar nada a clientes.
            /// "Activo": envía la push a los clientes de NestoTiendas.
            /// </summary>
            public const string RECORDATORIO_REPOSICION_PUSH = "RecordatorioReposicionPush";

            /// <summary>
            /// NestoAPI#662: hora (HH:mm) a partir de la cual ya no se manda la push de reposición ese día, porque lo
            /// que se pida ya no sale hoy y «lo tienes mañana» no sería verdad. Sin fila o ilegible: 11:00.
            /// </summary>
            public const string RECORDATORIO_REPOSICION_HORA_LIMITE = "RecordatorioReposicionHoraLimite";

            /// <summary>
            /// NestoAPI#736: tope de días desde la última compra del recordatorio de reposición (correo y push): lo que pase de
            /// ahí se queda fuera aunque toque por ritmo. Sin fila o ilegible: 240. «0» o vacío: sin tope.
            /// </summary>
            public const string RECORDATORIO_REPOSICION_TOPE_DIAS = "RecordatorioReposicionTopeDias";

            /// <summary>
            /// NestoAPI#736: puerta del correo del recordatorio de reposición con el modelo 1 de propensión (#671). «Apagado»:
            /// no se puntúa. «Sombra» (sin fila o cualquier otro valor): se puntúa y se registra la P1 y si habría quedado
            /// fuera, sin quitar nada. «Activo»: se quitan los de P1 menor que <see cref="RECORDATORIO_REPOSICION_UMBRAL_MODELO"/>.
            /// </summary>
            public const string RECORDATORIO_REPOSICION_PUERTA_MODELO = "RecordatorioReposicionPuertaModelo";

            /// <summary>NestoAPI#736: umbral de P1 de la puerta del modelo («0,15» o «0.15»). Sin fila o ilegible: 0,15.</summary>
            public const string RECORDATORIO_REPOSICION_UMBRAL_MODELO = "RecordatorioReposicionUmbralModelo";

            /// <summary>
            /// Carlos 10/12/26: % de clientes del grupo de control del correo del recordatorio de reposición (0 a 50). Sin fila,
            /// vacío, ilegible o fuera de rango: 10 (CalculadoraReposicion.PORCENTAJE_GRUPO_CONTROL). Subirlo no saca del control
            /// a nadie (el reparto es por hash del cliente), pero pasa al control a clientes que hasta ahora recibían el correo.
            /// </summary>
            public const string RECORDATORIO_REPOSICION_PORCENTAJE_CONTROL = "RecordatorioReposicionPorcentajeControl";

            /// <summary>
            /// NestoAPI#670: interruptor del job nocturno de las sugerencias de productos (pares «comprados juntos» y
            /// perfiles). Bajo «(defecto)». "Activo": calcula; sin fila o cualquier otro valor: no hace nada. El script
            /// Issue670_SugerenciasProductos.sql lo crea Activo.
            /// </summary>
            public const string SUGERENCIAS_PRODUCTOS_JOB = "SugerenciasProductosJob";

            /// <summary>
            /// NestoAPI#547 (corte b): interruptor de la sombra semanal de precios medios (job de Hangfire, domingo
            /// 06:30). Bajo «(defecto)». Sin fila, "0" o cualquier valor que no se reconozca: APAGADO. "1" o "Activo":
            /// calcula en C# y compara con lo que dejó el SP, registrando en PreciosMediosSombra. Nunca escribe
            /// en Productos, LinPedidoCmp ni LinPedidoVta.
            /// </summary>
            public const string PRECIOS_MEDIOS_SOMBRA = "PreciosMediosSombra";

            /// <summary>
            /// NestoAPI#563: interruptor de la sombra del modo de servicio por CAUSAS, bajo «(defecto)». Sin fila, "0" o
            /// cualquier valor que no se reconozca: APAGADO. "1" (o "Todo"): registra en ModoServicioSombra cada
            /// sugerencia comparada; "Diferencias": solo las que no coinciden. Se relee cada minuto. Nunca cambia lo
            /// que ve el usuario.
            /// </summary>
            public const string MODO_SERVICIO_SOMBRA = "ModoServicioSombra";

            /// <summary>
            /// NestoAPI#663: interruptor del pago con Aplázame en la app, bajo «(defecto)». "Apagado" (y sin fila o cualquier
            /// valor no reconocido): no se ofrece. "Sandbox": solo a los clientes de <see cref="APLAZAME_APP_CLIENTES_PRUEBA"/>,
            /// contra el entorno de pruebas de Aplázame (no mueve dinero, pero el pedido SÍ se crea en Nesto). "Activo": a todos.
            /// </summary>
            public const string APLAZAME_APP = "AplazameApp";

            /// <summary>NestoAPI#663: clientes (separados por comas) que ven Aplázame mientras el interruptor está en Sandbox.</summary>
            public const string APLAZAME_APP_CLIENTES_PRUEBA = "AplazameAppClientesPrueba";

            /// <summary>NestoAPI#663: importe mínimo con IVA («150» o «150,00») para ofrecer Aplázame. Sin fila: sin mínimo.</summary>
            public const string APLAZAME_IMPORTE_MINIMO = "AplazameImporteMinimo";

            /// <summary>NestoAPI#663: importe máximo con IVA para ofrecer Aplázame. Sin fila: sin máximo.</summary>
            public const string APLAZAME_IMPORTE_MAXIMO = "AplazameImporteMaximo";

            /// <summary>
            /// NestoAPI#547 (corte c): marca (yyyy-MM-ddTHH:mm:ss, hora del servidor de BD) de la última pasada nocturna
            /// completa del incremental de precios medios, bajo «(defecto)» de la empresa 1. La escribe el propio job; la
            /// siguiente pasada recalcula lo modificado desde entonces. Para forzar que repase más atrás, poner una fecha
            /// anterior; sin fila, se parte del inicio de la última pasada del SP de los domingos.
            /// </summary>
            public const string PRECIOS_MEDIOS_ULTIMA_PASADA_INCREMENTAL = "PreciosMediosUltimaPasadaIncremental";

            /// <summary>
            /// NestoAPI#547 (corte c): último <c>[Nº Orden]</c> de ExtractoProducto revisado por la pasada nocturna
            /// completa del incremental (riesgo 2: movimientos con fecha pasada), bajo «(defecto)» de la empresa 1. La
            /// siguiente pasada solo mira los apuntes con Nº Orden mayor (búsqueda por la clave primaria, sin recorrer la
            /// tabla). Sin fila, la primera pasada empieza a seguir desde el máximo actual (lo anterior lo cubre el SP).
            /// </summary>
            public const string PRECIOS_MEDIOS_ULTIMO_NUM_ORDEN_EXTRACTO = "PreciosMediosUltimoNumOrdenExtracto";

            /// <summary>Usuario bajo el que viven los parametros que no son de nadie en concreto.</summary>
            public const string USUARIO_POR_DEFECTO = "(defecto)";

            /// <summary>
            /// NestoAPI#361: destinatarios del aviso del picking automatico de las 11h, separados
            /// por ; o por coma. Si esta vacio se usa Correos.ALMACEN. Se puede cambiar sin
            /// desplegar.
            /// </summary>
            public const string CORREO_AVISO_PICKING_AUTOMATICO = "CorreoAvisoPickingAutomatico";

            /// <summary>
            /// Sugerencia 1696 (16/12/26): interruptor del aviso al coger picking de lo que quedaba pendiente de un pedido ya servido
            /// en parte (GestorAvisosPicking). En «(defecto)» de la empresa 1; sin fila o vacío = encendido; «0», «false», «no», «off»
            /// o «apagado» lo apagan.
            /// </summary>
            public const string AVISO_PICKING_LO_PENDIENTE = "Picking.AvisoLoPendiente";

            /// <summary>
            /// Permite crear o modificar un pedido que no pasa la validación (precios, ofertas,
            /// descuentos): es el "¿desea crearlo de todos modos?" de Nesto y NestoApp.
            /// </summary>
            public const string PERMITIR_CREAR_PEDIDO_CON_ERRORES = "PermitirCrearPedidoConErroresValidacion";

            /// <summary>
            /// NestoAPI#501: permiso APARTE para saltarse la denegación de familias incompatibles
            /// (vender Kinetics a quien compró Faby o Greenik). No vale el general de arriba: ese lo
            /// tiene gente que puede forzar precios pero que NO debe vender familias restringidas.
            /// </summary>
            public const string PERMITIR_VENDER_FAMILIAS_RESTRINGIDAS = "PermitirVenderFamiliasRestringidas";

            /// <summary>
            /// Carlos 01/12/26: facturar lo que ya está en albarán de un pedido que no está completo (modo «Al completar el pedido» o
            /// plazos distintos de la ficha): POST api/Facturas/FacturarLoServido. Solo la fila del propio usuario («1»); la de
            /// «(defecto)» (0) no da permiso. Lo tienen Alfredo y Santiago (Scripts/FacturarLoServido_Permiso.sql).
            /// </summary>
            public const string PERMITIR_FACTURAR_LO_SERVIDO = "PermitirFacturarLoServido";
            /// <summary>
            /// Carlos 02/12/26: ver la cuenta de explotación por sedes sin ser de Dirección ni de Informática («los mismos permisos que el
            /// balance»: Alfredo). Solo la fila del propio usuario («1»). Scripts/Informes_VerContabilidad_Permiso.sql.
            /// </summary>
            public const string INFORMES_VER_CONTABILIDAD = "Informes.VerContabilidad";
            /// <summary>
            /// Nesto#669 (Carlos 29/12/26): usar la ventana «Diario» (asientos manuales). Solo la fila del propio usuario («1»): de momento,
            /// ni Dirección ni Informática la tienen por el grupo. Scripts/Nesto669_DiarioContable_Permiso.sql.
            /// </summary>
            public const string CONTABILIDAD_USAR_DIARIO = "Contabilidad.UsarDiario";
            /// <summary>
            /// Nesto#660 (29/12/26): ver la ventana «Factura de proveedor». Solo la fila del propio usuario («1»). No cambia los permisos de los
            /// endpoints de compras. Scripts/Nesto660_FacturaProveedor_Permiso.sql.
            /// </summary>
            public const string COMPRAS_USAR_FACTURA_PROVEEDOR = "Compras.UsarFacturaProveedor";
        }
        public static class PlazosPago
        {
            public const string CONTADO = "CONTADO";
            public const string CONTADO_RIGUROSO = "CR";
            public const string PREPAGO = "PRE";

            /// <summary>
            /// NestoAPI#396 (Carlos 21/08/26): importe mínimo que debe quedar en CADA efecto.
            /// Vive aquí y no en cada sitio porque la misma regla de negocio se aplicaba en dos
            /// lados con números distintos: el selector de plazos (PlazosPagoController) usaba
            /// 100 € y el aviso del correo de nuevo pedido 150 €, así que el correo marcaba como
            /// sospechosos plazos que el propio selector le había ofrecido al vendedor. El valor
            /// bueno es 150; el 100 se quedó sin actualizar.
            /// </summary>
            public const decimal IMPORTE_MINIMO_EFECTO = 150M;

            /// <summary>
            /// NestoAPI#396: financiación media (días ponderados, columna Financiacion de
            /// PlazosPago) hasta la que NO se exige el mínimo por efecto. 30 días se los damos a
            /// todo el mundo, así que por debajo de eso no hay nada que revisar.
            /// </summary>
            public const decimal FINANCIACION_ESTANDAR_DIAS = 30M;
        }

        public static class Portes
        {
            /// <summary>
            /// NestoAPI#488: los portes provinciales suben de 3,50 € a 5 € el 01/10/2026. Interruptor por
            /// fecha para publicar cualquier día de septiembre sin tener que desplegar el día 1. La fecha
            /// que manda es la DEL PEDIDO (Carlos, 17/09/26): un pedido de septiembre que sale en octubre
            /// paga 3,50 €, que es lo que aceptó el cliente. El mínimo para portes pagados no cambia.
            /// </summary>
            public static readonly DateTime FECHA_CORTE_PROVINCIAL_5 = new DateTime(2026, 10, 1);
            public const decimal PROVINCIAL_HASTA_SEPTIEMBRE_2026 = 3.5M;
            public const decimal PROVINCIAL_DESDE_OCTUBRE_2026 = 5M;

            /// <summary>Importe de los portes provinciales para un pedido de la fecha dada.</summary>
            public static decimal Provincial(DateTime fechaPedido)
                => fechaPedido < FECHA_CORTE_PROVINCIAL_5 ? PROVINCIAL_HASTA_SEPTIEMBRE_2026 : PROVINCIAL_DESDE_OCTUBRE_2026;

            public const decimal PENINSULAR = 7M;
            public const decimal BALEARES = 20M;
            public const decimal CANARIAS = 100M;
            public const decimal INCREMENTO_REEMBOLSO = 3M;

            // NestoAPI#174: texto de la línea de comisión por contra reembolso. Es el
            // identificador real de la línea: la cuenta contable (CUENTA_PORTES_VENTA_GENERAL)
            // coincide con la de portes, así que el texto es lo que distingue una de otra
            // al detectar líneas existentes (búsqueda case-insensitive de "reembolso").
            public const string TEXTO_COMISION_REEMBOLSO = "Comisión contra reembolso";

            // NestoAPI#187: aviso que se devuelve al cliente en ValidarServirJunto cuando
            // el pedido aplica comisión contra reembolso y se está desmarcando servirJunto.
            // Informa de que, tras NestoAPI#174, cada envío llevará su propia comisión.
            public const string AVISO_COMISION_REEMBOLSO_SPLIT =
                "Si desmarcas Servir Junto, se aplicará una comisión de contra reembolso por cada envío que se haga al cliente. ¿Quieres continuar?";
        }

        public static class Productos
        {
            /// <summary>
            /// Valores que en Nesto viejo se han usado como «sin código de barras» (38 productos activos
            /// el 22/09/26: 32 con "1" y 6 con "0"). Hacia fuera (tienda, Odoo) viajan como vacío:
            /// un EAN de un dígito rompe la unicidad del código en Odoo (odoo-custom-addons#21).
            /// </summary>
            public static readonly string[] CODIGOS_BARRAS_VACIOS = { "0", "1" };

            /// <summary>Código de barras limpio para publicar: recortado, y null si está vacío o es un relleno.</summary>
            public static string NormalizarCodigoBarras(string codigoBarras)
            {
                string limpio = codigoBarras?.Trim();
                if (string.IsNullOrEmpty(limpio) || System.Array.IndexOf(CODIGOS_BARRAS_VACIOS, limpio) >= 0)
                {
                    return null;
                }
                return limpio;
            }

            public const string ALMACEN_POR_DEFECTO = "ALG";
            public const string ALMACEN_TIENDA = "REI";
            public const short ESTADO_A_EXTINGUIR = 4;
            public const short ESTADO_NO_SOBRE_PEDIDO = 0;
            /// <summary>NestoAPI#563: estado «SOBRE PEDIDO» de EstadosProducto (SobrePedido = 1): se pide al proveedor cuando se vende.</summary>
            public const short ESTADO_SOBRE_PEDIDO = 1;
            public const string FAMILIA_BONIFICACION = "Bonificac";
            public const string GRUPO_ACCESORIOS = "ACC";
            public const string GRUPO_APARATOS = "APA";
            public const string GRUPO_COSMETICA = "COS";
            public const string GRUPO_CURSOS = "CUR";
            public const string GRUPO_MATERIAS_PRIMAS = "MTP";
            public const string GRUPO_PELUQUERIA = "PEL";
            public const string SUBGRUPO_MUESTRAS = "MMP";
            public const int DEPOSITO_DIAS_ESTADISTICA = 60;
            public const decimal PORCENTAJE_MAXIMO_REGALOS = 0.10m; // 10%

            /// <summary>
            /// Sentinel de <c>PrestashopProductos.PVP_IVA_Incluido</c>: este producto se vende al
            /// público al MISMO precio que al profesional (público = PVP + IVA, sin el descuento
            /// del 30 %). Los tres valores posibles del campo son:
            ///
            ///   · positivo → ese es el precio público con IVA (el profesional y el público difieren)
            ///   · NULL     → el caso mayoritario: el público lleva el descuento por defecto del 30 %,
            ///                y lo calcula el módulo de PrestaShop (la regla del 30 % vive SOLO allí)
            ///   · -1       → público = profesional
            ///
            /// Es negativo a propósito: un precio negativo es imposible por naturaleza, así que
            /// cualquier consumidor que valide "es un precio" (&gt; 0) lo descarta solo, sin
            /// necesidad de conocer esta convención. Un sentinel positivo grande (int.MaxValue)
            /// pasaría esas validaciones y viajaría como un precio de verdad.
            ///
            /// Misma convención que <see cref="Agencias.REEMBOLSO_NO_COBRAR"/>.
            /// </summary>
            public const decimal PVP_IVA_MISMO_QUE_PROFESIONAL = -1M;

            /// <summary>
            /// El precio profesional (PVP) es el público MENOS el 30 %, así que el público sale de
            /// dividir por esto. Ojo: no es lo mismo que multiplicar por 1,30 — un descuento del
            /// 30 % sobre el público equivale a un margen del 42,86 % sobre el profesional.
            ///
            /// ⚠️ Este mismo factor está configurado en el módulo NestoSync de PrestaShop, que es
            /// el dueño del cálculo. Aquí solo se usa cuando PrestaShop NO da precio (producto que
            /// no está en la tienda, o tienda que no responde). Si allí se cambia el descuento por
            /// defecto, hay que cambiarlo también aquí o los dos precios divergirán.
            /// </summary>
            public const decimal FACTOR_PRECIO_PROFESIONAL = 0.7M;

            /// <summary>
            /// Grupos de producto que generan Ganavisiones (puntos para bonificaciones).
            /// Issue #94: Sistema Ganavisiones.
            /// NestoAPI#466 (Carlos, 09/09/26): la PELUQUERÍA (PEL) queda FUERA. 1.000 € de
            /// peluquería no dan derecho a ningún regalo. Esta es la lista que manda: la del
            /// validador del pedido y la que devuelve GET api/Ganavisiones/GruposBonificables.
            /// Nesto, NestoApp y TiendasNuevaVision la tienen copiada para pintar los regalos
            /// antes de guardar; si divergen, el servidor rechaza el regalo al guardar.
            /// </summary>
            public static readonly string[] GRUPOS_BONIFICABLES_CON_GANAVISIONES = { GRUPO_COSMETICA, GRUPO_ACCESORIOS };

            /// <summary>
            /// Valor en EUR de cada Ganavisión para bonificaciones.
            /// Issue #94: Sistema Ganavisiones
            /// </summary>
            public const decimal VALOR_GANAVISION_EN_EUROS = 10m;
        }

        public static class Proveedores
        {
            public static class PersonasContacto
            {
                public const int INFORMACION_PRODUCTO_DEPOSITO = 27;
                public const int RECEPCION_PEDIDOS = 3;
            }
        }
        public class Sedes
        {
            public static List<string> ListaSedes = new List<string>
            {
                "ALG",
                "REI",
                "ALC"
            };
        }
        public static class TiposExtractoCliente
        {
            public const string SIN_ESPECIFICAR = "0";
            public const string FACTURA = "1";
            public const string CARTERA = "2";
            public const string PAGO = "3";
            public const string IMPAGADO = "4";
        }

        public static class TiposLineaCompra
        {
            public const string TEXTO = "0";
            public const string PRODUCTO = "1";
            public const string CUENTA_CONTABLE = "2";
            public const string INMOVILIZADO = "3";
        }

        public static class TiposLineaVenta
        {
            public const int TEXTO = 0;
            public const int PRODUCTO = 1;
            public const int CUENTA_CONTABLE = 2;
            public const int INMOVILIZADO = 3;
        }

        public static class Ubicaciones
        {
            //public const int ESTADO_A_INSERTAR = -100;
            public const int ESTADO_A_MODIFICAR_CANTIDAD = -101;
            public const int ESTADO_REGISTRO_MONTAR_KITS = -102;
            public const int UBICADO = 0;
            public const int PENDIENTE_UBICAR = 2;
            public const int RESERVADO_PICKING = 3;
            public const int RESERVADO_REPOSICION = 3;
            public const int ENTREGADO_NOTA_ENTREGA = -3;
        }

        public static class Picking
        {
            // NestoAPI#577: la hora de corte (antes HORA_MAXIMA_AMPLIAR_PEDIDOS = 11) vive en Picking.HoraCortePicking.

            /// <summary>
            /// NestoAPI#361: "no habia nada que sacar" es un resultado NORMAL del picking, no un
            /// fallo. Se identifica por este codigo para poder tratarlo distinto del resto
            /// (correo tranquilizador en vez de alarma en el picking automatico).
            /// </summary>
            public const string ERROR_SIN_STOCK = "PICKING_SIN_STOCK";
            /// <summary>
            /// Todos los pedidos se han quedado fuera porque el cliente cierra el día de la entrega (NestoAPI#362).
            /// Nesto lo reconoce en el picking de UN pedido para preguntar «¿Aún así quieres asignarle picking?».
            /// </summary>
            public const string ERROR_CLIENTE_CERRADO = "PICKING_CLIENTE_CERRADO";
        }

        public static class ClientesEspeciales
        {
            public const string EL_EDEN = "15191";
            public const string TIENDA_ONLINE = "31517";
            public const string AMAZON = "32624";
            public const string PUBLICO_FINAL = "10458";
            /// <summary>Ficticio interno de agrupación de materiales de cursos (NIF '6').
            /// Decisión Carlos 17/08/26: deja de usarse para facturar (los materiales salen
            /// por diario); mientras existan facturas suyas, se declaran como simplificadas.</summary>
            public const string MATERIALES_CURSOS = "31794";
            /// <summary>Ficticio de venta en tienda "PEDIDO TIENDA" (NIF '00', pedidos desde 2002).
            /// NestoAPI#483: el circuito de NIF lo daba por NO IDENTIFICADO en cada pedido.</summary>
            public const string PEDIDO_TIENDA = "9500";

            // Clientes ficticios de venta a consumidor final: sus facturas son SIMPLIFICADAS
            // (F2 sin destinatario, art. 6.1.d RD 1619/2012). Criterio único compartido por
            // Verifactu (#325), la validación de NIF (#327/#391) y la subida de facturas a
            // Amazon (#366), que las excluye.
            private static readonly HashSet<string> _clientesFacturaSimplificada =
                new HashSet<string> { AMAZON, TIENDA_ONLINE, PUBLICO_FINAL, MATERIALES_CURSOS, PEDIDO_TIENDA };

            public static bool EsClienteFacturaSimplificada(string cliente)
                => !string.IsNullOrWhiteSpace(cliente) && _clientesFacturaSimplificada.Contains(cliente.Trim());

            // NestoAPI#391: el listado de NIF incorrectos los excluye por SQL, así que necesita
            // la lista completa (el resto del código usa el predicado de arriba).
            public static System.Collections.Generic.IReadOnlyCollection<string> ClientesFacturaSimplificada
                => _clientesFacturaSimplificada;
        }

        public static class Vendedores
        {
            public const int ESTADO_VENDEDOR_PRESENCIAL = 0;
            public const int ESTADO_VENDEDOR_MINI = 2;
            public const int ESTADO_VENDEDOR_TELEFONICO = 9;
            public const int ESTADO_VENDEDOR_PELUQUERIA = 4;
            public const int ESTADO_VENDEDOR_PARA_ANULAR = 99;
            public const string VENDEDOR_GENERAL = "NV";
            /// <summary>
            /// Carlos 02/12/26 (lead 42197): toda ficha NUEVA que da de alta el importador de leads de Meta (fichero y Graph) nace con
            /// este vendedor de estética, Alberto Sancho (jefe de ventas), tenga o no código postal. Así el vendedor de la zona no
            /// recibe el correo «Cambio de Vendedor» ni tiene que hacer nada. Los leads que ya eran clientes conservan el suyo.
            /// </summary>
            public const string VENDEDOR_LEADS = "ASH";
        }

        public static class SeguimientosCliente
        {
            public static class Tipos
            {
                public const string TIPO_VISITA_PRESENCIAL = "V";
                public const string TIPO_VISITA_TELEFONICA = "T";
                /// <summary>Los rapports que escribe el WhatsApp de Nesto.</summary>
                public const string TIPO_WHATSAPP = "W";
            }
        }

        public static class Contabilidad
        {
            public static class Diarios
            {
                public const string DIARIO_CIERRE = "_ASIENTCIE";
                // Nesto#340 (A4.1): diario donde caen los cobros de reembolso de las agencias.
                public const string DIARIO_REEMBOLSOS = "_Reembolso";
                // Nesto#415 (A4.3): diario del pago que la agencia hace de los reembolsos cobrados.
                public const string DIARIO_PAGO_REEMBOLSOS = "_PagoReemb";
                // NestoAPI#802: traspasos de caja (Nesto: Constantes.DiariosContables.DIARIO_TRASPASOS_CAJA).
                public const string DIARIO_TRASPASOS_CAJA = "_TraspCaja";
            }

            public static class TiposCuenta
            {
                public const string CUENTA_CONTABLE = "1";
                public const string CLIENTE = "2";
                public const string PROVEEDOR = "3";
            }
        }

        public static class ExtractoRuta
        {
            public const string TIPO_RUTA_PEDIDO = "P";
        }

        public static class Redsys
        {
            public const string MERCHANT_CODE = "329515704";
            public const string TERMINAL_P2F = "2";
            public const string TERMINAL_TPV_VIRTUAL = "1";
        }
    }
}