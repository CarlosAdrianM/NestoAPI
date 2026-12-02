/*
    CUENTA DE EXPLOTACIÓN POR SEDES (Algete, Reina, Alcobendas) — fichero único.
    Sustituye a las dos consultas que se lanzaban seguidas (la de ##CuentaResultadosSede y la de #CResultadosSede).
    Solo lee: no toca ninguna tabla de la base de datos (todo son tablas temporales de la sesión).

    Devuelve cuatro rejillas:
      1. La cuenta de explotación (la que se copia al Excel), igual que antes.
      2. El cuadre: resultado según contabilidad (grupos 6 y 7) contra el BENEFICIO d/i del informe.
      3. Cuentas con saldo que NO entran en ningún concepto  -> lo que hay que añadir a #Regla.
      4. Cuentas con saldo que entran en MÁS de un concepto   -> cuentan dos veces.
    Si la 2 no cuadra, la 3 y la 4 dicen por qué, cuenta a cuenta.

    CUENTA NUEVA DE GASTO O DE INGRESO: se añade UNA línea en la tabla #Regla de abajo (concepto + cuenta o patrón).
*/
SET NOCOUNT ON

-- La API (GET api/Informes/CuentaExplotacionSedes, CuentaExplotacionSedesSql.Preparar) quita el bloque entre las dos marcas y pasa
-- estos cuatro como parámetros de verdad. Para lanzarla a mano en SSMS, se cambian aquí las fechas. Sin GO en todo el fichero: es UN lote.
-- <parametros-manuales>
DECLARE @FechaDesde datetime, @FechaHasta datetime, @SepararCursos bit, @CuentaSubvencionCursos varchar(10)

SET @FechaDesde = '01/1/26'
SET @FechaHasta = '31/10/26'
SET @SepararCursos = 1      -- 1 = los cursos subvencionados van en su bloque, tras el margen neto · 0 = como antes (la subvención en Gastos diversos)
SET @CuentaSubvencionCursos = '74000005'   -- Subvenciones Comunidad de Madrid: el ingreso de los cursos subvencionados
-- </parametros-manuales>

-- Del primer día a las 00:00:00 al último a las 23:59:59
SET @FechaDesde = CAST(CAST(@FechaDesde AS date) AS datetime)
SET @FechaHasta = DATEADD(second, -1, DATEADD(day, 1, CAST(CAST(@FechaHasta AS date) AS datetime)))

IF OBJECT_ID('tempdb..#Saldo') IS NOT NULL DROP TABLE #Saldo
IF OBJECT_ID('tempdb..#Curso') IS NOT NULL DROP TABLE #Curso
IF OBJECT_ID('tempdb..#Regla') IS NOT NULL DROP TABLE #Regla
IF OBJECT_ID('tempdb..#Clasif') IS NOT NULL DROP TABLE #Clasif
IF OBJECT_ID('tempdb..#Tramo') IS NOT NULL DROP TABLE #Tramo
IF OBJECT_ID('tempdb..#Fact') IS NOT NULL DROP TABLE #Fact
IF OBJECT_ID('tempdb..#CResultadosSede') IS NOT NULL DROP TABLE #CResultadosSede
IF OBJECT_ID('tempdb..#CResultadosTotales') IS NOT NULL DROP TABLE #CResultadosTotales
IF OBJECT_ID('tempdb..#ConceptosTemplate') IS NOT NULL DROP TABLE #ConceptosTemplate

DECLARE @Sedes TABLE (SedeId char(3))
INSERT INTO @Sedes VALUES ('ALG'), ('REI'), ('ALC')


-- =====================================================================================================
-- 1. LA CONTABILIDAD SE LEE UNA SOLA VEZ: saldo (debe - haber) de cada cuenta de los grupos 6 y 7 por sede.
--    Lo que no es de Reina ni de Alcobendas (VAR, sin delegación) va a Algete.
-- =====================================================================================================
SELECT RTRIM(c.[Nº Cuenta]) AS Cuenta,
       CAST(CASE WHEN c.Delegación IN ('REI', 'ALC') THEN c.Delegación ELSE 'ALG' END AS char(3)) AS Sede,
       CAST(SUM(c.Debe - c.Haber) AS money) AS Saldo,
       CAST(SUM(CASE WHEN c.Diario = '_ASIENTCIE' THEN c.Debe - c.Haber ELSE 0 END) AS money) AS SaldoCierre
INTO #Saldo
FROM Contabilidad c
WHERE c.Fecha BETWEEN @FechaDesde AND @FechaHasta
  AND (c.[Nº Cuenta] LIKE '6%' OR c.[Nº Cuenta] LIKE '7%')
  AND c.Diario <> '_ASIENTREG'
GROUP BY RTRIM(c.[Nº Cuenta]), CASE WHEN c.Delegación IN ('REI', 'ALC') THEN c.Delegación ELSE 'ALG' END

DECLARE @ResultadoContabilidad money
SELECT @ResultadoContabilidad = -ISNULL(SUM(Saldo - SaldoCierre), 0) FROM #Saldo


-- =====================================================================================================
-- 2. CURSOS SUBVENCIONADOS (solo con @SepararCursos = 1). Salen de su cuenta y pasan a su bloque:
--      · el ingreso: TODA la cuenta de la subvención (@CuentaSubvencionCursos), sin que haga falta imputarla;
--      · los gastos (y cualquier otro apunte): lo imputado a proyectos de tipo CursoSEPE (Nesto, Contabilidad > Proyectos).
-- =====================================================================================================
CREATE TABLE #Curso (Cuenta varchar(10) NOT NULL, Sede char(3) NOT NULL, Saldo money NOT NULL)

