using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using NestoAPI.Infraestructure.Eventos;
using NestoAPI.Models;
using NestoAPI.Models.Pagos;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Pagos
{
    /// <summary>
    /// Pago de un efecto ya liquidado, corte A6 (Carlos 11/12/26): la columna PagosTPV.EfectoLiquidado (fuera del EDMX,
    /// Scripts/CobrosReservados_PagosTPV.sql, SIN LANZAR) con el nº de orden del recibo YA LIQUIDADO que paga el enlace. No se reutiliza
    /// ExtractoClienteId: ese campo acaba en Liquidado del apunte (prdContabilizar intentaría liquidar un efecto que ya no tiene pendiente)
    /// y lo leen la regla del prepago (#849), el reintento y la auditoría como «paga efectos».
    /// </summary>
    public static class ColumnaEfectoLiquidadoPagosTPV
    {
        public const string TABLA = "PagosTPV";
        public const string COLUMNA = "EfectoLiquidado";
        public const string SCRIPT = "Scripts/CobrosReservados_PagosTPV.sql";

        public static bool Existe(NVEntities db) => ColumnasOpcionales.Existen(db, TABLA, COLUMNA);

        /// <summary>El efecto ya liquidado que paga el enlace, o null (sin la columna, sin valor o si falla la lectura). Nunca lanza.</summary>
        public static int? De(NVEntities db, int idPago)
        {
            if (!Existe(db))
            {
                return null;
            }
            try
            {
                return db.Database.SqlQuery<int?>("SELECT EfectoLiquidado FROM dbo.PagosTPV WHERE Id = @p0", idPago).FirstOrDefault();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} No se ha podido leer el efecto liquidado del enlace {idPago}: {ex.Message}", ex),
                    "Sistema (enlaces de pago)");
                return null;
            }
        }

        public static async Task<bool> Guardar(NVEntities db, int idPago, int numOrdenEfecto)
            => Existe(db) && await db.Database.ExecuteSqlCommandAsync("UPDATE dbo.PagosTPV SET EfectoLiquidado = @p0 WHERE Id = @p1",
                numOrdenEfecto, idPago).ConfigureAwait(false) == 1;

        /// <summary>El enlace que se regenera tras un pago denegado paga el mismo efecto. Nunca lanza.</summary>
        public static async Task<bool> CopiarDe(NVEntities db, int idOriginal, int idNuevo)
        {
            if (!Existe(db))
            {
                return false;
            }
            try
            {
                return await db.Database.ExecuteSqlCommandAsync(
                    "UPDATE n SET EfectoLiquidado = o.EfectoLiquidado FROM dbo.PagosTPV n JOIN dbo.PagosTPV o ON o.Id = @p0 " +
                    "WHERE n.Id = @p1 AND o.EfectoLiquidado IS NOT NULL AND n.EfectoLiquidado IS NULL", idOriginal, idNuevo).ConfigureAwait(false) == 1;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ServicioLiquidarCobrosReservados.PREFIJO} No se ha podido copiar el efecto liquidado del enlace {idOriginal} al {idNuevo}: {ex.Message}", ex),
                    "Sistema (enlaces de pago)");
                return false;
            }
        }
    }

    /// <summary>A6: LAS reglas (puras) del enlace de pago de un efecto ya liquidado.</summary>
    public static class ReglaEnlaceEfectoLiquidado
    {
        public const string DIARIO = "_CobrosTPV";

        /// <summary>Por qué no se puede crear el enlace con <see cref="SolicitudPagoTPV.EfectoLiquidado"/> (null si se puede).</summary>
        public static string MotivoNoAdmitido(SolicitudPagoTPV solicitud, IReadOnlyCollection<EfectoAPagar> efectos, bool esCobroDeLaApp)
        {
            if (solicitud?.EfectoLiquidado == null)
            {
                return null;
            }
            if (solicitud.EfectoLiquidado.Value <= 0)
            {
                return "El efecto ya liquidado que paga el enlace tiene que ser su nº de orden.";
            }
            if (string.IsNullOrWhiteSpace(solicitud.Cliente))
            {
                return "Diga de qué cliente es el recibo ya liquidado que paga el enlace.";
            }
            if (esCobroDeLaApp)
            {
                return "Un cobro de la app no puede pagar un efecto ya liquidado.";
            }
            if ((efectos != null && efectos.Count > 0) || solicitud.ExtractoClienteId.HasValue)
            {
                return "Un enlace que paga un efecto ya liquidado no puede llevar además otros efectos: haga un enlace para cada cosa.";
            }
            return null;
        }

        /// <summary>
        /// La clave de idempotencia del cobro, derivada del pago (Id y orden de Redsys): la notificación y sus reintentos dan la misma y el
        /// núcleo devuelve lo de antes en vez de apuntarlo otra vez.
        /// </summary>
        public static Guid Clave(PagoTPV pago)
        {
            using (MD5 md5 = MD5.Create())
            {
                return new Guid(md5.ComputeHash(Encoding.UTF8.GetBytes($"PagoTPV:{pago?.Id}:{pago?.NumeroOrden?.Trim()}")));
            }
        }

        /// <summary>La petición al núcleo (<see cref="ServicioCobroEfectoLiquidado"/>) para el cobro del enlace.</summary>
        /// <param name="confirmarImporte">
        /// Carlos 11/12/26: al CREAR el enlace, el importe por encima de recibo + gastos previstos solo con la confirmación explícita de quien
        /// lo crea (<see cref="SolicitudPagoTPV.Confirmar"/>; sin ella, 409 COBRO_IMPORTE_NO_CUADRA confirmable con el desglose). Al COBRARLO
        /// (Redsys ya lo ha cobrado) siempre true: ya se confirmó al crearlo y el dinero hay que apuntarlo.
        /// </param>
        public static CobroEfectoLiquidadoDTO Peticion(PagoTPV pago, int numOrdenEfecto, bool ensayo, bool confirmarImporte = true) => new CobroEfectoLiquidadoDTO
        {
            Empresa = pago.Empresa?.Trim(),
            Cliente = pago.Cliente?.Trim(),
            Contacto = pago.Contacto?.Trim(),
            NumOrdenEfecto = numOrdenEfecto,
            Importe = pago.Importe,
            FormaPago = Constantes.FormasPago.TARJETA,
            Diario = DIARIO,
            Delegacion = pago.Delegacion,
            FormaVenta = pago.FormaVenta,
            ConceptoAdicional = null,
            Clave = Clave(pago),
            // COBRO_REPETIDO no aplica al enlace (la idempotencia va por la clave del pago). El importe de más, según confirmarImporte. Por
            // debajo del efecto sigue siendo 409 (no confirmable) y al crear el enlace no se deja.
            Confirmar = true,
            ConfirmarImporte = confirmarImporte,
            Ensayo = ensayo
        };

        /// <summary>La caja del cobro del enlace: la cuenta del banco de las tarjetas (como el resto de cobros del TPV virtual) y _CobrosTPV.</summary>
        public static CajaCobroSenal Caja(PagoTPV pago, string cuentaBancoTarjeta) => new CajaCobroSenal
        {
            Cuenta = cuentaBancoTarjeta?.Trim(),
            Diario = DIARIO,
            Delegacion = string.IsNullOrWhiteSpace(pago.Delegacion) ? "ALG" : pago.Delegacion.Trim(),
            FormaVenta = string.IsNullOrWhiteSpace(pago.FormaVenta) ? Constantes.FormasVenta.TIENDA_ONLINE : pago.FormaVenta.Trim(),
            AQuien = ""
        };

        /// <summary>El concepto del enlace cuando quien lo crea no pone uno (o pone el genérico).</summary>
        public static string Descripcion(ResultadoCobroEfectoLiquidadoDTO ensayo)
            => $"Pago recibo {ReglasEfectosLiquidados.Referencia(ensayo?.Documento, ensayo?.Efecto)}";
    }
}
