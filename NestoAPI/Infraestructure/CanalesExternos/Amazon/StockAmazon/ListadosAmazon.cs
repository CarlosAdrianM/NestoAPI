using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon
{
    /// <summary>Un listado de Amazon tal como lo da el informe GET_MERCHANT_LISTINGS_ALL_DATA.</summary>
    public class ListadoAmazon
    {
        public string Sku { get; set; }
        public string Asin { get; set; }
        public string Nombre { get; set; }
        /// <summary>null si el informe no trae cantidad (los de FBA la llevan vacía).</summary>
        public int? Cantidad { get; set; }
        /// <summary>DEFAULT = envío propio; AMAZON_EU = FBA.</summary>
        public string CanalLogistica { get; set; }
        /// <summary>Active / Inactive / Incomplete…</summary>
        public string Estado { get; set; }

        public bool EsFba => !string.IsNullOrWhiteSpace(CanalLogistica)
            && !string.Equals(CanalLogistica.Trim(), ParserListadosAmazon.CANAL_ENVIO_PROPIO, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>El informe leído: de cuándo es y sus listados.</summary>
    public class InformeListadosAmazon
    {
        public string ReportId { get; set; }
        public DateTime? FechaInformeUtc { get; set; }
        public List<ListadoAmazon> Listados { get; set; } = new List<ListadoAmazon>();
    }

    /// <summary>
    /// LA REGLA (pura) de lectura del informe de listados: texto separado por tabuladores con cabecera. Columnas por NOMBRE
    /// (seller-sku, asin1, item-name, quantity, fulfillment-channel, status), no por posición: Amazon añade columnas de vez en cuando.
    /// </summary>
    public static class ParserListadosAmazon
    {
        public const string TIPO_INFORME = "GET_MERCHANT_LISTINGS_ALL_DATA";
        public const string MARKETPLACE_ES = "A1RKKUPIHCS9HS";
        public const string CANAL_ENVIO_PROPIO = "DEFAULT";

        public static List<ListadoAmazon> Parsear(string texto)
        {
            var listados = new List<ListadoAmazon>();
            if (string.IsNullOrWhiteSpace(texto))
            {
                return listados;
            }
            string[] lineas = texto.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            string[] cabecera = lineas[0].TrimStart('﻿').Split('\t');
            int Columna(string nombre) => Array.FindIndex(cabecera, c => string.Equals(c.Trim(), nombre, StringComparison.OrdinalIgnoreCase));
            int colSku = Columna("seller-sku");
            int colAsin = Columna("asin1");
            int colNombre = Columna("item-name");
            int colCantidad = Columna("quantity");
            int colCanal = Columna("fulfillment-channel");
            int colEstado = Columna("status");
            if (colSku < 0)
            {
                throw new FormatException("El informe de listados de Amazon no trae la columna seller-sku.");
            }
            for (int i = 1; i < lineas.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lineas[i]))
                {
                    continue;
                }
                string[] campos = lineas[i].Split('\t');
                string Campo(int col) => col >= 0 && col < campos.Length ? campos[col].Trim() : null;
                string sku = Campo(colSku);
                if (string.IsNullOrEmpty(sku))
                {
                    continue;
                }
                listados.Add(new ListadoAmazon
                {
                    Sku = sku,
                    Asin = Campo(colAsin),
                    Nombre = Campo(colNombre),
                    Cantidad = int.TryParse(Campo(colCantidad), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cantidad) ? cantidad : (int?)null,
                    CanalLogistica = Campo(colCanal),
                    Estado = Campo(colEstado)
                });
            }
            return listados;
        }
    }

    /// <summary>Lo que hay ahora en Amazon. Solo lectura.</summary>
    public interface ILectorListadosAmazon
    {
        /// <summary>Con <paramref name="refrescar"/> = false reutiliza el último informe terminado de las últimas
        /// <see cref="LectorListadosAmazonSpApi.HORAS_INFORME_VALIDO"/> horas; si no hay, pide uno y espera a que termine.</summary>
        Task<InformeListadosAmazon> LeerAsync(bool refrescar);
    }

    /// <summary>
    /// Lee los listados por la SP-API (Reports). Pedir el informe no cambia nada en Amazon; se reutiliza uno reciente para no gastar
    /// el cupo (crear un informe ≈ 1 por minuto).
    /// </summary>
    public class LectorListadosAmazonSpApi : ILectorListadosAmazon
    {
        public const int HORAS_INFORME_VALIDO = 20;
        public const int ESPERA_MAXIMA_MINUTOS = 10;
        private static readonly TimeSpan PAUSA = TimeSpan.FromSeconds(30);

        private readonly IAmazonInformesGateway gateway;
        private readonly Func<TimeSpan, Task> esperar;
        private readonly Func<DateTime> ahoraUtc;

        public LectorListadosAmazonSpApi(IAmazonInformesGateway gateway, Func<TimeSpan, Task> esperar = null, Func<DateTime> ahoraUtc = null)
        {
            this.gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
            this.esperar = esperar ?? Task.Delay;
            this.ahoraUtc = ahoraUtc ?? (() => DateTime.UtcNow);
        }

        public async Task<InformeListadosAmazon> LeerAsync(bool refrescar)
        {
            AmazonInformeEstado informe = null;
            if (!refrescar)
            {
                informe = await gateway.BuscarInformeTerminadoAsync(ParserListadosAmazon.TIPO_INFORME, ParserListadosAmazon.MARKETPLACE_ES,
                    ahoraUtc().AddHours(-HORAS_INFORME_VALIDO)).ConfigureAwait(false);
            }
            if (informe == null)
            {
                string reportId = await gateway.CrearInformeAsync(ParserListadosAmazon.TIPO_INFORME, ParserListadosAmazon.MARKETPLACE_ES).ConfigureAwait(false);
                DateTime limite = ahoraUtc().AddMinutes(ESPERA_MAXIMA_MINUTOS);
                while (true)
                {
                    informe = await gateway.ObtenerInformeAsync(reportId).ConfigureAwait(false);
                    if (informe.Terminado)
                    {
                        break;
                    }
                    if (informe.Fallido)
                    {
                        throw new InvalidOperationException($"Amazon no ha podido generar el informe de listados {reportId} ({informe.ProcessingStatus}).");
                    }
                    if (ahoraUtc() >= limite)
                    {
                        throw new TimeoutException($"El informe de listados {reportId} de Amazon no ha terminado en {ESPERA_MAXIMA_MINUTOS} minutos.");
                    }
                    await esperar(PAUSA).ConfigureAwait(false);
                }
            }
            string texto = string.IsNullOrEmpty(informe.ReportDocumentId)
                ? null
                : await gateway.DescargarDocumentoAsync(informe.ReportDocumentId).ConfigureAwait(false);
            return new InformeListadosAmazon
            {
                ReportId = informe.ReportId,
                FechaInformeUtc = informe.CreatedTimeUtc,
                Listados = ParserListadosAmazon.Parsear(texto)
            };
        }
    }
}
