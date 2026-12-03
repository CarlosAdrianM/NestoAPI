using NestoAPI.Infraestructure.ValidadoresPedido;
using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure
{
    public class GestorPrecios
    {
        public static bool calcularAplicarDescuento(Producto producto)
        {
            return calcularAplicarDescuento(producto.Aplicar_Dto, producto.Familia, producto.SubGrupo);
        }

        public static bool calcularAplicarDescuento(bool aplicarDescuento, string familia, string subGrupo)
        {
            // Esto podríamos sacarlo a otra clase que sea más fácil de mantener
            // if (!aplicarDescuento || familia == "Ramason" || subGrupo == "ACP")
            if (!aplicarDescuento)
            {
                return false;
            }
            else
            {
                return true;
            }

        }

        public static void calcularDescuentoProducto(PrecioDescuentoProducto datos)
        {
            using (NVEntities db = new NVEntities())
            {
                calcularDescuentoProducto(datos, db);
            }
        }

        // Issue #229: en DescuentosProducto solo puede haber una fila aplicable por filtro.
        // Si hay más de una (p.ej. dos familias que solo difieren en mayúsculas y que SQL Server
        // considera iguales), es un error de datos: se lanza un error que indica qué está duplicado
        // para que el usuario lo corrija, en vez del genérico "La secuencia contiene más de un elemento".
        //
        // Issue #423: este método es el embudo por el que pasan 10 de los 12 niveles de descuento,
        // así que el filtro de vigencia se pone AQUÍ y no en cada nivel. Los otros dos niveles
        // (precio y descuento de tarifa por producto, que no pueden usar SingleOrDefault porque
        // admiten varias filas escalonadas por CantidadMínima) lo aplican por su cuenta.
        // Efecto colateral bueno: una fila caducada tampoco cuenta ya como duplicada, así que dos
        // campañas consecutivas sobre el mismo producto dejan de ser un error de datos.
        private static DescuentosProducto BuscarDescuentoUnico(NVEntities db, System.Linq.Expressions.Expression<Func<DescuentosProducto, bool>> filtro, PrecioDescuentoProducto datos, string ambito)
        {
            try
            {
                return Vigencia.Vigentes(db.DescuentosProductoes).SingleOrDefault(filtro);
            }
            catch (InvalidOperationException ex)
            {
                throw new Exceptions.DescuentosDuplicadosException(ambito, datos.producto.Empresa?.Trim(), datos.cliente?.Trim(), ex);
            }
        }

        // Issue #229: sobrecarga con el contexto inyectado para poder testear el control de duplicados.
        internal static void calcularDescuentoProducto(PrecioDescuentoProducto datos, NVEntities db)
        {

            DescuentosProducto dtoProducto;

            datos.descuentoCalculado = 0;
            datos.filaDescuento = null;
            datos.precioCalculado = (decimal)datos.producto.PVP;

            datos.aplicarDescuento = calcularAplicarDescuento(datos.aplicarDescuento, datos.producto.Familia, datos.producto.SubGrupo);

            // En Nesto Viejo, si no tiene el aplicar descuento marcado, solo calcula precios especiales, pero no descuentos
            // Ahora hacemos que no calcule nada, por eso lo pongo aquí arriba.
            if (!datos.aplicarDescuento)
            {
                return;
            }


            {
                // AQUÍ CALCULA PRECIOS, NO DESCUENTOS
                //select precio from descuentosproducto with (nolock) where [nº cliente]='15191     ' and contacto='0  ' and [nº producto]= '29487' and empresa='1  ' AND CANTIDADMÍNIMA<=1

                dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Nº_Cliente == datos.cliente && d.Contacto == datos.contacto && d.Nº_Producto == datos.producto.Número && d.CantidadMínima <= datos.cantidad,
                    datos, $"el precio especial del producto {datos.producto.Número?.Trim()} del cliente {datos.cliente?.Trim()} (contacto {datos.contacto?.Trim()})");
                // Distribuidores (Carlos 20/11/26): con precio especial PROPIO del producto no se compone la campaña.
                bool precioEspecialPropio = false;
                if (dtoProducto != null && dtoProducto.Precio < datos.precioCalculado)
                {
                    datos.precioCalculado = (decimal)dtoProducto.Precio;
                    precioEspecialPropio = true;
                }
                //select precio from descuentosproducto with (nolock) where [nº cliente]='15191     '  and [nº producto]= '29487' and empresa='1  ' AND CantidadMínima<=1
                //select recargopvp from clientes with (nolock) where empresa='1  ' and [nº cliente]='15191     ' and contacto='0  '
                //select top 1 precio,cantidadminima from descuentosproducto where cantidadminíma<=1 and  empresa='1  ' and [Nº Producto]='29352' and [nº cliente]='15191     ' and contacto='0  ' order by cantidadminima desc
                //select top 1 precio,cantidadminima from descuentosproducto where cantidadminíma<=1 and  empresa='1  ' and [Nº Producto]='29352' and [nº cliente]='15191     '  order by cantidadminima desc
                dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Nº_Cliente == datos.cliente && d.Nº_Producto == datos.producto.Número && d.CantidadMínima <= datos.cantidad,
                    datos, $"el precio especial del producto {datos.producto.Número?.Trim()} del cliente {datos.cliente?.Trim()}");
                if (dtoProducto != null && dtoProducto.Precio < datos.precioCalculado)
                {
                    datos.precioCalculado = (decimal)dtoProducto.Precio;
                    precioEspecialPropio = true;
                }
                //select top 1 precio,cantidadminima from descuentosproducto where cantidadminíma<=1 and  empresa='1  ' and [Nº Producto]='29352' and [nº cliente] is null and [nºproveedor] is null order by cantidadminima desc
                // Black Friday 2026 (Carlos 24/11/26): con dos filas de tarifa del mismo producto y la misma CantidadMínima
                // (un precio fijo de siempre y la fila de una campaña) gana lo mejor para el cliente: la de menor precio.
                // Antes salía la que SQL devolviera primero.
                dtoProducto = TarifaSinCampanaExcluida(Vigencia.Vigentes(db.DescuentosProductoes), datos)
                    .Where(d => d.Empresa == datos.producto.Empresa && d.Nº_Producto == datos.producto.Número && d.CantidadMínima <= datos.cantidad && d.Nº_Cliente == null && d.NºProveedor == null)
                    .OrderByDescending(d => d.CantidadMínima)
                    .ThenBy(d => d.Precio == null || d.Precio <= 0 ? 1 : 0)
                    .ThenBy(d => d.Precio)
                    .FirstOrDefault();
                if (dtoProducto != null && dtoProducto.Precio < datos.precioCalculado)
                {
                    datos.precioCalculado = (decimal)dtoProducto.Precio;
                }

                // CALCULA DESCUENTOS
                //select * from descuentosproducto where empresa='1  ' and [nº producto]='29352' and [nº cliente] is null and nºproveedor is null and familia is null
                //select * from descuentosproducto where empresa='1  ' and grupoproducto='PEL' and [nº cliente] is null and  nºproveedor is null and familia is null

                //select * from descuentosproducto where empresa='1  ' and grupoproducto='PEL' and [nº cliente]='15191     ' and nºproveedor is null and familia is null

                //select isnull(max(descuento),0) from descuentosproducto where [nº cliente]='15191     ' and empresa='1  ' and grupoproducto='PEL' and cantidadmínima<=1 and familia is null and nºproveedor is null
                dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Familia == datos.producto.Familia && d.CantidadMínima <= datos.cantidad && d.NºProveedor == null && d.GrupoProducto == null && d.FiltroProducto == null && d.Nº_Cliente == null,
                    datos, $"la familia {datos.producto.Familia?.Trim()}");
                if (dtoProducto != null) // && dtoProducto.Descuento > datos.descuentoCalculado)
                {
                    datos.descuentoCalculado = dtoProducto.Descuento;
                    datos.filaDescuento = dtoProducto;
                }

                dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Familia == datos.producto.Familia && d.CantidadMínima <= datos.cantidad && d.NºProveedor == null && d.GrupoProducto == datos.producto.Grupo && d.FiltroProducto == null && d.Nº_Cliente == null && d.SubGrupoProducto == null, // #467: las filas con subgrupo son otro nivel
                    datos, $"la familia {datos.producto.Familia?.Trim()} (grupo {datos.producto.Grupo?.Trim()})");
                if (dtoProducto != null) // && dtoProducto.Descuento > datos.descuentoCalculado)
                {
                    datos.descuentoCalculado = dtoProducto.Descuento;
                    datos.filaDescuento = dtoProducto;
                }

                // NestoAPI#467: familia + grupo + subgrupo, donde la categoría del producto es la
                // principal de la ficha O cualquiera de sus secundarias. "Maystar en COS/OUT al 15 %"
                // es una fila, y un producto de Maystar que entre mañana en Outlet la hereda sin tocar
                // nada. Misma forma que los otros niveles de familia: ASIGNA (pisa lo anterior aunque
                // sea menor); el nivel de producto, más abajo, sigue ganando solo si es mayor.
                dtoProducto = BuscarDescuentoCategoria(db, datos);
                if (dtoProducto != null)
                {
                    datos.descuentoCalculado = dtoProducto.Descuento;
                    datos.filaDescuento = dtoProducto;
                }

                dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Nº_Cliente == datos.cliente && d.Familia == null && d.CantidadMínima <= datos.cantidad && d.NºProveedor == null && d.GrupoProducto == datos.producto.Grupo,
                    datos, $"el grupo {datos.producto.Grupo?.Trim()} del cliente {datos.cliente?.Trim()}");
                if (dtoProducto != null) // && dtoProducto.Descuento > datos.descuentoCalculado)
                {
                    datos.descuentoCalculado = dtoProducto.Descuento;
                    datos.filaDescuento = dtoProducto;
                }
                //select * from descuentosproducto where empresa='1  ' and familia='Lisap     ' and [nº cliente]='15191     ' and nºproveedor is null and grupoproducto is null
                //select isnull(max(descuento),0) from descuentosproducto where [nº cliente]='15191     ' and empresa='1  ' and familia='Lisap     ' and cantidadmínima<=1 and nºproveedor is null  and grupoproducto is null
                dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Nº_Cliente == datos.cliente && d.Familia == datos.producto.Familia && d.CantidadMínima <= datos.cantidad && d.NºProveedor == null && d.GrupoProducto == null && d.FiltroProducto == null,
                    datos, $"la familia {datos.producto.Familia?.Trim()} del cliente {datos.cliente?.Trim()}");
                if (dtoProducto != null)// && dtoProducto.Descuento > datos.descuentoCalculado)
                {
                    datos.descuentoCalculado = dtoProducto.Descuento;
                    datos.filaDescuento = dtoProducto;
                }
                // Descuento por familia con filtro y contacto
                // Issue #229: el guard d.FiltroProducto != null replica la semántica de SQL (LIKE NULL no
                // matchea ninguna fila) y evita el ArgumentNullException de StartsWith(null) en memoria.
                dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Nº_Cliente == datos.cliente && d.Contacto == datos.contacto && d.Familia == datos.producto.Familia && d.FiltroProducto != null && datos.producto.Nombre.StartsWith(d.FiltroProducto) && d.CantidadMínima <= datos.cantidad && d.NºProveedor == null && d.GrupoProducto == null,
                    datos, $"la familia {datos.producto.Familia?.Trim()} con filtro de producto del cliente {datos.cliente?.Trim()} (contacto {datos.contacto?.Trim()})");
                if (dtoProducto != null) // && dtoProducto.Descuento > datos.descuentoCalculado)
                {
                    datos.descuentoCalculado = dtoProducto.Descuento;
                    datos.filaDescuento = dtoProducto;
                }
                // Descuento por familia con filtro sin contacto
                if (dtoProducto == null) // solo entramos si no ha encontrado el descuento con el contacto
                {
                    dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Nº_Cliente == datos.cliente && d.Contacto == null && d.Familia == datos.producto.Familia && d.FiltroProducto != null && datos.producto.Nombre.StartsWith(d.FiltroProducto) && d.CantidadMínima <= datos.cantidad && d.NºProveedor == null && d.GrupoProducto == null,
                        datos, $"la familia {datos.producto.Familia?.Trim()} con filtro de producto del cliente {datos.cliente?.Trim()}");
                    if (dtoProducto != null) // && dtoProducto.Descuento > datos.descuentoCalculado)
                    {
                        datos.descuentoCalculado = dtoProducto.Descuento;
                        datos.filaDescuento = dtoProducto;
                    datos.filaDescuento = dtoProducto;
                    }
                }
                //select * from descuentosproducto where empresa='1  ' and familia='Lisap     ' and [nº cliente]='15191     ' and grupoproducto='PEL' and nºproveedor is null
                dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Nº_Cliente == datos.cliente && d.Familia == datos.producto.Familia && d.CantidadMínima <= datos.cantidad && d.NºProveedor == null && d.GrupoProducto == datos.producto.Grupo,
                    datos, $"la familia {datos.producto.Familia?.Trim()} (grupo {datos.producto.Grupo?.Trim()}) del cliente {datos.cliente?.Trim()}");
                if (dtoProducto != null) // && dtoProducto.Descuento > datos.descuentoCalculado)
                {
                    datos.descuentoCalculado = dtoProducto.Descuento;
                    datos.filaDescuento = dtoProducto;
                }

                // Distribuidores (Carlos 20/11/26): lo que lleva el cliente SIN la fila de tarifa del producto (su «propio»).
                decimal propioSinCampana = datos.descuentoCalculado;
                // Mismo desempate (Carlos 24/11/26): a igual CantidadMínima, la fila de mayor descuento.
                dtoProducto = TarifaSinCampanaExcluida(Vigencia.Vigentes(db.DescuentosProductoes), datos)
                    .Where(d => d.Empresa == datos.producto.Empresa && d.Producto.Número == datos.producto.Número && d.Nº_Cliente == null && d.Familia == null && d.CantidadMínima <= datos.cantidad && d.NºProveedor == null && d.GrupoProducto == null)
                    .OrderByDescending(d => d.CantidadMínima)
                    .ThenByDescending(d => d.Descuento)
                    .FirstOrDefault();
                DescuentosProducto filaTarifaProducto = dtoProducto;
                if (dtoProducto != null && dtoProducto.Descuento > datos.descuentoCalculado)
                {
                    datos.descuentoCalculado = dtoProducto.Descuento;
                    datos.filaDescuento = dtoProducto;
                }

                //select * from descuentosproducto where empresa='1  ' and [nº producto]='29352' and [nº cliente]='15191     ' and nºproveedor is null and familia is null
                dtoProducto = BuscarDescuentoUnico(db, d => d.Empresa == datos.producto.Empresa && d.Nº_Cliente == datos.cliente && d.Nº_Producto == datos.producto.Número && d.CantidadMínima <= datos.cantidad && d.NºProveedor == null && d.Familia == null,
                    datos, $"el descuento del producto {datos.producto.Número?.Trim()} del cliente {datos.cliente?.Trim()}");
                if (dtoProducto != null)// && dtoProducto.Descuento > datos.descuentoCalculado)
                {
                    datos.descuentoCalculado = dtoProducto.Descuento;
                    datos.filaDescuento = dtoProducto;
                    propioSinCampana = dtoProducto.Descuento;
                }

                // Distribuidores: con una campaña marcada (dbo.CampanasAcumulanDistribuidores), la campaña ENCIMA del suyo.
                // Sin marca, o si no es distribuidor, no cambia nada.
                decimal antesDeDistribuidor = datos.descuentoCalculado;
                datos.descuentoCalculado = ConCampanaDeDistribuidor(datos, filaTarifaProducto, propioSinCampana, precioEspecialPropio);
                if (datos.descuentoCalculado != antesDeDistribuidor)
                {
                    datos.filaDescuento = filaTarifaProducto; // compuesto con la campaña: el motivo es la campaña
                }

                // Carlos 25/04/19: si es material promocional va con el 100% de descuento
                if (datos.producto.SubGrupo == Constantes.Productos.SUBGRUPO_MUESTRAS)
                {
                    datos.descuentoCalculado = 1;
                    datos.filaDescuento = null; // el 100 % es por ser muestra, no por una fila
                }

                if (datos.precioCalculado < datos.producto.PVP * (1 - datos.descuentoCalculado))
                {
                    datos.descuentoCalculado = 0;
                    datos.filaDescuento = null;
                }
                else
                {
                    datos.precioCalculado = (decimal)datos.producto.PVP;
                }

                // Si quisiéramos comprobar también las condiciones que tiene en ficha, descomentar la siguiente línea
                // comprobarCondiciones(datos);
            }
        }

        /// <summary>
        /// NestoAPI#889 (Black Friday 2026, Carlos 24/11/26): «sin la campaña». Solo si se pide (<see cref="PrecioDescuentoProducto.campanaExcluida"/>):
        /// las filas de tarifa del producto (sin cliente ni proveedor) de esa campaña no cuentan. Sin el dato, la consulta es la de siempre.
        /// </summary>
        private static IQueryable<DescuentosProducto> TarifaSinCampanaExcluida(IQueryable<DescuentosProducto> filas, PrecioDescuentoProducto datos)
        {
            if (string.IsNullOrWhiteSpace(datos.campanaExcluida))
            {
                return filas;
            }
            string campana = datos.campanaExcluida.Trim();
            return filas.Where(d => d.Campana == null || d.Campana.Trim() != campana);
        }

        /// <summary>
        /// Distribuidores (Carlos 20/11/26): si la fila de tarifa del producto que ha elegido el motor es de una campaña marcada
        /// para distribuidores y el cliente lo es, el descuento compuesto (<see cref="Campanas.DescuentoDistribuidorCampana"/>).
        /// Primero la marca (caché en memoria): sin campaña marcada no se pregunta nada más y el resultado es el de siempre.
        /// </summary>
        private static decimal ConCampanaDeDistribuidor(PrecioDescuentoProducto datos, DescuentosProducto filaTarifaProducto, decimal propioSinCampana,
            bool precioEspecialPropio)
        {
            if (filaTarifaProducto == null || string.IsNullOrWhiteSpace(filaTarifaProducto.Campana)
                || !Campanas.CampanasAcumulanDistribuidores.EstaMarcada(filaTarifaProducto.Campana, DateTime.Today))
            {
                return datos.descuentoCalculado;
            }
            bool esDistribuidor = Clientes.ClientesDistribuidores.EsDistribuidor(datos.producto.Empresa, datos.cliente);
            return Campanas.DescuentoDistribuidorCampana.Aplicar(datos.descuentoCalculado, propioSinCampana, filaTarifaProducto.Descuento,
                true, esDistribuidor, precioEspecialPropio);
        }

        /// <summary>
        /// NestoAPI#467: la fila de familia + grupo + subgrupo que aplica a este producto, si la hay.
        /// Solo se pregunta por las categorías del producto cuando su familia tiene alguna fila con
        /// subgrupo: para el 99 % de los productos no hay consulta extra.
        /// </summary>
        private static DescuentosProducto BuscarDescuentoCategoria(NVEntities db, PrecioDescuentoProducto datos)
        {
            List<DescuentosProducto> filasConSubgrupo = Vigencia.Vigentes(db.DescuentosProductoes)
                .Where(d => d.Empresa == datos.producto.Empresa && d.Familia == datos.producto.Familia
                    && d.SubGrupoProducto != null && d.CantidadMínima <= datos.cantidad
                    && d.NºProveedor == null && d.Nº_Cliente == null && d.FiltroProducto == null && d.Nº_Producto == null)
                .ToList();
            if (filasConSubgrupo.Count == 0)
            {
                return null;
            }
            return ElegirDescuentoDeCategoria(filasConSubgrupo, CategoriasDelProducto(db, datos.producto));
        }

        /// <summary>La categoría principal de la ficha más las secundarias (ProductosCategoriasSecundarias, #414).</summary>
        internal static List<CategoriaProducto> CategoriasDelProducto(NVEntities db, Producto producto)
        {
            List<CategoriaProducto> categorias = new List<CategoriaProducto>();
            if (!string.IsNullOrWhiteSpace(producto.Grupo) && !string.IsNullOrWhiteSpace(producto.SubGrupo))
            {
                categorias.Add(new CategoriaProducto(producto.Grupo, producto.SubGrupo));
            }
            categorias.AddRange(db.ProductosCategoriasSecundarias
                .Where(c => c.Empresa == producto.Empresa && c.Número == producto.Número)
                .Select(c => new { c.Grupo, c.SubGrupo })
                .ToList()
                .Select(c => new CategoriaProducto(c.Grupo, c.SubGrupo)));
            return categorias;
        }

        /// <summary>
        /// De las filas con subgrupo de la familia, la que casa con alguna categoría del producto.
        /// Si casan varias (Fama Fabre está en COS/OUT y en COS/OUM con filas distintas), la de mayor
        /// CantidadMínima y, a igualdad, la de mayor descuento. Pura, para poder probarla sin BD.
        /// </summary>
        internal static DescuentosProducto ElegirDescuentoDeCategoria(IEnumerable<DescuentosProducto> filasConSubgrupo, IEnumerable<CategoriaProducto> categorias)
        {
            HashSet<string> claves = new HashSet<string>((categorias ?? Enumerable.Empty<CategoriaProducto>()).Select(c => c.Clave));
            return (filasConSubgrupo ?? Enumerable.Empty<DescuentosProducto>())
                .Where(f => f.SubGrupoProducto != null && claves.Contains(CategoriaProducto.ClaveDe(f.GrupoProducto, f.SubGrupoProducto)))
                .OrderByDescending(f => f.CantidadMínima)
                .ThenByDescending(f => f.Descuento)
                .FirstOrDefault();
        }

        private static void cargarListaCondiciones()
        {
            // Rellenamos la lista estática de las condiciones que queremos comprobar.
            // Se implenta de esta forma para que sea sencillo en el futuro poner o 
            // o quitar condiciones, ya que se implementa como clases individuales que
            // implementan el interfaz ICondicionPrecioDescuento
            listaCondiciones.Add(new OtrosAparatosNoPuedeLlevarDescuento());
            listaCondiciones.Add(new DuNoPuedeLlevarCualquierDescuento());
            listaCondiciones.Add(new RamasonNoPuedeLlevarNingunDescuento());
            listaCondiciones.Add(new CerasConPrecioMinimo());
            listaCondiciones.Add(new ThuyaNoPuedeLlevarCualquierDescuento());
        }

        // NestoAPI#461: las dos listas son estáticas y las comparten TODAS las peticiones del
        // proceso. Antes se llenaban con .Add() sobre la lista ya publicada, con el patrón "si
        // está vacía, cárgala" y sin candado, y eso daba dos fallos distintos con varias
        // peticiones a la vez:
        //
        //   1. Un hilo enumeraba el foreach mientras otro añadía -> "Colección modificada" y el
        //      pedido, que era correcto, se caía (04/09/26, pedido de MariaJose).
        //   2. Dos hilos veían la lista vacía y cargaban los dos: como no se limpiaba antes de
        //      añadir, la lista se quedaba con 12 validadores en vez de 6 para el resto de la
        //      vida del proceso, y cada motivo de denegación salía repetido. Este NO lanzaba nada
        //      (comprobado el 07/09/26: ninguno de los 373 mensajes multi-motivo desde junio trae
        //      un motivo repetido, así que no llegó a pasar; pero la carrera estaba abierta).
        //
        // Ahora la lista se construye ENTERA aparte y se publica con una única asignación de
        // referencia, que es atómica: nadie puede ver una lista a medio llenar, y si dos hilos
        // coinciden el peor caso es construir dos veces lo mismo y que gane una. El candado con
        // doble comprobación evita incluso eso.
        private static readonly object candadoValidadores = new object();

        private static void CargarListaValidadoresPedido()
        {
            CargarValidadoresDenegacion();
            CargarValidadoresAceptacion();
        }

        private static void CargarValidadoresDenegacion()
        {
            lock (candadoValidadores)
            {
                if (listaValidadoresDenegacion != null && listaValidadoresDenegacion.Count > 0)
                {
                    return;
                }

                listaValidadoresDenegacion = new List<IValidadorDenegacion>
                {
                    new ValidadorOfertasPermitidas(),
                    new ValidadorDescuentosPermitidos(),
                    new ValidadorOtrosAparatosSiempreSinDescuento(),
                    new ValidadorLimiteRegalos(),
                    new ValidadorOfertaSinBeneficio(),
                    new ValidadorFamiliasIncompatibles(),
                    new ValidadorRegaloSinStock()
                };
            }
        }

        private static void CargarValidadoresAceptacion()
        {
            lock (candadoValidadores)
            {
                if (listaValidadoresAceptacion != null && listaValidadoresAceptacion.Count > 0)
                {
                    return;
                }

                listaValidadoresAceptacion = new List<IValidadorAceptacion>
                {
                    // NestoAPI#613: la línea del cupón (sus reglas son duras, fuera del pipeline). La primera: el motivo del
                    // rechazo que se enseña si nadie acepta es el del último.
                    new ValidadorCupon(),
                    // NestoAPI#912: una unidad del regalo de bienvenida en el primer pedido del cliente. No va la última: si nadie
                    // acepta, el motivo que se enseña es el del último de la lista.
                    new ValidadorRegaloPrimerPedido(),
                    new ValidadorOfertasCombinadas(),
                    new ValidadorOfertasEscalonadas(),
                    new ValidadorMuestrasYMaterialPromocional(),
                    new ValidadorRegalosTiendaOnline(),
                    new ValidadorDescuentoTiendaOnline(),
                    new ValidadorGanavisiones(),
                    new ValidadorRegaloPorImportePedido()
                };
            }
        }

        public static bool comprobarCondiciones(PrecioDescuentoProducto datos)
        {
            // Primero miramos si ese precio está en las oferta (tiene metidos los precios generales para todos los clientes)
            if (!datos.descuentosRellenos)
            {
                using (NVEntities db = new NVEntities())
                {
                    // Lo hacemos así para que se pueda rellenar por fuera para los test
                    datos.descuentosProducto = Vigencia.Vigentes(db.DescuentosProductoes).OrderByDescending(d => d.CantidadMínima).Where(d => d.Empresa == datos.producto.Empresa && d.Nº_Producto == datos.producto.Número && d.CantidadMínima <= datos.cantidad && d.Nº_Cliente == null && d.NºProveedor == null).ToList();
                }
            }
            if (datos.descuentosProducto != null)
            {
                // Issue #423: la vigencia se comprueba también aquí, en memoria, porque la lista se
                // puede rellenar desde fuera (descuentosRellenos) y entonces no ha pasado por el
                // filtro de la consulta.
                // A igual CantidadMínima (Carlos 24/11/26), la fila que más barato deja el producto: la más favorable al cliente.
                DescuentosProducto dtoProducto = datos.descuentosProducto
                    .Where(d => d.CantidadMínima <= datos.cantidad && Vigencia.EsVigente(d))
                    .OrderByDescending(d => d.CantidadMínima)
                    .ThenBy(d => d.Precio == null ? 1 : 0)
                    .ThenBy(d => d.Precio * (1 - d.Descuento))
                    .FirstOrDefault();
                if (dtoProducto != null && dtoProducto.Precio * (1 - dtoProducto.Descuento) <= datos.producto.PVP * (1 - datos.descuentoReal))
                {
                    return true;
                }
            }


            // Recorre listaCondiciones y mira una a una si "datos" cumplen todas las condiciones
            // Devuelve true si cumple todas y false si alguna no se cumple
            // Las que no se cumplen son corregidas durante la comprobación
            if (listaCondiciones == null || listaCondiciones.Count == 0)
            {
                cargarListaCondiciones();
            }

            bool cumpleTodasLasCondiciones = true;

            // Cambiar el for por un while para mejorar rendimiento
            foreach (ICondicionPrecioDescuento condicion in listaCondiciones)
            {
                cumpleTodasLasCondiciones = condicion.precioAceptado(datos) && cumpleTodasLasCondiciones;
            }
            ;
            return cumpleTodasLasCondiciones;
        }

        public static List<ICondicionPrecioDescuento> listaCondiciones = new List<ICondicionPrecioDescuento>();

        // Dos listas de validadores:
        // - Denegación: son aquellos que buscan los pedidos que NO son válidos
        // - Aceptación: una vez un validador de denegación ha encontrado un pedido que NO es válido
        //   se pasa el validador de aceptación por si hay algún motivo para que SÍ sea válido
        public static List<IValidadorDenegacion> listaValidadoresDenegacion = new List<IValidadorDenegacion>();
        public static List<IValidadorAceptacion> listaValidadoresAceptacion = new List<IValidadorAceptacion>();


        // Es para poder sobreescribirlo en los tests
        public static IServicioPrecios servicio = new ServicioPrecios();

        // Método para validar todas las ofertas de un pedido        
        // NestoAPI#517: cada validación usa su propia caché de lecturas (ServicioPreciosCacheado): los
        // validadores preguntan por los mismos productos una y otra vez (ProductosMismoPrecio recorre el
        // pedido entero por cada producto), y sin caché un pedido de 30 líneas eran cientos de consultas.
        // Feria online 11/26: los pedidos de la tienda online se validan con las ofertas vigentes el día del
        // pedido (VigenciaPedidoTienda); los demás, con hoy, como siempre.
        // Carlos 11/11/26: y solo si quien lo pasa es de la tienda online o de Dirección (lo decide el controlador con su
        // principal, VigenciaPedidoTienda.PuedeValidarConDiaDelPedido); sin ese dato, con hoy.
        public static RespuestaValidacion EsPedidoValido(PedidoVentaDTO pedido)
        {
            return EsPedidoValido(pedido, usuarioPuedeValidarConDiaDelPedido: false);
        }

        /// <summary>Como <see cref="EsPedidoValido(PedidoVentaDTO)"/>, diciendo si el usuario puede validar con el día del pedido.</summary>
        public static RespuestaValidacion EsPedidoValido(PedidoVentaDTO pedido, bool usuarioPuedeValidarConDiaDelPedido)
        {
            return EsPedidoValidoConFechaDelPedido(pedido, pedido?.fecha, usuarioPuedeValidarConDiaDelPedido);
        }

        /// <summary>
        /// Como <see cref="EsPedidoValido(PedidoVentaDTO, bool)"/>, pero con la fecha del pedido que se le da (en la
        /// modificación, la del pedido guardado, no la que mande el cliente).
        /// </summary>
        public static RespuestaValidacion EsPedidoValidoConFechaDelPedido(PedidoVentaDTO pedido, DateTime? fechaPedido, bool usuarioPuedeValidarConDiaDelPedido)
        {
            IServicioPrecios servicioValidacion = VigenciaPedidoTienda.ServicioParaValidar(servicio, pedido, fechaPedido, DateTime.Today,
                usuarioPuedeValidarConDiaDelPedido);
            return EsPedidoValido(pedido, ServicioPreciosCacheado.Envolver(servicioValidacion));
        }

        /// <summary>
        /// NestoAPI#517: la misma validación con el servicio que se le pase. Las sugerencias de ofertas
        /// validan el pedido una vez por candidata y comparten UNA caché en toda la petición.
        /// </summary>
        public static RespuestaValidacion EsPedidoValido(PedidoVentaDTO pedido, IServicioPrecios servicio)
        {
            // NestoAPI#691: la línea de un curso de la plantilla (con evento) vale el importe de su modalidad, sin descuentos: la fija
            // la API y los validadores de precio no la miran (se validan las demás y se devuelve la línea a su sitio).
            List<LineaPedidoVentaDTO> cursos = pedido?.Lineas?.Where(Eventos.ReglasCursosPlantilla.EsLineaConEvento).ToList();
            if (cursos == null || !cursos.Any())
            {
                return EsPedidoValidoSinCursos(pedido, servicio);
            }
            foreach (LineaPedidoVentaDTO curso in cursos)
            {
                _ = pedido.Lineas.Remove(curso);
            }
            try
            {
                return EsPedidoValidoSinCursos(pedido, servicio);
            }
            finally
            {
                foreach (LineaPedidoVentaDTO curso in cursos)
                {
                    pedido.Lineas.Add(curso);
                }
            }
        }

        private static RespuestaValidacion EsPedidoValidoSinCursos(PedidoVentaDTO pedido, IServicioPrecios servicio)
        {
            RespuestaValidacion respuesta = new RespuestaValidacion
            {
                ValidacionSuperada = true
            };

            if (pedido.cliente == Constantes.ClientesEspeciales.EL_EDEN)
            {
                return respuesta;
            }

            if (listaValidadoresDenegacion == null || listaValidadoresDenegacion.Count == 0)
            {
                CargarValidadoresDenegacion();
            }

            // NestoAPI#461: se recorre una referencia estable, no el campo estático: si otro hilo
            // publica una lista nueva a mitad del foreach, este pedido termina con la que empezó.
            List<IValidadorDenegacion> validadoresDenegacion = listaValidadoresDenegacion;

            List<string> erroresAcumulados = new List<string>();
            // NestoAPI#501: si alguno de los errores que quedan en pie exige un permiso propio, la
            // respuesta se lo lleva: el controlador no deja saltarselo con el permiso general.
            string permisoNecesario = null;
            string ultimoMotivoExitoso = null;
            bool hayMotivoDeValidadorAceptacion = false; // NUEVO
            // H1 (15/07/26): el flag de "denegado expresamente" de los errores acumulados se
            // consolida en la respuesta final (antes se perdía y el X-Context de ELMAH y los
            // clientes lo veían siempre a false).
            bool algunaDenegadaExpresamente = false;

            foreach (IValidadorDenegacion validador in validadoresDenegacion)
            {
                RespuestaValidacion respuestaValidacion = validador.EsPedidoValido(pedido, servicio);

                // Guardamos mensajes informativos cuando la validación pasa
                // PERO no sobrescribimos mensajes de validadores de aceptación
                if (respuestaValidacion.ValidacionSuperada && !string.IsNullOrEmpty(respuestaValidacion.Motivo) && !hayMotivoDeValidadorAceptacion)
                {
                    ultimoMotivoExitoso = respuestaValidacion.Motivo;
                }

                if (!respuestaValidacion.ValidacionSuperada)
                {
                    // Procesamos CADA error encontrado por el validador
                    if (respuestaValidacion.Errores != null && respuestaValidacion.Errores.Any())
                    {
                        foreach (var error in respuestaValidacion.Errores)
                        {
                            RespuestaValidacion respuestaAceptacion = null;
                            if (!error.AutorizadaDenegadaExpresamente)
                            {
                                respuestaAceptacion = GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, error.ProductoId, servicio);
                                if (respuestaAceptacion.ValidacionSuperada)
                                {
                                    // Este error está justificado - guardamos el motivo de aceptación
                                    if (!string.IsNullOrEmpty(respuestaAceptacion.Motivo))
                                    {
                                        ultimoMotivoExitoso = respuestaAceptacion.Motivo;
                                        hayMotivoDeValidadorAceptacion = true; // NUEVO: marcamos que viene de aceptación
                                    }
                                    continue;
                                }
                            }

                            // Acumulamos el error no justificado. Si un validador de aceptación reconoció
                            // el producto y dio un motivo específico (p. ej. "supera el 5 % del pedido"),
                            // lo preferimos al genérico de denegación ("No se encuentra autorizado el 100 %").
                            string motivoError = (respuestaAceptacion != null && respuestaAceptacion.MotivoEspecifico
                                    && !string.IsNullOrEmpty(respuestaAceptacion.Motivo))
                                ? respuestaAceptacion.Motivo
                                : error.Motivo;
                            if (!string.IsNullOrEmpty(motivoError))
                            {
                                erroresAcumulados.Add(motivoError);
                            }
                            algunaDenegadaExpresamente |= error.AutorizadaDenegadaExpresamente;
                            permisoNecesario = permisoNecesario
                                ?? error.PermisoNecesario
                                ?? respuestaValidacion.PermisoNecesario;
                        }
                    }
                    else
                    {
                        // Compatibilidad con validadores que no usan Errores
                        RespuestaValidacion respuestaAceptacion = null;
                        if (!respuestaValidacion.AutorizadaDenegadaExpresamente)
                        {
                            respuestaAceptacion = GestorPrecios.ComprobarValidadoresDeAceptacion(pedido, respuestaValidacion.ProductoId, servicio);
                            if (respuestaAceptacion.ValidacionSuperada)
                            {
                                if (!string.IsNullOrEmpty(respuestaAceptacion.Motivo))
                                {
                                    ultimoMotivoExitoso = respuestaAceptacion.Motivo;
                                    hayMotivoDeValidadorAceptacion = true; // NUEVO: marcamos que viene de aceptación
                                }
                                continue;
                            }
                        }

                        // Preferimos el motivo específico del validador de aceptación al genérico de denegación.
                        string motivoDenegacion = (respuestaAceptacion != null && respuestaAceptacion.MotivoEspecifico
                                && !string.IsNullOrEmpty(respuestaAceptacion.Motivo))
                            ? respuestaAceptacion.Motivo
                            : respuestaValidacion.Motivo;
                        if (!string.IsNullOrEmpty(motivoDenegacion))
                        {
                            erroresAcumulados.Add(motivoDenegacion);
                        }
                        algunaDenegadaExpresamente |= respuestaValidacion.AutorizadaDenegadaExpresamente;
                        permisoNecesario = permisoNecesario ?? respuestaValidacion.PermisoNecesario;
                    }
                }
            }

            // Consolidamos todos los errores encontrados
            erroresAcumulados = erroresAcumulados.Distinct().ToList();
            erroresAcumulados = ValidadoresPedido.ValidadorMuestrasYMaterialPromocional.AgruparMotivos5PorCiento(erroresAcumulados); // NestoAPI#638
            if (erroresAcumulados.Any())
            {
                respuesta.ValidacionSuperada = false;
                respuesta.Motivos = erroresAcumulados;
                respuesta.AutorizadaDenegadaExpresamente = algunaDenegadaExpresamente;
                respuesta.PermisoNecesario = permisoNecesario;
            }
            else if (!string.IsNullOrEmpty(ultimoMotivoExitoso))
            {
                // Si no hay errores pero hay un mensaje exitoso, lo guardamos
                respuesta.Motivo = ultimoMotivoExitoso;
            }

            return respuesta;
        }

        public static RespuestaValidacion ComprobarValidadoresDeAceptacion(PedidoVentaDTO pedido, string numeroProducto)
        {
            return ComprobarValidadoresDeAceptacion(pedido, numeroProducto, servicio);
        }

        public static RespuestaValidacion ComprobarValidadoresDeAceptacion(PedidoVentaDTO pedido, string numeroProducto, IServicioPrecios servicio)
        {
            if (listaValidadoresAceptacion == null || listaValidadoresAceptacion.Count == 0)
            {
                CargarValidadoresAceptacion();
            }

            // NestoAPI#461: referencia estable para el foreach, como en EsPedidoValido.
            List<IValidadorAceptacion> validadoresAceptacion = listaValidadoresAceptacion;

            RespuestaValidacion respuesta = new RespuestaValidacion
            {
                ValidacionSuperada = false,
                Motivo = "No hay ninguna oferta que permita poner el producto " + numeroProducto + " a ese precio"
            };

            // Si ningún validador acepta, preferimos devolver el rechazo de un validador que "reconozca"
            // el producto (MotivoEspecifico) en vez del genérico del último de la lista: así el pipeline
            // puede dar un mensaje útil al usuario (p. ej. "supera el 5 % del pedido").
            RespuestaValidacion rechazoEspecifico = null;
            foreach (IValidadorAceptacion validador in validadoresAceptacion)
            {
                respuesta = validador.EsPedidoValido(pedido, numeroProducto, servicio);
                if (respuesta.ValidacionSuperada)
                {
                    return respuesta;
                }
                if (respuesta.MotivoEspecifico && rechazoEspecifico == null)
                {
                    rechazoEspecifico = respuesta;
                }
            }

            return rechazoEspecifico ?? respuesta;
        }
    }

    /// <summary>
    /// NestoAPI#467: un par grupo/subgrupo de producto, comparado como lo haría SQL Server (sin el
    /// relleno de los char y sin distinguir mayúsculas).
    /// </summary>
    public class CategoriaProducto
    {
        public CategoriaProducto(string grupo, string subGrupo)
        {
            Grupo = grupo?.Trim();
            SubGrupo = subGrupo?.Trim();
        }
        public string Grupo { get; }
        public string SubGrupo { get; }
        public string Clave => ClaveDe(Grupo, SubGrupo);
        public static string ClaveDe(string grupo, string subGrupo)
        {
            return (grupo ?? string.Empty).Trim().ToUpperInvariant() + "/" + (subGrupo ?? string.Empty).Trim().ToUpperInvariant();
        }
    }

    public class PrecioDescuentoProducto
    {
        public decimal precioCalculado;
        public decimal descuentoCalculado;
        public Producto producto;
        public string cliente;
        public string contacto;
        public short cantidad;
        public short cantidadOferta;
        public bool aplicarDescuento;
        public string motivo; // cadena para mostrar en la interfaz de usuario
        public decimal? descuentoReal
        {
            get
            {
                decimal dividendo = precioCalculado * (1 - descuentoCalculado) * cantidad;
                decimal divisor = (decimal)producto.PVP * (cantidad + cantidadOferta);
                return divisor != 0 ? 1 - (dividendo / divisor) : 0;
            }
        }
        /// <summary>
        /// Laura 26/11/26 (pedido de la tienda, 22450 a 1,503 € = el 10 % justo del Black Friday sobre 1,67 €): el precio medio de
        /// las líneas SIN redondear a céntimos. <see cref="precioCalculado"/> va redondeado (1,50) y con él el descuento real de un
        /// producto barato sale mayor del que es (10,18 %). Null = no se conoce (el motor de precios no lo rellena).
        /// </summary>
        public decimal? precioSinRedondear;
        /// <summary>El descuento real con el precio sin redondear; null si no se conoce ese precio.</summary>
        public decimal? descuentoRealSinRedondear
        {
            get
            {
                if (!precioSinRedondear.HasValue || producto == null)
                {
                    return null;
                }
                decimal dividendo = precioSinRedondear.Value * (1 - descuentoCalculado) * cantidad;
                decimal divisor = (decimal)(producto.PVP ?? 0) * (cantidad + cantidadOferta);
                return divisor != 0 ? 1 - (dividendo / divisor) : (decimal?)null;
            }
        }
        public decimal precioCalculadoDeFicha
        {
            get
            {
                decimal? precioProducto = producto.PVP;
                decimal? descuentoFinal = 1 - descuentoReal;
                double baseRedondear = (double)(precioProducto * descuentoFinal);
                return (decimal)Math.Round(baseRedondear, 2, MidpointRounding.AwayFromZero);
            }

        }
        public bool descuentosRellenos;
        public List<DescuentosProducto> descuentosProducto;
        /// <summary>NestoAPI#889: opcional; el precio y el descuento «sin la campaña» (sus filas de tarifa del producto no cuentan). Null = como siempre.</summary>
        public string campanaExcluida;
        /// <summary>
        /// Caso Cazcarra COS/OUM (01/12/26): la fila de DescuentosProducto que ha dado <see cref="descuentoCalculado"/> (la última que lo
        /// ha fijado, la misma que ya ha leído el motor; null si el descuento no sale de una fila o es 0). Solo para explicarlo
        /// (<see cref="ReglaMotivoDescuento"/>): no cambia ningún cálculo.
        /// </summary>
        public DescuentosProducto filaDescuento;
    }

    public class RespuestaValidacion
    {
        private List<string> _motivos = new List<string>();

        public bool ValidacionSuperada { get; set; }

        public List<string> Motivos
        {
            get => _motivos;
            set => _motivos = value ?? new List<string>();
        }

        // Para mantener el ProductoId de cada error
        public List<ErrorValidacion> Errores { get; set; } = new List<ErrorValidacion>();

        public string Motivo
        {
            get
            {
                if (!Motivos.Any())
                {
                    return null;
                }

                if (Motivos.Count == 1)
                {
                    return Motivos[0];
                }

                return string.Join(Environment.NewLine,
                    Motivos.Select((m, i) => $"• {m}"));
            }
            set
            {
                if (!string.IsNullOrEmpty(value))
                {
                    _motivos = new List<string> { value };
                }
            }
        }

        public string ProductoId { get; set; }
        public bool AutorizadaDenegadaExpresamente { get; set; }

        /// <summary>
        /// NestoAPI#501: clave de ParametrosUsuario que hace falta para poder saltarse ESTA
        /// denegación concreta. Null (lo normal) = basta el permiso general de omitir validación.
        /// Sirve para denegaciones que no puede levantar cualquiera que pueda forzar precios.
        /// </summary>
        public string PermisoNecesario { get; set; }

        // Carlos 04/06/26: cuando un validador de ACEPTACIÓN rechaza un producto que él "reconoce"
        // (p. ej. el de muestras sabe que es material promocional y el motivo es que supera el 5 %),
        // marca su rechazo como específico. El pipeline (EsPedidoValido) prefiere este motivo concreto
        // al genérico de denegación ("No se encuentra autorizado el descuento del 100 %"), que no le
        // dice al usuario QUÉ pasa. Los rechazos genéricos lo dejan en false (comportamiento previo).
        public bool MotivoEspecifico { get; set; }
    }

    public class ErrorValidacion
    {
        public string Motivo { get; set; }
        public string ProductoId { get; set; }
        public bool AutorizadaDenegadaExpresamente { get; set; }

        /// <summary>NestoAPI#501: ver <see cref="RespuestaValidacion.PermisoNecesario"/>.</summary>
        public string PermisoNecesario { get; set; }
    }

    public interface ICondicionPrecioDescuento
    {
        // Pasamos datos del producto para ver qué precio mínimo se le puede dejar.
        // En caso de ser correctos todos los datos que hemos pasado, el procedimiento
        // devolverá true sin modificar "precio", y en caso de no poder ser esas condiciones
        // devolverá false y se modificarán los campos de "precio" que sea necesario para
        // que se pueda producir la venta cumpliendo nuestras condiciones.
        bool precioAceptado(PrecioDescuentoProducto precio);
    }

    public interface IValidadorDenegacion
    {
        RespuestaValidacion EsPedidoValido(PedidoVentaDTO pedido, IServicioPrecios servicio);
    }

    public interface IValidadorAceptacion
    {
        RespuestaValidacion EsPedidoValido(PedidoVentaDTO pedido, string numeroProducto, IServicioPrecios servicio);
    }

}
