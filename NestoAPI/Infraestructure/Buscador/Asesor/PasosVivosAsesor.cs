using Microsoft.AspNet.SignalR;
using NestoAPI.Infraestructure.Notificaciones;
using System;
using System.Globalization;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Lo que se manda por SignalR al empezar cada paso de una pregunta (evento «asesorPaso»).</summary>
    public class PasoVivoAsesorDTO
    {
        public string IdPeticion { get; set; }
        public string Paso { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>
    /// Los pasos de una pregunta que se enseñan mientras se espera (18/12/26): nombres y textos de usted, en un único sitio. Los manda
    /// <see cref="AvisadorPasosAsesor"/> por el hub de siempre (<see cref="AvisosHub"/>) al grupo del usuario que pregunta.
    /// </summary>
    public static class PasosVivosAsesor
    {
        public const string EVENTO = "asesorPaso";
        public const int LARGO_MAXIMO_ID = 100;

        public const string ENTENDER = "ENTENDER";
        public const string BUSCAR = "BUSCAR";
        public const string ELEGIR = "ELEGIR";
        public const string REPASO = "REPASO";
        public const string DUDA = "DUDA";
        public const string JUEZ = "JUEZ";

        public const string TextoEntender = "Entendiendo su pregunta…";
        public const string TextoElegir = "Eligiendo los que mejor encajan…";
        public const string TextoRepaso = "Repasando la respuesta…";
        public const string TextoDuda = "Buscando la respuesta en nuestras fichas…";
        public const string TextoJuez = "Comprobando la respuesta…";

        /// <summary>«Buscando entre 2.453 productos…» (con el punto de los miles).</summary>
        public static string TextoBuscar(int productos) =>
            "Buscando entre " + productos.ToString("#,0", CultureInfo.GetCultureInfo("es-ES")) + (productos == 1 ? " producto…" : " productos…");

        /// <summary>El identificador que manda Nesto, limpio; null si no vale (vacío o demasiado largo): entonces no se avisa.</summary>
        public static string IdValido(string idPeticion)
        {
            string id = idPeticion?.Trim();
            return string.IsNullOrEmpty(id) || id.Length > LARGO_MAXIMO_ID ? null : id;
        }
    }

    public interface IAvisadorPasosAsesor
    {
        /// <summary>Manda el paso a los Nesto conectados de ese usuario. Nunca lanza.</summary>
        void Avisar(string usuario, PasoVivoAsesorDTO paso);
    }

    /// <summary>Por el hub de los avisos (<see cref="AvisosHub"/>), al grupo del usuario (<see cref="AvisosTiempoReal.GrupoDe"/>).</summary>
    public class AvisadorPasosAsesor : IAvisadorPasosAsesor
    {
        private readonly Func<IHubContext> hub;
        private readonly Action<Exception> registrar;

        public AvisadorPasosAsesor() : this(() => GlobalHost.ConnectionManager.GetHubContext<AvisosHub>(), ex => ElmahHelper.Log(ex, "Sistema (asesor)"))
        {
        }

        internal AvisadorPasosAsesor(Func<IHubContext> hub, Action<Exception> registrar)
        {
            this.hub = hub;
            this.registrar = registrar ?? (_ => { });
        }

        public void Avisar(string usuario, PasoVivoAsesorDTO paso)
        {
            if (string.IsNullOrWhiteSpace(usuario) || paso == null)
            {
                return;
            }
            try
            {
                // Al grupo del nombre del token (cada conexión entra en él al conectarse): uno solo, para que no llegue repetido
                hub().Clients.Group(AvisosTiempoReal.GrupoDe(usuario)).asesorPaso(paso);
            }
            catch (Exception ex)
            {
                // Es un extra: la respuesta llega igual
                try
                {
                    registrar(new Exception("[Buscador asesor] No se ha podido avisar del paso por SignalR: " + ex.Message, ex));
                }
                catch
                {
                    // nada
                }
            }
        }
    }
}
