using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web.Http;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias;
using NestoAPI.Infraestructure.Rectificativas;
using NestoAPI.Models;
using NestoAPI.Models.Rectificativas;
using Newtonsoft.Json.Linq;

namespace NestoAPI.Tests.Infrastructure.Agencias
{
    /// <summary>
    /// Circuito de devoluciones, punto 2 (Carlos 02/12/26): abonar escaneando lo que ha vuelto en la caja de un envío: las líneas de la(s)
    /// factura(s) de lo que salió en ESE envío y la rectificativa por el mismo camino que Copiar factura.
    /// </summary>
    [TestClass]
    public class AbonoEnvioDevueltoTests
    {
        private const int ENVIO = 251300;
        private const int PEDIDO = 925137;
        private const string FACTURA = "NV26/01000";
        private const string FACTURA2 = "NV26/01200";

        // ===== Qué salió en el envío =====

        private static List<LineaPedidoEnvio> LineasPedido() => new List<LineaPedidoEnvio>
        {
            new LineaPedidoEnvio { Empresa = "1", Pedido = PEDIDO, NumeroOrden = 1, Estado = 4, Picking = 100095, Albaran = 7001, Factura = FACTURA, Cliente = "15191", Contacto = "0" },
            new LineaPedidoEnvio { Empresa = "1", Pedido = PEDIDO, NumeroOrden = 2, Estado = 4, Picking = 100095, Albaran = 7001, Factura = FACTURA, Cliente = "15191", Contacto = "0" },
            new LineaPedidoEnvio { Empresa = "1", Pedido = PEDIDO, NumeroOrden = 3, Estado = 4, Picking = 100114, Albaran = 7050, Factura = FACTURA2, Cliente = "15191", Contacto = "0" },
            new LineaPedidoEnvio { Empresa = "1", Pedido = PEDIDO, NumeroOrden = 4, Estado = 1, Picking = 100114 }
        };

        [TestMethod]
        public void Seleccionar_ConPickings_SoloLasDeEseEnvio()
        {
            SeleccionLineasEnvio s = ReglasLineasEnvio.Seleccionar(LineasPedido(), new[] { 100095 });

            Assert.AreEqual(CriteriosLineasEnvio.PICKINGS, s.Criterio);
            CollectionAssert.AreEqual(new[] { 1, 2 }, s.Lineas.Select(l => l.NumeroOrden).ToArray());
            Assert.AreEqual(FACTURA, s.Facturas.Single().Factura);
            Assert.AreEqual(0, s.Avisos.Count);
        }

        [TestMethod]
        public void Seleccionar_SinDato_TodoLoServidoDelPedido_SinLoQueNoHaSalido()
        {
            SeleccionLineasEnvio s = ReglasLineasEnvio.Seleccionar(LineasPedido(), new int[0]);

            Assert.AreEqual(CriteriosLineasEnvio.PEDIDO, s.Criterio);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, s.Lineas.Select(l => l.NumeroOrden).ToArray(), "La 4 sigue en curso: no salió");
            CollectionAssert.AreEqual(new[] { FACTURA, FACTURA2 }, s.Facturas.Select(f => f.Factura).ToArray());
        }

        [TestMethod]
        public void Seleccionar_PickingsQueNoCasan_TodoElPedidoConAviso_YElRetornoNoCuenta()
        {
            SeleccionLineasEnvio s = ReglasLineasEnvio.Seleccionar(LineasPedido(), new[] { 999 });
            Assert.AreEqual(CriteriosLineasEnvio.PEDIDO, s.Criterio);
            StringAssert.Contains(s.Avisos.Single(), "no casan");

            SeleccionLineasEnvio retorno = ReglasLineasEnvio.Seleccionar(LineasPedido(), new[] { ReglasPickingsEnvio.SIN_MERCANCIA });
            Assert.AreEqual(CriteriosLineasEnvio.PEDIDO, retorno.Criterio);
            Assert.AreEqual(0, retorno.Avisos.Count);
        }

        [TestMethod]
        public void Seleccionar_EnAlbaranSinFacturar_SinFacturasYConSuAlbaran()
        {
            var lineas = new List<LineaPedidoEnvio>
            {
                new LineaPedidoEnvio { Empresa = "1", Pedido = PEDIDO, NumeroOrden = 1, Estado = 2, Picking = 100095, Albaran = 7001 }
            };
            SeleccionLineasEnvio s = ReglasLineasEnvio.Seleccionar(lineas, new[] { 100095 });

            Assert.AreEqual(0, s.Facturas.Count);
            CollectionAssert.AreEqual(new[] { 7001 }, s.AlbaranesSinFacturar);
        }