IF @SepararCursos = 1
BEGIN
    INSERT INTO #Curso (Cuenta, Sede, Saldo)
    SELECT RTRIM(c.[Nº Cuenta]),
           CASE WHEN c.Delegación IN ('REI', 'ALC') THEN c.Delegación ELSE 'ALG' END,
           SUM(CAST(i.Importe AS money) * SIGN(c.Debe - c.Haber))
    FROM ProyectosImputaciones i
    INNER JOIN Proyectos p ON p.Id = i.ProyectoId
    INNER JOIN Contabilidad c ON c.Empresa = i.Empresa AND c.[Nº Orden] = i.NumeroOrdenApunte
    WHERE p.Tipo = 'CursoSEPE'
      AND RTRIM(c.[Nº Cuenta]) <> @CuentaSubvencionCursos      -- esa va entera, abajo
      AND c.Fecha BETWEEN @FechaDesde AND @FechaHasta
      AND (c.[Nº Cuenta] LIKE '6%' OR c.[Nº Cuenta] LIKE '7%')
      AND c.Diario <> '_ASIENTREG'
    GROUP BY RTRIM(c.[Nº Cuenta]), CASE WHEN c.Delegación IN ('REI', 'ALC') THEN c.Delegación ELSE 'ALG' END

    INSERT INTO #Curso (Cuenta, Sede, Saldo)
    SELECT Cuenta, Sede, Saldo - SaldoCierre FROM #Saldo WHERE Cuenta = @CuentaSubvencionCursos

    UPDATE s SET Saldo = s.Saldo - k.Saldo
    FROM #Saldo s INNER JOIN #Curso k ON k.Cuenta = s.Cuenta AND k.Sede = s.Sede
END


-- =====================================================================================================
-- 3. QUÉ CUENTA VA A QUÉ CONCEPTO. Es lo único que hay que tocar cuando se crea una cuenta.
--    Tipo:   101 = ventas (VENTA BRUTA) · 102 = descuentos y devoluciones de venta (hasta VENTA NETA)
--            103 = coste de la venta (hasta MARGEN BRUTO)
--            2 = gastos variables (MARGEN NETO) · 3 = GASTOS FIJOS · 5 = financiero · 6 = extraordinario · 8 = impuesto
--    Patron: la cuenta exacta o un LIKE ('627%').   Excluir = 1: esa cuenta NO entra en ese concepto.
--    Partida: una cuenta cuenta una vez por concepto y partida (solo importa en Ventas y Descuentos, que
--             estaban hechos por familias).
-- =====================================================================================================
CREATE TABLE #Regla (
    Tipo int NOT NULL,
    Concepto varchar(41) NOT NULL,
    Partida varchar(20) NOT NULL,
    Patron varchar(12) NOT NULL,
    Excluir bit NOT NULL DEFAULT (0)
)

-- ---- Hasta la VENTA BRUTA
INSERT INTO #Regla (Tipo, Concepto, Partida, Patron, Excluir) VALUES
(101, 'Ventas', 'Cosmetica',   '70000000', 0),
(101, 'Ventas', 'Cosmetica',   '701%',     0),
(101, 'Ventas', 'Cosmetica',   '70000003', 0),
(101, 'Ventas', 'Cosmetica',   '70200008', 0),
(101, 'Ventas', 'Cosmetica',   '75400001', 0),
(101, 'Ventas', 'Aparatos',    '70000001', 0),
(101, 'Ventas', 'Aparatos',    '73200000', 0),   -- aparatos (inmovilizado)
(101, 'Ventas', 'Aparatos',    '752%',     0),   -- alquileres
(101, 'Ventas', 'Aparatos',    '70000006', 0),
(101, 'Ventas', 'Accesorios',  '70000002', 0),
(101, 'Ventas', 'Otros Aptos', '70000005', 0),
(101, 'Ventas', 'Peluqueria',  '70000008', 0),
(101, 'Ventas', 'Cursos',      '70500001', 0),
(101, 'Ventas', 'Cursos',      '70500101', 0),
(101, 'Ventas', 'Prest.Serv',  '705%',     0),
(101, 'Ventas', 'Prest.Serv',  '70500001', 1)

-- ---- Hasta la VENTA NETA
INSERT INTO #Regla (Tipo, Concepto, Partida, Patron, Excluir) VALUES
(102, 'Descuentos', 'Cosmetica',   '70000100', 0),
(102, 'Descuentos', 'Aparatos',    '70000101', 0),
(102, 'Descuentos', 'Accesorios',  '70000102', 0),
(102, 'Descuentos', 'Otros Aptos', '70000105', 0),
(102, 'Descuentos', 'Peluqueria',  '70000108', 0),
(102, 'Descuentos', 'Cursos',      '70500101', 0),
(102, 'Devoluciones', '', '70800000', 0),
(102, 'Devoluciones', '', '70800001', 0),
(102, 'Devoluciones', '', '70800002', 0),
(102, 'Devoluciones', '', '70800005', 0),
(102, 'Devoluciones', '', '70800008', 0)

-- Las cuentas de descuento por pronto pago y de descuento de cliente son las de la ficha de cada empresa
INSERT INTO #Regla (Tipo, Concepto, Partida, Patron)
SELECT DISTINCT 102, 'Descuento Pronto Pago', '', RTRIM(CtaDtoPPVta) FROM Empresas WHERE CtaDtoPPVta IS NOT NULL
INSERT INTO #Regla (Tipo, Concepto, Partida, Patron)
SELECT DISTINCT 102, 'Descuento de cliente', '', RTRIM(CtaDtoCliente) FROM Empresas WHERE CtaDtoCliente IS NOT NULL AND Número IN ('1', '3')

