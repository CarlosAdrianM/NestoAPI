using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas
{
    /// <summary>
    /// Los datos fiscales del cliente que se congelan en la factura (CabFacturaVta.NombreFiscal, CifNif y dirección), leídos de su ficha
    /// PRINCIPAL. El único sitio que dice qué campo de la ficha va a cuál de la factura: al facturar se copian todos
    /// (ServicioFacturas.PersistirDatosFiscalesFactura) y en una factura que se quedó sin ellos se rellenan solo los vacíos
    /// (ServicioFacturasPendientesVerifactu.CompletarDatosFiscales, CV2600877).
    /// </summary>
    public class DatosFiscalesFactura
    {
        private class Campo
        {
            public string Nombre;
            public Func<CabFacturaVta, string> Leer;
            public Action<CabFacturaVta, string> Escribir;
        }

        private static readonly Campo[] CAMPOS =
        {
            new Campo { Nombre = nameof(CabFacturaVta.NombreFiscal), Leer = f => f.NombreFiscal, Escribir = (f, v) => f.NombreFiscal = v },
            new Campo { Nombre = nameof(CabFacturaVta.CifNif), Leer = f => f.CifNif, Escribir = (f, v) => f.CifNif = v },
            new Campo { Nombre = nameof(CabFacturaVta.DireccionFiscal), Leer = f => f.DireccionFiscal, Escribir = (f, v) => f.DireccionFiscal = v },
            new Campo { Nombre = nameof(CabFacturaVta.CodPostalFiscal), Leer = f => f.CodPostalFiscal, Escribir = (f, v) => f.CodPostalFiscal = v },
            new Campo { Nombre = nameof(CabFacturaVta.PoblacionFiscal), Leer = f => f.PoblacionFiscal, Escribir = (f, v) => f.PoblacionFiscal = v },
            new Campo { Nombre = nameof(CabFacturaVta.ProvinciaFiscal), Leer = f => f.ProvinciaFiscal, Escribir = (f, v) => f.ProvinciaFiscal = v }
        };

        private readonly Dictionary<string, string> valores;

        private DatosFiscalesFactura(Dictionary<string, string> valores)
        {
            this.valores = valores;
        }

        /// <summary>
        /// Las fichas principales del cliente. Siempre en la empresa por defecto (ahí viven los clientes), también si la factura es de la
        /// empresa espejo por traspaso.
        /// </summary>
        public static Task<List<Cliente>> LeerPrincipales(NVEntities db, string cliente)
        {
            return db.Clientes
                .Where(c => c.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && c.Nº_Cliente == cliente && c.ClientePrincipal)
                .ToListAsync();
        }

        public static DatosFiscalesFactura DeLaFicha(NVEntities db, Cliente principal)
        {
            return new DatosFiscalesFactura(new Dictionary<string, string>
            {
                { nameof(CabFacturaVta.NombreFiscal), principal.Nombre?.Trim() },
                { nameof(CabFacturaVta.CifNif), principal.CIF_NIF?.Trim() },
                // NestoAPI#874 (bloque 4a): solo las facturas que se emiten desde hoy llevan la Dirección 2 (si cabe entera en los 200);
                // lo ya guardado en facturas emitidas no se toca nunca.
                { nameof(CabFacturaVta.DireccionFiscal), DireccionCompletaCliente.ParaFiscal(principal.Dirección,
                    Direccion2ClienteSql.Leer(db, principal.Empresa, principal.Nº_Cliente, principal.Contacto)) },
                { nameof(CabFacturaVta.CodPostalFiscal), principal.CodPostal?.Trim() },
                { nameof(CabFacturaVta.PoblacionFiscal), principal.Población?.Trim() },
                { nameof(CabFacturaVta.ProvinciaFiscal), principal.Provincia?.Trim() }
            });
        }

        /// <summary>Todos los campos, como al crear la factura.</summary>
        public void CopiarEn(CabFacturaVta factura)
        {
            foreach (Campo campo in CAMPOS)
            {
                campo.Escribir(factura, valores[campo.Nombre]);
            }
        }

        /// <summary>Lo que cambiaría al completar: los campos vacíos de la factura que la ficha sí tiene. No escribe nada.</summary>
        public List<CambioDatoFiscalDTO> QueCompletaria(CabFacturaVta factura)
        {
            return CAMPOS
                .Where(c => string.IsNullOrWhiteSpace(c.Leer(factura)) && !string.IsNullOrWhiteSpace(valores[c.Nombre]))
                .Select(c => new CambioDatoFiscalDTO { Campo = c.Nombre, Antes = c.Leer(factura)?.Trim(), Despues = valores[c.Nombre] })
                .ToList();
        }

        /// <summary>Escribe solo lo de <see cref="QueCompletaria"/>: nunca pisa un dato que la factura ya tenga.</summary>
        public void CompletarEn(CabFacturaVta factura)
        {
            foreach (CambioDatoFiscalDTO cambio in QueCompletaria(factura))
            {
                CAMPOS.Single(c => c.Nombre == cambio.Campo).Escribir(factura, cambio.Despues);
            }
        }

        /// <summary>¿Le falta el nombre o el NIF del destinatario? (Lo que mira el invariante «factura-sin-datos-fiscales».)</summary>
        public static bool LeFaltan(CabFacturaVta factura)
            => string.IsNullOrWhiteSpace(factura.NombreFiscal) || string.IsNullOrWhiteSpace(factura.CifNif);
    }
}
