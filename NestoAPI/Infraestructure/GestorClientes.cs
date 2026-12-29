using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Infraestructure.Sincronizacion;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using NestoAPI.Models.Clientes;
using ModeloContactoEntrada = ModeloLlamadaPedido.Features.ModeloContactoEntrada;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Data.Entity.Validation;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure
{
    public class GestorClientes : IGestorClientes
    {
        /// <summary>PersonasContactoCliente.Saludo es char(15).</summary>
        internal const int LONGITUD_SALUDO = 15;

        /// <summary>
        /// 09/11/26 (leads de Meta): el saludo de una persona de contacto nueva es su nombre con mayúscula inicial si cabe en 15 letras;
        /// si no, solo el nombre de pila (recortado a 15). Antes iba el nombre entero y, con más de 15 letras, fallaba toda el alta.
        /// </summary>
        internal static string SaludoDesdeNombre(string nombre)
        {
            if (string.IsNullOrWhiteSpace(nombre))
            {
                return null;
            }
            string[] palabras = nombre.Trim().ToLower().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string entero = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(string.Join(" ", palabras));
            if (entero.Length <= LONGITUD_SALUDO)
            {
                return entero;
            }
            string pila = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(palabras[0]);
            return pila.Length <= LONGITUD_SALUDO ? pila : pila.Substring(0, LONGITUD_SALUDO);
        }

        private readonly IServicioGestorClientes servicio;
        private readonly IServicioAgencias servicioAgencias;
        private readonly SincronizacionEventWrapper _sincronizacionEventWrapper;

        /// <summary>NestoAPI#499: lector del parámetro ExigirDireccionVerificadaAlta (sustituible en tests).</summary>
        internal ILectorParametrosUsuario LectorParametros { get; set; } = new LectorParametrosUsuario();

        /// <summary>NestoAPI#874: Google para comprobar el número propio (sustituible en tests).</summary>
        internal Direcciones.IServicioDireccionesGoogle DireccionesGoogle { get; set; } = new Direcciones.ServicioDireccionesGoogle();

        private Direcciones.IResolvedorCodigoPostal resolvedorCodigoPostal;
        /// <summary>
        /// Incidencia 1540: contrasta con CartoCiudad el CP de Google que no está en la tabla antes de crearlo (sustituible en
        /// tests). Por defecto, el de producción sobre el mismo servicio (la tabla CodigosPostales).
        /// </summary>
        internal Direcciones.IResolvedorCodigoPostal ResolvedorCodigoPostal
        {
            get => resolvedorCodigoPostal ?? (resolvedorCodigoPostal = new Direcciones.ResolvedorCodigoPostal(servicio));
            set => resolvedorCodigoPostal = value;
        }

        /// <summary>NestoAPI#541: por donde sale el aviso a almacén (sustituible en tests).</summary>
        internal IServicioCorreoElectronico ServicioCorreo { get; set; } = new ServicioCorreoElectronico();
        /// <summary>NestoAPI#541: el aviso que deja preparado PrepararClienteModificar y manda ModificarCliente tras guardar.</summary>
        internal System.Net.Mail.MailMessage avisoAlmacenPendiente;
        /// <summary>NestoAPI#716: el motivo del cambio de estado que deja PrepararClienteModificar y anota ModificarCliente tras guardar.</summary>
        internal string motivoCambioEstadoPendiente;
        /// <summary>16/12/26 (retención por NIF): cambian el NIF o el país en PrepararClienteModificar; ModificarCliente libera tras guardar.</summary>
        internal bool liberarRetencionNifPendiente;

        public GestorClientes(IServicioGestorClientes servicio, IServicioAgencias servicioAgencias, SincronizacionEventWrapper sincronizacionEventWrapper)
        {
            this.servicio = servicio;
            this.servicioAgencias = servicioAgencias;
            _sincronizacionEventWrapper = sincronizacionEventWrapper;
        }

        public async Task<RespuestaDatosGeneralesClientes> ComprobarDatosGenerales(string direccion, string codigoPostal, string telefono, bool direccionVerificada = false, string pais = null, string poblacion = null, string provincia = null, string numero = null)
        {
            if (string.IsNullOrWhiteSpace(direccion))
            {
                throw new ArgumentException("La dirección no puede estar en blanco");
            }

            // NestoAPI#874: Google dio la calle sin número y el usuario lo ha tecleado aparte. Se comprueba con Google (calle +
            // número + CP) y la dirección vuelve ya con el número; «S/N» no se pregunta. Si Google no lo encuentra, no se
            // bloquea: la respuesta lo dice (NumeroSinConfirmarPorGoogle + AvisoNumero) para que el cliente pregunte.
            string avisoNumero = null;
            if (direccionVerificada && !string.IsNullOrWhiteSpace(numero))
            {
                (direccion, avisoNumero) = await CalleConNumeroComprobado(direccion, numero, codigoPostal, pais).ConfigureAwait(false);
            }

            //¿Qué ocurre si el Código postal no existe?

            if (string.IsNullOrWhiteSpace(codigoPostal))
            {
                throw new ArgumentException("El código postal no puede estar en blanco");
            }

            // NestoAPI#596: el usuario teclea el CP como quiere («4480 670», «8850»); se busca y se
            // devuelve el canónico, que es el que acabará grabado en la ficha.
            codigoPostal = await CodigoPostalParaGuardar(Constantes.Empresas.EMPRESA_POR_DEFECTO, codigoPostal, pais).ConfigureAwait(false);

            RespuestaDatosGeneralesClientes respuesta;
            if (EsPaisExtranjero(pais))
            {
                // Nesto#436: dirección en el extranjero. Su CP no está en nuestra tabla (lanzaría
                // "No existe el código postal...") y el geocoding restringido a España colaba
                // ", España" o tiraba "El código postal X es incorrecto". Sin ruta de reparto
                // propia (la 00 "Fuera de Madrid", la que llevan los clientes extranjeros) y la
                // dirección solo se normaliza; población/provincia las pone el cliente con lo que
                // dio el combo de Google.
                respuesta = new RespuestaDatosGeneralesClientes
                {
                    CodigoPostal = codigoPostal.Trim(),
                    Ruta = Constantes.Clientes.RUTA_CLIENTES_EXTRANJEROS,
                    DireccionFormateada = NormalizarDireccionExtranjera(direccion)
                };
            }
            else
            {
                // NestoAPI#821 (Carlos 05/11/26): con la dirección de Google, un CP español que aún no está
                // en la tabla no es un error: se dará de alta al guardar el cliente (AsegurarCodigoPostal).
                // Aquí solo se comprueba (no se escribe) y se devuelve lo que tendrá la fila nueva.
                string codigoPostalGoogle = null;
                bool cpNuevo = direccionVerificada && await servicio.BuscarCodigoPostal(Constantes.Empresas.EMPRESA_POR_DEFECTO, codigoPostal).ConfigureAwait(false) == null;
                if (cpNuevo)
                {
                    // Incidencia 1540: antes de proponer un CP nuevo, se contrasta (Google dio el 28949, que no existe, por el 28049).
                    // Si se corrige, el bueno SÍ está en la tabla y sus datos (población, ruta, vendedor) salen de ella.
                    Direcciones.ResultadoCodigoPostalGoogle contraste = await ResolvedorCodigoPostal.Resolver(codigoPostal, pais, null, null, direccion, poblacion).ConfigureAwait(false);
                    if (contraste != null && contraste.Corregido)
                    {
                        codigoPostalGoogle = codigoPostal;
                        codigoPostal = contraste.CodigoPostal;
                        cpNuevo = false;
                    }
                }
                if (cpNuevo)
                {
                    respuesta = new RespuestaDatosGeneralesClientes
                    {
                        CodigoPostal = codigoPostal,
                        // Las de Google si el cliente las manda; si no, null (Nesto conserva las suyas).
                        Poblacion = string.IsNullOrWhiteSpace(poblacion) ? null : Truncar(poblacion.ToUpper().Trim(), 30),
                        Provincia = string.IsNullOrWhiteSpace(provincia) ? null : Truncar(provincia.ToUpper().Trim(), 30),
                        Ruta = await RutaParaCodigoPostalNuevo(Constantes.Empresas.EMPRESA_POR_DEFECTO, codigoPostal).ConfigureAwait(false),
                        VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL
                    };
                }
                else
                {
                    respuesta = await servicio.CogerDatosCodigoPostal(codigoPostal);
                }
                respuesta.CodigoPostalGoogle = codigoPostalGoogle; // incidencia 1540

                if (direccionVerificada)
                {
                    // NestoAPI#306: la dirección viene del combo de Places (dirección y CP ya son
                    // consistentes entre sí, los dio Google juntos) → NO hay que volver a preguntar a
                    // Google ni pasar por la cirugía de strings de LimpiarDireccion (la fuente de los
                    // falsos "El código postal X es incorrecto"). Solo se aplica la normalización de
                    // nuestra BD (mayúsculas + abreviaturas C/, Av., ...).
                    respuesta.DireccionFormateada = ComaAntesDelNumero(PonerAbreviaturas(direccion.ToUpper().Trim()));
                }
                else
                {
                    string direccionProcesar = ProcesarDireccion(direccion, respuesta);
                    RespuestaAgencia respuestaAgencia = await servicioAgencias.LeerDireccionGoogleMaps(direccionProcesar, codigoPostal);

                    respuesta.DireccionFormateada = LimpiarDireccion(direccion, respuestaAgencia.DireccionFormateada, codigoPostal);
                }
            }
            respuesta.NumeroSinConfirmarPorGoogle = avisoNumero != null; // NestoAPI#874
            respuesta.AvisoNumero = avisoNumero;
            respuesta.TelefonoFormateado = LimpiarTelefono(telefono);

            string[] listaTelefonos = respuesta.TelefonoFormateado.Split(Constantes.Clientes.SEPARADOR_TELEFONOS);
            respuesta.ClientesMismoTelefono = new List<ClienteTelefonoLookup>();

            foreach (var tel in listaTelefonos)
            {
                respuesta.ClientesMismoTelefono.AddRange(await servicio.ClientesMismoTelefono(tel));
            }

            respuesta.ClientesMismoTelefono = respuesta.ClientesMismoTelefono.Distinct().ToList();

            return respuesta;
        }

        /// <summary>
        /// NestoAPI#874: la calle de Google (sin número) con el número tecleado. Un número que no es de portal (texto, «Nº 99»,
        /// «99 local 6») es ArgumentException (400) siempre. Uno válido que Google no encuentra en ese CP no es un error (Carlos
        /// 17/11/26): devuelve la pregunta para el usuario en Aviso. «S/N» no se pregunta a Google. Si Google falla, 400 para que
        /// el usuario lo repita (en el alta, en cambio, un fallo de Google no la para).
        /// </summary>
        internal async Task<(string Direccion, string Aviso)> CalleConNumeroComprobado(string calle, string numero, string codigoPostal, string pais)
        {
            if (!Clientes.NumeroPropioDireccion.FormatoValido(numero))
            {
                throw new ArgumentException(Clientes.NumeroPropioDireccion.MOTIVO_FORMATO);
            }
            string n = Clientes.NumeroPropioDireccion.Normalizar(numero);
            string paisIso = string.IsNullOrWhiteSpace(pais) ? "ES" : pais.Trim().ToUpperInvariant();
            string conNumero = Direcciones.ServicioDireccionesGoogle.DireccionCalleNumero(calle, n, paisIso);
            if (n == Clientes.NumeroPropioDireccion.SIN_NUMERO)
            {
                return (conNumero, null);
            }
            Models.Direcciones.DireccionDetalleDTO google;
            try
            {
                google = await DireccionesGoogle.Geocodificar(conNumero, codigoPostal, paisIso).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new ArgumentException($"No se ha podido comprobar el número con Google ({ex.Message}). Vuelva a intentarlo en un momento.", ex);
            }
            return Clientes.NumeroPropioDireccion.Confirmado(google, n, codigoPostal)
                ? (conNumero, null)
                : (conNumero, Clientes.NumeroPropioDireccion.PreguntaNoEncontrado(
                    EsPaisExtranjero(paisIso) ? calle : PonerAbreviaturas(calle.ToUpper().Trim()), n, codigoPostal));
        }

        /// <summary>
        /// NestoAPI#874: el alta vuelve a comprobar el número propio (<see cref="ClienteCrear.Numero"/>): tiene que ser un número
        /// de portal (si no, 400 siempre), la dirección tiene que llevarlo y Google tiene que encontrarlo en ese CP. Si Google no
        /// lo encuentra, el alta solo sigue con <see cref="ClienteCrear.NumeroConfirmadoSinGoogle"/> (el usuario lo ha
        /// confirmado; queda rastro tras guardar); sin él, 400 con la pregunta para que el cliente la haga. Si Google no contesta,
        /// el alta sigue (queda en ELMAH): ya se comprobó en el paso del asistente.
        /// </summary>
        internal async Task<Clientes.ResultadoNumeroPropio> ComprobarNumeroPropio(ClienteCrear clienteCrear)
        {
            if (clienteCrear == null || !clienteCrear.DireccionVerificada || string.IsNullOrWhiteSpace(clienteCrear.Numero)
                || string.IsNullOrWhiteSpace(clienteCrear.Direccion))
            {
                return Clientes.ResultadoNumeroPropio.Sigue;
            }
            if (!Clientes.NumeroPropioDireccion.FormatoValido(clienteCrear.Numero))
            {
                return new Clientes.ResultadoNumeroPropio { Motivo = Clientes.NumeroPropioDireccion.MOTIVO_FORMATO };
            }
            if (!Clientes.NumeroPropioDireccion.DireccionLlevaElNumero(clienteCrear.Direccion, clienteCrear.Numero))
            {
                return new Clientes.ResultadoNumeroPropio { Motivo = Clientes.NumeroPropioDireccion.MotivoNumeroNoEstaEnLaDireccion(clienteCrear.Direccion, clienteCrear.Numero) };
            }
            if (Clientes.NumeroPropioDireccion.EsSinNumero(clienteCrear.Numero))
            {
                return Clientes.ResultadoNumeroPropio.Sigue;
            }
            Models.Direcciones.DireccionDetalleDTO google;
            try
            {
                google = await DireccionesGoogle.Geocodificar(clienteCrear.Direccion, clienteCrear.CodigoPostal,
                    string.IsNullOrWhiteSpace(clienteCrear.Pais) ? "ES" : clienteCrear.Pais).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Clientes #874] No se ha podido volver a comprobar con Google el número {clienteCrear.Numero} de «{clienteCrear.Direccion}» ({clienteCrear.CodigoPostal}); el alta sigue: {ex.Message}", ex));
                return Clientes.ResultadoNumeroPropio.Sigue;
            }
            if (Clientes.NumeroPropioDireccion.Confirmado(google, clienteCrear.Numero, clienteCrear.CodigoPostal))
            {
                return Clientes.ResultadoNumeroPropio.Sigue;
            }
            return clienteCrear.NumeroConfirmadoSinGoogle
                ? new Clientes.ResultadoNumeroPropio { ConfirmadoSinGoogle = true }
                : new Clientes.ResultadoNumeroPropio { Motivo = Clientes.NumeroPropioDireccion.PreguntaNoEncontrado(clienteCrear.Direccion, clienteCrear.Numero, clienteCrear.CodigoPostal) };
        }

        /// <summary>
        /// NestoAPI#826 (sugerencia 1058, Enrique): la dirección de fuera de España NO se pasa al formato
        /// español. En Francia (y en otros países) el número va DELANTE («12 Rue de la Paix»); la coma
        /// antes del número (<see cref="ComaAntesDelNumero"/>) y las abreviaturas de vías españolas
        /// (<see cref="PonerAbreviaturas"/>: C/, Av., Pl., Dr., Ctra.…) son solo para ES. Aquí solo se
        /// recorta y se pasa a mayúsculas, como el resto de direcciones de la BD.
        /// </summary>
        internal static string NormalizarDireccionExtranjera(string direccion)
            => direccion?.Trim().ToUpper();

        /// <summary>Nesto#436: ¿la dirección está fuera de España? (pais = ISO-2; vacío = España).</summary>
        /// <summary>
        /// Incidencia 1762 (23/12/26, caso 39292): la empresa con la que nace un código postal que se crea al MODIFICAR una ficha. Tiene
        /// que ser exactamente la de la ficha leída («1  », char(3) con su relleno): Entity Framework compara las claves carácter a
        /// carácter y, con «1», no relaciona la ficha con su código postal nuevo, no ordena las escrituras y la base rechaza la ficha.
        /// </summary>
        internal static string EmpresaParaCodigoPostalNuevo(Cliente fichaLeida) => fichaLeida?.Empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;

        internal static bool EsPaisExtranjero(string pais)
            => !string.IsNullOrWhiteSpace(pais) && !string.Equals(pais.Trim(), "ES", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// NestoAPI#821 (Carlos 05/11/26): el mensaje cuando un CP español no está en la tabla y no se
        /// puede dar de alta (la dirección no viene del buscador de Google). Desde el REVOKE del 05/11
        /// solo la API escribe en CódigosPostales, así que el usuario no tiene otra forma de crearlo.
        /// </summary>
        internal static string MensajeCodigoPostalNoExiste(string codigoPostal)
            => $"No existe el código postal {codigoPostal?.Trim()}. Elija la dirección en el buscador de Google para darlo de alta.";

        /// <summary>
        /// NestoAPI#376: envoltorio con el nombre antiguo; los CPs extranjeros se crean igual que siempre.
        /// </summary>
        internal Task<(CodigoPostal CodigoPostal, bool EsNuevo)> AsegurarCodigoPostalExtranjero(NVEntities db, string empresa, string codigoPostal, string poblacion, string provincia, string pais)
            => AsegurarCodigoPostal(db, empresa, codigoPostal, poblacion, provincia, pais, direccionVerificada: false);

        /// <summary>
        /// Devuelve la fila de CódigosPostales del CP, creándola si hace falta (la FK
        /// FK_Clientes_CódigosPostales impide guardar el cliente sin ella).
        /// <list type="bullet">
        /// <item>NestoAPI#376: extranjero que no existe → se crea siempre, en la ruta 00 de clientes
        /// extranjeros (si existe, se autocompletan país y textos: #378/#409).</item>
        /// <item>NestoAPI#821 (Carlos 05/11/26): español (país vacío o ES) que no existe → se crea SOLO si
        /// <paramref name="direccionVerificada"/> (la dirección la eligió el usuario en el combo de
        /// Google Places: si Google da ese CP, existe; Correos crea alguno cada año). Sin verificar →
        /// <see cref="CodigoPostalNoExisteException"/> (un ArgumentException; 400 en PUT/POST) con <see cref="MensajeCodigoPostalNoExiste"/>. Sin población
        /// o provincia tampoco se crea (no se da de alta en blanco). Un CP español existente no se
        /// toca (ni se adjunta al contexto).</item>
        /// </list>
        /// La fila española nueva: Descripción/Provincia = las de Google, Pais = ES, Vendedor = NV y
        /// Ruta = la más frecuente entre los CP de la misma provincia (las dos primeras cifras del CP son
        /// el código de provincia, más fiable que el texto: «VIZCAYA»/«BIZKAIA») o 00 si no hay ninguno.
        /// Es una conjetura razonable: el trigger trgCodigosPostalesUpd manda el «Informe de Códigos
        /// Postales» con la fila nueva y Dirección corrige ruta/vendedor en la ventana de CPs.
        /// </summary>
        /// <param name="direccion">Incidencia 1540: calle y número, para contrastar con CartoCiudad un CP español que no está en la
        /// tabla antes de crearlo. Si da otro que SÍ tenemos, se devuelve ESE (EsNuevo = false) y quien llama tiene que poner su
        /// Número en la ficha.</param>
        internal async Task<(CodigoPostal CodigoPostal, bool EsNuevo)> AsegurarCodigoPostal(NVEntities db, string empresa, string codigoPostal, string poblacion, string provincia, string pais, bool direccionVerificada, string direccion = null)
        {
            empresa = empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;
            // ELMAH 10/08/26: el CP puede llegar con blancos invisibles al PRINCIPIO (espacio,
            // NBSP de un autocompletado...). La comparación de SQL Server ignora los blancos
            // finales pero no los iniciales, así que la búsqueda no encontraba el CP existente
            // y el INSERT (que sí hacía Trim) chocaba con PK_CódigosPostales (caso real: CAP
            // 16145 de Génova vs CP 16145 de Cuenca ya en la tabla). Búsqueda e insert deben
            // usar el mismo valor normalizado.
            // NestoAPI#596: además, en su formato canónico («4480 670» -> «4480-670») para que la tabla no
            // siga acumulando el mismo CP en tres formatos (CodigoPostalParaGuardar ya hace el Trim).
            codigoPostal = await CodigoPostalParaGuardar(empresa, codigoPostal, pais).ConfigureAwait(false);
            CodigoPostal cpDb = await servicio.BuscarCodigoPostal(empresa, codigoPostal).ConfigureAwait(false);
            if (!EsPaisExtranjero(pais))
            {
                if (cpDb == null && direccionVerificada)
                {
                    // Incidencia 1540: la red. Si el cliente manda un CP de Google que no existe, se contrasta antes de crearlo.
                    Direcciones.ResultadoCodigoPostalGoogle contraste = await ResolvedorCodigoPostal.Resolver(codigoPostal, pais, null, null, direccion, poblacion).ConfigureAwait(false);
                    if (contraste != null && contraste.Corregido)
                    {
                        CodigoPostal corregido = await servicio.BuscarCodigoPostal(empresa, contraste.CodigoPostal).ConfigureAwait(false);
                        if (corregido != null)
                        {
                            return (corregido, false);
                        }
                    }
                }
                return cpDb != null
                    ? (cpDb, false) // NestoAPI#821: el español existente no se toca
                    : (await CrearCodigoPostalEspanol(db, empresa, codigoPostal, poblacion, provincia, direccionVerificada).ConfigureAwait(false), true);
            }
            if (cpDb != null)
            {
                // NestoAPI#403: BuscarCodigoPostal abre su PROPIO DbContext y lo cierra, así que
                // devuelve una entidad DESCONECTADA. Al colgarla de cliente.CódigosPostales y
                // hacer db.Clientes.Add(cliente), EF trae al contexto TODO el grafo alcanzable que
                // no esté ya siendo seguido y lo marca como Added: intentaba INSERTAR un código
                // postal que ya existe y reventaba con PK_CódigosPostales duplicada.
                //
                // Solo se ve cuando el CP extranjero YA existe, que es justo la colisión de
                // Empresa+Número que documenta #378: el 13210 de Francia contra el de Villarta de
                // San Juan (Ciudad Real). Casos reales: 16145 Génova (10/08) y 13210 (24/08).
                //
                // Los tests no lo cazaron porque usan un NVEntities falso, que no tiene
                // seguimiento de cambios: comprobaban que no se llamara a Add —cierto— pero el
                // INSERT no lo pedía Add, lo decidía EF al recorrer el grafo.
                AdjuntarCodigoPostalExistente(db, cpDb);

                // #378: si el CP ya existía pero sin país (Nesto viejo, o altas anteriores a la
                // columna), se autocompleta con el de esta dirección. Solo rellena NULL: si ya
                // tiene país (aunque sea otro por la colisión Empresa+Número), no se pisa.
                if (string.IsNullOrWhiteSpace(cpDb.Pais))
                {
                    cpDb.Pais = pais?.Trim().ToUpper();
                }

                // #409: si el CP quedó con los textos vacíos (o con el placeholder antiguo, que
                // era el código de país repetido) y esta dirección los trae, se completan. Solo
                // si la fila es de ESTE país: en una colisión Empresa+Número con un CP español
                // (el 13210 de #378) no se le escribe una población extranjera.
                if (string.Equals(cpDb.Pais?.Trim(), pais?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(poblacion) && EsTextoPendienteDeCompletar(cpDb.Descripción, cpDb.Pais))
                    {
                        cpDb.Descripción = Truncar(poblacion.ToUpper().Trim(), 50);
                    }
                    if (!string.IsNullOrWhiteSpace(provincia) && EsTextoPendienteDeCompletar(cpDb.Provincia, cpDb.Pais))
                    {
                        cpDb.Provincia = Truncar(provincia.ToUpper().Trim(), 30);
                    }
                }
                return (cpDb, false);
            }
            cpDb = new CodigoPostal
            {
                Empresa = empresa,
                Número = codigoPostal,
                // #409: si el alta no trae población/provincia se dejan en blanco, que es lo
                // honesto: quien reciba el informe de CPs nuevos sabe que hay que completarlas.
                // Antes se rellenaban con el código de país ("IT"/"IT"), que parecía un dato
                // bueno y encima podía acabar como Población de la ficha del cliente.
                Descripción = string.IsNullOrWhiteSpace(poblacion) ? null : Truncar(poblacion.ToUpper().Trim(), 50),
                Provincia = string.IsNullOrWhiteSpace(provincia) ? string.Empty : Truncar(provincia.ToUpper().Trim(), 30),
                Ruta = Constantes.Clientes.RUTA_CLIENTES_EXTRANJEROS,
                Vendedor = Constantes.Vendedores.VENDEDOR_GENERAL,
                Pais = pais?.Trim().ToUpper() // #378: que el CP extranjero nazca con su país
            };
            _ = db.CodigosPostales.Add(cpDb);
            return (cpDb, true);
        }

        /// <summary>NestoAPI#821: alta de un CP español que no está en la tabla (ver <see cref="AsegurarCodigoPostal"/>).</summary>
        private async Task<CodigoPostal> CrearCodigoPostalEspanol(NVEntities db, string empresa, string codigoPostal, string poblacion, string provincia, bool direccionVerificada)
        {
            if (!direccionVerificada)
            {
                throw new CodigoPostalNoExisteException(MensajeCodigoPostalNoExiste(codigoPostal));
            }
            if (string.IsNullOrWhiteSpace(poblacion) || string.IsNullOrWhiteSpace(provincia))
            {
                // No se crea en blanco: la población de la fila acaba en las fichas y en las etiquetas.
                throw new CodigoPostalNoExisteException($"No existe el código postal {codigoPostal?.Trim()} y no se puede dar de alta sin la población y la provincia. Vuelva a elegir la dirección en el buscador de Google.");
            }
            CodigoPostal cpDb = new CodigoPostal
            {
                Empresa = empresa,
                Número = codigoPostal,
                Descripción = Truncar(poblacion.ToUpper().Trim(), 50),
                Provincia = Truncar(provincia.ToUpper().Trim(), 30),
                Ruta = await RutaParaCodigoPostalNuevo(empresa, codigoPostal).ConfigureAwait(false),
                Vendedor = Constantes.Vendedores.VENDEDOR_GENERAL,
                Pais = "ES"
            };
            _ = db.CodigosPostales.Add(cpDb);
            return cpDb;
        }

        /// <summary>
        /// NestoAPI#821: la ruta de un CP español nuevo = la más frecuente entre los CP de su provincia
        /// (mismas dos primeras cifras) o 00 («fuera de Madrid») si no hay ninguno.
        /// </summary>
        internal async Task<string> RutaParaCodigoPostalNuevo(string empresa, string codigoPostal)
        {
            string ruta = await servicio.RutaMasFrecuenteProvincia(empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO, codigoPostal).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(ruta) ? Constantes.Clientes.RUTA_CLIENTES_EXTRANJEROS : ruta.Trim();
        }

        /// <summary>
        /// NestoAPI#596: el CP que se graba en la ficha (y en CódigosPostales). El canónico de
        /// <see cref="Direcciones.CodigoPostal.Normalizar"/> según el país (ISO-2; vacío = se deduce del
        /// formato). Mientras la limpieza de la BD (paso 4) no fusione los duplicados, si la tabla solo
        /// tiene el CP en el formato tecleado y no en el canónico, se queda el tecleado: si no, la FK
        /// FK_Clientes_CódigosPostales rompería (español) o se crearía otra fila (extranjero).
        /// Nunca rechaza nada por formato.
        /// </summary>
        internal async Task<string> CodigoPostalParaGuardar(string empresa, string codigoPostal, string pais)
        {
            string tecleado = codigoPostal?.Trim();
            string canonico = Direcciones.CodigoPostal.Normalizar(codigoPostal, pais);
            if (string.IsNullOrEmpty(canonico) || canonico == tecleado)
            {
                return canonico;
            }
            empresa = empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;
            if (await servicio.BuscarCodigoPostal(empresa, canonico).ConfigureAwait(false) != null)
            {
                return canonico;
            }
            return await servicio.BuscarCodigoPostal(empresa, tecleado).ConfigureAwait(false) != null
                ? tecleado
                : canonico;
        }

        /// <summary>
        /// #409: ¿la descripción/provincia de un CP está pendiente de completar? Vacía, o con el
        /// placeholder de las altas antiguas (el código de país repetido, "IT"/"IT").
        /// </summary>
        internal static bool EsTextoPendienteDeCompletar(string texto, string pais)
        {
            return string.IsNullOrWhiteSpace(texto)
                || string.Equals(texto.Trim(), pais?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// NestoAPI#403: dice al contexto que este código postal YA está en la base de datos, para
        /// que al guardar el cliente no intente insertarlo. Sin esto, EF lo trata como entidad
        /// nueva (ver el comentario de <see cref="AsegurarCodigoPostalExtranjero"/>).
        ///
        /// Adjuntarlo como Unchanged tiene además un efecto que antes no funcionaba: el
        /// autocompletado de país de #378 pasa a generar un UPDATE de verdad. Antes se cambiaba la
        /// propiedad de una entidad desconectada y no llegaba nunca a la base de datos.
        /// </summary>
        internal static void AdjuntarCodigoPostalExistente(NVEntities db, CodigoPostal cp)
        {
            try
            {
                _ = db.CodigosPostales.Attach(cp);
            }
            catch (InvalidOperationException)
            {
                // El contexto ya sigue otra instancia con esa misma clave: no hay nada que
                // adjuntar, y lo que importa (que EF no lo inserte) ya se cumple.
            }
        }

        private static string Truncar(string texto, int longitud)
            => texto != null && texto.Length > longitud ? texto.Substring(0, longitud) : texto;

        public async Task<RespuestaNifNombreCliente> ComprobarNifNombre(string nif, string nombre)
        {
            if (string.IsNullOrWhiteSpace(nombre))
            {
                throw new ArgumentException("El nombre no puede estar en blanco");
            }

            nif = LimpiarNif(nif);

            var respuesta = new RespuestaNifNombreCliente();
            if (string.IsNullOrWhiteSpace(nif))
            {
                respuesta.EstadoCliente = Constantes.Clientes.Estados.PRIMERA_VISITA;
                respuesta.NombreFormateado = nombre.ToUpper().Trim();
                return respuesta;
            }
            ClienteDTO clienteEncontrado = await servicio.BuscarClientePorNif(nif);
            if (clienteEncontrado != null && clienteEncontrado.cliente != null)
            {
                respuesta.ExisteElCliente = true;
                respuesta.Empresa = clienteEncontrado.empresa;
                respuesta.NumeroCliente = clienteEncontrado.cliente;
                respuesta.Contacto = clienteEncontrado.contacto;
                respuesta.NombreFormateado = clienteEncontrado.nombre;
                respuesta.NifFormateado = clienteEncontrado.cifNif;
                respuesta.NifValidado = true;
            }
            else
            {
                respuesta = await servicio.ComprobarNifNombre(nif, nombre);
                respuesta.ExisteElCliente = false;
            }
            return respuesta;
        }

        /// <summary>
        /// NestoAPI#388 (21/08/26): el nombre fiscal que llega para grabar en la ficha nunca
        /// puede ser el relleno que los wizards mandan cuando esperan la razón social del censo
        /// de la AEAT. Con el certificado caducado el censo no contesta y, sin esta guarda, el
        /// cliente se daba de alta llamándose "UNDEFINED".
        /// </summary>
        /// <param name="nombre">Nombre fiscal que viene del cliente.</param>
        /// <param name="exigirNombre">
        /// true al CREAR (un cliente nuevo sin nombre no tiene sentido). Al modificar solo se
        /// rechaza el relleno, para no cambiar el comportamiento de otros llamantes del PUT.
        /// </param>
        internal static void ValidarNombreFiscal(string nombre, bool exigirNombre = true)
        {
            if (Clientes.NombreFiscalPlaceholder.EsRelleno(nombre)
                || (exigirNombre && string.IsNullOrWhiteSpace(nombre)))
            {
                throw new ValidationException(Clientes.NombreFiscalPlaceholder.MENSAJE_ERROR);
            }
        }

        private string LimpiarNif(string param)
        {
            var resultado = Regex.Replace(param, "[^a-zA-Z0-9_]+", string.Empty);
            return resultado.Trim();
        }

        public string LimpiarDireccion(string direccion, string direccionGoogle, string codigoPostal)
        {
            direccion = direccion.ToUpper().Trim();
            codigoPostal = codigoPostal.Trim();
            direccionGoogle = direccionGoogle.ToUpper().Trim();

            var posicionCodigoPostal = direccionGoogle.LastIndexOf(codigoPostal);
            // Si es -1 el código postal es incorrecto
            if (posicionCodigoPostal == -1)
            {
                throw new ArgumentException($"El código postal {codigoPostal} es incorrecto.\n {direccionGoogle}");
            }
            var direccionFormateada = string.Empty;
            if (posicionCodigoPostal >= 2)
            {
                direccionFormateada = direccionGoogle.Substring(0, posicionCodigoPostal - 2); // porque quitamos coma y espacio
            }


            var posicionComaFormateada = direccionFormateada.IndexOf(", ", StringComparison.InvariantCulture);
            string numeroCalleFormateada;
            // Si es -1 es porque no hay coma: buscamos el primer numero
            if (posicionComaFormateada == -1)
            {
                string direccionHastaNumero = new string(direccionFormateada
                    .TakeWhile(x => !char.IsNumber(x)).ToArray());
                numeroCalleFormateada = new string(
                    direccionFormateada.Substring(direccionHastaNumero.Length)
                    .TakeWhile(x => char.IsNumber(x)).ToArray()
                );
                if (string.IsNullOrEmpty(numeroCalleFormateada))
                {
                    numeroCalleFormateada = direccion.IndexOf("S/N", StringComparison.InvariantCulture) != -1 ? "S/N" : string.Empty;
                }
                if (string.IsNullOrEmpty(numeroCalleFormateada) && direccionGoogle.Substring(0, 5) != codigoPostal)
                {
                    Match m = Regex.Match(direccion, "(\\d+)");
                    if (m.Success)
                    {
                        numeroCalleFormateada = m.Value;
                    }
                }
                direccionHastaNumero = direccionHastaNumero?.Trim();
                if (!string.IsNullOrEmpty(direccionFormateada))
                {
                    direccionFormateada = direccionHastaNumero.Substring(0, direccionHastaNumero.Length) +
                        ", " + numeroCalleFormateada;
                }
            }
            else
            {
                numeroCalleFormateada = direccionFormateada.Substring(posicionComaFormateada + 2);
            }

            var posicionComaEnNumero = numeroCalleFormateada.IndexOf(",");
            if (posicionComaEnNumero != -1)
            {
                direccionFormateada = direccionFormateada.Substring(0, direccionFormateada.Length - numeroCalleFormateada.Length + posicionComaEnNumero);
                numeroCalleFormateada = numeroCalleFormateada.Substring(0, posicionComaEnNumero);
            }
            var posicionNumero = direccion.IndexOf(numeroCalleFormateada);
            //Si posicionNumero es -1, buscar el número anterior (porque tiene dos)
            // También puede ser porque no tenga ninguno
            if (posicionNumero == -1)
            {
                posicionComaFormateada = direccionFormateada.Substring(0, posicionComaFormateada).LastIndexOf(", ");
                if (posicionComaFormateada != -1)
                {
                    numeroCalleFormateada = direccionFormateada.Substring(posicionComaFormateada + 2, direccionFormateada.Length - numeroCalleFormateada.Length - posicionComaFormateada - 4);
                    posicionNumero = direccion.IndexOf(numeroCalleFormateada);
                }
                else
                {
                    string sinNumero = "S/N";
                    direccionFormateada = direccionFormateada.Replace(numeroCalleFormateada, sinNumero);
                    numeroCalleFormateada = sinNumero;
                    posicionNumero = direccion.IndexOf(numeroCalleFormateada);
                }
            }
            var inicioDireccion = direccion.Substring(0, posicionNumero + numeroCalleFormateada.Length);
            var finalDireccion = direccion.Substring(inicioDireccion.Length);
            if (finalDireccion.Trim() == ",")
            {
                finalDireccion = string.Empty;
            }

            if (posicionNumero == -1 && direccionFormateada.ToUpper() != direccion.ToUpper())
            {
                direccion = direccionFormateada + "-" + direccion;
            }
            else
            {
                direccion = direccionFormateada + finalDireccion;
            }

            direccion = direccion.Replace("º ", "º");
            direccion = PonerAbreviaturas(direccion);

            return direccion;
        }

        private static string PonerAbreviaturas(string direccion)
        {
            // CALLE
            if (direccion.StartsWith("CALLE DE LA "))
            {
                direccion = "C/ " + direccion.Substring(12);
            }
            if (direccion.StartsWith("CALLE DE "))
            {
                direccion = "C/ " + direccion.Substring(9);
            }
            if (direccion.StartsWith("CALLE "))
            {
                direccion = "C/ " + direccion.Substring(6);
            }
            if (direccion.StartsWith("C. "))
            {
                direccion = "C/ " + direccion.Substring(3);
            }
            if (direccion.StartsWith("C/ DE LA "))
            {
                direccion = "C/ " + direccion.Substring(9);
            }
            if (direccion.StartsWith("C/ DEL "))
            {
                direccion = "C/ " + direccion.Substring(7);
            }
            if (direccion.StartsWith("C/ DE "))
            {
                direccion = "C/ " + direccion.Substring(6);
            }

            // Avenida
            if (direccion.StartsWith("AVENIDA DE LA "))
            {
                direccion = "Av. " + direccion.Substring(14);
            }
            if (direccion.StartsWith("AVENIDA DE "))
            {
                direccion = "Av. " + direccion.Substring(11);
            }
            if (direccion.StartsWith("AVENIDA "))
            {
                direccion = "Av. " + direccion.Substring(8);
            }
            if (direccion.StartsWith("AV. DE LA "))
            {
                direccion = "Av. " + direccion.Substring(10);
            }
            if (direccion.StartsWith("AV. DE "))
            {
                direccion = "Av. " + direccion.Substring(7);
            }
            if (direccion.StartsWith("AV. "))
            {
                direccion = "Av. " + direccion.Substring(4);
            }
            // Plaza
            if (direccion.StartsWith("PLAZA DE LA "))
            {
                direccion = "Pl. " + direccion.Substring(12);
            }
            if (direccion.StartsWith("PLAZA DE "))
            {
                direccion = "Pl. " + direccion.Substring(9);
            }
            if (direccion.StartsWith("PLAZA "))
            {
                direccion = "Pl. " + direccion.Substring(6);
            }

            Dictionary<string, string> abreviaturas = CargarAbreviaturas();
            foreach (var abr in abreviaturas)
            {
                string buscar = abr.Key.ToUpper();
                direccion = direccion.Replace(buscar + " ", abr.Value);
                if (abr.Value != "Sra.")
                {
                    direccion = direccion.Replace(abr.Value + "DE LA ", abr.Value);
                    direccion = direccion.Replace(abr.Value + "DEL ", abr.Value);
                    direccion = direccion.Replace(abr.Value + "DE ", abr.Value);
                }

                if (direccion.EndsWith(buscar))
                {
                    direccion = direccion.Substring(0, direccion.Length - buscar.Length) + abr.Value;
                }
            }

            return direccion;
        }

        /// <summary>
        /// 28/09/26 (cliente 41966): NestoApp junta calle y número del combo de Google con un espacio
        /// («Paseo de la Chopera 204») y Nesto con coma («…, 204»), que es el formato de la BD. La dirección
        /// verificada no vuelve a pasar por Google, así que la coma se pone aquí: si termina en un número
        /// (con letra opcional, 12B) separado por espacio de un texto que no acaba en número, va «, número».
        /// Lo que ya lleva coma o no termina en número se queda igual.
        /// </summary>
        internal static string ComaAntesDelNumero(string direccion)
        {
            if (string.IsNullOrWhiteSpace(direccion) || direccion.Contains(","))
            {
                return direccion;
            }
            return Regex.Replace(direccion.Trim(), @"^(.*[^\s\d])\s+(\d+[A-Z]?)$", "$1, $2");
        }

        private static Dictionary<string, string> CargarAbreviaturas()
        {
            return new Dictionary<string, string>
            {
                { "Arroyo", "Arr." },
                { "Avenida", "Av." },
                { "Bajada", "Bda." },
                { "Barrio", "Bº" },
                { "Bloque", "Bloq." },
                { "Callejón", "Cjón." },
                { "Camino", "Cº" },
                { "Carretera", "Ctra." },
                { "Centro Comercial", "C.Cial." },
                { "Colonia", "Col." },
                { "Costanilla", "Cost." },
                { "Cuesta", "Cta." },
                { "Doctor", "Dr." },
                { "Duplicado", "dup." },
                { "Escalinta", "Escta." },
                { "Galería", "Gal." },
                { "General", "Gral." },
                { "Glorieta", "Gta." },
                { "Nuestra", "Ntra." },
                { "Pasadizo", "Pzo." },
                { "Pasaje", "Pje." },
                { "Paseo", "Pº" },
                { "Plaza", "Pl." },
                { "Poblado", "Pobl." },
                { "Postigo", "Pgo." },
                { "Provincia", "Pv." },
                { "Ronda", "Rda." },
                { "Santa", "Sta." },
                { "Santo", "Sto." },
                { "Senda", "Sa." },
                { "Señora", "Sra." },
                { "Subida", "Sda." },
                { "Travesía", "Trv." },
                { "Urbanización", "Urb." }
            };
        }

        private string ProcesarDireccion(string direccion, RespuestaDatosGeneralesClientes respuesta)
        {
            string direccionRespuesta = direccion.Replace("  ", " ") + "+";
            //direccionRespuesta += respuesta.CodigoPostal + "+";
            direccionRespuesta += respuesta.Poblacion;
            if (respuesta.Poblacion?.ToUpper().Trim() != respuesta.Provincia?.ToUpper().Trim())
            {
                direccionRespuesta += "+" + respuesta.Provincia;
            }
            direccionRespuesta = Regex.Replace(direccionRespuesta, @"\s+", " ");
            direccionRespuesta = direccionRespuesta.Replace(" ", "+");
            return direccionRespuesta;
        }

        public RespuestaDatosBancoCliente ComprobarDatosBanco(string formaPago, string plazosPago, string ibanComprobar)
        {
            RespuestaDatosBancoCliente respuesta;
            if (ibanComprobar != null && ibanComprobar.ToLower() != "null")
            {
                Iban iban = new Iban(ibanComprobar);
                respuesta = new RespuestaDatosBancoCliente
                {
                    Iban = iban.Codigo,
                    IbanFormateado = iban.Formateado,
                    IbanValido = iban.EsValido
                };
            }
            else
            {
                respuesta = new RespuestaDatosBancoCliente
                {
                    Iban = string.Empty,
                    IbanFormateado = string.Empty,
                    IbanValido = true
                };
            }
            if (((plazosPago == "CONTADO" || plazosPago == "PRE") && formaPago != "RCB") || (formaPago == "RCB" && respuesta.IbanValido && (plazosPago == "1/30" || plazosPago == "CONTADO")))
            {
                respuesta.DatosPagoValidos = true;
            }
            else
            {
                respuesta.DatosPagoValidos = false;
            }

            return respuesta;
        }

        public string LimpiarTelefono(string telefono)
        {
            if (telefono == null)
            {
                return string.Empty;
            }

            string telefonoFormateado = string.Empty;

            foreach (var ch in telefono)
            {
                if (char.IsDigit(ch))
                {
                    telefonoFormateado += ch;
                }
            }

            if (telefonoFormateado.Length > 9)
            {
                telefonoFormateado = telefonoFormateado.Substring(0, 9) + "/" + telefonoFormateado.Substring(9);
            }
            if (telefonoFormateado.Length > 19)
            {
                telefonoFormateado = telefonoFormateado.Substring(0, 19) + "/" + telefonoFormateado.Substring(19);
            }

            return telefonoFormateado;
        }

        public async Task<ClienteCrear> ConstruirClienteCrear(string empresa, string cliente, string contacto)
        {
            Cliente clienteDb = await servicio.BuscarCliente(empresa, cliente, contacto);
            if (clienteDb == null)
            {
                throw new NotFoundException($"No existe el cliente {empresa}/{cliente}/{contacto}");
            }
            ClienteCrear clienteCrear = new ClienteCrear
            {
                Empresa = clienteDb.Empresa.Trim(),
                Cliente = clienteDb.Nº_Cliente.Trim(),
                Contacto = clienteDb.Contacto.Trim(),
                CodigoPostal = clienteDb.CodPostal?.Trim(),
                Comentarios = clienteDb.Comentarios?.Trim(),
                ComentariosPicking = clienteDb.ComentarioPicking?.Trim(),
                ComentariosRuta = clienteDb.ComentarioRuta?.Trim(),
                Direccion = clienteDb.Dirección?.Trim(),
                Estado = clienteDb.Estado,
                Nif = clienteDb.CIF_NIF?.Trim(),
                DiasEnServir = clienteDb.DiasEnServir?.Trim(),
                Pais = clienteDb.Pais?.Trim(),
                Nombre = clienteDb.Nombre?.Trim(),
                Poblacion = clienteDb.Población?.Trim(),
                Provincia = clienteDb.Provincia?.Trim(),
                Ruta = clienteDb.Ruta?.Trim(),
                Telefono = clienteDb.Teléfono?.Trim(),
                VendedorEstetica = clienteDb.Vendedor?.Trim(),
                EsContacto = !clienteDb.ClientePrincipal
            };

            VendedorClienteGrupoProducto vendedorGrupo = await servicio.BuscarVendedorGrupo(empresa, cliente, contacto, Constantes.Productos.GRUPO_PELUQUERIA);
            if (vendedorGrupo != null)
            {
                clienteCrear.VendedorPeluqueria = vendedorGrupo.Vendedor?.Trim();
            }
            clienteCrear.Estetica = clienteCrear.VendedorEstetica != null && clienteCrear.VendedorEstetica != Constantes.Vendedores.VENDEDOR_GENERAL;
            clienteCrear.Peluqueria = clienteCrear.VendedorPeluqueria != null && clienteCrear.VendedorPeluqueria != Constantes.Vendedores.VENDEDOR_GENERAL;

            // 28/09/26 (cliente 1668/1, NestoApp): hay ~160 contactos activos sin CondPagoClientes; la
            // ficha se abre igual, con la forma y los plazos de pago vacíos, en vez de un 500.
            CondPagoCliente condPagoCliente = await servicio.BuscarCondicionesPago(empresa, cliente, contacto);
            clienteCrear.FormaPago = condPagoCliente?.FormaPago?.Trim();
            clienteCrear.PlazosPago = condPagoCliente?.PlazosPago?.Trim();

            CCC cccCliente = await servicio.BuscarCCC(empresa, cliente, contacto, clienteDb.CCC);
            if (cccCliente != null)
            {
                clienteCrear.Iban = cccCliente.Pais + cccCliente.DC_IBAN + cccCliente.Entidad + cccCliente.Oficina + cccCliente.DC + cccCliente.Nº_Cuenta;
            }

            clienteCrear.PersonasContacto = await LeerPersonasContacto(empresa, cliente, contacto);

            // NestoAPI#874 (corte 2): la Dirección 2 guardada, descompuesta en «¿Qué es?» y sus campos para que la modificación la enseñe
            // y deje cambiarla. Sin columnas o si falla, sin ella (el PUT sin campos no la toca).
            await RellenarDireccion2Guardada(clienteCrear).ConfigureAwait(false);

            return clienteCrear;
        }

        /// <summary>NestoAPI#874 (corte 2): pone en el formulario la Dirección 2 guardada (Direccion2Cliente.Descomponer). Nunca lanza.</summary>
        internal async Task RellenarDireccion2Guardada(ClienteCrear clienteCrear)
        {
            try
            {
                Dictionary<string, Clientes.Direccion2Contacto> filas = await servicio.LeerDireccion2Clientes(clienteCrear.Empresa, new[] { clienteCrear.Cliente }).ConfigureAwait(false);
                if (filas == null || !filas.TryGetValue(Clientes.Direccion2ClienteSql.ClaveContacto(clienteCrear.Cliente, clienteCrear.Contacto), out Clientes.Direccion2Contacto fila) || fila == null)
                {
                    return;
                }
                Clientes.CamposDireccion2 campos = Clientes.Direccion2Cliente.Descomponer(fila.TipoLugar, fila.Direccion2);
                clienteCrear.Direccion2 = campos.Direccion2;
                clienteCrear.TipoLugar = campos.TipoLugar;
                clienteCrear.Piso = campos.Piso;
                clienteCrear.Puerta = campos.Puerta;
                clienteCrear.Portal = campos.Portal;
                clienteCrear.NumeroLocal = campos.NumeroLocal;
                clienteCrear.Rotulo = campos.Rotulo;
                clienteCrear.NumeroNave = campos.NumeroNave;
                clienteCrear.OtroTexto = campos.OtroTexto;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Clientes #874] No se ha podido leer la dirección 2 de {clienteCrear.Cliente}/{clienteCrear.Contacto} para modificarla: {ex.Message}", ex));
            }
        }

        // Nesto#340 (1C.8, slice 4): personas de contacto en DTO con Cargo y su descripción, para
        // que la ficha comercial de Nesto pinte el grid y calcule el correo de agencia (cargo 26)
        // sin la entidad EF. Lo reutiliza ConstruirClienteCrear (único punto de mapeo).
        public async Task<List<PersonaContactoDTO>> LeerPersonasContacto(string empresa, string cliente, string contacto)
        {
            List<PersonaContactoCliente> personas = await servicio.BuscarPersonasContacto(empresa, cliente, contacto);
            Dictionary<short, string> descripcionesCargos = personas.Any()
                ? await servicio.LeerDescripcionesCargos()
                : new Dictionary<short, string>();
            List<PersonaContactoDTO> personasContacto = new List<PersonaContactoDTO>();
            foreach (var persona in personas)
            {
                int numeroPersona;
                try
                {
                    numeroPersona = int.Parse(persona.Número);
                }
                catch
                {
                    numeroPersona = 1;
                }
                personasContacto.Add(new PersonaContactoDTO
                {
                    Numero = numeroPersona,
                    Nombre = persona.Nombre?.Trim(),
                    CorreoElectronico = persona.CorreoElectrónico?.Trim(),
                    FacturacionElectronica = persona.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO,
                    Cargo = persona.Cargo,
                    CargoDescripcion = descripcionesCargos.TryGetValue(persona.Cargo, out string descripcion) ? descripcion : null,
                    Comentarios = persona.Comentarios?.Trim(),
                    EnviarBoletin = persona.EnviarBoletin,
                    Saludo = persona.Saludo?.Trim(),
                    Estado = persona.Estado
                });
            }
            return personasContacto;
        }

        public async Task<List<EstadoCCCDTO>> LeerEstadosCCC(string empresa)
        {
            if (string.IsNullOrWhiteSpace(empresa))
            {
                throw new ArgumentException("La empresa no puede estar en blanco");
            }
            return await servicio.LeerEstadosCCC(empresa).ConfigureAwait(false);
        }

        // 1C.8 slice 5: guardado del CRUD de CCCs de la ficha de clientes (antes lo hacía
        // ClientesViewModel con el ChangeTracker de EF). Upsert por clave completa y avisos
        // de efectos/pedidos que apuntan a un CCC distinto del activo (los grids de la ficha).
        // No hace SaveChanges: eso es del controller, como en PutCliente.
        public async Task<GuardarCCCsRespuesta> GuardarCCCs(NVEntities db, GuardarCCCsRequest peticion, string usuario)
        {
            if (peticion == null || string.IsNullOrWhiteSpace(peticion.empresa)
                || string.IsNullOrWhiteSpace(peticion.cliente) || peticion.contacto == null)
            {
                throw new ArgumentException("Empresa, cliente y contacto son obligatorios para guardar los CCCs");
            }
            // Carlos 17/11/26: con establecerComoCuentaDelCliente se puede llamar sin cuentas modificadas
            // (solo cambiar la cuenta de la ficha); sin él, como siempre.
            if ((peticion.cccs == null || !peticion.cccs.Any()) && !peticion.establecerComoCuentaDelCliente)
            {
                throw new ArgumentException("No se ha recibido ningún CCC para guardar");
            }
            List<CCCDTO> cccsRecibidos = peticion.cccs ?? new List<CCCDTO>();
            string erroresCCCs = ValidarCCCs(cccsRecibidos);
            if (erroresCCCs != null)
            {
                throw new ArgumentException(erroresCCCs);
            }

            Dictionary<string, CCC> guardados = new Dictionary<string, CCC>();
            foreach (CCCDTO dto in cccsRecibidos)
            {
                CCC cccDB = await db.CCCs.SingleOrDefaultAsync(c =>
                    c.Empresa == peticion.empresa && c.Cliente == peticion.cliente &&
                    c.Contacto == peticion.contacto && c.Número == dto.numero).ConfigureAwait(false);

                if (cccDB == null)
                {
                    cccDB = new CCC
                    {
                        Empresa = peticion.empresa,
                        Cliente = peticion.cliente,
                        Contacto = peticion.contacto,
                        Número = dto.numero
                    };
                    _ = db.CCCs.Add(cccDB);
                }

                cccDB.Pais = dto.pais;
                cccDB.DC_IBAN = dto.dcIban;
                cccDB.Entidad = dto.entidad;
                cccDB.Oficina = dto.oficina;
                cccDB.DC = dto.dc;
                cccDB.Nº_Cuenta = dto.numeroCuenta;
                cccDB.BIC = dto.bic;
                cccDB.Estado = dto.estado;
                cccDB.TipoMandato = dto.tipoMandato;
                cccDB.FechaMandato = dto.fechaMandato;
                cccDB.Secuencia = dto.secuencia;
                cccDB.Usuario = usuario;
                cccDB.Fecha_Modificación = DateTime.Now;
                guardados[dto.numero?.Trim() ?? string.Empty] = cccDB;
            }

            GuardarCCCsRespuesta respuesta = new GuardarCCCsRespuesta();
            if (peticion.establecerComoCuentaDelCliente)
            {
                respuesta.cccCliente = await EstablecerCuentaDelCliente(db, peticion, guardados, usuario).ConfigureAwait(false);
            }
            if (!string.IsNullOrWhiteSpace(peticion.cccActivo))
            {
                respuesta.extractoOtroCCC = await db.ExtractosCliente
                    .Where(e => e.Empresa == peticion.empresa && e.Número == peticion.cliente &&
                                e.Contacto == peticion.contacto && e.ImportePdte != 0 &&
                                e.CCC != peticion.cccActivo)
                    .Select(e => new ExtractoCCCDTO
                    {
                        fechaVencimiento = e.FechaVto,
                        concepto = e.Concepto,
                        importePendiente = e.ImportePdte,
                        ccc = e.CCC
                    })
                    .ToListAsync().ConfigureAwait(false);

                var pedidos = await (
                    from p in db.CabPedidoVtas
                    join l in db.LinPedidoVtas on new { p.Empresa, Numero = p.Número } equals new { l.Empresa, Numero = l.Número }
                    where p.Empresa == peticion.empresa && p.Nº_Cliente == peticion.cliente &&
                          (p.CCC != peticion.cccActivo || p.CCC == null) &&
                          l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE &&
                          l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO
                    select new { p.Fecha, Numero = p.Número, p.CCC })
                    .Distinct()
                    .ToListAsync().ConfigureAwait(false);
                respuesta.pedidosOtroCCC = pedidos.Select(p => new PedidoCCCDTO
                {
                    fecha = p.Fecha,
                    numero = p.Numero,
                    ccc = p.CCC
                }).ToList();
            }

            return respuesta;
        }

        /// <summary>Tabla de Modificaciones del rastro del cambio de cuenta de la ficha desde PUT api/Clientes/CCCs.</summary>
        internal const string TABLA_MODIFICACIONES_CUENTA_CLIENTE = "ClienteCuentaRecibos";

        // Carlos 17/11/26 (cliente 37480/2): elegir otra cuenta en la ficha y guardar NO cambiaba Clientes.CCC (nadie lo
        // escribía desde la ficha, tampoco la versión EF). Ahora es una orden explícita: la cuenta tiene que existir en ese
        // contacto (ya guardada o en esta misma petición) y no estar anulada. Mismo patrón que ModificarCliente (escalar CCC
        // de la entidad + Usuario; Fecha Modificación la pone la BD, es Computed en el EDMX); el SaveChanges es del controller,
        // así que el upsert de las cuentas y el cambio de la ficha van juntos. No se publica a Nesto_sync: el mensaje del
        // cliente no lleva la cuenta. Devuelve la cuenta que queda en la ficha (sin espacios).
        private static async Task<string> EstablecerCuentaDelCliente(NVEntities db, GuardarCCCsRequest peticion,
            Dictionary<string, CCC> guardados, string usuario)
        {
            string numero = peticion.cccActivo?.Trim();
            if (string.IsNullOrEmpty(numero))
            {
                throw new ArgumentException("Indique qué cuenta quiere usar para los recibos del cliente.");
            }

            if (!guardados.TryGetValue(numero, out CCC cuenta))
            {
                cuenta = await db.CCCs.SingleOrDefaultAsync(c =>
                    c.Empresa == peticion.empresa && c.Cliente == peticion.cliente &&
                    c.Contacto == peticion.contacto && c.Número == peticion.cccActivo).ConfigureAwait(false);
            }
            string quien = $"{peticion.cliente.Trim()}/{peticion.contacto.Trim()}";
            if (cuenta == null)
            {
                throw new ArgumentException($"La cuenta {numero} no existe en el cliente {quien}: no se puede usar para los recibos. Guárdela antes o elija otra.");
            }
            if (cuenta.Estado == Constantes.Clientes.Estados.NULO)
            {
                throw new ArgumentException($"La cuenta {numero} está anulada: no se puede usar para los recibos del cliente {quien}. Cambie antes su estado o elija otra.");
            }

            Cliente clienteDB = await db.Clientes.SingleOrDefaultAsync(c =>
                c.Empresa == peticion.empresa && c.Nº_Cliente == peticion.cliente &&
                c.Contacto == peticion.contacto).ConfigureAwait(false);
            if (clienteDB == null)
            {
                throw new ArgumentException($"No existe el cliente {quien} en la empresa {peticion.empresa.Trim()}.");
            }

            string anterior = clienteDB.CCC?.Trim();
            string nueva = cuenta.Número?.Trim();
            if (anterior == nueva)
            {
                return nueva;
            }

            clienteDB.CCC = cuenta.Número;
            clienteDB.Usuario = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            _ = db.Modificaciones.Add(new Modificacion
            {
                Tabla = TABLA_MODIFICACIONES_CUENTA_CLIENTE,
                Anterior = $"{quien}: {(string.IsNullOrEmpty(anterior) ? "(sin cuenta)" : anterior)}",
                Nuevo = $"{quien}: {nueva}",
                // Computed en el EDMX (lo pone la BD); el cliente y la cuenta van en Anterior/Nuevo.
                Usuario = UsuarioAuditoriaHelper.ParaAuditoria(usuario),
                Fecha = DateTime.Now
            });
            return nueva;
        }

        // Incidente 13/10/26 (Laura Magán): una cuenta nueva sin entidad, oficina, DC o número de cuenta
        // (NOT NULL en la tabla CCC) llegaba a SaveChanges y EF lanzaba DbEntityValidationException: un 500
        // sin explicación. Se comprueba antes con las mismas reglas del modelo (obligatorio = no null, como
        // EF; longitud máxima de cada columna) y se dice qué falta en cada cuenta, en palabras del usuario.
        private static readonly (string Nombre, Func<CCCDTO, string> Valor, bool Obligatorio, int Maximo)[] CamposCCC =
        {
            ("el número de la cuenta", d => d.numero, true, 3),
            ("el país", d => d.pais, false, 2),
            ("el DC del IBAN", d => d.dcIban, false, 2),
            ("la entidad", d => d.entidad, true, 4),
            ("la oficina", d => d.oficina, true, 4),
            ("el DC", d => d.dc, true, 2),
            ("el número de cuenta", d => d.numeroCuenta, true, 10),
            ("el BIC", d => d.bic, false, 11),
            ("la secuencia", d => d.secuencia, true, 4)
        };

        internal static string ValidarCCCs(IEnumerable<CCCDTO> cccs)
        {
            List<string> errores = new List<string>();
            foreach (CCCDTO dto in cccs)
            {
                if (dto == null)
                {
                    continue;
                }
                List<string> faltan = CamposCCC.Where(c => c.Obligatorio && c.Valor(dto) == null).Select(c => c.Nombre).ToList();
                List<string> largos = CamposCCC.Where(c => c.Valor(dto) != null && c.Valor(dto).Length > c.Maximo)
                    .Select(c => $"{c.Nombre} no puede tener más de {c.Maximo} caracteres").ToList();
                if (!faltan.Any() && !largos.Any())
                {
                    continue;
                }
                List<string> partes = new List<string>();
                if (faltan.Any())
                {
                    partes.Add("falta " + UnirConY(faltan));
                }
                partes.AddRange(largos);
                string cuenta = string.IsNullOrWhiteSpace(dto.numero) ? "Una de las cuentas" : $"La cuenta {dto.numero.Trim()}";
                errores.Add($"{cuenta} no se puede guardar: {string.Join("; ", partes)}.");
            }
            return errores.Any() ? string.Join(" ", errores) : null;
        }

        private static string UnirConY(List<string> elementos)
        {
            return elementos.Count == 1
                ? elementos[0]
                : string.Join(", ", elementos.Take(elementos.Count - 1)) + " y " + elementos.Last();
        }

        public async Task<ClienteTelefonoLookup> BuscarClientePorEmail(string email)
        {
            return await servicio.BuscarClientePorEmail(email);
        }

        public Task<List<Cliente>> DejarDeVisitar(NVEntities db, ClienteCrear cliente)
        {
            return DejarDeVisitar(db, cliente, cliente?.Contacto);
        }

        public async Task<List<Cliente>> DejarDeVisitar(NVEntities db, ClienteCrear cliente, string contactoSeguimiento)
        {
            // En el parámetro "cliente" es donde marcamos el cambio:
            // - Si vendedorEstetica es NV es el vendedor de estética el que se lo quita
            // - Si vendedorPeluqueria es NV es el vendedor de peluquería el que se lo quita
            // No hay riesgo de que el cliente ya fuese de NV, porque solo marcamos el vendedor que se lo quita, no el que tiene actualmente

            List<Cliente> clientesModificados = new List<Cliente>();

            Cliente clienteDB = await servicio.BuscarCliente(db, cliente.Empresa, cliente.Cliente, cliente.Contacto);
            if (clienteDB == null)
            {
                throw new NotFoundException($"No existe el cliente {cliente.Empresa}/{cliente.Cliente}/{cliente.Contacto}");
            }
            short? estadoAnterior = clienteDB.Estado; // sugerencia 1691
            string nuevoVendedor = string.Empty;
            short nuevoEstado = Constantes.Clientes.Estados.VISITA_TELEFONICA;
            List<Cliente> contactos = await servicio.BuscarContactos(db, cliente.Empresa, cliente.Cliente, cliente.Contacto);
            List<string> vendedoresContacto = VendedoresContactosCliente(contactos);

            // NestoAPI#424: el estado que se compara es el del CLIENTE, no el del vendedor.
            // Funcionaba por casualidad porque ambos catálogos usan el 9 para "telefónico".
            if (clienteDB.Estado != Constantes.Clientes.Estados.VISITA_TELEFONICA)
            {

                var vendedoresQueRecibenClientes = await servicio.VendedoresQueRecibenClientes();

                int diaVendedor = servicio.Hoy().Minute % vendedoresQueRecibenClientes.Count;
                nuevoVendedor = vendedoresQueRecibenClientes.Contains(clienteDB.Vendedor) ?
                    clienteDB.Vendedor :
                    vendedoresQueRecibenClientes.ElementAt(diaVendedor);

                if (nuevoVendedor == vendedoresQueRecibenClientes.ElementAt(diaVendedor))
                {
                    var vendedoresContactoTelefonicos = vendedoresContacto.Intersect(vendedoresQueRecibenClientes);
                    if (vendedoresContactoTelefonicos.FirstOrDefault() != null)
                    {
                        nuevoVendedor = vendedoresContactoTelefonicos.First();
                    }
                }
            }
            string vendedorPeluqueria = string.Empty;
            short estadoPeluqueria = Constantes.Clientes.Estados.VISITA_PRESENCIAL;
            List<string> vendedoresPresenciales = await servicio.VendedoresPresenciales();

            // Se lo quita un comercial de estética telefónico
            // NestoAPI#424: mismo caso que arriba — clienteDB.Estado es un estado de CLIENTE.
            if (cliente.VendedorEstetica == Constantes.Vendedores.VENDEDOR_GENERAL && clienteDB.Vendedor != Constantes.Vendedores.VENDEDOR_GENERAL && clienteDB.Estado == Constantes.Clientes.Estados.VISITA_TELEFONICA)
            {
                nuevoVendedor = Constantes.Vendedores.VENDEDOR_GENERAL;
                SeguimientoCliente seguimiento = await servicio.BuscarSeguimiento(cliente.Empresa, cliente.Cliente, contactoSeguimiento ?? cliente.Contacto).ConfigureAwait(false);
                if (seguimiento != null && !string.IsNullOrEmpty(seguimiento.Comentarios))
                {
                    bool soloEstetica = CultureInfo.InvariantCulture.CompareInfo.IndexOf(seguimiento.Comentarios, "solo estetica", CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
                    bool soloPeluqueria = CultureInfo.InvariantCulture.CompareInfo.IndexOf(seguimiento.Comentarios, "solo peluqueria", CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
                    bool esteticaYPeluqueria = CultureInfo.InvariantCulture.CompareInfo.IndexOf(seguimiento.Comentarios, "estetica y peluqueria", CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
                    bool pasarANulo = CultureInfo.InvariantCulture.CompareInfo.IndexOf(seguimiento.Comentarios, "pasar a nulo", CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
                    if (soloEstetica)
                    {
                        nuevoEstado = Constantes.Clientes.Estados.SIN_ACCION_COMERCIAL_SOLO_ESTETICA;
                    }
                    else if (soloPeluqueria)
                    {
                        nuevoEstado = Constantes.Clientes.Estados.SIN_ACCION_COMERCIAL_SOLO_PELUQUERIA;
                    }
                    else if (esteticaYPeluqueria)
                    {
                        nuevoEstado = Constantes.Clientes.Estados.SIN_ACCION_COMERCIAL_ESTETICA_Y_PELUQUERIA;
                    }
                    else if (pasarANulo)
                    {
                        // NestoAPI#476: con pendientes o deuda no se anula; ValidationException -> 400.
                        await GuardiaAnulacionCliente.ExigirAnulable(db, clienteDB.Empresa, clienteDB.Nº_Cliente, clienteDB.Contacto).ConfigureAwait(false);
                        nuevoEstado = Constantes.Clientes.Estados.NULO;
                    }
                    else
                    {
                        throw new Exception("Debe especificar en el texto del seguimiento algún texto que ayude a determinar a qué estado se debe pasar el cliente");
                    }
                }
            }

            // Se lo quita un comercial de estética (presencial o telefónico)
            if (cliente.VendedorEstetica == Constantes.Vendedores.VENDEDOR_GENERAL && clienteDB.Vendedor != Constantes.Vendedores.VENDEDOR_GENERAL)
            {
                if (clienteDB.VendedoresClienteGrupoProductoes == null ||
                    clienteDB.VendedoresClienteGrupoProductoes
                        .SingleOrDefault(v => v.GrupoProducto == Constantes.Productos.GRUPO_PELUQUERIA)?
                        .Vendedor?.Trim() == Constantes.Vendedores.VENDEDOR_GENERAL ||
                    clienteDB.VendedoresClienteGrupoProductoes
                        .SingleOrDefault(v => v.GrupoProducto == Constantes.Productos.GRUPO_PELUQUERIA)?
                        .Vendedor?.Trim() == clienteDB.Vendedor)
                {
                    vendedorPeluqueria = nuevoVendedor;
                    estadoPeluqueria = nuevoEstado;
                }

                clienteDB.Vendedor = nuevoVendedor;
                clienteDB.Estado = nuevoEstado;

                contactos = contactos.Where(c => c.Estado == Constantes.Clientes.Estados.COMISIONA_SIN_VISITA).ToList();
                foreach (Cliente contacto in contactos.Where(c => c.Vendedor == clienteDB.Vendedor || !vendedoresPresenciales.Contains(c.Vendedor)))
                {
                    contacto.Vendedor = nuevoVendedor;
                    contacto.Usuario = cliente.Usuario;
                    clientesModificados.Add(contacto);
                }
            }

            // Se lo quita un comercial de peluquería
            if (cliente.VendedorPeluqueria == Constantes.Vendedores.VENDEDOR_GENERAL)
            {
                vendedoresPresenciales = vendedoresPresenciales.Where(v => !v.Equals(clienteDB.VendedoresClienteGrupoProductoes?.FirstOrDefault().Vendedor)).ToList();
                if (vendedoresPresenciales.Contains(clienteDB.Vendedor))
                {
                    vendedorPeluqueria = Constantes.Vendedores.VENDEDOR_GENERAL;
                }
                else
                {
                    vendedoresContacto = vendedoresContacto.Where(v => v != clienteDB.VendedoresClienteGrupoProductoes?.FirstOrDefault().Vendedor).ToList();
                    bool tieneVendedorPresencialEnContactos = vendedoresContacto.Intersect(vendedoresPresenciales).Any();
                    bool noTieneNingunVendedorEnContactos = vendedoresContacto.All(v => v == Constantes.Vendedores.VENDEDOR_GENERAL || v == nuevoVendedor);
                    vendedorPeluqueria = tieneVendedorPresencialEnContactos ? Constantes.Vendedores.VENDEDOR_GENERAL : nuevoVendedor;
                    if (clienteDB.Vendedor == Constantes.Vendedores.VENDEDOR_GENERAL && !tieneVendedorPresencialEnContactos)
                    {
                        clienteDB.Vendedor = nuevoVendedor;
                        clienteDB.Estado = Constantes.Clientes.Estados.VISITA_TELEFONICA;
                        clienteDB.Usuario = cliente.Usuario;
                    }
                    if (tieneVendedorPresencialEnContactos)
                    {
                        foreach (Cliente contacto in contactos)
                        {
                            var vendedorPeluqueriaContacto = contacto.VendedoresClienteGrupoProductoes.FirstOrDefault();
                            if (vendedorPeluqueriaContacto != null)
                            {
                                vendedorPeluqueriaContacto.Vendedor = Constantes.Vendedores.VENDEDOR_GENERAL;
                                contacto.Usuario = cliente.Usuario;
                                clientesModificados.Add(contacto);
                            }
                        }
                    }
                    if (noTieneNingunVendedorEnContactos)
                    {
                        foreach (Cliente contacto in contactos)
                        {
                            contacto.Vendedor = nuevoVendedor;
                            contacto.Usuario = cliente.Usuario;
                            var vendedorPeluqueriaContacto = contacto.VendedoresClienteGrupoProductoes.FirstOrDefault();
                            if (vendedorPeluqueriaContacto != null)
                            {
                                vendedorPeluqueriaContacto.Vendedor = nuevoVendedor;
                                vendedorPeluqueriaContacto.Usuario = cliente.Usuario;
                                clientesModificados.Add(contacto);
                            }
                        }
                    }
                }
            }

            // Si no existe el vendedor de peluquería y lo necesitamos, lo creamos
            if (vendedorPeluqueria != string.Empty)
            {
                if (clienteDB.VendedoresClienteGrupoProductoes.SingleOrDefault(v => v.GrupoProducto == Constantes.Productos.GRUPO_PELUQUERIA) != null)
                {
                    clienteDB.VendedoresClienteGrupoProductoes.SingleOrDefault(v => v.GrupoProducto == Constantes.Productos.GRUPO_PELUQUERIA).Vendedor = vendedorPeluqueria;
                    clienteDB.VendedoresClienteGrupoProductoes.SingleOrDefault(v => v.GrupoProducto == Constantes.Productos.GRUPO_PELUQUERIA).Estado = estadoPeluqueria;
                    clienteDB.VendedoresClienteGrupoProductoes.SingleOrDefault(v => v.GrupoProducto == Constantes.Productos.GRUPO_PELUQUERIA).Usuario = cliente.Usuario;
                }
                else
                {
                    clienteDB.VendedoresClienteGrupoProductoes.Add(new VendedorClienteGrupoProducto
                    {
                        GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA,
                        Vendedor = vendedorPeluqueria,
                        Usuario = cliente.Usuario
                    });
                }
            }

            // Sugerencia 1691: si este camino lo anula («pasar a nulo»), se queda en el genérico, venga de la rama que venga (hoy ya lo
            // hace la rama del telefónico, pero la regla es UNA para todos los caminos).
            clienteDB.Vendedor = ReglaVendedorContactoAnulado.VendedorQueQueda(estadoAnterior, clienteDB.Estado, clienteDB.Vendedor);
            // Y sus filas de peluquería también (las que haya, incluida la que se acabe de crear arriba como siempre)
            _ = ReglaVendedorContactoAnulado.AplicarAGrupos(estadoAnterior, clienteDB.Estado, clienteDB.VendedoresClienteGrupoProductoes, cliente.Usuario);

            clienteDB.Usuario = cliente.Usuario;

            clientesModificados.Add(clienteDB);

            return clientesModificados;
        }

        private List<string> VendedoresContactosCliente(List<Cliente> contactos)
        {
            List<string> vendedoresGrupo = contactos.SelectMany(v => v.VendedoresClienteGrupoProductoes).Select(c => c.Vendedor).ToList();
            var todosVendedores = contactos.Select(c => c.Vendedor).Union(vendedoresGrupo).Distinct();
            return todosVendedores.ToList();
        }

        public async Task<Cliente> PrepararClienteModificar(ClienteCrear clienteModificar, NVEntities db)
        {
            // GUARDA #388 (21/08/26): igual que al crear — modificar la ficha tampoco puede
            // dejar el nombre de relleno que debía haber traído el censo de la AEAT.
            ValidarNombreFiscal(clienteModificar.Nombre, exigirNombre: false);

            Cliente clienteDB = await servicio.BuscarCliente(db, clienteModificar.Empresa, clienteModificar.Cliente, clienteModificar.Contacto);
            if (clienteDB == null)
            {
                throw new Exception(string.Format("Bad request: no existe el cliente {0}/{1}/{2}", clienteModificar.Empresa, clienteModificar.Cliente, clienteModificar.Contacto));
            }

            // Factura CV2600877 (Carlos 21/12/26): la ficha PRINCIPAL es la de los datos fiscales de las facturas; sin nombre no se puede
            // facturar (ReglaDatosFiscalesParaFacturar). No se deja guardar vacía. Las demás fichas, como antes.
            string motivoNombre = Clientes.ReglaNombreFichaPrincipal.MotivoModificar(clienteDB.ClientePrincipal, clienteModificar.Nombre,
                clienteModificar.Cliente, clienteModificar.Contacto);
            if (motivoNombre != null)
            {
                throw new ValidationException(motivoNombre);
            }

            //test estado 5 -> 0 o 9
            if ((string.IsNullOrWhiteSpace(clienteDB.CIF_NIF) && !string.IsNullOrWhiteSpace(clienteModificar.Nif)) ||
                ((clienteDB.Estado == Constantes.Clientes.Estados.PRIMERA_VISITA) && !string.IsNullOrWhiteSpace(clienteDB.CIF_NIF)))
            {
                short? estadoAntes = clienteDB.Estado;
                clienteDB.Estado = clienteDB.Vendedore.Estado == Constantes.Vendedores.ESTADO_VENDEDOR_TELEFONICO ?
                    Constantes.Clientes.Estados.VISITA_TELEFONICA : Constantes.Clientes.Estados.VISITA_PRESENCIAL;
                // NestoAPI#716 (2.2): el porqué se anota tras guardar (la fila la crea el trigger), en ModificarCliente.
                motivoCambioEstadoPendiente = clienteDB.Estado != estadoAntes ? Clientes.MotivoCambioEstadoCliente.ALTA_CON_NIF : null;
            }

            // Retención por NIF incorrecto, punto I (16/12/26): un NIF sin formato español con el país en España se rechaza (400) si cambian
            // el NIF o el país; con otros datos de una ficha antigua, nada. Y, si cambian, sus pedidos retenidos por el NIF se liberan tras guardar.
            string motivoNifPais = !clienteDB.ClientePrincipal ? null : Clientes.ReglaNifPaisFicha.MotivoModificar(clienteDB.CIF_NIF, clienteDB.Pais, clienteModificar.Nif, clienteModificar.Pais,
                global::NestoAPI.Infraestructure.PedidosVenta.Retencion.InterruptorRetencionNif.Encendido());
            if (motivoNifPais != null)
            {
                throw new ValidationException(motivoNifPais);
            }
            liberarRetencionNifPendiente = Clientes.ReglaNifPaisFicha.CambiaNifOPais(clienteDB.CIF_NIF, clienteDB.Pais, clienteModificar.Nif, clienteModificar.Pais);
            // test se rellenan los datos y el CIF sobre todo
            clienteDB.CIF_NIF = clienteModificar.Nif;
            // NestoAPI#471: los días de servir solo se pisan si el DTO los trae (y bien formados)
            string diasDespues = GestorDiasEnServir.AplicarCambio(clienteDB.DiasEnServir, clienteModificar.DiasEnServir);
            // NestoAPI#541: cerrar un día con pedidos ya en picking se rechaza hasta que el usuario acepte
            // avisar a almacén; el correo se manda después de guardar (ModificarCliente).
            avisoAlmacenPendiente = CambioDiasEnServirConPicking.Comprobar(clienteDB, diasDespues,
                () => db.LinPedidoVtas.Where(l => l.Empresa == clienteDB.Empresa && l.Nº_Cliente == clienteDB.Nº_Cliente && l.Contacto == clienteDB.Contacto).ToList(),
                clienteModificar.ConfirmarDiasEnServirConPicking, clienteModificar.Usuario);
            clienteDB.DiasEnServir = diasDespues;
            // NestoAPI#355: solo se pisa el país si el DTO trae uno (la ficha comercial y otros
            // llamantes que aún no envían país no deben blanquear el que ya tenga el cliente).
            if (!string.IsNullOrWhiteSpace(clienteModificar.Pais))
            {
                clienteDB.Pais = clienteModificar.Pais.Trim().ToUpper();
            }
            clienteDB.Nombre = clienteModificar.Nombre;
            direccionAnteriorPendiente = clienteDB.Dirección; // NestoAPI#874: para saber si la dirección cambia
            clienteDB.Dirección = clienteModificar.Direccion;
            // NestoAPI#596: si el CP cambia, se graba canónico («4480 670» -> «4480-670», «8850» en
            // España -> «08850»). Si el usuario no lo ha tocado se deja como está: lo que ya hay en la
            // BD lo limpia el script del paso 4, no una edición de otro campo (hay CPs de 4 cifras de
            // Bélgica o Suiza en fichas con país ES que no deben convertirse en uno español).
            // Incidencia 1762 (Carlos 22/12/26): el código postal es del país de la DIRECCIÓN (el que se elige junto a ella), que puede
            // no ser el país fiscal de la ficha (39292: ficha ES, dirección en Berlín, CP 13156). Sin él, el de la ficha, como siempre.
            // El país fiscal (clienteDB.Pais) no se toca aquí.
            string paisDireccion = ReglaPaisDireccion.Decidir(clienteModificar.PaisDireccion, clienteDB.Pais);
            if (clienteDB.CodPostal?.Trim() != clienteModificar.CodigoPostal?.Trim())
            {
                clienteModificar.CodigoPostal = await CodigoPostalParaGuardar(clienteModificar.Empresa, clienteModificar.CodigoPostal, paisDireccion).ConfigureAwait(false);
            }
            // Aquí hay que modificar la población y la provincia si el código postal ha cambiado
            if (clienteDB.CodPostal?.Trim() != clienteModificar.CodigoPostal)
            {
                CodigoPostal cp = await servicio.BuscarCodigoPostal(clienteModificar.Empresa, clienteModificar.CodigoPostal).ConfigureAwait(false);
                if (cp == null)
                {
                    // NestoAPI#376 (extranjero) y NestoAPI#821 (español con la dirección de Google): se crea;
                    // español sin verificar → ArgumentException «No existe el código postal X. Elija...».
                    // Incidencia 1762 (23/12/26): con la empresa TAL COMO la tiene la ficha leída (con su relleno), no la del DTO: si no,
                    // Entity Framework no ve que la ficha depende del código postal nuevo y escribe antes la ficha (FK_Clientes_CódigosPostales).
                    cp = (await AsegurarCodigoPostal(db, EmpresaParaCodigoPostalNuevo(clienteDB), clienteModificar.CodigoPostal, clienteModificar.Poblacion, clienteModificar.Provincia, paisDireccion, clienteModificar.DireccionVerificada, clienteModificar.Direccion).ConfigureAwait(false)).CodigoPostal;
                    // Incidencia 1540: si el CP de Google no existía y CartoCiudad dio otro que sí, la ficha lleva ese.
                    clienteModificar.CodigoPostal = cp.Número?.Trim() ?? clienteModificar.CodigoPostal;
                }
                // #409: en un CP extranjero la tabla puede no tener población/provincia (se crean
                // en blanco a propósito); si el DTO las trae, mandan las del DTO. Antes el cliente
                // heredaba el placeholder del CP recién creado y perdía las que había tecleado.
                bool preferirLasDelDto = EsPaisExtranjero(paisDireccion);
                clienteDB.Población = preferirLasDelDto && !string.IsNullOrWhiteSpace(clienteModificar.Poblacion)
                    ? Truncar(clienteModificar.Poblacion.ToUpper().Trim(), 30)
                    : Truncar(cp.Descripción, 30);
                clienteDB.Provincia = preferirLasDelDto && !string.IsNullOrWhiteSpace(clienteModificar.Provincia)
                    ? Truncar(clienteModificar.Provincia.ToUpper().Trim(), 30)
                    : cp.Provincia;
            }
            clienteDB.CodPostal = clienteModificar.CodigoPostal?.Trim();
            clienteDB.Teléfono = clienteModificar.Telefono;
            clienteDB.Vendedor = clienteModificar.VendedorEstetica;
            clienteDB.Comentarios = clienteModificar.Comentarios;
            clienteDB.ComentarioPicking = clienteModificar.ComentariosPicking;
            clienteDB.ComentarioRuta = clienteModificar.ComentariosRuta;

            if (clienteDB.CondPagoClientes != null && clienteDB.CondPagoClientes.Count > 0 && (
                clienteDB.CondPagoClientes.OrderBy(c => c.ImporteMínimo).First().PlazosPago.Trim() != clienteModificar.PlazosPago.Trim() ||
                clienteDB.CondPagoClientes.OrderBy(c => c.ImporteMínimo).First().FormaPago.Trim() != clienteModificar.FormaPago.Trim()))
            {
                CondPagoCliente condPagoNueva = new CondPagoCliente
                {
                    Empresa = clienteModificar.Empresa,
                    Nº_Cliente = clienteModificar.Cliente,
                    Contacto = clienteModificar.Contacto,
                    PlazosPago = clienteModificar.PlazosPago,
                    FormaPago = clienteModificar.FormaPago,
                    ImporteMínimo = 0
                };
                CondPagoCliente condPagoActual = clienteDB.CondPagoClientes.OrderBy(c => c.ImporteMínimo).First();
                _ = clienteDB.CondPagoClientes.Remove(condPagoActual);
                clienteDB.CondPagoClientes.Add(condPagoNueva);
            }


            if (clienteModificar.FormaPago == Constantes.FormasPago.RECIBO_BANCARIO && !string.IsNullOrWhiteSpace(clienteModificar.Iban))
            {
                Iban iban = new Iban(clienteModificar.Iban);
                bool esElMismoIban = false;
                //CCC cccEncontrado = await servicio.BuscarIban(clienteModificar.Empresa, clienteModificar.Cliente, iban).ConfigureAwait(false);
                if (clienteDB.CCC1 != null &&
                clienteDB.CCC1.Pais == iban.Pais &&
                clienteDB.CCC1.DC_IBAN == iban.DigitoControlPais &&
                clienteDB.CCC1.Entidad == iban.Entidad &&
                clienteDB.CCC1.Oficina == iban.Oficina &&
                clienteDB.CCC1.DC == iban.DigitoControl &&
                clienteDB.CCC1.Nº_Cuenta == iban.NumeroCuenta)
                {
                    // TODO: permitir modificar IBAN, pero ponerlo en estado "en poder del vendedor"
                    //throw new Exception("El IBAN no se puede modificar. Debe hacerlo administración cuando tenga el mandato firmado en su poder.");
                    esElMismoIban = true;
                }

                // TODO: hacer test que si añado iban a uno que no tiene, me deja
                if (!esElMismoIban && !string.IsNullOrWhiteSpace(clienteModificar.Iban))
                {
                    // 1. mirar si existe pero no está puesto en ficha y ponerlo
                    CCC cccEncontrado = await servicio.BuscarIban(db, clienteModificar.Empresa, clienteModificar.Cliente, clienteModificar.Contacto, iban).ConfigureAwait(false);
                    if (cccEncontrado == null)
                    {
                        cccEncontrado = await servicio.BuscarIban(db, clienteModificar.Empresa, clienteModificar.Cliente, iban).ConfigureAwait(false);
                    }
                    if (cccEncontrado != null)
                    {
                        if (cccEncontrado.Contacto?.Trim() == clienteModificar.Contacto?.Trim())
                        {
                            clienteDB.CCC = cccEncontrado.Número;
                            if (cccEncontrado.Estado == Constantes.Clientes.Estados.NULO)
                            {
                                bool recuperado = await servicio.RecuperarCCC(cccEncontrado);
                                if (!recuperado)
                                {
                                    throw new Exception("No se pudo recuperar el CCC");
                                }
                            }
                        }
                        else
                        {
                            // crear el CCC en el contacto
                            CCC nuevoCCC = new CCC
                            {
                                //Cliente1 = clienteDB, 
                                Empresa = clienteDB.Empresa,
                                Cliente = clienteDB.Nº_Cliente,
                                Contacto = clienteDB.Contacto,
                                Número = cccEncontrado.Número,
                                Pais = iban.Pais,
                                DC_IBAN = iban.DigitoControlPais,
                                Entidad = iban.Entidad,
                                Oficina = iban.Oficina,
                                DC = iban.DigitoControl,
                                Nº_Cuenta = iban.NumeroCuenta,
                                Estado = cccEncontrado.Estado,
                                Secuencia = cccEncontrado.Secuencia,
                                Usuario = clienteModificar.Usuario
                            };

                            /*
                            //db.Entry(nuevoCCC).State = EntityState.Added;
                            //clienteDB.CCC1 = nuevoCCC;
                            nuevoCCC.Clientes.Add(clienteDB);
                            db.Entry(nuevoCCC).State = EntityState.Detached;
                            //clienteDB.CCCs.Add(nuevoCCC);
                            clienteDB.CCC = nuevoCCC.Número;
                            //clienteDB.CCC = cccEncontrado.Número;
                            */
                            bool creado = await servicio.CrearCCC(nuevoCCC).ConfigureAwait(false);
                            if (!creado)
                            {
                                throw new Exception("No se pudo crear el CCC");
                            }
                            clienteDB.CCC = nuevoCCC.Número;
                        }
                    }
                    else
                    {
                        // 2. cc. crearlo -> Comentar y hacer test
                        CCC nuevoCCC = new CCC
                        {
                            //Cliente1 = clienteDB, 
                            Empresa = clienteDB.Empresa,
                            Cliente = clienteDB.Nº_Cliente,
                            Contacto = clienteDB.Contacto,
                            Número = (await servicio.MayorCCC(clienteModificar.Empresa, clienteModificar.Cliente).ConfigureAwait(false) + 1).ToString(),
                            Pais = iban.Pais,
                            DC_IBAN = iban.DigitoControlPais,
                            Entidad = iban.Entidad,
                            Oficina = iban.Oficina,
                            DC = iban.DigitoControl,
                            Nº_Cuenta = iban.NumeroCuenta,
                            Estado = Constantes.Clientes.EstadosMandatos.EN_PODER_DEL_CLIENTE,
                            Secuencia = Constantes.Clientes.SECUENCIA_POR_DEFECTO,
                            Usuario = clienteModificar.Usuario
                        };

                        bool creado = await servicio.CrearCCC(nuevoCCC).ConfigureAwait(false);
                        if (!creado)
                        {
                            throw new Exception("No se pudo crear el CCC");
                        }
                        clienteDB.CCC = nuevoCCC.Número;
                    }
                }
            }



            // Sugerencia 1687: los números de TODAS las que había (también las que se borran ahora: no se reutiliza el número de una que
            // se borra en esta misma petición) y el borrado sobre una copia (quitar mientras se recorre por índice se saltaba la siguiente).
            // Sin lista (null) no se toca ninguna persona: antes daba un error; borrarlas todas sería peor.
            var personasPeticion = clienteModificar.PersonasContacto ?? new List<PersonaContactoDTO>();
            var numerosUsados = clienteDB.PersonasContactoClientes.Select(p => p.Número).ToList();
            foreach (PersonaContactoCliente personaQuitada in clienteModificar.PersonasContacto == null ? new List<PersonaContactoCliente>() : Clientes.ReglaPersonasContactoModificar.ABorrar(clienteDB.PersonasContactoClientes.ToList(), personasPeticion))
            {
                _ = clienteDB.PersonasContactoClientes.Remove(personaQuitada);
            }

            // personas de contacto
            foreach (var persona in personasPeticion)
            {
                bool encontrada = persona.Numero > 0;
                PersonaContactoCliente personaEncontrada = null;
                if (encontrada)
                {
                    personaEncontrada = clienteDB.PersonasContactoClientes.FirstOrDefault(p => p.Número.Trim() == persona.Numero.ToString());
                    encontrada = personaEncontrada != null;
                }

                if (!encontrada)
                {
                    // Sugerencia 1687: una fila en blanco (sin nombre ni correo) no se crea, como en el alta.
                    if (Clientes.ReglaPersonasContactoModificar.EsFilaEnBlanco(persona))
                    {
                        continue;
                    }
                    // Sugerencia 1687: el máximo NUMÉRICO + 1 (antes, como texto: «9» ganaba a «10» y se repetía el número).
                    string numeroNuevo = Clientes.ReglaPersonasContactoModificar.SiguienteNumero(numerosUsados).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    numerosUsados.Add(numeroNuevo);
                    PersonaContactoCliente personaContacto = new PersonaContactoCliente
                    {
                        Empresa = clienteDB.Empresa,
                        Cliente = clienteDB,
                        Número = numeroNuevo,
                        Cargo = persona.FacturacionElectronica ? Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO : Constantes.Clientes.CARGO_POR_DEFECTO,
                        Nombre = persona.Nombre,
                        CorreoElectrónico = NestoAPI.Infraestructure.Facturas.GestorFacturas.CorreosSinSaltos(persona.CorreoElectronico),
                        EnviarBoletin = true,
                        Estado = 0,
                        Usuario = clienteModificar.Usuario
                    };
                    clienteDB.PersonasContactoClientes.Add(personaContacto);
                }
                else
                {
                    if (persona.Nombre?.Trim() != personaEncontrada.Nombre?.Trim())
                    {
                        personaEncontrada.Nombre = persona.Nombre;
                    }
                    // 29/12/26 (cliente 14040): dos correos pegados con un salto de línea se guardan en una línea
                    if (NestoAPI.Infraestructure.Facturas.GestorFacturas.CorreosSinSaltos(persona.CorreoElectronico)?.Trim() != personaEncontrada.CorreoElectrónico?.Trim())
                    {
                        personaEncontrada.CorreoElectrónico = NestoAPI.Infraestructure.Facturas.GestorFacturas.CorreosSinSaltos(persona.CorreoElectronico);
                    }
                    if (persona.FacturacionElectronica && personaEncontrada.Cargo != Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO)
                    {
                        personaEncontrada.Cargo = Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO;
                    }
                    if (!persona.FacturacionElectronica && personaEncontrada.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO)
                    {
                        personaEncontrada.Cargo = Constantes.Clientes.CARGO_POR_DEFECTO;
                    }
                }
            }

            return clienteDB;
        }

        public Task<Cliente> PrepararClienteCrear(ClienteCrear clienteCrear, NVEntities db)
            => PrepararClienteCrear(clienteCrear, db, null);

        /// <param name="contactoForzado">Alta con dirección de entrega (19/11/26): el número del contacto de entrega, que no se puede
        /// pedir a la BD porque el principal aún no está guardado. Null = el siguiente libre (lo de siempre).</param>
        internal async Task<Cliente> PrepararClienteCrear(ClienteCrear clienteCrear, NVEntities db, string contactoForzado)
        {
            // GUARDA #388 (21/08/26): con el certificado de la AEAT caducado, el wizard de una
            // persona jurídica manda el nombre de relleno ("UNDEFINED") esperando la razón
            // social del censo. Sin esta guarda se daba de alta un cliente llamado UNDEFINED.
            // Va aquí, en el último punto antes de grabar, para que proteja a TODOS los clientes
            // (Nesto, NestoApp) sin depender de que estén actualizados.
            ValidarNombreFiscal(clienteCrear.Nombre);

            // Nesto#555: alumna (estado 10) o público final (estado 8), las dos con vendedor NV: lo decide la API, no el cliente.
            _ = Clientes.AltaClienteEspecial.Aplicar(clienteCrear);

            string contacto = contactoForzado ?? await servicio.CalcularSiguienteContacto(clienteCrear.Empresa, clienteCrear.Cliente);

            if (clienteCrear.Nif != null && clienteCrear.Nif.Trim() == string.Empty)
            {
                clienteCrear.Nif = null;
            }

            var vendedoresTelefono = await servicio.VendedoresTelefonicos().ConfigureAwait(false);
            if (clienteCrear.Estado == Constantes.Clientes.Estados.VISITA_PRESENCIAL && vendedoresTelefono.Contains(clienteCrear.VendedorEstetica))
            {
                clienteCrear.Estado = Constantes.Clientes.Estados.VISITA_TELEFONICA;
            }

            // NestoAPI#596: el CP se graba canónico («4480 670» -> «4480-670», «8850» en España -> «08850»).
            string paisCliente = string.IsNullOrWhiteSpace(clienteCrear.Pais) ? "ES" : clienteCrear.Pais.Trim().ToUpper();
            // Retención por NIF incorrecto, punto I (16/12/26): un NIF sin formato español con el país en España (o sin país) no se da de alta:
            // se pide el país que expidió el documento (así un cliente extranjero sale EXTRANJERO y no INCORRECTO). Sin NIF, como siempre.
            string motivoNifPais = clienteCrear.EsContacto ? null : Clientes.ReglaNifPaisFicha.MotivoAlta(clienteCrear.Nif, paisCliente,
                global::NestoAPI.Infraestructure.PedidosVenta.Retencion.InterruptorRetencionNif.Encendido());
            if (motivoNifPais != null)
            {
                throw new ValidationException(motivoNifPais);
            }
            // Incidencia 1762 (Carlos 23/12/26): también en el alta el código postal es del país de la DIRECCIÓN si viene (ficha
            // española con la dirección en el extranjero); sin él, el fiscal, como siempre. El país de la ficha sigue siendo el fiscal.
            string paisDireccionAlta = Clientes.ReglaPaisDireccion.Decidir(clienteCrear.PaisDireccion, paisCliente);
            clienteCrear.CodigoPostal = await CodigoPostalParaGuardar(Constantes.Empresas.EMPRESA_POR_DEFECTO, clienteCrear.CodigoPostal, paisDireccionAlta).ConfigureAwait(false);

            Cliente cliente = new Cliente
            {
                Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Nº_Cliente = clienteCrear.Cliente,
                Contacto = contacto,

                AlbaranValorado = true,
                CIF_NIF = clienteCrear.Nif,
                // NestoAPI#355: país ISO-2; sin indicar = ES (default de la casa para el histórico).
                Pais = paisCliente,
                ClientePrincipal = !clienteCrear.EsContacto,
                CodPostal = clienteCrear.CodigoPostal?.Trim(),
                Comentarios = clienteCrear.Comentarios,
                ComentarioPicking = clienteCrear.ComentariosPicking,
                ComentarioRuta = clienteCrear.ComentariosRuta,
                ContactoBonificacion = contacto,
                ContactoCobro = contacto,
                ContactoDefecto = contacto,
                DiasEnServir = GestorDiasEnServir.AplicarCambio(null, clienteCrear.DiasEnServir),
                Dirección = clienteCrear.Direccion,
                Estado = clienteCrear.Estado,
                Grupo = Constantes.Clientes.GRUPO_POR_DEFECTO,
                IVA = Constantes.Empresas.IVA_POR_DEFECTO,
                Nombre = clienteCrear.Nombre?.ToUpper(),
                PeriodoFacturación = Constantes.Pedidos.PERIODO_FACTURACION_NORMAL,
                Población = clienteCrear.Poblacion,
                // Sugerencia 1276 (16/11/26): la columna admite 30; una provincia más larga tumbaba el alta entera
                Provincia = Truncar(clienteCrear.Provincia?.Trim(), 30),
                Ruta = clienteCrear.Ruta,
                ServirJunto = true,
                Teléfono = clienteCrear.Telefono,
                Vendedor = clienteCrear.VendedorEstetica,
                Usuario = clienteCrear.Usuario
            };

            if (!string.IsNullOrWhiteSpace(cliente.CodPostal))
            {
                // NestoAPI#821: también los españoles (se crean solo con la dirección de Google; si no,
                // ArgumentException «No existe el código postal X...» en vez del choque con la FK al guardar).
                // NestoAPI#403: la navegación se cuelga SOLO si el código postal hay que crearlo, para
                // que EF sepa que debe insertarlo ANTES que el cliente. Si ya existía basta con el FK
                // escalar (cliente.CodPostal), que ya está puesto y apunta a una fila real.
                //
                // Colgar el CP existente reventaba de otra forma: EF propaga los valores de clave del
                // principal al dependiente, y ese CP viene de la BD con el padding de char(3)
                // ("1  "), así que cliente.Empresa pasaba de "1" a "1  " DESPUÉS de que
                // CondPagoCliente hubiera copiado el "1". Al guardar, la fila entraba bien pero el
                // fixup posterior de EF fallaba con "A referential integrity constraint violation
                // occurred" y el usuario veía un error en un alta que SÍ se había hecho (caso real:
                // cliente 41864 de Enrique, 24/08/26).
                (CodigoPostal codigoPostal, bool esNuevo) = await AsegurarCodigoPostal(
                    db, cliente.Empresa, cliente.CodPostal, cliente.Población, cliente.Provincia, paisDireccionAlta, clienteCrear.DireccionVerificada, clienteCrear.Direccion).ConfigureAwait(false);
                // Incidencia 1540: si el CP de Google no existía y CartoCiudad dio otro que sí, la ficha lleva ese.
                if (!esNuevo && !string.IsNullOrWhiteSpace(codigoPostal?.Número) && !EsPaisExtranjero(paisDireccionAlta))
                {
                    cliente.CodPostal = codigoPostal.Número.Trim();
                }
                if (esNuevo)
                {
                    cliente.CódigosPostales = codigoPostal;
                }
            }

            if (clienteCrear.Peluqueria && !clienteCrear.Estetica)
            {
                clienteCrear.VendedorPeluqueria = clienteCrear.VendedorPeluqueria ?? cliente.Vendedor;
                clienteCrear.VendedorEstetica = Constantes.Vendedores.VENDEDOR_GENERAL;
                cliente.Vendedor = Constantes.Vendedores.VENDEDOR_GENERAL;
            }

            if (clienteCrear.Peluqueria && clienteCrear.VendedorPeluqueria != null && clienteCrear.VendedorPeluqueria != clienteCrear.VendedorEstetica)
            {
                cliente.VendedoresClienteGrupoProductoes.Add(new VendedorClienteGrupoProducto
                {
                    Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Cliente = clienteCrear.Cliente,
                    Contacto = contacto,
                    Vendedor = clienteCrear.Peluqueria ? clienteCrear.VendedorPeluqueria : Constantes.Vendedores.VENDEDOR_GENERAL,
                    GrupoProducto = Constantes.Productos.GRUPO_PELUQUERIA,
                    Usuario = clienteCrear.Usuario
                });
            }

            int i = 1;
            foreach (PersonaContactoDTO personaCrear in clienteCrear.PersonasContacto.Where(p => !string.IsNullOrEmpty(p.Nombre) || !string.IsNullOrEmpty(p.CorreoElectronico)))
            {
                PersonaContactoCliente persona = new PersonaContactoCliente
                {
                    Empresa = cliente.Empresa,
                    Cliente = cliente,
                    Número = i++.ToString(),
                    Cargo = personaCrear.FacturacionElectronica ? Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO : Constantes.Clientes.CARGO_POR_DEFECTO,
                    Nombre = personaCrear.Nombre,
                    CorreoElectrónico = NestoAPI.Infraestructure.Facturas.GestorFacturas.CorreosSinSaltos(personaCrear.CorreoElectronico),
                    EnviarBoletin = true,
                    Estado = 0,
                    Saludo = SaludoDesdeNombre(personaCrear.Nombre), // 09/11/26: char(15); con el nombre entero fallaba el alta
                    Usuario = clienteCrear.Usuario
                };
                cliente.PersonasContactoClientes.Add(persona);
            }

            CondPagoCliente condicionesPago = new CondPagoCliente
            {
                Empresa = cliente.Empresa,
                Cliente = cliente,
                ImporteMínimo = 0,
                FormaPago = clienteCrear.FormaPago,
                PlazosPago = clienteCrear.PlazosPago
            };
            cliente.CondPagoClientes.Add(condicionesPago);

            if (clienteCrear.FormaPago == Constantes.FormasPago.RECIBO_BANCARIO && clienteCrear.Iban != null && !string.IsNullOrEmpty(clienteCrear.Iban))
            {
                CCC ccc = new CCC
                {
                    Empresa = cliente.Empresa,
                    Cliente1 = cliente,
                    Número = "1",
                    Pais = clienteCrear.Iban.Substring(0, 2),
                    DC_IBAN = clienteCrear.Iban.Substring(2, 2),
                    Entidad = clienteCrear.Iban.Substring(5, 4),
                    Oficina = clienteCrear.Iban.Substring(10, 4),
                    DC = clienteCrear.Iban.Substring(15, 2),
                    Nº_Cuenta = clienteCrear.Iban.Substring(17, 2)
                    + clienteCrear.Iban.Substring(20, 4)
                    + clienteCrear.Iban.Substring(25, 4),
                    Estado = Constantes.Clientes.EstadosMandatos.EN_PODER_DEL_CLIENTE,
                    Secuencia = Constantes.Clientes.SECUENCIA_POR_DEFECTO,
                    Usuario = clienteCrear.Usuario
                };
                cliente.CCCs.Add(ccc);
            }

            return cliente;
        }


        /// <summary>
        /// Nesto#490 / Nesto#340: el mandato SEPA sale de QuestPDF (GeneradorPdfMandatoSepa).
        /// NestoAPI#735: desde el 29/10/26 MotorPdfMandatoSepa estaba en QuestPDF para todos y sin quejas;
        /// se quitan el RDLC (MandatoCoreSEPA.rdlc) y el ReportViewer: ya no hay motor que elegir.
        /// </summary>
        public ByteArrayContent MandatoEnPDF(List<Mandato> mandatos)
        {
            return CrearGeneradorMandato().GenerarPdf(mandatos);
        }

        /// <summary>NestoAPI#735: para los tests (que no vayan a internet a por el logo).</summary>
        internal Func<GeneradorPdfMandatoSepa> CrearGeneradorMandato { get; set; } = () => new GeneradorPdfMandatoSepa();

        /// <summary>NestoAPI#874: la Dirección 2 de un contacto por el servicio (null sin ella, sin columnas o si falla). Nunca lanza.</summary>
        internal async Task<string> LeerDireccion2Contacto(Cliente ficha)
        {
            try
            {
                Dictionary<string, Clientes.Direccion2Contacto> filas = await servicio.LeerDireccion2Clientes(ficha.Empresa?.Trim(), new[] { ficha.Nº_Cliente?.Trim() }).ConfigureAwait(false);
                return Clientes.Direccion2ClienteSql.ParaPublicar(filas, ficha.Nº_Cliente, ficha.Contacto).Direccion2;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Clientes #874] No se ha podido leer la dirección 2 de {ficha.Nº_Cliente?.Trim()}/{ficha.Contacto?.Trim()}: {ex.Message}", ex));
                return null;
            }
        }

        public async Task<Mandato> LeerMandato(string empresa, string cliente, string contacto, string ccc)
        {
            Cliente clienteDB = await servicio.BuscarCliente(empresa, cliente, contacto).ConfigureAwait(false);
            if (clienteDB == null)
            {
                throw new NotFoundException($"No existe el cliente {empresa}/{cliente}/{contacto}");
            }
            CCC cccDB = await servicio.BuscarCCC(empresa, cliente, contacto, ccc).ConfigureAwait(false);
            // 03/11/26 (ELMAH 12:22): sin la cuenta saltaba un NullReference al montar el mandato
            if (cccDB == null)
            {
                throw new NotFoundException($"El cliente {empresa}/{cliente}/{contacto} no tiene la cuenta bancaria «{ccc}»: no se puede generar el mandato");
            }

            Mandato mandato = new Mandato
            {
                Referencia = $"{empresa}/{cliente}/{ccc}",
                IdentificadorAcreedor = "ESA78368255",
                NombreAcreedor = "Nueva Visión, S.A.",
                DireccionAcreedor = "C/ Río Tiétar, 11, nave",
                CodigoPostalAcreedor = "28119",
                PoblacionAcreedor = "Algete",
                ProvinciaAcreedor = "Madrid",
                PaisAcreedor = "España",
                NombreDeudor = clienteDB.Nombre?.Trim() ?? string.Empty,
                DireccionDeudor = Clientes.DireccionCompletaCliente.ParaFiscal(clienteDB.Dirección, await LeerDireccion2Contacto(clienteDB).ConfigureAwait(false)) ?? string.Empty, // NestoAPI#874 (4a)
                CodigoPostalDeudor = clienteDB.CodPostal?.Trim() ?? string.Empty,
                PoblacionDeudor = clienteDB.Población?.Trim() ?? string.Empty,
                ProvinciaDeudor = clienteDB.Provincia?.Trim() ?? string.Empty,
                PaisDeudor = "España",
                Iban = new Iban($"{cccDB.Pais}{cccDB.DC_IBAN}{cccDB.Entidad}{cccDB.Oficina}{cccDB.DC}{cccDB.Nº_Cuenta}"),
                SwiftBic = cccDB.BIC,
                PersonaFirmante = !string.IsNullOrWhiteSpace(clienteDB.CIF_NIF) && "0123456789XY".Contains(clienteDB.CIF_NIF.Trim().Substring(0, 1)) ? clienteDB.Nombre : string.Empty
            };

            return mandato;
        }

        public async Task<List<ClienteProbabilidadVenta>> BuscarClientesPorProbabilidadVenta(string vendedor, int numeroClientes, string tipoInteraccion, string grupoSubgrupo = "")
        {
            // NestoAPI#603 c3b: el mismo modelo (y el mismo zip) que las sugerencias de contacto, con la entrada nueva
            // calculada como en el entrenamiento. La consulta no se cachea aquí (como antes): quien acaba de ser contactado
            // tiene que salir del filtro de 7 días.
            DateTime ahora = DateTime.Now;
            List<HistorialContacto> historiales = await Task.Run(() => new RepositorioFeaturesContactoSql().Leer(vendedor, ahora.Date)).ConfigureAwait(false);
            List<ClientePuntuadoAntiguo> mejoresClientes = PuntuarParaEndpointAntiguo(historiales, ahora, tipoInteraccion, grupoSubgrupo, numeroClientes,
                entradas => ModeloContacto.Puntuar(entradas));

            // Preparar lista de clientes con probabilidad de venta
            List<ClienteProbabilidadVenta> clientesProbabilidadVenta = new List<ClienteProbabilidadVenta>();

            // Recorrer cada cliente y obtener datos adicionales de la base de datos
            foreach (var item in mejoresClientes)
            {
                // Dividir el ClienteId para obtener Cliente y Contacto
                string[] clienteParts = item.ClienteId.Split('/');
                string clienteId = clienteParts[0];   // Cliente
                string contacto = clienteParts.Length > 1 ? clienteParts[1] : string.Empty; // Contacto

                // Obtener datos del cliente desde la base de datos (similar al método GetCliente)
                var clienteEncontrado = await servicio.BuscarCliente(Constantes.Empresas.EMPRESA_POR_DEFECTO, clienteId, contacto);

                if (clienteEncontrado != null)
                {
                    // Crear un ClienteProbabilidadVenta y asignar la probabilidad
                    ClienteProbabilidadVenta clienteProbabilidad = new ClienteProbabilidadVenta
                    {
                        albaranValorado = clienteEncontrado.AlbaranValorado,
                        cadena = clienteEncontrado.Cadena?.Trim(),
                        ccc = clienteEncontrado.CCC?.Trim(),
                        cifNif = clienteEncontrado.CIF_NIF?.Trim(),
                        cliente = clienteEncontrado.Nº_Cliente.Trim(),
                        clientePrincipal = clienteEncontrado.ClientePrincipal,
                        codigoPostal = clienteEncontrado.CodPostal?.Trim(),
                        comentarioPicking = clienteEncontrado.ComentarioPicking,
                        comentarioRuta = clienteEncontrado.ComentarioRuta,
                        comentarios = clienteEncontrado.Comentarios,
                        contacto = clienteEncontrado.Contacto.Trim(),
                        copiasAlbaran = clienteEncontrado.NºCopiasAlbarán,
                        copiasFactura = clienteEncontrado.NºCopiasFactura,
                        direccion = clienteEncontrado.Dirección?.Trim(),
                        empresa = clienteEncontrado.Empresa.Trim(),
                        estado = clienteEncontrado.Estado,
                        grupo = clienteEncontrado.Grupo,
                        iva = clienteEncontrado.IVA,
                        mantenerJunto = clienteEncontrado.MantenerJunto,
                        noComisiona = clienteEncontrado.NoComisiona,
                        nombre = clienteEncontrado.Nombre?.Trim(),
                        periodoFacturacion = clienteEncontrado.PeriodoFacturación,
                        poblacion = clienteEncontrado.Población?.Trim(),
                        provincia = clienteEncontrado.Provincia?.Trim(),
                        ruta = clienteEncontrado.Ruta,
                        servirJunto = clienteEncontrado.ServirJunto,
                        telefono = clienteEncontrado.Teléfono,
                        vendedor = clienteEncontrado.Vendedor,
                        web = clienteEncontrado.Web,
                        Probabilidad = item.Probabilidad,
                        DiasDesdeUltimaInteraccion = item.DiasDesdeUltimaInteraccion,
                        DiasDesdeUltimoPedido = item.DiasDesdeUltimoPedido
                    };

                    // Agregar el cliente a la lista final
                    clientesProbabilidadVenta.Add(clienteProbabilidad);
                }
            }

            return clientesProbabilidadVenta;
        }

        /// <summary>NestoAPI#603 c3b: un cliente puntuado para GetClientesProbabilidadVenta.</summary>
        internal class ClientePuntuadoAntiguo
        {
            public string ClienteId { get; set; }
            public float Probabilidad { get; set; }
            /// <summary>Días desde el último rapport Estado 0 sin pedido (cualquier tipo); 9999 si no hay.</summary>
            public int DiasDesdeUltimaInteraccion { get; set; }
            /// <summary>La feature del modelo (1000 si no hay pedido en 24 meses).</summary>
            public int DiasDesdeUltimoPedido { get; set; }
        }

        internal const int DIAS_MINIMOS_DESDE_INTERACCION_ANTIGUO = 7;
        internal const int DIAS_MINIMOS_DESDE_PEDIDO_ANTIGUO = 6;
        internal const int SIN_INTERACCION_ANTIGUO = 9999;

        /// <summary>
        /// NestoAPI#603 c3b: lo que hacía el endpoint antiguo, con la entrada nueva: filtro fijo de salida (≥ 7 días desde la
        /// última interacción y ≥ 6 desde el último pedido), el grupo/subgrupo pisado en todas, y los <paramref name="numero"/>
        /// de más probabilidad.
        /// </summary>
        internal static List<ClientePuntuadoAntiguo> PuntuarParaEndpointAntiguo(IEnumerable<HistorialContacto> historiales, DateTime ahora,
            string tipoInteraccion, string grupoSubgrupo, int numero, Func<IList<ModeloContactoEntrada>, List<float>> puntuar)
        {
            var candidatos = historiales
                .Select(h => new
                {
                    Entrada = CalculadoraFeaturesContacto.Calcular(h, ahora, NormalizarTipoInteraccion(tipoInteraccion)),
                    DiasInteraccion = h.UltimaInteraccion.HasValue ? (ahora.Date - h.UltimaInteraccion.Value.Date).Days : SIN_INTERACCION_ANTIGUO
                })
                .Where(c => c.DiasInteraccion >= DIAS_MINIMOS_DESDE_INTERACCION_ANTIGUO && c.Entrada.DiasDesdeUltimoPedido >= DIAS_MINIMOS_DESDE_PEDIDO_ANTIGUO)
                .ToList();
            if (!candidatos.Any())
            {
                return new List<ClientePuntuadoAntiguo>();
            }
            List<ModeloContactoEntrada> entradas = ModeloContacto.ConGrupoSubgrupo(candidatos.Select(c => c.Entrada), grupoSubgrupo);
            List<float> probabilidades = puntuar(entradas);
            return candidatos
                .Select((c, i) => new ClientePuntuadoAntiguo
                {
                    ClienteId = c.Entrada.ClienteId,
                    Probabilidad = probabilidades[i],
                    DiasDesdeUltimaInteraccion = c.DiasInteraccion,
                    DiasDesdeUltimoPedido = (int)c.Entrada.DiasDesdeUltimoPedido
                })
                .OrderByDescending(c => c.Probabilidad)
                .Take(numero)
                .ToList();
        }

        /// <summary>El tipo de interacción por defecto del modelo es la llamada.</summary>
        internal static string NormalizarTipoInteraccion(string tipoInteraccion)
        {
            return string.IsNullOrEmpty(tipoInteraccion) || tipoInteraccion == "Teléfono" ? "Llamada" : tipoInteraccion;
        }

        public async Task<Cliente> ModificarCliente(ClienteCrear clienteCrear, NVEntities db)
        {
            Cliente cliente = new Cliente();
            try
            {
                cliente = await PrepararClienteModificar(clienteCrear, db);

                // NestoAPI#874 (corte 2): la Dirección 2 con la MISMA regla que el alta; se exige solo si cambia la dirección (y con
                // ExigirDireccion2Alta = 1). Antes de guardar nada: si no vale, 400 y la BD no se toca.
                Clientes.DecisionDireccion2Modificar direccion2 = Clientes.Direccion2Cliente.ParaModificar(clienteCrear, direccionAnteriorPendiente,
                    ExigirDireccion2Alta(clienteCrear.Empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO));
                if (!direccion2.Valida)
                {
                    throw new ValidationException(direccion2.Motivo);
                }

                // NestoAPI#544 (a): transferencia a plazo exige correo de cobros (detrás de interruptor).
                // Va ANTES de marcar nada como modificado y de guardar: si se rechaza, no se toca la BD.
                string motivoCobros = MotivoRechazoSinCorreoCobros(clienteCrear.FormaPago, clienteCrear.PlazosPago,
                    cliente.PersonasContactoClientes, ExigirCorreoCobrosTransferencia(clienteCrear.Empresa));
                if (motivoCobros != null)
                {
                    throw new ValidationException(motivoCobros);
                }

                db.Entry(cliente).State = EntityState.Modified;

                // NestoAPI#874: la Dirección 2 NUEVA en la sesión de SQL para el correo «Cambios de Dirección» de trgClientesUpd
                using (Clientes.Direccion2EnSesion.Seguro(() => direccion2.Accion == Clientes.DecisionDireccion2Modificar.Acciones.Guardar
                    ? PonerDireccion2EnSesion(db, Clientes.Direccion2EnSesion.Entradas(new[] { (cliente, direccion2.Direccion2) }))
                    : null))
                {
                    _ = await db.SaveChangesAsync();
                }
                if (cliente.CCCs.Count != 0 && cliente.CCC == null)
                {
                    cliente.CCC1 = cliente.CCCs.FirstOrDefault();
                    _ = await db.SaveChangesAsync();
                }
                // NestoAPI#874: se escribe DESPUÉS de guardar la ficha y ANTES de publicar a Odoo (el mensaje la lleva)
                GuardarDireccion2Modificada(db, cliente, direccion2);

                // NestoAPI#716 (2.2): si PrepararClienteModificar cambió el estado (alta que completa el NIF), su porqué.
                if (motivoCambioEstadoPendiente != null && cliente.Estado.HasValue)
                {
                    _ = Clientes.RegistroMotivoCambioEstado.Anotar(db, cliente.Empresa, cliente.Nº_Cliente, cliente.Contacto, cliente.Estado.Value,
                        motivoCambioEstadoPendiente, null, clienteCrear.Usuario);
                }

                // Publicar evento de sincronización
                await PublicarClienteSincronizar(cliente);

                EnviarAvisoAlmacenPendiente(cliente);
                if (liberarRetencionNifPendiente)
                {
                    // Retención por NIF incorrecto (16/12/26): con el NIF o el país cambiados, sus pedidos retenidos por el NIF se revisan ya
                    global::NestoAPI.Infraestructure.PedidosVenta.Retencion.RetencionNifJobsService.EncolarLiberacion(cliente.Nº_Cliente);
                }
                return cliente;
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!ClienteExists(db, cliente.Empresa, cliente.Nº_Cliente, cliente.Contacto))
                {
                    throw new NotFoundException();
                }
                throw;
            }
            catch (Exception ex)
            {
                throw ex;
            }
            finally
            {
                avisoAlmacenPendiente = null;
                motivoCambioEstadoPendiente = null;
                liberarRetencionNifPendiente = false;
                direccionAnteriorPendiente = null;
            }
        }

        /// <summary>NestoAPI#874 (corte 2): la dirección que tenía la ficha antes de modificarla (la deja PrepararClienteModificar).</summary>
        private string direccionAnteriorPendiente;

        /// <summary>Para los tests (no tienen BD): cómo se escribe la Dirección 2 al modificar. Por defecto, Direccion2ClienteSql.</summary>
        internal Action<NVEntities, Cliente, Clientes.DecisionDireccion2Modificar> GuardarDireccion2Modificada { get; set; } = (db, cliente, decision) =>
        {
            if (decision.Accion == Clientes.DecisionDireccion2Modificar.Acciones.Guardar)
            {
                _ = Clientes.Direccion2ClienteSql.Guardar(db, cliente, decision.Direccion2);
            }
            else if (decision.Accion == Clientes.DecisionDireccion2Modificar.Acciones.Quitar)
            {
                _ = Clientes.Direccion2ClienteSql.Quitar(db, cliente);
            }
        };

        /// <summary>NestoAPI#541: el cambio ya está guardado; que falle el correo no lo deshace, pero se registra.</summary>
        internal void EnviarAvisoAlmacenPendiente(Cliente cliente)
        {
            if (avisoAlmacenPendiente == null)
            {
                return;
            }
            bool enviado;
            try
            {
                enviado = ServicioCorreo.EnviarCorreoSMTP(avisoAlmacenPendiente);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Días de servir #541] No se ha podido avisar a almacén del cliente {cliente.Nº_Cliente?.Trim()}/{cliente.Contacto?.Trim()}: {ex.Message}", ex));
                return;
            }
            if (!enviado)
            {
                ElmahHelper.Log(new Exception($"[Días de servir #541] El correo a almacén del cliente {cliente.Nº_Cliente?.Trim()}/{cliente.Contacto?.Trim()} no se ha enviado."));
            }
        }

        public async Task<Cliente> CrearCliente(ClienteCrear clienteCrear, NVEntities db)
        {
            Cliente cliente = new Cliente();
            try
            {
                // Alta con dirección de entrega distinta (19/11/26): solo en un cliente nuevo y con las dos direcciones.
                string motivoEntrega = Clientes.AltaConDireccionEntrega.MotivoNoAdmitida(clienteCrear);
                if (motivoEntrega != null)
                {
                    throw new ValidationException(motivoEntrega);
                }

                ContadorGlobal contador;
                if (!clienteCrear.EsContacto)
                {
                    // Issue #223: al crear un cliente nuevo, saltar los números ya ocupados
                    // (p.ej. creados por "Nesto viejo" u otro sistema que no pasa por NestoAPI),
                    // para no acabar creando un contacto del cliente equivocado.
                    contador = db.ContadoresGlobales.SingleOrDefault();
                    (clienteCrear.Cliente, contador.Clientes) = CalcularNumeroClienteLibre(
                        contador.Clientes,
                        numero => db.Clientes.Any(c => c.Nº_Cliente == numero));
                }

                // Issue #263: la coherencia de NIF es UNIVERSAL (antes solo se validaba en la
                // rama EsContacto=true). La carrera de dos altas casi simultáneas metía la
                // segunda por la rama de cliente nuevo con el MISMO número recién asignado,
                // saltándose la validación: acababa como contacto 1 de OTRA entidad fiscal
                // (casos reales 41094/41639). Con número nuevo de verdad no hay NIF previo y
                // la validación pasa sin coste.
                ValidarNifContactoCoincideConCliente(db, clienteCrear);

                if (clienteCrear.Empresa == null)
                {
                    clienteCrear.Empresa = Constantes.Empresas.EMPRESA_POR_DEFECTO;
                }

                // NestoAPI#499 (dirección elegida de Google) y NestoAPI#874 («¿Qué es?» y número propio); ValidationException → 400.
                ValidacionDireccionAlta direccionValidada = await ValidarDireccionAlta(clienteCrear).ConfigureAwait(false);
                if (direccionValidada.Motivo != null)
                {
                    throw new ValidationException(direccionValidada.Motivo);
                }

                // Alta con dirección de entrega distinta (19/11/26): la segunda dirección pasa por las MISMAS reglas, antes de tocar nada.
                ValidacionDireccionAlta entregaValidada = null;
                if (clienteCrear.DireccionEntrega != null)
                {
                    entregaValidada = await ValidarDireccionAlta(Clientes.AltaConDireccionEntrega.ContactoDeEntrega(clienteCrear)).ConfigureAwait(false);
                    if (entregaValidada.Motivo != null)
                    {
                        throw new ValidationException(Clientes.AltaConDireccionEntrega.DeLaEntrega(entregaValidada.Motivo));
                    }
                }

                cliente = await PrepararClienteCrear(clienteCrear, db);

                // NestoAPI#544 (a): transferencia a plazo exige correo de cobros (detrás de interruptor;
                // ValidationException → 400 en PostCliente). Antes de añadir nada al contexto.
                string motivoCobros = MotivoRechazoSinCorreoCobros(clienteCrear.FormaPago, clienteCrear.PlazosPago,
                    cliente.PersonasContactoClientes, ExigirCorreoCobrosTransferencia(clienteCrear.Empresa));
                if (motivoCobros != null)
                {
                    throw new ValidationException(motivoCobros);
                }

                // Issue #263: guarda dura — nunca dos ClientePrincipal bajo el mismo número.
                // Cubre el doble-submit con el MISMO NIF (que la coherencia de NIF no caza):
                // el segundo alta se crea como contacto normal en vez de romper los
                // SingleOrDefault(ClientePrincipal) de media aplicación.
                if (cliente.ClientePrincipal &&
                    db.Clientes.Any(c => c.Empresa == cliente.Empresa && c.Nº_Cliente == cliente.Nº_Cliente && c.ClientePrincipal))
                {
                    cliente.ClientePrincipal = false;
                }

                if (entregaValidada != null)
                {
                    return await GuardarConDireccionEntrega(clienteCrear, cliente, direccionValidada, entregaValidada, db).ConfigureAwait(false);
                }

                _ = db.Clientes.Add(cliente);

                // NestoAPI#874 (42154/0): la Dirección 2 en la sesión de SQL para el correo que manda trgClientesUpd en el INSERT
                using (Clientes.Direccion2EnSesion.Seguro(() => PonerDireccion2EnSesion(db, Clientes.Direccion2EnSesion.Entradas(new[] { (cliente, direccionValidada?.Direccion2) }))))
                {
                    await GuardarFichaNueva(cliente, db).ConfigureAwait(false);
                }
                GuardarDatosDelAlta(db, cliente, clienteCrear, direccionValidada);

                await PublicarClienteSincronizar(cliente);

                return cliente;
            }
            catch (DbUpdateException)
            {
                if (ClienteExists(db, cliente.Empresa, cliente.Nº_Cliente, cliente.Contacto))
                {
                    throw new ConflictException();
                }
                throw;
            }
            catch (DbEntityValidationException ex)
            {
                var error = ex.EntityValidationErrors
                    .FirstOrDefault()?.ValidationErrors
                    .FirstOrDefault();

                if (error != null)
                {
                    throw new ValidationException(error.ErrorMessage);
                }
                throw;
            }
        }

        /// <summary>Lo que dicen las reglas de una dirección del alta (la fiscal o la de entrega): el motivo del 400 o lo que se guarda.</summary>
        internal sealed class ValidacionDireccionAlta
        {
            public string Motivo { get; set; }
            public Clientes.ResultadoDireccion2 Direccion2 { get; set; }
            public Clientes.ResultadoNumeroPropio NumeroPropio { get; set; }
        }

        /// <summary>
        /// El núcleo de las reglas de una dirección del alta, el mismo para la fiscal y para la de entrega (19/11/26): NestoAPI#499
        /// (elegida de Google, con su interruptor), NestoAPI#874 («¿Qué es?», con su interruptor, y el número propio comprobado con Google).
        /// </summary>
        internal async Task<ValidacionDireccionAlta> ValidarDireccionAlta(ClienteCrear alta)
        {
            string empresa = alta.Empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO;
            string motivoDireccion = MotivoRechazoDireccionNoVerificada(alta, ExigirDireccionVerificadaAlta(empresa));
            if (motivoDireccion != null)
            {
                return new ValidacionDireccionAlta { Motivo = motivoDireccion };
            }
            Clientes.ResultadoDireccion2 direccion2 = Clientes.Direccion2Cliente.ParaDireccion(alta, ExigirDireccion2Alta(empresa));
            if (!direccion2.Valida)
            {
                return new ValidacionDireccionAlta { Motivo = direccion2.Motivo };
            }
            Clientes.ResultadoNumeroPropio numeroPropio = await ComprobarNumeroPropio(alta).ConfigureAwait(false);
            return new ValidacionDireccionAlta { Motivo = numeroPropio.Motivo, Direccion2 = direccion2, NumeroPropio = numeroPropio };
        }

        /// <summary>Guarda una ficha recién añadida al contexto y, si tiene cuenta, la deja como la suya (dos guardados, NestoAPI#462).</summary>
        private static async Task GuardarFichaNueva(Cliente cliente, NVEntities db)
        {
            _ = await db.SaveChangesAsync();
            if (cliente.CCCs.Count != 0 && cliente.CCC == null)
            {
                cliente.CCC1 = cliente.CCCs.FirstOrDefault();
                _ = await db.SaveChangesAsync();
            }
        }

        /// <summary>Lo que se apunta de una ficha ya guardada, fuera del EDMX (best-effort, nunca lanza).</summary>
        private static void GuardarDatosDelAlta(NVEntities db, Cliente cliente, ClienteCrear alta, ValidacionDireccionAlta direccion)
        {
            // NestoAPI#716 (2.3): fecha, usuario y aplicación del alta (columnas fuera del EDMX; best-effort).
            _ = Clientes.DatosAltaCliente.Registrar(db, cliente, alta.Usuario, alta.AplicacionAlta, DateTime.Now);
            // NestoAPI#874: Dirección 2 y tipo de lugar (columnas fuera del EDMX; sin el script, ELMAH una vez y sigue).
            _ = Clientes.Direccion2ClienteSql.Guardar(db, cliente, direccion.Direccion2);
            // NestoAPI#874: número que Google no encuentra y el usuario confirmó: rastro en Modificaciones para medirlo y revisarlo.
            if (direccion.NumeroPropio?.ConfirmadoSinGoogle == true)
            {
                _ = Clientes.Direccion2ClienteSql.RegistrarNumeroSinGoogle(db, cliente, alta.Numero, alta.Usuario);
            }
        }

        /// <summary>
        /// NestoAPI#874 (42154/0): cómo se deja la Dirección 2 en la sesión de SQL antes del INSERT (para el correo de trgClientesUpd). Los tests
        /// lo cambian; por defecto, <see cref="Clientes.Direccion2EnSesion.Poner"/>.
        /// </summary>
        internal Func<NVEntities, IReadOnlyList<KeyValuePair<string, string>>, IDisposable> PonerDireccion2EnSesion { get; set; }
            = Clientes.Direccion2EnSesion.Poner;

        /// <summary>Para los tests (no tienen BD): cómo se abre la transacción del alta con dirección de entrega.</summary>
        internal Func<NVEntities, Clientes.ITransaccionAltaCliente> AbrirTransaccionAlta { get; set; }
            = db => new Clientes.TransaccionAltaClienteEf(db.Database.BeginTransaction());

        /// <summary>
        /// Alta con dirección de entrega distinta (19/11/26): el principal (ya preparado) y el contacto de entrega en UNA transacción; si
        /// algo falla, no queda ninguno. El contacto de entrega es un alta de contacto de las de siempre (PrepararClienteCrear con
        /// EsContacto), con su número reservado por delante. El ContactoDefecto del principal pasa a ser el de entrega (la entrega por
        /// defecto); ContactoCobro y ContactoBonificacion siguen siendo el principal. Se publican los dos (primero el principal) al acabar.
        /// Todo lo que lee la BD por fuera de este contexto (siguiente contacto, códigos postales, vendedores) se lee ANTES del primer
        /// guardado: dentro de la transacción esa otra conexión esperaría a las filas sin confirmar.
        /// </summary>
        private async Task<Cliente> GuardarConDireccionEntrega(ClienteCrear clienteCrear, Cliente principal, ValidacionDireccionAlta direccionPrincipal,
            ValidacionDireccionAlta direccionEntrega, NVEntities db)
        {
            // Con lo del principal ya preparado (estado, vendedores, NIF y CP en su forma final): lo hereda tal cual.
            ClienteCrear altaEntrega = Clientes.AltaConDireccionEntrega.ContactoDeEntrega(clienteCrear);
            altaEntrega.Cliente = principal.Nº_Cliente;
            Cliente entrega = await PrepararClienteCrear(altaEntrega, db, Clientes.AltaConDireccionEntrega.SiguienteContacto(principal.Contacto)).ConfigureAwait(false);
            entrega.ClientePrincipal = false;
            Clientes.AltaConDireccionEntrega.CompartirCodigoPostalNuevo(db, principal, entrega);

            using (Clientes.ITransaccionAltaCliente transaccion = AbrirTransaccionAlta(db))
            {
                // NestoAPI#874: las Direcciones 2 en la sesión (la de la transacción) para el correo del disparador en los INSERT
                using (Clientes.Direccion2EnSesion.Seguro(() => PonerDireccion2EnSesion(db, Clientes.Direccion2EnSesion.Entradas(new[]
                    { (principal, direccionPrincipal?.Direccion2), (entrega, direccionEntrega?.Direccion2) }))))
                {
                    _ = db.Clientes.Add(principal);
                    await GuardarFichaNueva(principal, db).ConfigureAwait(false);
                    _ = db.Clientes.Add(entrega);
                    await GuardarFichaNueva(entrega, db).ConfigureAwait(false);
                }

                // Con las dos fichas ya guardadas (FK_Clientes_Clientes: el ContactoDefecto tiene que existir).
                principal.ContactoDefecto = entrega.Contacto;
                _ = await db.SaveChangesAsync().ConfigureAwait(false);

                GuardarDatosDelAlta(db, principal, clienteCrear, direccionPrincipal);
                GuardarDatosDelAlta(db, entrega, altaEntrega, direccionEntrega);

                transaccion.Commit();
            }

            principal.ContactoEntrega = entrega.Contacto?.Trim();

            await PublicarClienteSincronizar(principal);
            await PublicarClienteSincronizar(entrega);

            return principal;
        }

        public async Task PublicarClienteSincronizar(Cliente cliente, string source = "Nesto", string usuario = null)
        {
            // NestoAPI#874 (corte 3): publicación suelta (alta, modificación…): la Dirección 2 se lee de nuevo, nunca de la memoria
            OlvidarDireccion2();
            // NestoAPI#498: publicación suelta de un cliente, así que se calculan sus fechas aquí.
            // Quien publica muchos (carga inicial, job de Nesto_sync) las calcula antes de una vez
            // con LeerFechasCompras y usa la otra sobrecarga.
            Dictionary<string, FechasComprasCliente> fechas = await LeerFechasCompras(new[] { cliente.Nº_Cliente }).ConfigureAwait(false);
            await PublicarClienteSincronizar(cliente, CalculoFechasComprasCliente.Buscar(fechas, cliente.Nº_Cliente), source, usuario).ConfigureAwait(false);
        }

        public Task<Dictionary<string, FechasComprasCliente>> LeerFechasCompras(IEnumerable<string> clientes)
        {
            return servicio.LeerFechasCompras(clientes);
        }

        public Task PublicarClienteSincronizar(Cliente cliente, FechasComprasCliente fechasCompras, string source = "Nesto", string usuario = null)
            => PublicarClienteSincronizar(cliente, fechasCompras, source, usuario, null);

        /// <summary>NestoAPI#623: con <paramref name="completar"/> se añaden campos opcionales al mensaje antes de publicarlo
        /// (el embudo de Odoo, odoo-custom-addons#45, añade así los del bloque).</summary>
        public async Task PublicarClienteSincronizar(Cliente cliente, FechasComprasCliente fechasCompras, string source, string usuario, Action<ClienteSyncMessage> completar)
        {
            // NestoAPI#498: Odoo VACÍA el campo si llega null (odoo-custom-addons#3), así que no se
            // publica nunca sin las fechas calculadas: sin fechas, borraríamos las que ya tiene.
            if (fechasCompras == null)
            {
                throw new ArgumentNullException(nameof(fechasCompras),
                    "Las fechas de compras del cliente son obligatorias: si viajan a null, Odoo borra las que tiene");
            }

            var personasContacto = cliente.PersonasContactoClientes
                .Where(p => p.Empresa.Trim() == Constantes.Empresas.EMPRESA_POR_DEFECTO && p.Estado >= 0)
                .Select(p => new PersonaContactoSyncDTO
                {
                    Id = p.Número?.Trim(),
                    Nombre = p.Nombre?.Trim(),
                    CorreoElectronico = p.CorreoElectrónico?.Trim(),
                    Telefonos = p.Teléfono?.Trim(),
                    Cargo = p.Cargo,
                    // odoo-custom-addons#45: false = baja expresa (el embudo no le escribe)
                    EnviarBoletin = p.EnviarBoletin
                })
                .ToList();

            string vendedorPeluqueria = await VendedorPeluqueriaParaPublicar(cliente).ConfigureAwait(false);
            (string direccion2, string tipoLugar) = await Direccion2ParaPublicar(cliente).ConfigureAwait(false);

            // Obtener email del vendedor. Si Vendedore está cargado (por Include) usamos su Mail;
            // si no, consulta al servicio. NestoAPI#504: un Mail en blanco NO es "resuelto" (antes el
            // Trim() lo dejaba en "" y se saltaba la consulta).
            string mailVendedor = cliente.Vendedore?.Mail;
            if (string.IsNullOrWhiteSpace(mailVendedor) && !string.IsNullOrWhiteSpace(cliente.Vendedor))
            {
                mailVendedor = await servicio.ObtenerEmailVendedor(
                    cliente.Empresa?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    cliente.Vendedor?.Trim()
                );
            }
            string vendedorEmail = VendedorEmailParaPublicar(cliente.Vendedor, mailVendedor);
            if (vendedorEmail == null)
            {
                Console.WriteLine($"   ⚠️ NestoAPI#504: el vendedor '{cliente.Vendedor?.Trim()}' del cliente {cliente.Nº_Cliente?.Trim()}-{cliente.Contacto?.Trim()} " +
                    "no tiene Mail en Vendedores: el mensaje viaja SIN VendedorEmail para que Odoo no le quite el vendedor. Rellenar el Mail.");
            }

            // Log para rastrear de dónde viene cada publicación
            var personasInfo = personasContacto.Any()
                ? string.Join(", ", personasContacto.Select(p => $"Id={p.Id} ({p.Nombre})"))
                : "ninguna";
            string usuarioInfo = !string.IsNullOrWhiteSpace(usuario) ? $", Usuario={usuario}" : "";
            Console.WriteLine($"📤 Publicando mensaje: Cliente {cliente.Nº_Cliente?.Trim()}-{cliente.Contacto?.Trim()}, Source={source}{usuarioInfo}, PersonasContacto=[{personasInfo}]");

            // Publicar evento de sincronización
            var message = new ClienteSyncMessage
            {
                Tabla = "Clientes",
                Source = source,
                Usuario = usuario,
                Nif = cliente.CIF_NIF?.Trim(),
                Cliente = cliente.Nº_Cliente?.Trim(),
                Contacto = cliente.Contacto?.Trim(),
                ClientePrincipal = cliente.ClientePrincipal,
                Nombre = cliente.Nombre?.Trim(),
                Direccion = cliente.Dirección?.Trim(),
                Direccion2 = direccion2,
                TipoLugar = tipoLugar,
                CodigoPostal = cliente.CodPostal?.Trim(),
                Poblacion = cliente.Población?.Trim(),
                Provincia = cliente.Provincia?.Trim(),
                Telefono = cliente.Teléfono?.Trim(),
                Comentarios = cliente.Comentarios?.Trim(),
                Vendedor = cliente.Vendedor?.Trim(),
                VendedorEmail = vendedorEmail,
                VendedorPeluqueria = vendedorPeluqueria,
                Estado = cliente.Estado,
                FechaPrimerPresupuesto = fechasCompras.FechaPrimerPresupuesto,
                FechaPrimerPedido = fechasCompras.FechaPrimerPedido,
                FechaUltimoPedido = fechasCompras.FechaUltimoPedido,
                PersonasContacto = personasContacto
            };

            completar?.Invoke(message);

            // Pasar el objeto directamente - GooglePubSubEventPublisher se encarga de serializar
            await _sincronizacionEventWrapper.PublishSincronizacionEventAsync("sincronizacion-tablas", message);
        }

        // NestoAPI#874 (corte 3): las filas del último cliente leído. Quien publica todos los contactos de un cliente seguidos (el job de
        // Nesto_sync, la carga de un vendedor) hace UNA consulta por cliente, no una por contacto. La publicación suelta la olvida antes.
        private string direccion2DelCliente;
        private Dictionary<string, Clientes.Direccion2Contacto> direccion2Filas;

        internal void OlvidarDireccion2()
        {
            direccion2DelCliente = null;
            direccion2Filas = null;
        }

        /// <summary>
        /// NestoAPI#874 (corte 3): la Dirección 2 y el tipo de lugar del contacto para el mensaje a Odoo, o (null, null): sin las columnas, sin
        /// Dirección 2 o si falla la lectura (el mensaje sale sin ellos, como antes). Nunca para la publicación.
        /// </summary>
        private async Task<(string Direccion2, string TipoLugar)> Direccion2ParaPublicar(Cliente cliente)
        {
            string numero = cliente?.Nº_Cliente?.Trim();
            if (string.IsNullOrEmpty(numero))
            {
                return (null, null);
            }
            if (!string.Equals(direccion2DelCliente, numero, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    direccion2Filas = await servicio.LeerDireccion2Clientes(cliente.Empresa?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO,
                        new[] { numero }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"   ⚠️ NestoAPI#874: no se ha podido leer la dirección 2 de {numero}; se publica sin ella: {ex.Message}");
                    direccion2Filas = null;
                }
                direccion2DelCliente = numero;
            }
            return Clientes.Direccion2ClienteSql.ParaPublicar(direccion2Filas, numero, cliente.Contacto);
        }

        /// <summary>
        /// odoo-custom-addons#45: el vendedor de peluquería del contacto (VendedoresClienteGrupoProducto, grupo PEL), o null si no
        /// tiene fila (la propiedad no viaja: Odoo no lo toca). Si la navegación viene cargada (Include del job de Nesto_sync), de
        /// ahí; si no, una consulta. Un fallo al leerlo no para la publicación: viaja sin él.
        /// </summary>
        private async Task<string> VendedorPeluqueriaParaPublicar(Cliente cliente)
        {
            string cargado = cliente.VendedoresClienteGrupoProductoes?
                .FirstOrDefault(v => v?.GrupoProducto?.Trim() == Constantes.Productos.GRUPO_PELUQUERIA)?.Vendedor;
            if (!string.IsNullOrWhiteSpace(cargado))
            {
                return cargado.Trim();
            }
            if (string.IsNullOrWhiteSpace(cliente.Nº_Cliente) || string.IsNullOrWhiteSpace(cliente.Contacto))
            {
                return null;
            }
            try
            {
                VendedorClienteGrupoProducto fila = await servicio.BuscarVendedorGrupo(
                    cliente.Empresa?.Trim() ?? Constantes.Empresas.EMPRESA_POR_DEFECTO, cliente.Nº_Cliente.Trim(), cliente.Contacto.Trim(),
                    Constantes.Productos.GRUPO_PELUQUERIA).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(fila?.Vendedor) ? null : fila.Vendedor.Trim();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"   ⚠️ odoo-custom-addons#45: no se ha podido leer el vendedor de peluquería de {cliente.Nº_Cliente?.Trim()}-{cliente.Contacto?.Trim()}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// NestoAPI#623 corte 4: publica a Odoo (nesto_sync) el contacto principal del cliente con su origen y el consentimiento
        /// de comunicaciones del lead (campos opcionales del mensaje, odoo-custom-addons#43). Lo usa la importación de leads de Meta,
        /// tanto al crear el cliente como al ponerle el origen a uno que ya existía.
        /// </summary>
        public async Task PublicarClienteConOrigenSincronizar(string empresa, string cliente, string origen, DateTime fechaOrigen, bool aceptaComunicaciones, string usuario)
        {
            string empresaLimpia = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            string clienteLimpio = cliente?.Trim();
            Cliente clienteDb;
            using (var db = new NVEntities())
            {
                db.Configuration.LazyLoadingEnabled = false;
                db.Configuration.ProxyCreationEnabled = false;
                clienteDb = await db.Clientes.Include(c => c.PersonasContactoClientes)
                    .Where(c => c.Empresa == empresaLimpia && c.Nº_Cliente == clienteLimpio && c.Estado >= 0)
                    .OrderByDescending(c => c.ClientePrincipal).ThenBy(c => c.Contacto)
                    .FirstOrDefaultAsync().ConfigureAwait(false);
            }
            if (clienteDb == null)
            {
                return;
            }
            Dictionary<string, FechasComprasCliente> fechas = await LeerFechasCompras(new[] { clienteDb.Nº_Cliente }).ConfigureAwait(false);
            OlvidarDireccion2();
            await PublicarClienteSincronizar(clienteDb, CalculoFechasComprasCliente.Buscar(fechas, clienteDb.Nº_Cliente), "Nesto", usuario, m =>
            {
                m.Origen = origen?.Trim();
                m.FechaOrigen = fechaOrigen;
                m.AceptaComunicaciones = aceptaComunicaciones;
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// NestoAPI#504: qué <c>VendedorEmail</c> viaja en el mensaje de sincronización. El contrato con
        /// Odoo (odoo-custom-addons#25) y con nuestro propio <c>ClientesSyncHandler</c> es el mismo en
        /// los dos sentidos: <b>propiedad ausente = no tocar el vendedor; "" = sin vendedor</b>.
        /// <list type="bullet">
        /// <item>Sin vendedor o vendedor general (NV): "" → Odoo quita el comercial, que es lo que hay.</item>
        /// <item>Vendedor con Mail: el Mail.</item>
        /// <item>Vendedor SIN Mail en la tabla Vendedores: <c>null</c> → la propiedad no se serializa
        /// (<see cref="Models.Sincronizacion.ClienteSyncMessage.VendedorEmail"/>) y Odoo conserva el que
        /// tenga. Es un dato mal puesto en Vendedores, no una desasignación: antes viajaba null y Odoo
        /// lo leía como "quítalo" (133 clientes desasignados en silencio de abril a septiembre de 2026).</item>
        /// </list>
        /// </summary>
        internal static string VendedorEmailParaPublicar(string vendedor, string mailVendedor)
        {
            string codigo = vendedor?.Trim();
            if (string.IsNullOrEmpty(codigo) || codigo == Constantes.Vendedores.VENDEDOR_GENERAL)
            {
                return string.Empty;
            }
            string mail = mailVendedor?.Trim();
            return string.IsNullOrEmpty(mail) ? null : mail;
        }

        /// <summary>
        /// NestoAPI#499: guardarraíl de servidor para Nesto#480 / NestoApp#180. Si <paramref name="exigir"/>
        /// (parámetro ExigirDireccionVerificadaAlta = "1"), un alta que trae dirección sin que el usuario
        /// la haya elegido de las que propone Google se rechaza. Sin dirección no hay nada que
        /// verificar (contactos de cobro, altas parciales), y con el interruptor apagado nunca se
        /// rechaza: los clientes que aún no mandan el flag lo dejarían a false. Devuelve el motivo del
        /// rechazo o null si el alta puede seguir.
        /// </summary>
        internal static string MotivoRechazoDireccionNoVerificada(ClienteCrear clienteCrear, bool exigir)
        {
            if (!exigir || clienteCrear == null)
            {
                return null;
            }
            if (string.IsNullOrWhiteSpace(clienteCrear.Direccion))
            {
                return null;
            }
            if (clienteCrear.DireccionVerificada)
            {
                return null;
            }
            return "La dirección tiene que elegirse de las que propone Google, no escribirse a mano. " +
                "Busca la dirección y selecciónala en la lista; si Google no la encuentra, avisa para darla de alta desde el Nesto viejo.";
        }

        /// <summary>
        /// NestoAPI#544 (a): un cliente que paga por transferencia a plazo (TRN y plazos distintos de
        /// prepago y contado) recibe las facturas y los avisos de pago por correo: tiene que tener una
        /// persona de contacto activa con correo y cargo Cobros o Factura por correo. Si
        /// <paramref name="exigir"/> (parámetro ExigirCorreoCobrosTransferencia = "1") y no la tiene,
        /// devuelve el motivo del rechazo (400); si no, null. Se evalúa sobre las personas YA
        /// preparadas del cliente (las que van a quedar en la BD), tanto al crear como al modificar.
        /// Con el interruptor apagado nunca rechaza: los clientes que aún no mandan persona de
        /// contacto en el alta seguirían funcionando.
        /// </summary>
        internal static string MotivoRechazoSinCorreoCobros(string formaPago, string plazosPago,
            IEnumerable<PersonaContactoCliente> personas, bool exigir)
        {
            if (!exigir)
            {
                return null;
            }
            string forma = formaPago?.Trim();
            string plazos = plazosPago?.Trim();
            if (!string.Equals(forma, Constantes.FormasPago.TRANSFERENCIA, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrEmpty(plazos)
                || Cobros.SelectorAvisosFacturasVencidas.PLAZOS_EXCLUIDOS.Contains(plazos, StringComparer.OrdinalIgnoreCase))
            {
                return null;
            }
            bool tieneCorreoDeCobros = (personas ?? Enumerable.Empty<PersonaContactoCliente>()).Any(p =>
                p != null
                && p.Estado >= Constantes.Clientes.PersonasContacto.ESTADO_POR_DEFECTO
                && !string.IsNullOrWhiteSpace(p.CorreoElectrónico)
                && (p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_COBROS
                    || p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO));
            if (tieneCorreoDeCobros)
            {
                return null;
            }
            return $"El cliente paga por transferencia a plazo ({forma} {plazos}) y necesita una persona de contacto activa " +
                "con correo electrónico y cargo Cobros o Factura por correo, para poder mandarle las facturas y los avisos de pago. " +
                "Añade la persona con su correo marcando «Factura por correo», o cambia la forma de pago a prepago o contado.";
        }

        /// <summary>NestoAPI#544: ¿está encendido el interruptor? Cualquier fallo al leerlo cuenta como apagado.</summary>
        internal bool ExigirCorreoCobrosTransferencia(string empresa)
        {
            try
            {
                string valor = LectorParametros.LeerParametro(
                    empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO,
                    Constantes.ParametrosUsuario.EXIGIR_CORREO_COBROS_TRANSFERENCIA);
                return valor?.Trim() == "1";
            }
            catch
            {
                return false;
            }
        }

        /// <summary>NestoAPI#874: ¿se exige «¿Qué es?» en las altas? Sin fila o con cualquier fallo, apagado.</summary>
        internal bool ExigirDireccion2Alta(string empresa)
        {
            try
            {
                string valor = LectorParametros.LeerParametro(
                    empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO,
                    Constantes.ParametrosUsuario.EXIGIR_DIRECCION2_ALTA);
                return valor?.Trim() == "1";
            }
            catch
            {
                return false;
            }
        }

        /// <summary>NestoAPI#499: ¿está encendido el interruptor? Cualquier fallo al leerlo cuenta como apagado.</summary>
        internal bool ExigirDireccionVerificadaAlta(string empresa)
        {
            try
            {
                string valor = LectorParametros.LeerParametro(
                    empresa ?? Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO,
                    Constantes.ParametrosUsuario.EXIGIR_DIRECCION_VERIFICADA_ALTA);
                return valor?.Trim() == "1";
            }
            catch
            {
                return false;
            }
        }

        private bool ClienteExists(NVEntities db, string empresa, string numCliente, string contacto)
        {
            return db.Clientes.Count(e => e.Empresa == empresa && e.Nº_Cliente == numCliente && e.Contacto == contacto) > 0;
        }

        /// <summary>
        /// Issue #223: dado el valor actual del contador de clientes, devuelve el primer número
        /// libre (saltando los ya ocupados, p.ej. por altas externas que no pasan por NestoAPI) y
        /// el nuevo valor del contador (apuntando justo tras el número asignado). Lógica pura y
        /// testeable: la existencia del número se consulta a través de <paramref name="numeroClienteExiste"/>.
        /// </summary>
        internal static (string numeroCliente, int nuevoContador) CalcularNumeroClienteLibre(
            int contadorActual, Func<string, bool> numeroClienteExiste)
        {
            int candidato = contadorActual;
            while (numeroClienteExiste(candidato.ToString()))
            {
                candidato++;
            }
            return (candidato.ToString(), candidato + 1);
        }

        /// <summary>
        /// Issue #223: ¿el NIF de un contacto adicional es incompatible con el del cliente?
        /// Lo es solo cuando ambos están informados y difieren. Si el contacto no trae NIF (o el
        /// cliente no lo tiene), no se considera incompatible (no se cambia la identidad fiscal).
        /// Lógica pura y testeable.
        /// </summary>
        internal static bool NifContactoEsIncompatible(string nifContacto, string nifCliente)
        {
            nifContacto = nifContacto?.Trim();
            nifCliente = nifCliente?.Trim();
            if (string.IsNullOrEmpty(nifContacto) || string.IsNullOrEmpty(nifCliente))
            {
                return false;
            }
            return !string.Equals(nifContacto, nifCliente, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Issue #223: al crear un contacto adicional, comprueba que su NIF coincide con el del
        /// cliente existente. Si se especifica un NIF distinto, se rechaza para no crear dos
        /// identidades fiscales bajo el mismo nº de cliente.
        /// </summary>
        internal void ValidarNifContactoCoincideConCliente(NVEntities db, ClienteCrear clienteCrear)
        {
            string nifContacto = clienteCrear.Nif?.Trim();
            if (string.IsNullOrEmpty(nifContacto))
            {
                return;
            }

            string nifCliente = db.Clientes
                .Where(c => c.Nº_Cliente == clienteCrear.Cliente && c.CIF_NIF != null)
                .Select(c => c.CIF_NIF)
                .FirstOrDefault();

            if (NifContactoEsIncompatible(nifContacto, nifCliente))
            {
                throw new ValidationException(
                    $"El NIF '{nifContacto}' no coincide con el del cliente {clienteCrear.Cliente?.Trim()} ('{nifCliente?.Trim()}'). " +
                    "Un contacto adicional debe tener el mismo NIF que el cliente.");
            }
        }

        public async Task<ClienteDTO> BuscarClientePorEmailNif(string email, string nif)
        {
            return await servicio.BuscarClientePorEmailNif(email, nif);
        }

        public async Task<ResultadoCopiaDatosPrincipal> CopiarDatosDelPrincipal(string empresa, string cliente, string contactoDestino, string usuario)
        {
            return await servicio.CopiarDatosDelPrincipal(empresa, cliente, contactoDestino, usuario);
        }

        // Nesto#340: mínimo 7 dígitos para no devolver medio fichero de clientes por un
        // teléfono corto (misma regla que ClientesMismoTelefono)
        public async Task<List<ClienteDTO>> BuscarClientesPorTelefono(string telefono)
        {
            telefono = telefono?.Trim();
            return string.IsNullOrEmpty(telefono) || telefono.Length < 7
                ? new List<ClienteDTO>()
                : await servicio.BuscarClientesPorTelefono(telefono).ConfigureAwait(false);
        }

        // Nesto#340: mínimo 5 caracteres — el cliente de Prestashop limpia el DNI (quita
        // separadores y ceros iniciales) y un resto demasiado corto barrería el fichero
        // entero con el Contains del fallback
        // NestoAPI#614: la regla vive en CasamientoClientePrestashop, el único casamiento cliente ↔ tienda PrestaShop
        public Task<List<ClienteDTO>> BuscarClientesPorNif(string nif) =>
            Prestashop.CasamientoClientePrestashop.ClientesDelNif(servicio, nif);

        /// <summary>NestoAPI#614: lo que hace CanalesExternos con el DNI de la dirección de un pedido de la tienda, entero.</summary>
        public Task<List<ClienteDTO>> BuscarClientesPorDniTiendaOnline(string dni) =>
            Prestashop.CasamientoClientePrestashop.ClientesDelDni(servicio, dni);
    }
}

public class NotFoundException : Exception
{
    public NotFoundException() { }
    public NotFoundException(string message) : base(message) { }
}
public class ConflictException : Exception { }