-- ---- Hasta el MARGEN BRUTO
INSERT INTO #Regla (Tipo, Concepto, Partida, Patron, Excluir) VALUES
(103, 'Compras', '', '60000000', 0),
(103, 'Compras', '', '60000004', 0),
(103, 'Compras', '', '60100008', 0),
(103, 'Compras', '', '60000003', 0),
(103, 'Compras', '', '60000001', 0),
(103, 'Compras', '', '62000001', 0),
(103, 'Compras', '', '60000002', 0),
(103, 'Compras', '', '60000005', 0),
(103, 'Compras', '', '60000008', 0),
(103, 'DescuentosC', '', '60000100', 0),
(103, 'DescuentosC', '', '60000101', 0),
(103, 'DescuentosC', '', '60000102', 0),
(103, 'DescuentosC', '', '60000105', 0),
(103, 'DescuentosC', '', '60000108', 0),
(103, 'Descuento de proveedor', '', '60000198', 0),
(103, 'Descuento de proveedor', '', '60000199', 0),
(103, 'DevolucionesC', '', '60800000', 0),
(103, 'DevolucionesC', '', '60800001', 0),
(103, 'DevolucionesC', '', '60800002', 0),
(103, 'DevolucionesC', '', '60800005', 0),
(103, 'DevolucionesC', '', '60800008', 0),
(103, 'Variacion de existencias', '', '61000000', 0),
(103, 'Variacion de existencias', '', '61100008', 0),
(103, 'Variacion de existencias', '', '61000001', 0),
(103, 'Variacion de existencias', '', '61000002', 0),
(103, 'Variacion de existencias', '', '61000005', 0),
(103, 'Variacion de existencias', '', '61000008', 0),
(103, 'Profesores', '', '62300007', 0)

-- ---- Gastos variables (hasta el MARGEN NETO)
INSERT INTO #Regla (Tipo, Concepto, Partida, Patron, Excluir) VALUES
(2, 'Aprovisionamientos', '', '602%', 0),
(2, 'Aprovisionamientos', '', '60000006', 0),
(2, 'Aprovisionamientos', '', '68222301', 0),
(2, 'Aprovisionamientos', '', '68222302', 0),
(2, 'Aprovisionamientos', '', '68222303', 0),
(2, 'Aprovisionamientos', '', '66900008', 0),
(2, 'Rappells', '', '609%', 0),
(2, 'Rappells', '', '709%', 0),
(2, 'Reparacion de aparatos', '', '62200006%', 0),
(2, 'Instalaciones camas', '', '62200008%', 0),
(2, 'Publicidad (resto) y Rel. publicas', '', '627%', 0),
(2, 'Comisiones Vendedores', '', '64000002%', 0),
(2, 'Gratificacion Tienda/Alm/Rep.', '', '64010000%', 0),
(2, 'Premios Vendedores', '', '64900001%', 0),
(2, 'Premios Vendedores', '', '64000006', 0),
(2, 'Premios Vendedores', '', '64000005', 0),
(2, 'Agencias de transporte', '', '759%', 0),
(2, 'Agencias de transporte', '', '75900004', 1),
(2, 'Agencias de transporte', '', '624%', 0)