        // ===== Qué se pide abonar =====

        private static LineasParaAbonarEnvioDTO Disponibles() => new LineasParaAbonarEnvioDTO
        {
            Envio = ENVIO,
            Facturas = new List<FacturaParaAbonarEnvioDTO>
            {
                new FacturaParaAbonarEnvioDTO
                {
                    Empresa = "1", Factura = FACTURA, Cliente = "15191",
                    Lineas = new List<LineaFacturaParaCopiarDTO>
                    {
                        Linea(PEDIDO, 1, "17404", 5, 1, 100m, 21m),
                        Linea(PEDIDO, 2, "41752", 2, 0, 20m, 4.2m),
                        new LineaFacturaParaCopiarDTO { Pedido = PEDIDO, NumeroOrden = 9, Texto = "Portes", EsCuentaContable = true, Cantidad = 1, QuedanPorAbonar = 1, BaseImponible = 6.5m }
                    }
                },
                new FacturaParaAbonarEnvioDTO
                {
                    Empresa = "1", Factura = FACTURA2, Cliente = "15191",
                    Lineas = new List<LineaFacturaParaCopiarDTO> { Linea(PEDIDO, 1, "99999", 1, 0, 10m, 2.1m) }
                }
            }
        };

        private static LineaFacturaParaCopiarDTO Linea(int pedido, int orden, string producto, decimal cantidad, decimal yaAbonada, decimal baseImponible, decimal iva)
            => new LineaFacturaParaCopiarDTO
            {
                Pedido = pedido,
                NumeroOrden = orden,
                Producto = producto,
                Cantidad = cantidad,
                YaAbonada = yaAbonada,
                QuedanPorAbonar = cantidad - yaAbonada,
                Precio = baseImponible / cantidad,
                BaseImponible = baseImponible,
                ImporteIVA = iva,
                PorcentajeIVA = 21
            };

        [TestMethod]
        public void Elegir_TodosLosErroresJuntos()
        {
            var (elegidas, errores) = ReglasLineasEnvio.Elegir(Disponibles(), new[]
            {
                new LineaAbonarEnvioDTO { NumeroOrden = 1, Cantidad = 1 },                          // en las dos facturas: ambigua
                new LineaAbonarEnvioDTO { Factura = FACTURA, NumeroOrden = 2, Cantidad = 3 },       // de más
                new LineaAbonarEnvioDTO { Factura = FACTURA, NumeroOrden = 7, Cantidad = 1 },       // no salió
                new LineaAbonarEnvioDTO { Factura = "NV26/9", NumeroOrden = 1, Cantidad = 1 },      // factura ajena
                new LineaAbonarEnvioDTO { Factura = FACTURA2, NumeroOrden = 1, Cantidad = 0 }       // cero
            });

            Assert.AreEqual(0, elegidas.Count);
            Assert.AreEqual(5, errores.Count);
            StringAssert.Contains(errores[0], "indique la factura");
            StringAssert.Contains(errores[1], "quedan 2 unidades por abonar: no se pueden abonar 3 unidades");
            StringAssert.Contains(errores[2], "no salió en este envío");
            StringAssert.Contains(errores[3], "no es de lo que salió en este envío");
            StringAssert.Contains(errores[4], "mayor que cero");
        }

        [TestMethod]
        public void Elegir_SinLineas_Y_Repetida()
        {
            Assert.AreEqual(1, ReglasLineasEnvio.Elegir(Disponibles(), null).Errores.Count);
            var (_, errores) = ReglasLineasEnvio.Elegir(Disponibles(), new[]
            {
                new LineaAbonarEnvioDTO { Factura = FACTURA, NumeroOrden = 2, Cantidad = 1 },
                new LineaAbonarEnvioDTO { Factura = FACTURA, NumeroOrden = 2, Cantidad = 1 }
            });
            StringAssert.Contains(errores.Single(), "repetida");
        }

