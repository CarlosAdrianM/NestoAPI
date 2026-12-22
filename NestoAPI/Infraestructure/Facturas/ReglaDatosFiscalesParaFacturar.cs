using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>Lo que hace falta de la ficha PRINCIPAL de un cliente para facturarle (empresa 1, donde viven los clientes).</summary>
    public class FichaFiscalPrincipal
    {
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Nif { get; set; }
    }

    /// <summary>Si se puede facturar con los datos fiscales de la ficha y, si no, el código y el motivo (de usted).</summary>
    public class DecisionDatosFiscalesFactura
    {
        public bool SePuedeFacturar => Codigo == null;
        public string Codigo { get; set; }
        public string Motivo { get; set; }
        /// <summary>
        /// No impide facturar: la ficha principal no tiene NIF y la factura no lo exige (rectificativa o abono, o en la empresa espejo;
        /// ver <see cref="ReglaDatosFiscalesParaFacturar.ExigeNif"/>).
        /// </summary>
        public string AvisoSinNif { get; set; }
    }

    /// <summary>
    /// Factura CV2600877 (18/12/26, cliente 17159; Carlos 21/12/26): una factura no se crea si la ficha principal del cliente no
    /// tiene nombre fiscal. Antes se creaba (prdCrearFacturaVta), PersistirDatosFiscalesFactura copiaba el nombre vacío y Verifactu
    /// la rechazaba dos segundos después; la avisaba de noche el invariante «factura-sin-datos-fiscales». Se mira ANTES de escribir
    /// nada, en el único sitio que llama a prdCrearFacturaVta (<see cref="ServicioFacturas.CrearFactura(string, int, string, string, OpcionesPlazoLegalFactura)"/>),
    /// así que cubre todos los caminos de la API (pedido suelto, rutas, fin de mes, P.O., «Facturar lo servido», copias y rectificativas,
    /// cursos y eventos, Amazon). El fin de mes, además, salta al cliente antes de reunir sus albaranes (<see cref="MotivoSaltoFinDeMes"/>).
    /// <para>
    /// También se adelantan aquí las dos comprobaciones que PersistirDatosFiscalesFactura hacía DESPUÉS de crear la factura (ninguna
    /// ficha principal o varias), con los mismos códigos y mensajes: así no queda una factura creada sin datos.
    /// </para>
    /// <para>
    /// Sin NIF (Carlos 21/12/26, confirmado el 22/12/26): una factura COMPLETA no sale sin el NIF del cliente, con el mismo código
    /// <see cref="CODIGO"/>. Simplificada = el criterio único que ya hay (<see cref="Constantes.ClientesEspeciales.EsClienteFacturaSimplificada"/>,
    /// el mismo de Verifactu, MapeadorFacturaVerifactu.EsFacturaSimplificada: van como F2 sin destinatario): esas no necesitan ni
    /// nombre ni NIF. La marca a mano «declarar como simplificada» (NestoAPI#392) se pone DESPUÉS de crear la factura, así que no sirve
    /// para decidir aquí. Lo que no se sabe con certeza antes de crearla no se bloquea, como antes se factura y se avisa
    /// (<see cref="ExigeNif"/>): las rectificativas y los abonos puros (pueden heredar esa marca de la factura que rectifican e ir
    /// como R5 sin destinatario, y la vinculación se hace después) y la empresa espejo (serie GB, que no va a Verifactu; tampoco la
    /// valida el censo).
    /// </para>
    /// </summary>
    public static class ReglaDatosFiscalesParaFacturar
    {
        public const string CODIGO = "FACTURACION_FICHA_SIN_DATOS_FISCALES";
        public const string CODIGO_SIN_PRINCIPAL = "FACTURACION_CLIENTE_PRINCIPAL_NO_ENCONTRADO";
        public const string CODIGO_VARIOS_PRINCIPALES = "FACTURACION_MULTIPLES_CLIENTES_PRINCIPALES";

        /// <summary>Puro. <paramref name="cliente"/> tal cual viene del pedido; <paramref name="principales"/>, las fichas con ClientePrincipal.</summary>
        /// <paramref name="exigeNif"/>: si la factura que va a salir es completa y tiene que llevar NIF (<see cref="ExigeNif"/>); sin
        /// él, el NIF solo se avisa.
        public static DecisionDatosFiscalesFactura Decidir(string cliente, IEnumerable<FichaFiscalPrincipal> principales, bool exigeNif = true)
        {
            List<FichaFiscalPrincipal> lista = (principales ?? Enumerable.Empty<FichaFiscalPrincipal>()).Where(f => f != null).ToList();
            if (lista.Count == 0)
            {
                // El mismo mensaje que daba PersistirDatosFiscalesFactura (tras crear la factura).
                return new DecisionDatosFiscalesFactura
                {
                    Codigo = CODIGO_SIN_PRINCIPAL,
                    Motivo = $"No se encontró el cliente principal para el cliente {cliente}. " +
                        "Debe existir un contacto con ClientePrincipal = true para poder facturar."
                };
            }
            if (lista.Count > 1)
            {
                string contactos = string.Join(", ", lista.Select(c => c.Contacto?.Trim()));
                return new DecisionDatosFiscalesFactura
                {
                    Codigo = CODIGO_VARIOS_PRINCIPALES,
                    Motivo = $"El cliente {cliente} tiene {lista.Count} contactos marcados como ClientePrincipal. " +
                        $"Solo debe haber uno. Contactos: {contactos}"
                };
            }

            if (Constantes.ClientesEspeciales.EsClienteFacturaSimplificada(cliente?.Trim()))
            {
                return new DecisionDatosFiscalesFactura();
            }

            FichaFiscalPrincipal ficha = lista[0];
            string numero = cliente?.Trim();
            string contacto = ficha.Contacto?.Trim();
            bool sinNif = string.IsNullOrWhiteSpace(ficha.Nif);
            if (NombreFiscalPlaceholder.NoEsNombreFiscalValido(ficha.Nombre))
            {
                string falta = sinNif ? "ni nombre fiscal ni NIF" : "nombre fiscal";
                return new DecisionDatosFiscalesFactura
                {
                    Codigo = CODIGO,
                    Motivo = $"No se puede facturar al cliente {numero}: su ficha principal (contacto {contacto}) no tiene {falta}, " +
                        "y la factura saldría sin el nombre del cliente (Verifactu la rechaza). Escríbalo en la ficha del cliente y vuelva a facturar."
                };
            }
            if (sinNif && exigeNif)
            {
                return new DecisionDatosFiscalesFactura
                {
                    Codigo = CODIGO,
                    Motivo = $"No se puede facturar al cliente {numero}: su ficha principal (contacto {contacto}) no tiene NIF, y una factura " +
                        "completa tiene que llevarlo (Verifactu la rechaza sin él). Escríbalo en la ficha del cliente y vuelva a facturar."
                };
            }
            var decision = new DecisionDatosFiscalesFactura();
            if (sinNif)
            {
                decision.AvisoSinNif = $"La ficha principal del cliente {numero} (contacto {contacto}) no tiene NIF: la factura sale sin él y " +
                    "Verifactu la rechazará salvo que se declare como simplificada (o rectifique una declarada así). Póngalo en la ficha del cliente.";
            }
            return decision;
        }

        /// <summary>
        /// Puro. ¿La factura que va a salir es completa y tiene que llevar NIF? Solo lo inequívoco: en la empresa por defecto (la que
        /// declara a Verifactu y valida el NIF en el censo; la espejo factura en serie GB), con IVA (sin él va a la espejo) y que no sea una
        /// rectificativa ni un abono puro que va a pasar a su serie rectificativa (<paramref name="esRectificativa"/>). Los clientes de
        /// facturas simplificadas ya quedan fuera en <see cref="Decidir"/>.
        /// </summary>
        public static bool ExigeNif(string empresa, string iva, bool esRectificativa)
        {
            return (string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim()) == Constantes.Empresas.EMPRESA_POR_DEFECTO
                && !Traspasos.ServicioTraspasoEmpresa.VaAEmpresaEspejo(iva)
                && !esRectificativa;
        }

        /// <summary>
        /// El motivo para saltar al cliente en el fin de mes (antes de reunir nada), o null si se le puede facturar o si no se ha podido
        /// leer (entonces decide <see cref="ServicioFacturas.CrearFactura(string, int, string, string, OpcionesPlazoLegalFactura)"/>). Solo
        /// la falta de nombre o, si <paramref name="exigeNif"/>, de NIF: lo de las fichas principales lo sigue diciendo CrearFactura como siempre.
        /// </summary>
        public static string MotivoSaltoFinDeMes(string cliente, IEnumerable<FichaFiscalPrincipal> principales, bool exigeNif = true)
        {
            if (principales == null)
            {
                return null;
            }
            DecisionDatosFiscalesFactura decision = Decidir(cliente, principales, exigeNif);
            return decision.Codigo == CODIGO ? decision.Motivo : null;
        }

        /// <summary>Las fichas principales del cliente (siempre en la empresa 1, también si la factura va a la espejo).</summary>
        public static async Task<List<FichaFiscalPrincipal>> LeerAsync(NVEntities db, string cliente)
        {
            return await db.Clientes
                .Where(c => c.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && c.Nº_Cliente == cliente && c.ClientePrincipal)
                .Select(c => new FichaFiscalPrincipal { Contacto = c.Contacto, Nombre = c.Nombre, Nif = c.CIF_NIF })
                .ToListAsync()
                .ConfigureAwait(false);
        }

        /// <summary>Lo mismo, síncrono y sin lanzar nunca: null si no se ha podido leer (para el fin de mes).</summary>
        public static List<FichaFiscalPrincipal> LeerSeguro(NVEntities db, string cliente)
        {
            try
            {
                return db.Clientes
                    .Where(c => c.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && c.Nº_Cliente == cliente && c.ClientePrincipal)
                    .Select(c => new FichaFiscalPrincipal { Contacto = c.Contacto, Nombre = c.Nombre, Nif = c.CIF_NIF })
                    .ToList();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Datos fiscales al facturar] No se ha podido leer la ficha principal del cliente {cliente?.Trim()}: {ex.Message}", ex));
                return null;
            }
        }
    }
}