-- ---- Gastos fijos
INSERT INTO #Regla (Tipo, Concepto, Partida, Patron, Excluir) VALUES
(3, 'Sueldos y salarios', '', '64000000%', 0),
(3, 'Sueldos y salarios', '', '64000001%', 0),
(3, 'Sueldos y salarios', '', '64000004%', 0),
(3, 'Sueldos y salarios', '', '64030000', 0),
(3, 'Sueldos y salarios', '', '74000001', 0),
(3, 'Sueldos y salarios', '', '649%', 0),
(3, 'Sueldos y salarios', '', '64900001', 1),
(3, 'Seguridad social', '', '642%', 0),
(3, 'Tpte. personal mensual', '', '62400009%', 0),
(3, 'Renting Furgonetas', '', '62100014%', 0),
(3, 'Renting ordenadores e impresoras', '', '62100015%', 0),
(3, 'Renting ordenadores e impresoras', '', '62100017%', 0),
(3, 'Renting ordenadores e impresoras', '', '62100019%', 0),
(3, 'Renting ordenadores e impresoras', '', '62100025%', 0),
(3, 'Comunidad de propietarios', '', '62100002%', 0),
(3, 'Comunidad de propietarios', '', '62100005%', 0),
(3, 'Comunidad de propietarios', '', '62100006%', 0),
(3, 'Alarma y seguridad', '', '62100001%', 0),
(3, 'Otros arrendamientos y canones', '', '621%', 0),
(3, 'Otros arrendamientos y canones', '', '62100020', 1),    -- va en Electricidad
(3, 'Otros arrendamientos y canones', '', '62100014%', 1),   -- renting furgonetas
(3, 'Otros arrendamientos y canones', '', '62100002%', 1),   -- comunidad de propietarios
(3, 'Otros arrendamientos y canones', '', '62100005%', 1),
(3, 'Otros arrendamientos y canones', '', '62100006%', 1),
(3, 'Otros arrendamientos y canones', '', '62100001%', 1),   -- alarma
(3, 'Otros arrendamientos y canones', '', '62100015%', 1),   -- renting ordenadores
(3, 'Otros arrendamientos y canones', '', '62100017%', 1),
(3, 'Otros arrendamientos y canones', '', '62100019%', 1),
(3, 'Otros arrendamientos y canones', '', '62100025%', 1),
(3, 'Reparacion y conservacion', '', '622%', 0),
(3, 'Reparacion y conservacion', '', '62200006%', 1),
(3, 'Reparacion y conservacion', '', '62200008%', 1),
(3, 'Servicios de profesionales independientes', '', '623%', 0),
(3, 'Servicios de profesionales independientes', '', '62800007%', 0),
(3, 'Servicios de profesionales independientes', '', '62300007', 1),   -- profesores: va en el margen bruto
(3, 'Primas de seguro', '', '625%', 0),
(3, 'Electricidad', '', '62800001%', 0),
(3, 'Electricidad', '', '62800002%', 0),
(3, 'Electricidad', '', '62100020', 0),
(3, 'Electricidad', '', '62800009', 0),
(3, 'Gasoleo calefaccion', '', '62800005%', 0),
(3, 'Telefono', '', '6291%', 0),
(3, 'Telefono', '', '62950000', 0),
(3, 'Material oficina y fotocopias', '', '6290%', 0),
(3, 'Suscripciones y donativos', '', '6292%', 0),
(3, 'Gasolina', '', '6293%', 0),
(3, 'Gastos diversos', '', '6299%', 0),
(3, 'Gastos diversos', '', '6295%', 0),
(3, 'Gastos diversos', '', '65%', 0),
(3, 'Gastos diversos', '', '740%', 0),
(3, 'Gastos diversos', '', '62800000', 0),
(3, 'Gastos diversos', '', '746%', 0),
(3, 'Gastos diversos', '', '62950001', 1),   -- va en Ajustes y regularizaciones
(3, 'Gastos diversos', '', '62950000', 1),   -- va en Telefono
(3, 'Gastos diversos', '', '74000001', 1),   -- va en Sueldos y salarios
(3, 'I.A.E.', '', '63100001%', 0),
(3, 'I.B.I. y tasas municipales', '', '63100000%', 0),
(3, 'I.B.I. y tasas municipales', '', '63100003%', 0),
(3, 'I.B.I. y tasas municipales', '', '63100006%', 0),
(3, 'I.B.I. y tasas municipales', '', '63100007%', 0),
(3, 'I.B.I. y tasas municipales', '', '63100008%', 0),
(3, 'I.B.I. y tasas municipales', '', '63100009%', 0),
(3, 'Camara de comercio', '', '63100004%', 0),
(3, 'Amortizaciones', '', '68%', 0),
(3, 'Amortizaciones', '', '68222301', 1),    -- van en Aprovisionamientos
(3, 'Amortizaciones', '', '68222302', 1),
(3, 'Amortizaciones', '', '68222303', 1)

-- ---- Financiero, extraordinario e impuesto
INSERT INTO #Regla (Tipo, Concepto, Partida, Patron, Excluir) VALUES
(5, 'Dividendos de filiales', '', '760%', 0),
(5, 'Dividendos de filiales', '', '696%', 0),
(5, 'Interes bancarios netos', '', '669%', 0),
(5, 'Interes bancarios netos', '', '763%', 0),
(5, 'Interes bancarios netos', '', '769%', 0),
(5, 'Interes bancarios netos', '', '765%', 0),
(5, 'Interes bancarios netos', '', '768%', 0),
(5, 'Interes bancarios netos', '', '668%', 0),
(5, 'Interes bancarios netos', '', '66900008', 1),   -- va en Aprovisionamientos
(5, 'Servicios bancarios', '', '626%', 0),
(5, 'Intereses deudas', '', '663%', 0),
(5, 'Intereses deudas', '', '665%', 0),
(5, 'Intereses deudas', '', '662%', 0),
(5, 'Intereses descuento efectos', '', '664%', 0),
(6, 'Extraordinarios diversos', '', '77800000%', 0),
(6, 'Extraordinarios diversos', '', '67800001%', 0),
(6, 'Extraordinarios diversos', '', '67800002%', 0),
(6, 'Extraordinarios diversos', '', '67800004%', 0),
(6, 'Extraordinarios diversos', '', '75900004', 0),
(6, 'Extraordinarios diversos', '', '771%', 0),
(6, 'Ajustes y regularizaciones', '', '77800001%', 0),
(6, 'Ajustes y regularizaciones', '', '62950001%', 0),
(6, 'Ajustes y regularizaciones', '', '63410000%', 0),
(6, 'Indemnizaciones personal', '', '641%', 0),
(6, 'Multas y sanciones', '', '67800000%', 0),
(8, 'Impuesto sobre sociedades', '', '630%', 0)