        [TestMethod]
        public void Elegir_Bien_YLosImportesProporcionales()
        {
            var (elegidas, errores) = ReglasLineasEnvio.Elegir(Disponibles(), new[]
            {
                new LineaAbonarEnvioDTO { Factura = FACTURA, NumeroOrden = 1, Cantidad = 2, NoVendible = true }
            });
            Assert.AreEqual(0, errores.Count);
            LineaAbonoEnvioDTO importes = ReglasLineasEnvio.Importes(FACTURA, elegidas.Single().Linea, 2, true);

            Assert.AreEqual(40m, importes.BaseImponible, "2 de 5 unidades de 100 € de base");
            Assert.AreEqual(8.4m, importes.ImporteIVA);
            Assert.AreEqual(48.4m, importes.Total);
            Assert.IsTrue(importes.NoVendible);
        }

        [TestMethod]
        public void QuedaParcial_SoloCuentanLosProductos()
        {
            LineasParaAbonarEnvioDTO d = Disponibles();
            d.Facturas.RemoveAt(1);
            var todo = ReglasLineasEnvio.Elegir(d, new[]
            {
                new LineaAbonarEnvioDTO { NumeroOrden = 1, Cantidad = 4 },
                new LineaAbonarEnvioDTO { NumeroOrden = 2, Cantidad = 2 }
            }).Elegidas;
            Assert.IsFalse(ReglasLineasEnvio.QuedaParcial(d, todo), "Los portes sin abonar no hacen parcial el abono");

            var parte = ReglasLineasEnvio.Elegir(d, new[] { new LineaAbonarEnvioDTO { NumeroOrden = 1, Cantidad = 1 } }).Elegidas;
            Assert.IsTrue(ReglasLineasEnvio.QuedaParcial(d, parte));
        }

        // ===== El servicio =====

        private sealed class RepoHaVueltoFalso : IRepositorioEnviosHaVuelto
        {
            public bool Tabla { get; set; } = true;
            public Dictionary<int, RegistroHaVuelto> Filas { get; } = new Dictionary<int, RegistroHaVuelto>();
            public bool TablaDisponible() => Tabla;
            public Task<RegistroHaVuelto> LeerAsync(int envio) => Task.FromResult(Filas.TryGetValue(envio, out RegistroHaVuelto r) ? r : null);
            public Task<Dictionary<int, RegistroHaVuelto>> LeerAsync(IEnumerable<int> envios)
                => Task.FromResult(envios.Where(Filas.ContainsKey).Distinct().ToDictionary(n => n, n => Filas[n]));
            public Task<bool> MarcarAsync(RegistroHaVuelto registro, string observacionesHistoria)
            {
                Filas[registro.Envio] = registro;
                return Task.FromResult(true);
            }
        }

        private sealed class DatosFalsos : IDatosAbonoEnvioDevuelto
        {
            public AbonosEnvioTests.RepoAbonosFalso RepoAbonos { get; } = new AbonosEnvioTests.RepoAbonosFalso();
            public AbonosEnvioTests.RepoDecisionesFalso Decisiones { get; } = new AbonosEnvioTests.RepoDecisionesFalso();
            public RepoHaVueltoFalso Vueltas { get; } = new RepoHaVueltoFalso();
            public EnviosAgencia Envio { get; set; } = new EnviosAgencia
            {
                Numero = ENVIO, Empresa = "1", Pedido = PEDIDO, Cliente = "15191", Contacto = "0", Nombre = "Peluquería Ejemplo", Estado = Constantes.Agencias.ESTADO_DEVUELTO
            };
            public List<int> Pickings { get; set; } = new List<int> { 100095 };
            public List<LineaPedidoEnvio> Lineas { get; set; } = LineasPedido();
            public List<int> Otros { get; set; } = new List<int>();
            public List<string> Historia { get; } = new List<string>();
            public List<string> EmpresasLeidas { get; } = new List<string>();

            public IRepositorioAbonosEnvio Abonos => RepoAbonos;
            public IRepositorioReenviosEnvio Reenvios => Decisiones;
            public IRepositorioEnviosHaVuelto HaVuelto => Vueltas;
            public Task<EnviosAgencia> LeerEnvioAsync(int numero) => Task.FromResult(Envio?.Numero == numero ? Envio : null);
            public Task<List<int>> PickingsDelEnvioAsync(int envio) => Task.FromResult(Pickings);
            public Task<List<LineaPedidoEnvio>> LineasDelPedidoAsync(IEnumerable<string> empresas, int pedido)
            {
                EmpresasLeidas.AddRange(empresas);
                return Task.FromResult(Lineas.Where(l => l.Pedido == pedido).ToList());
            }
            public Task<List<int>> OtrosEnviosDelPedidoAsync(int pedido, int envio) => Task.FromResult(Otros);
            public Task AnotarHistoriaAsync(int envio, string campo, string valorAnterior, string observaciones, string usuario)
            {
                Historia.Add($"{campo}|{valorAnterior}|{observaciones}");
                return Task.CompletedTask;
            }
        }

