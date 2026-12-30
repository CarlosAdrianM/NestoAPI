using System.Collections.Generic;

namespace NestoAPI.Models.Facturas
{
    /// <summary>
    /// NestoAPI#727: body de POST api/FacturacionRutas/FinDeMes (y, sugerencia 1522, de POST api/FacturacionRutas/FinDeMes/Previa).
    /// </summary>
    public class FacturarFinDeMesRequestDTO
    {
        /// <summary>Por defecto, la empresa por defecto.</summary>
        public string Empresa { get; set; }

        /// <summary>yyyy-MM-dd. Entran los albaranes de ese día incluido. Por defecto, hoy (todos los albaranes).</summary>
        public string FechaCorte { get; set; }

        /// <summary>Opcional: solo este cliente.</summary>
        public string Cliente { get; set; }

        /// <summary>Opcional (exige Cliente): solo los pedidos de este contacto.</summary>
        public string Contacto { get; set; }

        /// <summary>
        /// Sugerencia 1522 (opcional): clientes que NO entran en este fin de mes (se facturan cuando lo diga Dirección). Salen en
        /// «Saltados» con el motivo «Excluido al lanzar el fin de mes». Si alguno no existe en la empresa, 400 con todos ellos.
        /// </summary>
        public List<string> ClientesExcluidos { get; set; }

        /// <summary>
        /// Sugerencia 1522 (opcional, solo al facturar): los grupos que se revisaron en la vista previa, con su clave y su huella.
        /// Null o ausente: no se comprueba nada (como antes). Con lista: solo se facturan esos grupos y si la huella no coincide
        /// (algo ha cambiado desde la previa) el grupo no se factura y sale en «Saltados» con el motivo. Lista vacía: 400.
        /// </summary>
        public List<GrupoConfirmadoFinDeMesDTO> GruposConfirmados { get; set; }

        /// <summary>
        /// Carlos 01/12/26 (opcional, solo al facturar y con GruposConfirmados): las claves de los grupos que superan el plazo legal de
        /// pago (60 días desde la entrega, Ley 3/2004) y que el usuario ha aceptado facturar igualmente. Un grupo que supera y no está
        /// aquí no se factura: sale en Saltados con Codigo = PLAZO_LEGAL_SIN_ACEPTAR. Sin GruposConfirmados (Nesto anterior) se ignora:
        /// se factura y se avisa a Administración igualmente.
        /// </summary>
        public List<string> PlazoLegalAceptado { get; set; }

        /// <summary>
        /// Novedad 1811 (opcional, en la previa y al facturar): pedidos «Al completar el pedido» en su segundo cierre sin completarse de los
        /// que se decide facturar lo servido en este fin de mes. Cada uno sale en una factura propia, con su Clave (acabada en «|pedido») y su
        /// Huella en la previa: con GruposConfirmados tiene que ir también ahí. Se ignora, con un aviso, si el límite no aplica.
        /// </summary>
        public List<int> FacturarLoServidoDe { get; set; }
    }

    /// <summary>Novedad 1811: body (opcional) de PUT api/FacturacionRutas/FinDeMes/AlCompletar/{empresa}/{pedido}/SeQuedaOtroMes.</summary>
    public class SeQuedaOtroMesRequestDTO
    {
        /// <summary>yyyy-MM, AlCompletar.Cierre de la previa. Por defecto: hasta el día 15, el mes anterior; después, el actual.</summary>
        public string Cierre { get; set; }
    }

    /// <summary>Sugerencia 1522: un grupo de la vista previa que el usuario confirma (copiar Clave y Huella de la previa).</summary>
    public class GrupoConfirmadoFinDeMesDTO
    {
        public string Clave { get; set; }
        public string Huella { get; set; }
    }

    /// <summary>
    /// Carlos 01/12/26 (Facturación): body de PUT api/FacturacionRutas/FinDeMes/Grupos/Plazos. Cambia la forma y los plazos de pago
    /// de TODOS los pedidos del grupo de la vista previa.
    /// </summary>
    public class CambiarPlazosGrupoFinDeMesRequestDTO
    {
        /// <summary>Por defecto, la empresa por defecto.</summary>
        public string Empresa { get; set; }
        /// <summary>yyyy-MM-dd, la MISMA de la vista previa (por defecto hoy, como en la previa).</summary>
        public string FechaCorte { get; set; }
        /// <summary>La Clave del grupo en la vista previa.</summary>
        public string Clave { get; set; }
        /// <summary>La Huella del grupo en la vista previa: si no coincide, 409.</summary>
        public string Huella { get; set; }
        /// <summary>Opcional: null o vacía = no cambia la forma de pago.</summary>
        public string FormaPago { get; set; }
        /// <summary>Obligatorio.</summary>
        public string PlazosPago { get; set; }
        /// <summary>true = no escribe nada: devuelve cómo quedaría el grupo (sobre todo su PlazoLegal).</summary>
        public bool Ensayo { get; set; }
    }

    /// <summary>Carlos 01/12/26: body de PUT api/FacturacionRutas/FinDeMes/Retenciones/{cliente}.</summary>
    public class RetencionFinDeMesRequestDTO
    {
        /// <summary>Por defecto, la empresa por defecto.</summary>
        public string Empresa { get; set; }
        /// <summary>yyyy-MM, el mes de los albaranes que se retienen. Por defecto: hasta el día 15, el anterior; después, el actual.</summary>
        public string Mes { get; set; }
        /// <summary>Obligatorio: por qué se retiene (albarán a 0 €, resto pequeño, espera al siguiente pedido…).</summary>
        public string Motivo { get; set; }
    }

    /// <summary>Sugerencia 1522: body de PUT api/FacturacionRutas/FinDeMes/Clientes/{cliente}.</summary>
    public class ClienteFinDeMesRequestDTO
    {
        /// <summary>Por defecto, la empresa por defecto.</summary>
        public string Empresa { get; set; }

        /// <summary>true = todos sus contactos en una factura a la ficha principal; false = una factura por contacto (por defecto).</summary>
        public bool JuntarContactos { get; set; }
    }
}
