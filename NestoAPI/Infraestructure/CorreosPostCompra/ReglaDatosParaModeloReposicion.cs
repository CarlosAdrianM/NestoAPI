using System;
using System.Collections.Generic;

namespace NestoAPI.Infraestructure.CorreosPostCompra
{
    /// <summary>Si ya hay datos para entrenar un modelo propio de respuesta al recordatorio de reposición, y cuánto falta.</summary>
    public class DatosModeloReposicionDTO
    {
        public bool HayDatos { get; set; }
        /// <summary>Productos de ventana cerrada, Enviado + Control.</summary>
        public int Filas { get; set; }
        /// <summary>De ellos, los que el cliente volvió a pedir (los «sí» del modelo).</summary>
        public int Recompras { get; set; }
        public int Control { get; set; }
        public int FaltanFilas { get; set; }
        public int FaltanRecompras { get; set; }
        public int FaltanControl { get; set; }
        public string Explicacion { get; set; }
    }

    /// <summary>
    /// Carlos (10/12/26): ¿hay ya datos para empezar a entrenar un modelo propio de respuesta al recordatorio (aunque sea solo para
    /// medir cuándo supera a la regla)? Pura. Solo cuentan los productos con la ventana cerrada. Los umbrales son un mínimo para que
    /// un modelo sencillo (pocas variables) no aprenda ruido: unos cientos de filas, al menos unas decenas de «sí» y un grupo de
    /// control con el que comparar.
    /// </summary>
    public static class ReglaDatosParaModeloReposicion
    {
        public const int MINIMO_FILAS = 500;
        public const int MINIMO_RECOMPRAS = 75;
        public const int MINIMO_CONTROL = 100;

        public static DatosModeloReposicionDTO Evaluar(int enviadoProductos, int enviadoRecomprados, int controlProductos, int controlRecomprados)
        {
            int filas = Math.Max(0, enviadoProductos) + Math.Max(0, controlProductos);
            int recompras = Math.Max(0, enviadoRecomprados) + Math.Max(0, controlRecomprados);
            int control = Math.Max(0, controlProductos);
            var datos = new DatosModeloReposicionDTO
            {
                Filas = filas,
                Recompras = recompras,
                Control = control,
                FaltanFilas = Math.Max(0, MINIMO_FILAS - filas),
                FaltanRecompras = Math.Max(0, MINIMO_RECOMPRAS - recompras),
                FaltanControl = Math.Max(0, MINIMO_CONTROL - control)
            };
            datos.HayDatos = datos.FaltanFilas == 0 && datos.FaltanRecompras == 0 && datos.FaltanControl == 0;
            datos.Explicacion = Explicar(datos);
            return datos;
        }

        internal static string Explicar(DatosModeloReposicionDTO d)
        {
            string tiene = $"{d.Filas} productos con la ventana cerrada, {d.Recompras} recompras y {d.Control} de control";
            if (d.HayDatos)
            {
                return $"Ya hay datos para entrenar un modelo propio: {tiene} (mínimo {MINIMO_FILAS}, {MINIMO_RECOMPRAS} y {MINIMO_CONTROL}).";
            }
            var faltan = new List<string>();
            if (d.FaltanFilas > 0)
            {
                faltan.Add($"{d.FaltanFilas} productos");
            }
            if (d.FaltanRecompras > 0)
            {
                faltan.Add($"{d.FaltanRecompras} recompras");
            }
            if (d.FaltanControl > 0)
            {
                faltan.Add($"{d.FaltanControl} productos de control");
            }
            return $"Todavía no hay datos para un modelo propio: {tiene}. Faltan {string.Join(", ", faltan)} " +
                $"(mínimo {MINIMO_FILAS} productos, {MINIMO_RECOMPRAS} recompras y {MINIMO_CONTROL} de control).";
        }
    }
}