        /// <summary>El gestor de Copiar factura: las líneas de cada factura (con otro pedido de la misma factura) y lo que copia.</summary>
        private static IGestorCopiaPedidos Gestor(List<CopiarFacturaRequest> pedidas, Func<CopiarFacturaRequest, CopiarFacturaResponse> responder = null)
        {
            var gestor = A.Fake<IGestorCopiaPedidos>();
            A.CallTo(() => gestor.LineasParaCopiar("1", FACTURA)).Returns(Task.FromResult(new LineasFacturaParaCopiarDTO
            {
                Empresa = "1",
                Factura = FACTURA,
                Lineas = new List<LineaFacturaParaCopiarDTO>
                {
                    Linea(PEDIDO, 1, "17404", 5, 1, 100m, 21m),
                    Linea(PEDIDO, 2, "41752", 2, 0, 20m, 4.2m),
                    Linea(930000, 1, "OTRO", 3, 0, 30m, 6.3m) // otro pedido de la misma factura (fin de mes): no es del envío
                }
            }));
            A.CallTo(() => gestor.LineasParaCopiar("1", FACTURA2)).Returns(Task.FromResult(new LineasFacturaParaCopiarDTO
            {
                Empresa = "1",
                Factura = FACTURA2,
                Lineas = new List<LineaFacturaParaCopiarDTO> { Linea(PEDIDO, 3, "99999", 1, 0, 10m, 2.1m) }
            }));
            int siguiente = 932100;
            A.CallTo(() => gestor.CopiarFactura(A<CopiarFacturaRequest>._, A<string>._)).ReturnsLazily((CopiarFacturaRequest r, string u) =>
            {
                pedidas?.Add(r);
                CopiarFacturaResponse respuesta = responder?.Invoke(r)
                    ?? new CopiarFacturaResponse { Exitoso = true, NumeroPedido = siguiente, NumeroFactura = $"RV26/{siguiente}", Mensaje = "ok" };
                siguiente++;
                return Task.FromResult(respuesta);
            });
            return gestor;
        }

        private static ServicioAbonoEnvioDevuelto Servicio(DatosFalsos datos, IGestorCopiaPedidos gestor, List<string> apuntadoPor = null)
            => new ServicioAbonoEnvioDevuelto(datos, () => gestor, (envio, usuario) =>
            {
                apuntadoPor?.Add(usuario);
                datos.Decisiones.Filas[envio] = new RegistroReenvioEnvio { EnvioOrigen = envio, Decision = DecisionesReenvio.ABONAR, Usuario = usuario };
                return Task.FromResult(ResultadoReenvio.Correcto(new DecisionReenvioDTO { EnvioOrigen = envio, Decision = DecisionesReenvio.ABONAR }));
            }, (empresa, lineas) =>
            {
                foreach (var l in lineas)
                {
                    l.CodigosBarras = new List<string> { "8400000" + ((LineaFacturaParaCopiarDTO)l).Producto };
                }
                return Task.CompletedTask;
            });