-- =====================================================================================================
-- 4. CLASIFICACIÓN: cada cuenta con cada concepto en el que entra
-- =====================================================================================================
SELECT g.Tipo, g.Concepto, g.Partida, s.Cuenta, s.Sede, s.Saldo
INTO #Clasif
FROM #Saldo s
INNER JOIN (SELECT DISTINCT Tipo, Concepto, Partida FROM #Regla) g
    ON EXISTS (SELECT 1 FROM #Regla r WHERE r.Concepto = g.Concepto AND r.Partida = g.Partida AND r.Excluir = 0 AND s.Cuenta LIKE r.Patron)
   AND NOT EXISTS (SELECT 1 FROM #Regla r WHERE r.Concepto = g.Concepto AND r.Partida = g.Partida AND r.Excluir = 1 AND s.Cuenta LIKE r.Patron)


-- =====================================================================================================
-- 5. EL INFORME
-- =====================================================================================================
CREATE TABLE #CResultadosSede (
    Id int IDENTITY(1,1) NOT NULL,
    Sede char(3) NOT NULL,
    Tipo int,
    Concepto char(41),
    Importe decimal(11, 4) NOT NULL DEFAULT (0),
    Porcentaje bit NOT NULL DEFAULT (0)
)
CREATE TABLE #CResultadosTotales (
    Concepto char(41),
    Importe decimal(10, 4) NOT NULL DEFAULT (0)
)

-- ---- Venta bruta, venta neta y margen bruto (lo que hacía la primera consulta)
SELECT s.SedeId AS Sede,
       ISNULL((SELECT SUM(k.Saldo) FROM #Clasif k WHERE k.Sede = s.SedeId AND k.Tipo = 101), 0) AS Ventas,
       ISNULL((SELECT SUM(k.Saldo) FROM #Clasif k WHERE k.Sede = s.SedeId AND k.Tipo IN (101, 102)), 0) AS VentaNeta,
       ISNULL((SELECT SUM(k.Saldo) FROM #Clasif k WHERE k.Sede = s.SedeId AND k.Tipo IN (101, 102, 103)), 0) AS MargenBruto
INTO #Tramo
FROM @Sedes s

INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe) SELECT 1, 'VENTA BRUTA', Sede, -Ventas FROM #Tramo
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe) SELECT 1, 'VENTA NETA', Sede, -VentaNeta FROM #Tramo
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe, Porcentaje)
    SELECT 1, '% s/ venta neta s/venta bruta', Sede, CASE WHEN Ventas = 0 THEN 0 ELSE ((VentaNeta / Ventas) * 100) / 100.0 END, 1 FROM #Tramo
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe) SELECT 1, 'MARGEN BRUTO', Sede, -MargenBruto FROM #Tramo

INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe, Porcentaje)
SELECT 1, '% s/ ventas netas', s.SedeId,
    ISNULL(CASE WHEN v.VentaNeta = 0 THEN 0 ELSE m.MargenBruto / v.VentaNeta END, 0), 1
FROM @Sedes s
CROSS APPLY (SELECT SUM(Importe) AS MargenBruto FROM #CResultadosSede WHERE Sede = s.SedeId AND Concepto = 'MARGEN BRUTO') m
CROSS APPLY (SELECT SUM(Importe) AS VentaNeta FROM #CResultadosSede WHERE Sede = s.SedeId AND Concepto = 'VENTA NETA') v

-- ---- Venta neta y margen bruto AJUSTADOS: lo facturado por almacén (una sola lectura de las líneas)
SELECT RTRIM(l.Almacén) AS Almacen, SUM(l.[Base Imponible]) AS Base, SUM(l.Coste * l.Cantidad) AS Coste
INTO #Fact
FROM CabFacturaVta c
INNER JOIN LinPedidoVta l ON c.Empresa = l.Empresa AND c.Número = l.[Nº Factura]
WHERE (c.Empresa = '1' OR (c.Empresa = '3' AND c.Origen = '1'))
  AND l.[Fecha Factura] BETWEEN @FechaDesde AND @FechaHasta
  AND l.Grupo IS NOT NULL
GROUP BY RTRIM(l.Almacén)

INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe) SELECT 1, 'VENTA NETA AJUSTADA', Almacen, ISNULL(Base, 0) FROM #Fact
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe) SELECT 1, 'Coste venta neta ajustada (borrar)', Almacen, ISNULL(-Coste, 0) FROM #Fact
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT 1, 'margen bruto ajustado (borrar)', Sede, ISNULL(SUM(Importe), 0) FROM #CResultadosSede
    WHERE Concepto IN ('VENTA NETA AJUSTADA', 'Coste venta neta ajustada (borrar)') GROUP BY Sede

DECLARE @TotalMargenBruto money, @TotalMargenBrutoBorrar money
SELECT @TotalMargenBruto = SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'MARGEN BRUTO'
SELECT @TotalMargenBrutoBorrar = SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'margen bruto ajustado (borrar)'

INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT 2, 'MARGEN BRUTO AJUSTADO', Sede, ISNULL(SUM(Importe) / @TotalMargenBrutoBorrar * @TotalMargenBruto, 0)
    FROM #CResultadosSede WHERE Concepto = 'margen bruto ajustado (borrar)' GROUP BY Sede
UPDATE #CResultadosSede
    SET Importe = @TotalMargenBruto - (SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'MARGEN BRUTO AJUSTADO' AND Sede <> 'ALG')
    WHERE Concepto = 'MARGEN BRUTO AJUSTADO' AND Sede = 'ALG'
DELETE #CResultadosSede WHERE Concepto IN ('Coste venta neta ajustada (borrar)', 'margen bruto ajustado (borrar)')

-- OJO (se deja como estaba para no cambiar el resultado): este porcentaje de Algete se calcula ANTES de sumarle
-- los otros almacenes (AMZ...), así que sale con la venta de ALG sola y el margen que queda tras Reina y Alcobendas.
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe, Porcentaje)
    SELECT 1, '% s/ ventas netas ajustadas', SedeId,
        ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Sede = s.SedeId AND Concepto = 'MARGEN BRUTO AJUSTADO')
             / NULLIF((SELECT SUM(Importe) FROM #CResultadosSede WHERE Sede = s.SedeId AND Concepto = 'VENTA NETA AJUSTADA'), 0), 0), 1
    FROM @Sedes s

-- ---- Gastos variables
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT Tipo, Concepto, Sede, -SUM(Saldo) FROM #Clasif WHERE Tipo = 2 GROUP BY Tipo, Concepto, Sede

-- Los almacenes que no son sede (AMZ...) pasan a Algete
UPDATE #CResultadosSede SET Sede = 'ALG' WHERE Sede NOT IN (SELECT SedeId FROM @Sedes)

-- Comisiones y gratificaciones se reparten en proporción a la venta neta ajustada
DECLARE @TotalVentaAjustada money, @TotalReparto money, @ConceptoReparto varchar(41), @n int
SELECT @TotalVentaAjustada = ISNULL(SUM(Importe), 0) FROM #CResultadosSede WHERE Concepto = 'VENTA NETA AJUSTADA'

SET @n = 1
WHILE @n <= 2
BEGIN
    SET @ConceptoReparto = CASE @n WHEN 1 THEN 'Comisiones Vendedores' ELSE 'Gratificacion Tienda/Alm/Rep.' END
    SELECT @TotalReparto = ISNULL(SUM(Importe), 0) FROM #CResultadosSede WHERE Concepto = @ConceptoReparto

    IF @TotalVentaAjustada <> 0 AND @TotalReparto <> 0
    BEGIN
        DELETE FROM #CResultadosSede WHERE Concepto = @ConceptoReparto

        INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
        SELECT 2, @ConceptoReparto, s.SedeId, @TotalReparto * ISNULL(v.VentaAjustada, 0) / @TotalVentaAjustada
        FROM @Sedes s
        CROSS APPLY (SELECT SUM(Importe) AS VentaAjustada FROM #CResultadosSede WHERE Concepto = 'VENTA NETA AJUSTADA' AND Sede = s.SedeId) v

        -- Algete se lleva el redondeo para que el total cuadre exacto
        UPDATE #CResultadosSede
        SET Importe = Importe + (@TotalReparto - (SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = @ConceptoReparto))
        WHERE Concepto = @ConceptoReparto AND Sede = 'ALG'
    END
    SET @n = @n + 1
END

INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT 0, 'MARGEN NETO', SedeId, ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Sede = s.SedeId AND Tipo = 2), 0) FROM @Sedes s
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe, Porcentaje)
    SELECT 0, '% margen neto s/ ventas netas ajustadas', SedeId,
        ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Sede = s.SedeId AND Concepto = 'MARGEN NETO')
             / NULLIF((SELECT SUM(Importe) FROM #CResultadosSede WHERE Sede = s.SedeId AND Concepto = 'VENTA NETA AJUSTADA'), 0), 0), 1
    FROM @Sedes s

-- ---- Cursos subvencionados (solo con @SepararCursos = 1)
IF @SepararCursos = 1
BEGIN
    INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
        SELECT 10, 'Ingresos cursos subvencionados', SedeId, ISNULL((SELECT -SUM(Saldo) FROM #Curso WHERE Sede = s.SedeId AND Cuenta LIKE '7%'), 0) FROM @Sedes s
    INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
        SELECT 10, 'Gastos cursos subvencionados', SedeId, ISNULL((SELECT -SUM(Saldo) FROM #Curso WHERE Sede = s.SedeId AND Cuenta LIKE '6%'), 0) FROM @Sedes s
    INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
        SELECT 11, 'RESULTADO CURSOS SUBVENCIONADOS', SedeId, (SELECT SUM(Importe) FROM #CResultadosSede WHERE Sede = s.SedeId AND Tipo = 10) FROM @Sedes s
    INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
        SELECT 11, 'MARGEN DE CONTRIBUCION', SedeId,
            (SELECT SUM(Importe) FROM #CResultadosSede WHERE Sede = s.SedeId AND Concepto IN ('MARGEN NETO', 'RESULTADO CURSOS SUBVENCIONADOS')) FROM @Sedes s
END

-- ---- Gastos fijos
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT Tipo, Concepto, Sede, -SUM(Saldo) FROM #Clasif WHERE Tipo = 3 GROUP BY Tipo, Concepto, Sede

INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT 0, 'GASTOS FIJOS', SedeId, ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Tipo = 3 AND Sede = s.SedeId), 0) FROM @Sedes s

-- Umbral = lo que hay que vender para cubrir los gastos fijos (menos lo que dejan los cursos subvencionados, si van aparte)
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
SELECT 0, 'Umbral de rentabilidad (Ventas)', s.SedeId,
    CASE WHEN gf.Importe <> 0 AND pm.Importe <> 0 THEN -(gf.Importe + ISNULL(rc.Importe, 0)) / pm.Importe ELSE 0 END
FROM @Sedes s
CROSS APPLY (SELECT SUM(Importe) AS Importe FROM #CResultadosSede WHERE Concepto = 'GASTOS FIJOS' AND Sede = s.SedeId) gf
CROSS APPLY (SELECT SUM(Importe) AS Importe FROM #CResultadosSede WHERE Concepto = '% margen neto s/ ventas netas ajustadas' AND Sede = s.SedeId) pm
CROSS APPLY (SELECT SUM(Importe) AS Importe FROM #CResultadosSede WHERE Concepto = 'RESULTADO CURSOS SUBVENCIONADOS' AND Sede = s.SedeId) rc

INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT 4, 'BENEFICIO(PERDIDA) EXPLOTACION', SedeId,
        (SELECT SUM(Importe) FROM #CResultadosSede WHERE Sede = s.SedeId AND Concepto IN ('MARGEN NETO', 'RESULTADO CURSOS SUBVENCIONADOS', 'GASTOS FIJOS'))
    FROM @Sedes s

-- ---- Financiero
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT Tipo, Concepto, Sede, -SUM(Saldo) FROM #Clasif WHERE Tipo = 5 GROUP BY Tipo, Concepto, Sede
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT 5, 'RESULTADO FINANCIERO', s.SedeId, ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Tipo = 5 AND Sede = s.SedeId), 0) FROM @Sedes s

-- ---- Extraordinario
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT Tipo, Concepto, Sede, -SUM(Saldo) FROM #Clasif WHERE Tipo = 6 GROUP BY Tipo, Concepto, Sede
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT 6, 'RESULTADO EXTRAORDINARIO', SedeId, ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Tipo = 6 AND Sede = s.SedeId), 0) FROM @Sedes s

-- ---- Resultado
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT 7, 'BENEFICIO/(PERDIDA) a/i', SedeId,
        (SELECT SUM(Importe) FROM #CResultadosSede
         WHERE Concepto IN ('MARGEN NETO', 'RESULTADO CURSOS SUBVENCIONADOS', 'GASTOS FIJOS', 'RESULTADO FINANCIERO', 'RESULTADO EXTRAORDINARIO') AND Sede = s.SedeId)
    FROM @Sedes s
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT Tipo, Concepto, Sede, -SUM(Saldo) FROM #Clasif WHERE Tipo = 8 GROUP BY Tipo, Concepto, Sede
INSERT INTO #CResultadosSede (Tipo, Concepto, Sede, Importe)
    SELECT 9, 'BENEFICIO/(PERDIDA) d/i', SedeId,
        (SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto IN ('BENEFICIO/(PERDIDA) a/i', 'Impuesto sobre sociedades') AND Sede = s.SedeId)
    FROM @Sedes s

-- ---- Porcentajes de la columna Total
INSERT INTO #CResultadosTotales (Concepto, Importe)
    SELECT '% s/ venta neta s/venta bruta',
        ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'VENTA NETA') / NULLIF((SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'VENTA BRUTA'), 0), 0)
INSERT INTO #CResultadosTotales (Concepto, Importe)
    SELECT '% s/ ventas netas',
        ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'MARGEN BRUTO') / NULLIF((SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'VENTA NETA'), 0), 0)
INSERT INTO #CResultadosTotales (Concepto, Importe)
    SELECT '% s/ ventas netas ajustadas',
        ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'MARGEN BRUTO AJUSTADO') / NULLIF((SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'VENTA NETA AJUSTADA'), 0), 0)
