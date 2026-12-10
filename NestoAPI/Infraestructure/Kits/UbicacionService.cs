using NestoAPI.Infraestructure.Contadores;
using NestoAPI.Infraestructure.ExtractosProducto;
using NestoAPI.Models;
using NestoAPI.Models.Kits;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Kits
{
    public class UbicacionService : IUbicacionService
    {
        private readonly IServicioExtractoProducto extractos;
        private readonly INumeradorTraspasos numeradorTraspasos;

        public UbicacionService() : this(null)
        {
        }

        internal UbicacionService(IServicioExtractoProducto extractos, INumeradorTraspasos numeradorTraspasos = null)
        {
            this.extractos = extractos ?? new ServicioExtractoProducto();
            this.numeradorTraspasos = numeradorTraspasos ?? new NumeradorTraspasosSql();
        }

        public async Task<int> PersistirMontarKit(List<PreExtractoProductoDTO> preExtractosUbicados)
        {
            using (var db = new NVEntities())
            {
                using (var transaction = db.Database.BeginTransaction())
                {
                    // El mismo número que antes (último usado + 1), pero reservado en BD de una vez y dentro de la
                    // transacción: dos montajes a la vez ya no se llevan el mismo
                    var traspaso = await numeradorTraspasos.Siguiente(db).ConfigureAwait(false);

                    try
                    {
                        // Parte 1: Insertar registros en una tabla
                        // ... lógica para crear nuevos registros

                        var controlPorAlmacen = new Dictionary<string, bool>();
                        foreach (var alm in preExtractosUbicados.Select(p => p.Almacen).Distinct())
                        {
                            controlPorAlmacen[alm] = await AlmacenGestionaUbicaciones(preExtractosUbicados[0].Empresa, alm);
                        }

                        foreach (var preExtracto in preExtractosUbicados)
                        {
                            bool elAlmacenTieneControlDeUbicaciones = controlPorAlmacen[preExtracto.Almacen];
                            foreach (var ubicacion in preExtracto.Ubicaciones)
                            {
                                if (ubicacion.Estado == Constantes.Ubicaciones.ESTADO_REGISTRO_MONTAR_KITS)
                                {
                                    _ = await extractos.CrearLineas(db, new List<PreExtrProducto> { new PreExtrProducto
                                    {
                                        Empresa = preExtracto.Empresa,
                                        Diario = preExtracto.Diario,
                                        Número = preExtracto.Producto,
                                        Fecha = DateTime.Now,
                                        Almacén = preExtracto.Almacen,
                                        Grupo = preExtracto.Grupo,
                                        Cantidad = (short)ubicacion.Cantidad,
                                        Asiento_Automático = true,
                                        Estado = 1,
                                        Pasillo = ubicacion.Pasillo,
                                        Fila = ubicacion.Fila,
                                        Columna = ubicacion.Columna,
                                        NºTraspaso = traspaso,
                                        Delegación = preExtracto.Almacen, // habría que leerlo de los parámetros
                                        Forma_Venta = Constantes.Empresas.FORMA_VENTA_POR_DEFECTO,
                                        Texto = preExtracto.Texto,
                                        Usuario = preExtracto.Usuario,
                                        Fecha_Modificación = DateTime.Now
                                    } });
                                }
                                if (ubicacion.Id == 0 && elAlmacenTieneControlDeUbicaciones)
                                {
                                    var nuevaUbicacion = new Ubicacion
                                    {
                                        Empresa = ubicacion.Empresa,
                                        Almacén = ubicacion.Almacen,
                                        Número = ubicacion.Producto,
                                        Estado = ubicacion.Estado,
                                        NºTraspaso = traspaso,
                                        Pasillo = ubicacion.Pasillo,
                                        Fila = ubicacion.Fila,
                                        Columna = ubicacion.Columna,
                                        Cantidad = ubicacion.Cantidad,
                                        Usuario = preExtracto.Usuario
                                    };
                                    db.Ubicaciones.Add(nuevaUbicacion);
                                } 
                                else if (ubicacion.Estado == Constantes.Ubicaciones.ESTADO_REGISTRO_MONTAR_KITS && elAlmacenTieneControlDeUbicaciones)
                                {
                                    var ubicacionModificada = db.Ubicaciones.Find(ubicacion.Id);

                                    if (ubicacionModificada != null)
                                    {
                                        ubicacionModificada.Estado = (short)ubicacion.Estado;
                                        ubicacionModificada.NºTraspaso = traspaso;

                                        // Marcar los campos modificados
                                        db.Entry(ubicacionModificada).Property(x => x.Estado).IsModified = true;
                                        db.Entry(ubicacionModificada).Property(x => x.NºTraspaso).IsModified = true;
                                    }                                    
                                }
                                else if (ubicacion.Estado == Constantes.Ubicaciones.ESTADO_A_MODIFICAR_CANTIDAD && elAlmacenTieneControlDeUbicaciones)
                                {
                                    // Obtener la entidad existente del contexto por su clave primaria
                                    var ubicacionModificada = db.Ubicaciones.Find(ubicacion.Id);

                                    // Verificar si la entidad existe antes de intentar modificarla
                                    if (ubicacionModificada != null)
                                    {
                                        ubicacionModificada.Cantidad = (short)ubicacion.Cantidad;
                                        ubicacionModificada.NºTraspaso = traspaso;

                                        if (string.IsNullOrEmpty(ubicacion.Pasillo) && string.IsNullOrEmpty(ubicacion.Fila) && string.IsNullOrEmpty(ubicacion.Columna))
                                        {
                                            ubicacionModificada.Estado = Constantes.Ubicaciones.PENDIENTE_UBICAR;
                                        }
                                        else
                                        {
                                            ubicacionModificada.Estado = Constantes.Ubicaciones.UBICADO;
                                        }

                                        // Marcar los campos modificados
                                        db.Entry(ubicacionModificada).Property(x => x.Cantidad).IsModified = true;
                                        db.Entry(ubicacionModificada).Property(x => x.NºTraspaso).IsModified = true;
                                        db.Entry(ubicacionModificada).Property(x => x.Estado).IsModified = true;
                                    }
                                }
                                else if (elAlmacenTieneControlDeUbicaciones)
                                {
                                    throw new Exception("Estado no contemplado en ubicaciones");
                                }
                                // Almacén sin control de ubicaciones: basta con haber insertado el PreExtrProducto,
                                // no se toca la tabla Ubicaciones.
                            }
                        }
                        db.SaveChanges();

                        // Parte 2: contabilizar el diario (prdExtrProducto, por su único punto de llamada)
                        var resultadoProcedimiento = await extractos.ContabilizarDiario(db,
                            preExtractosUbicados[0].Empresa, preExtractosUbicados[0].Diario, null);

                        // Verificar el resultado del procedimiento almacenado si es necesario
                        if (resultadoProcedimiento <= 0)
                        {
                            throw new Exception("El procedimiento almacenado no se ejecutó correctamente.");
                        }

                        // Commit de la transacción si todo ha ido bien
                        transaction.Commit();
                        return traspaso;
                    }
                    catch (Exception ex)
                    {
                        // Algo salió mal, realizar un rollback. #291: seguro, para que si la
                        // transacción está zombi no se pierda el return 0 de negocio.
                        transaction.RollbackSeguro();
                        // Incidencia 1629: el error ya no se pierde en la consola; el llamante sigue recibiendo 0
                        ElmahHelper.Log(new Exception($"[Montar kit] No se ha podido montar el kit (traspaso {traspaso}); se ha deshecho todo: {ex.Message}", ex),
                            "Sistema (montar kit)");
                        return 0;
                    }
                }
            }

        }

        public async Task<List<UbicacionProductoDTO>> LeerUbicacionesProducto(string empresa, string almacen, string producto)
        {
            using (var db = new NVEntities())
            {
                return await db.Ubicaciones
                    .Where(u => u.Empresa == empresa && u.Almacén == almacen && u.Número == producto && (u.Estado == Constantes.Ubicaciones.UBICADO || u.Estado == Constantes.Ubicaciones.PENDIENTE_UBICAR))
                    .OrderBy(u => u.NºOrden)
                    .Select(u => new UbicacionProductoDTO
                    {
                        Id = u.NºOrden,
                        Empresa = u.Empresa.Trim(),
                        Almacen = u.Almacén.Trim(),
                        Producto = u.Número.Trim(),
                        Cantidad = u.Cantidad,
                        Pasillo = u.Pasillo,
                        Fila = u.Fila,
                        Columna = u.Columna,
                        Estado = (int)u.Estado
                    }).ToListAsync();
            }
        }

        public async Task<bool> AlmacenGestionaUbicaciones(string empresa, string almacen)
        {
            using (var db = new NVEntities())
            {
                var resultado = await db.Database
                    .SqlQuery<bool?>("SELECT CAST(ControlUbicaciones AS bit) FROM Almacenes WHERE Empresa = @p0 AND Número = @p1", empresa, almacen)
                    .FirstOrDefaultAsync();
                return resultado == true;
            }
        }
    }
}