        private static DatosFalsos ConCajaYAbonar()
        {
            var datos = new DatosFalsos();
            datos.Vueltas.Filas[ENVIO] = new RegistroHaVuelto { Envio = ENVIO, Fecha = new DateTime(2026, 12, 2) };
            datos.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR };
            return datos;
        }

        [TestMethod]
        public async Task Lineas_SoloLasDelEnvio_ConCodigosYElFormatoDeCopiarFactura()
        {
            DatosFalsos datos = ConCajaYAbonar();

            ResultadoCircuito<LineasParaAbonarEnvioDTO> r = await Servicio(datos, Gestor(null)).LineasParaAbonarAsync(ENVIO);

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            LineasParaAbonarEnvioDTO d = r.Contenido;
            Assert.AreEqual(CriteriosLineasEnvio.PICKINGS, d.Criterio);
            FacturaParaAbonarEnvioDTO f = d.Facturas.Single();
            Assert.AreEqual(FACTURA, f.Factura);
            CollectionAssert.AreEqual(new[] { 1, 2 }, f.Lineas.Select(l => l.NumeroOrden).ToArray(), "Sin la línea del otro pedido de la factura");
            Assert.AreEqual("840000017404", f.Lineas[0].CodigosBarras.Single());
            Assert.AreEqual(4, f.Lineas[0].QuedanPorAbonar);
            Assert.IsTrue(d.Abonable);
            Assert.IsTrue(d.HaVuelto);
            Assert.AreEqual(DecisionesReenvio.ABONAR, d.Decision);
            CollectionAssert.Contains(datos.EmpresasLeidas, Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO, "El pedido puede estar traspasado a la espejo");
        }

        [TestMethod]
        public async Task Lineas_SinDato_TodoElPedidoYAvisoDeOtrosEnvios()
        {
            DatosFalsos datos = ConCajaYAbonar();
            datos.Pickings = new List<int>();
            datos.Otros = new List<int> { 251400 };

            LineasParaAbonarEnvioDTO d = (await Servicio(datos, Gestor(null)).LineasParaAbonarAsync(ENVIO)).Contenido;

            Assert.AreEqual(CriteriosLineasEnvio.PEDIDO, d.Criterio);
            Assert.AreEqual(2, d.Facturas.Count);
            CollectionAssert.AreEqual(new List<int> { 251400 }, d.OtrosEnviosDelPedido);
            Assert.IsTrue(d.Avisos.Any(a => a.Contains("tiene otros envíos (251400)")));
        }

        [TestMethod]
        public async Task Lineas_SinPedido_YSinFacturar_200ConMensaje()
        {
            DatosFalsos datos = ConCajaYAbonar();
            datos.Envio.Pedido = null;
            LineasParaAbonarEnvioDTO sinPedido = (await Servicio(datos, Gestor(null)).LineasParaAbonarAsync(ENVIO)).Contenido;
            Assert.AreEqual(0, sinPedido.Facturas.Count);
            StringAssert.Contains(sinPedido.Mensaje, "no tiene pedido");

            datos.Envio.Pedido = PEDIDO;
            datos.Lineas = new List<LineaPedidoEnvio> { new LineaPedidoEnvio { Empresa = "1", Pedido = PEDIDO, NumeroOrden = 1, Estado = 2, Picking = 100095, Albaran = 7001 } };
            LineasParaAbonarEnvioDTO sinFacturar = (await Servicio(datos, Gestor(null)).LineasParaAbonarAsync(ENVIO)).Contenido;
            Assert.AreEqual(0, sinFacturar.Facturas.Count);
            CollectionAssert.AreEqual(new List<int> { 7001 }, sinFacturar.AlbaranesSinFacturar);
            StringAssert.Contains(sinFacturar.Mensaje, "aún no está facturado");
        }

        [TestMethod]
        public async Task Lineas_EnvioQueNoExiste_404()
        {
            Assert.AreEqual(TipoResultadoCircuito.NoEncontrado, (await Servicio(new DatosFalsos(), Gestor(null)).LineasParaAbonarAsync(1)).Tipo);
        }

        private static AbonarEnvioDTO Peticion(bool ensayo, bool forzar = false) => new AbonarEnvioDTO
        {
            Ensayo = ensayo,
            Forzar = forzar,
            Motivo = "Vuelve con la caja rota",
            Lineas = new List<LineaAbonarEnvioDTO>
            {
                new LineaAbonarEnvioDTO { NumeroOrden = 1, Cantidad = 2, NoVendible = true },
                new LineaAbonarEnvioDTO { NumeroOrden = 2, Cantidad = 1 }
            }
        };

        [TestMethod]
        public async Task Abonar_CajaSinVolver_409_YForzarSoloConPermiso()
        {
            var datos = new DatosFalsos();
            datos.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.ABONAR };
            var pedidas = new List<CopiarFacturaRequest>();
            ServicioAbonoEnvioDevuelto servicio = Servicio(datos, Gestor(pedidas));

            ResultadoCircuito<AbonoEnvioResultadoDTO> sinCaja = await servicio.AbonarAsync(ENVIO, Peticion(false), "Andre", true);
            Assert.AreEqual(TipoResultadoCircuito.Conflicto, sinCaja.Tipo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.CAJA_NO_HA_VUELTO, sinCaja.Codigo);

            ResultadoCircuito<AbonoEnvioResultadoDTO> sinPermiso = await servicio.AbonarAsync(ENVIO, Peticion(false, forzar: true), "Laura", false);
            Assert.AreEqual(TipoResultadoCircuito.Prohibido, sinPermiso.Tipo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.FORZAR_SIN_PERMISO, sinPermiso.Codigo);
            Assert.AreEqual(0, pedidas.Count);

            ResultadoCircuito<AbonoEnvioResultadoDTO> forzado = await servicio.AbonarAsync(ENVIO, Peticion(false, forzar: true), "Andre", true);
            Assert.AreEqual(TipoResultadoCircuito.Correcto, forzado.Tipo);
            Assert.IsTrue(forzado.Contenido.Forzado);
            Assert.IsTrue(datos.Historia.Single().StartsWith("Abono|Forzado|Abono forzado sin que conste"));
        }

        [TestMethod]
        public async Task Abonar_Reenviar_409_SinCopiar()
        {
            DatosFalsos datos = ConCajaYAbonar();
            datos.Decisiones.Filas[ENVIO] = new RegistroReenvioEnvio { EnvioOrigen = ENVIO, Decision = DecisionesReenvio.REENVIAR, EnvioNuevo = 300000 };
            var pedidas = new List<CopiarFacturaRequest>();

            ResultadoCircuito<AbonoEnvioResultadoDTO> r = await Servicio(datos, Gestor(pedidas)).AbonarAsync(ENVIO, Peticion(false), "Andre", true);

            Assert.AreEqual(CodigosCircuitoDevoluciones.DECISION_REENVIAR, r.Codigo);
            Assert.AreEqual(0, pedidas.Count);
        }

        [TestMethod]
        public async Task Abonar_Ensayo_DiceLoQueSeAbonariaSinEscribir()
        {
            DatosFalsos datos = ConCajaYAbonar();
            var pedidas = new List<CopiarFacturaRequest>();

            ResultadoCircuito<AbonoEnvioResultadoDTO> r = await Servicio(datos, Gestor(pedidas)).AbonarAsync(ENVIO, Peticion(true), "Andre", true);

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            AbonoEnvioResultadoDTO d = r.Contenido;
            Assert.IsTrue(d.Ensayo);
            Assert.AreEqual(3, d.Unidades);
            Assert.AreEqual(50m, d.BaseImponible, "2 de 5 de 100 € + 1 de 2 de 20 €");
            Assert.AreEqual(10.5m, d.ImporteIVA);
            Assert.AreEqual(60.5m, d.Total);
            Assert.IsTrue(d.Parcial);
            Assert.AreEqual(0, pedidas.Count);
            Assert.AreEqual(0, datos.RepoAbonos.Filas.Count);
            StringAssert.StartsWith(d.Mensaje, "Ensayo:");
        }

        [TestMethod]
        public async Task Abonar_PorElMismoCaminoQueCopiarFactura_YApuntaElAbono()
        {
            DatosFalsos datos = ConCajaYAbonar();
            var pedidas = new List<CopiarFacturaRequest>();

            ResultadoCircuito<AbonoEnvioResultadoDTO> r = await Servicio(datos, Gestor(pedidas)).AbonarAsync(ENVIO, Peticion(false), @"NUEVAVISION\Andre", true);

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            CopiarFacturaRequest request = pedidas.Single();
            Assert.AreEqual("1", request.Empresa);
            Assert.AreEqual("15191", request.Cliente);
            Assert.AreEqual(FACTURA, request.NumeroFactura);
            Assert.IsTrue(request.InvertirCantidades);
            Assert.IsTrue(request.CrearAlbaranYFactura);
            Assert.IsFalse(request.RehacerPedido);
            CollectionAssert.AreEqual(new[] { 1, 2 }, request.Lineas.Select(l => l.NumeroOrden).ToArray());
            CollectionAssert.AreEqual(new short?[] { 2, 1 }, request.Lineas.Select(l => l.Cantidad).ToArray());
            CollectionAssert.AreEqual(new List<int> { 1 }, request.LineasNoVendibles);
            Assert.AreEqual("[Abono del envío 251300 devuelto por la agencia] Vuelve con la caja rota", request.Comentarios);

            RegistroAbonoEnvio fila = datos.RepoAbonos.Filas.Single();
            Assert.AreEqual(TiposAbonoEnvio.CIRCUITO, fila.Tipo);
            Assert.AreEqual(932100, fila.PedidoAbono);
            Assert.AreEqual("RV26/932100", fila.FacturaAbono);
            Assert.AreEqual(FACTURA, fila.FacturaOriginal);
            Assert.IsTrue(fila.Parcial);
            Assert.AreEqual(3m, fila.Unidades);
            Assert.AreEqual(50m, fila.Importe);
            Assert.IsTrue(r.Contenido.Estado.AbonoHecho);
            CollectionAssert.AreEqual(new List<string> { "RV26/932100" }, r.Contenido.Estado.FacturasAbono);
            StringAssert.Contains(r.Contenido.Mensaje, "rectificativa RV26/932100 (pedido 932100)");
        }

        [TestMethod]
        public async Task Abonar_SinDecidir_ApuntaAbonarEnElMismoPaso()
        {
            var datos = new DatosFalsos();
            datos.Vueltas.Filas[ENVIO] = new RegistroHaVuelto { Envio = ENVIO };
            var apuntadoPor = new List<string>();

            ResultadoCircuito<AbonoEnvioResultadoDTO> r = await Servicio(datos, Gestor(null), apuntadoPor).AbonarAsync(ENVIO, Peticion(false), "Andre", true);

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            CollectionAssert.AreEqual(new List<string> { "Andre" }, apuntadoPor);
            Assert.IsTrue(r.Contenido.DecisionApuntada);
            Assert.AreEqual(DecisionesReenvio.ABONAR, r.Contenido.Estado.Decision);
        }

        [TestMethod]
        public async Task Abonar_LineasMal_400_YSinEscribirNada()
        {
            DatosFalsos datos = ConCajaYAbonar();
            var pedidas = new List<CopiarFacturaRequest>();
            var peticion = new AbonarEnvioDTO { Ensayo = false, Lineas = new List<LineaAbonarEnvioDTO> { new LineaAbonarEnvioDTO { NumeroOrden = 1, Cantidad = 9 } } };

            ResultadoCircuito<AbonoEnvioResultadoDTO> r = await Servicio(datos, Gestor(pedidas)).AbonarAsync(ENVIO, peticion, "Andre", true);

            Assert.AreEqual(TipoResultadoCircuito.Invalido, r.Tipo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.LINEAS_INVALIDAS, r.Codigo);
            Assert.AreEqual(0, pedidas.Count);
        }

        [TestMethod]
        public async Task Abonar_CopiaFallida_400ConSuMensaje_SinApuntar()
        {
            DatosFalsos datos = ConCajaYAbonar();
            IGestorCopiaPedidos gestor = Gestor(null, req => new CopiarFacturaResponse { Exitoso = false, Mensaje = "17404 (4 de 5 ya abonadas: quedan 1 y se piden 2)" });

            ResultadoCircuito<AbonoEnvioResultadoDTO> r = await Servicio(datos, gestor).AbonarAsync(ENVIO, Peticion(false), "Andre", true);

            Assert.AreEqual(TipoResultadoCircuito.Invalido, r.Tipo);
            Assert.AreEqual(CodigosCircuitoDevoluciones.COPIA_FALLIDA, r.Codigo);
            StringAssert.Contains(r.Mensaje, "ya abonadas");
            Assert.AreEqual(0, datos.RepoAbonos.Filas.Count);
        }

        [TestMethod]
        public async Task Abonar_DosFacturas_UnaRectificativaPorFactura_YSiFallaLaSegundaAviso()
        {
            DatosFalsos datos = ConCajaYAbonar();
            datos.Pickings = new List<int>();
            var pedidas = new List<CopiarFacturaRequest>();
            IGestorCopiaPedidos gestor = Gestor(pedidas, req => req.NumeroFactura == FACTURA2 ? new CopiarFacturaResponse { Exitoso = false, Mensaje = "Fecha no permitida." } : null);
            var peticion = new AbonarEnvioDTO
            {
                Ensayo = false,
                Lineas = new List<LineaAbonarEnvioDTO>
                {
                    new LineaAbonarEnvioDTO { Factura = FACTURA, NumeroOrden = 1, Cantidad = 4 },
                    new LineaAbonarEnvioDTO { Factura = FACTURA2, NumeroOrden = 3, Cantidad = 1 }
                }
            };

            ResultadoCircuito<AbonoEnvioResultadoDTO> r = await Servicio(datos, gestor).AbonarAsync(ENVIO, peticion, "Andre", true);

            Assert.AreEqual(TipoResultadoCircuito.Correcto, r.Tipo);
            Assert.AreEqual(2, pedidas.Count);
            Assert.AreEqual(1, datos.RepoAbonos.Filas.Count);
            Assert.IsTrue(r.Contenido.Avisos.Any(a => a.Contains("No se ha podido abonar la factura NV26/01200: Fecha no permitida.")));
        }

        [TestMethod]
        public async Task Abonar_SinScript_503_PeroElEnsayoVa()
        {
            DatosFalsos datos = ConCajaYAbonar();
            datos.RepoAbonos.Tabla = false;
            ServicioAbonoEnvioDevuelto servicio = Servicio(datos, Gestor(null));

            Assert.AreEqual(TipoResultadoCircuito.SinScript, (await servicio.AbonarAsync(ENVIO, Peticion(false), "Andre", true)).Tipo);
            Assert.AreEqual(TipoResultadoCircuito.Correcto, (await servicio.AbonarAsync(ENVIO, Peticion(true), "Andre", true)).Tipo);
        }

        [TestMethod]
        public async Task Abonar_NoProcedeApuntado_409()
        {
            DatosFalsos datos = ConCajaYAbonar();
            datos.RepoAbonos.Filas.Add(new RegistroAbonoEnvio { Envio = ENVIO, Tipo = TiposAbonoEnvio.NO_PROCEDE, Motivo = "x" });

            ResultadoCircuito<AbonoEnvioResultadoDTO> r = await Servicio(datos, Gestor(null)).AbonarAsync(ENVIO, Peticion(true), "Andre", true);

            Assert.AreEqual(CodigosCircuitoDevoluciones.ABONO_HECHO, r.Codigo);
        }

        // ===== Controlador =====

        [TestMethod]
        public async Task Controlador_Abono_VendedorSinGrupo403_YForzarPorLaRuta()
        {
            var servicio = A.Fake<IServicioAbonoEnvioDevuelto>();
            var vendedor = new EnviosAgenciasController(A.Fake<NVEntities>()) { ServicioAbonoEnvio = servicio, User = AbonosEnvioTests.Usuario("jesus", null) };
            Assert.AreEqual(HttpStatusCode.Forbidden, AbonosEnvioTests.Estado(await vendedor.AbonarEnvio(ENVIO, new AbonarEnvioDTO())));
            A.CallTo(() => servicio.AbonarAsync(A<int>._, A<AbonarEnvioDTO>._, A<string>._, A<bool>._)).MustNotHaveHappened();

            A.CallTo(() => servicio.AbonarAsync(ENVIO, A<AbonarEnvioDTO>._, A<string>._, A<bool>._))
                .Returns(Task.FromResult(ResultadoCircuito<AbonoEnvioResultadoDTO>.Correcto(new AbonoEnvioResultadoDTO { Envio = ENVIO })));
            var almacen = new EnviosAgenciasController(A.Fake<NVEntities>())
            {
                ServicioAbonoEnvio = servicio,
                User = AbonosEnvioTests.Usuario("Andre", Constantes.GruposSeguridad.ALMACEN)
            };
            IHttpActionResult r = await almacen.AbonarEnvio(ENVIO, new AbonarEnvioDTO { Ensayo = false }, forzar: true);
            Assert.AreEqual(HttpStatusCode.OK, AbonosEnvioTests.Estado(r));
            A.CallTo(() => servicio.AbonarAsync(ENVIO, A<AbonarEnvioDTO>.That.Matches(p => p.Forzar && !p.Ensayo), A<string>._, true)).MustHaveHappenedOnceExactly();
        }

        [TestMethod]
        public void AbonarEnvioDTO_SinEnsayo_EsEnsayoPorDefecto()
        {
            Assert.IsTrue(Newtonsoft.Json.JsonConvert.DeserializeObject<AbonarEnvioDTO>("{\"Lineas\":[]}").Ensayo);
        }

        [TestMethod]
        public void Regresion_LineasDeCopiarFactura_ConservaSuContrato()
        {
            JObject json = JObject.FromObject(new LineaFacturaParaCopiarDTO());
            foreach (string campo in new[] { "CodigosBarras", "Pedido", "NumeroOrden", "Albaran", "FechaAlbaran", "TipoLinea", "EsCuentaContable",
                "EsGastosEnvio", "Producto", "Texto", "Cantidad", "YaAbonada", "QuedanPorAbonar", "Precio", "BaseImponible" })
            {
                Assert.IsNotNull(json.Property(campo), campo);
            }
            Assert.IsNull(json.Property("CodigoBarras"));
        }
    }
}