INSERT INTO #CResultadosTotales (Concepto, Importe)
    SELECT '% margen neto s/ ventas netas ajustadas',
        ISNULL((SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'MARGEN NETO') / NULLIF((SELECT SUM(Importe) FROM #CResultadosSede WHERE Concepto = 'VENTA NETA AJUSTADA'), 0), 0)

-- ---- Las filas del informe, en su orden
CREATE TABLE #ConceptosTemplate (Ord int NOT NULL, Concepto char(41), Porcentaje bit NOT NULL DEFAULT (0))
INSERT INTO #ConceptosTemplate (Ord, Concepto, Porcentaje) VALUES
(10, 'VENTA BRUTA', 0),
(20, 'VENTA NETA', 0),
(30, '% s/ venta neta s/venta bruta', 1),
(40, 'MARGEN BRUTO', 0),
(50, '% s/ ventas netas', 1),
(60, 'VENTA NETA AJUSTADA', 0),
(70, 'MARGEN BRUTO AJUSTADO', 0),
(80, '% s/ ventas netas ajustadas', 1),
(90, 'Aprovisionamientos', 0),
(100, 'Rappells', 0),
(110, 'Reparacion de aparatos', 0),
(120, 'Instalaciones camas', 0),
(130, 'Publicidad (resto) y Rel. publicas', 0),
(140, 'Comisiones Vendedores', 0),
(150, 'Gratificacion Tienda/Alm/Rep.', 0),
(160, 'Premios Vendedores', 0),
(170, 'Agencias de transporte', 0),
(180, 'MARGEN NETO', 0),
(190, '% margen neto s/ ventas netas ajustadas', 1),
(200, 'Sueldos y salarios', 0),
(210, 'Seguridad social', 0),
(220, 'Tpte. personal mensual', 0),
(230, 'Renting Furgonetas', 0),
(240, 'Renting ordenadores e impresoras', 0),
(250, 'Comunidad de propietarios', 0),
(260, 'Alarma y seguridad', 0),
(270, 'Otros arrendamientos y canones', 0),
(280, 'Reparacion y conservacion', 0),
(290, 'Servicios de profesionales independientes', 0),
(300, 'Primas de seguro', 0),
(310, 'Electricidad', 0),
(320, 'Gasoleo calefaccion', 0),
(330, 'Telefono', 0),
(340, 'Material oficina y fotocopias', 0),
(350, 'Suscripciones y donativos', 0),
(360, 'Gasolina', 0),
(370, 'Gastos diversos', 0),
(380, 'I.A.E.', 0),
(390, 'I.B.I. y tasas municipales', 0),
(400, 'Camara de comercio', 0),
(410, 'Amortizaciones', 0),
(420, 'GASTOS FIJOS', 0),
(430, 'Umbral de rentabilidad (Ventas)', 0),
(440, 'BENEFICIO(PERDIDA) EXPLOTACION', 0),
(450, 'Dividendos de filiales', 0),
(460, 'Interes bancarios netos', 0),
(470, 'Servicios bancarios', 0),
(480, 'Intereses deudas', 0),
(490, 'Intereses descuento efectos', 0),
(500, 'RESULTADO FINANCIERO', 0),
(510, 'Extraordinarios diversos', 0),
(520, 'Ajustes y regularizaciones', 0),
(530, 'Indemnizaciones personal', 0),
(540, 'Multas y sanciones', 0),
(550, 'RESULTADO EXTRAORDINARIO', 0),
(560, 'BENEFICIO/(PERDIDA) a/i', 0),
(570, 'Impuesto sobre sociedades', 0),
(580, 'BENEFICIO/(PERDIDA) d/i', 0)

IF @SepararCursos = 1
    INSERT INTO #ConceptosTemplate (Ord, Concepto, Porcentaje) VALUES
    (192, 'Ingresos cursos subvencionados', 0),
    (194, 'Gastos cursos subvencionados', 0),
    (196, 'RESULTADO CURSOS SUBVENCIONADOS', 0),
    (198, 'MARGEN DE CONTRIBUCION', 0)


-- =====================================================================================================
-- REJILLA 1: la cuenta de explotación (la que se copia al Excel)
-- =====================================================================================================
SELECT t.Concepto,
    ISNULL(SUM(CASE WHEN rs.Sede NOT IN ('REI', 'ALC') THEN CAST(rs.Importe AS money) ELSE 0 END), 0) AS Algete,
    ISNULL(SUM(CASE WHEN rs.Sede = 'REI' THEN CAST(rs.Importe AS money) ELSE 0 END), 0) AS Reina,
    ISNULL(SUM(CASE WHEN rs.Sede = 'ALC' THEN CAST(rs.Importe AS money) ELSE 0 END), 0) AS Alcobendas,
    CASE WHEN t.Porcentaje = 0
         THEN CAST(ISNULL(SUM(rs.Importe), 0) AS money)
         ELSE ISNULL((SELECT CAST(Importe AS money) FROM #CResultadosTotales WHERE Concepto = t.Concepto), 0)
    END AS Total
FROM #ConceptosTemplate t
LEFT JOIN #CResultadosSede rs ON RTRIM(rs.Concepto) = RTRIM(t.Concepto)
GROUP BY t.Ord, t.Concepto, t.Porcentaje
ORDER BY t.Ord


-- =====================================================================================================
-- REJILLA 2: el cuadre con la contabilidad
-- =====================================================================================================
DECLARE @ResultadoInforme money
SELECT @ResultadoInforme = ISNULL(SUM(Importe), 0) FROM #CResultadosSede WHERE Concepto = 'BENEFICIO/(PERDIDA) d/i'

SELECT @ResultadoContabilidad AS [Resultado contabilidad (6 y 7)],
       @ResultadoInforme AS [BENEFICIO d/i del informe],
       @ResultadoInforme - @ResultadoContabilidad AS Diferencia,
       CASE WHEN ABS(@ResultadoInforme - @ResultadoContabilidad) < 0.01 THEN 'CUADRA' ELSE 'NO CUADRA: mirar las dos rejillas siguientes' END AS Estado


-- =====================================================================================================
-- REJILLA 3: cuentas con saldo que no entran en ningún concepto (haber - debe, como el informe)
-- =====================================================================================================
SELECT s.Cuenta,
       (SELECT TOP 1 RTRIM(p.Concepto) FROM PlanCuentas p WHERE p.[Nº Cuenta] = s.Cuenta ORDER BY p.Empresa) AS Nombre,
       -SUM(CASE WHEN s.Sede = 'ALG' THEN s.Saldo ELSE 0 END) AS Algete,
       -SUM(CASE WHEN s.Sede = 'REI' THEN s.Saldo ELSE 0 END) AS Reina,
       -SUM(CASE WHEN s.Sede = 'ALC' THEN s.Saldo ELSE 0 END) AS Alcobendas,
       -SUM(s.Saldo) AS Total,
       'SIN CLASIFICAR' AS Problema
FROM #Saldo s
WHERE NOT EXISTS (SELECT 1 FROM #Clasif k WHERE k.Cuenta = s.Cuenta)
GROUP BY s.Cuenta
HAVING SUM(s.Saldo) <> 0 OR SUM(ABS(s.Saldo)) <> 0
ORDER BY s.Cuenta


-- =====================================================================================================
-- REJILLA 4: cuentas con saldo que entran en más de un concepto (cuentan dos veces)
-- =====================================================================================================
SELECT d.Cuenta,
       (SELECT TOP 1 RTRIM(p.Concepto) FROM PlanCuentas p WHERE p.[Nº Cuenta] = d.Cuenta ORDER BY p.Empresa) AS Nombre,
       d.Veces,
       -(SELECT SUM(s.Saldo) FROM #Saldo s WHERE s.Cuenta = d.Cuenta) AS Total,
       (SELECT STRING_AGG(y.Donde, ' + ')
        FROM (SELECT DISTINCT k.Concepto + CASE WHEN k.Partida = '' THEN '' ELSE ' (' + k.Partida + ')' END AS Donde
              FROM #Clasif k WHERE k.Cuenta = d.Cuenta) y) AS Conceptos
FROM (
    SELECT x.Cuenta, COUNT(*) AS Veces
    FROM (SELECT DISTINCT Cuenta, Concepto, Partida FROM #Clasif) x
    GROUP BY x.Cuenta
    HAVING COUNT(*) > 1
) d
WHERE EXISTS (SELECT 1 FROM #Saldo s WHERE s.Cuenta = d.Cuenta AND s.Saldo <> 0)
ORDER BY d.Cuenta
