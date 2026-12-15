/*
    Sugerencia 1691 de Manuel (Carlos 15/12/26), LIMPIEZA de una vez: los contactos ANULADOS (Estado = -1) de la empresa 1 que siguen a
    nombre de un vendedor pasan al genérico «NV». Medido el 15/12/26: 45 contactos (los demás nulos, unos 22.000, ya están
    en NV o con el vendedor vacío; los de vendedor vacío NO se tocan).

    CÓMO SE LANZA: como sa (o una cuenta con UPDATE en dbo.Clientes, INSERT en dbo.logmodificaciones y dbo.Nesto_sync, y permiso para
    msdb.dbo.sp_send_dbmail con el perfil «Nesto», que es lo que usan los disparadores), en la base de datos NV, desde SSMS. Se puede
    lanzar entero: primero ENSEÑA lo que va a cambiar (con el vendedor anterior) y luego lo cambia, todo en una transacción.
    Tope de seguridad: si salen más de 60 contactos, no cambia nada y lo dice (lo normal son unos 45).

    QUÉ VA A PASAR AL LANZARLO (los disparadores de dbo.Clientes, revisados con la definición de producción del 15/12/26):
    - Es UNA sola sentencia UPDATE de varias filas a propósito: trgClientesUpd manda UN correo «Cambio de Vendedor» por SENTENCIA, así
      que saldrá UN correo (no 45) con la tabla de los contactos cambiados, a todos los vendedores afectados (los anteriores y NV, los
      que tengan correo y estén de alta) y con copia a Carlos y a Manuel. Cada vendedor recibe la tabla ENTERA, no solo los suyos.
      Si alguno es del equipo de ASH, también va a Alberto Sancho. «Usuario que hace el cambio» saldrá como sa (o la cuenta con que se
      lance).
    - trgClientesUpd apunta el vendedor anterior de cada fila en logmodificaciones (columna «Vendedor») y, como cambia el vendedor,
      apunta los clientes en Nesto_sync: se mandan a Odoo con el vendedor NV (unas decenas de mensajes, nada pesado).
    - El resto de trgClientesUpd no actúa: el UPDATE solo lleva Vendedor en el SET (ni estado, ni CIF/NIF, ni CCC, ni dirección...).
      Las partes de ese disparador que valen para una sola fila (el CCC con «select top 1») no se ejecutan.
    - trgClientesNestoViejoVendedor y trgClientesNestoViejoDirecciones salen en su primera línea (dbo.fnEsNestoViejo() = 0 desde SSMS).
    - Si en la base de datos hay algún otro disparador sobre dbo.Clientes, el primer SELECT de abajo lo lista: si sale uno que no sea
      esos tres o trgClientesIns (solo actúa en las altas), parar y mirarlo antes.

    DESHACER: el vendedor anterior de cada contacto se guarda en dbo.Sugerencia1691_VendedorAnteriorNulos (se crea si no existe). Al
    final del script está el bloque para devolverlos (comentado; también manda un correo).

    SEGUNDA PARTE (decidido el 15/12/26, Manuel: «sí, todos a NV»): las filas de vendedor por grupo de producto (peluquería,
    dbo.VendedoresClienteGrupoProducto) de los contactos de la empresa 1 con Estado = -1 en Clientes y vendedor de grupo distinto de NV y
    no vacío pasan a NV. Medido el 15/12/26: 117 filas (IF 66, PI 14, KCP 7 y el resto sueltos). Solo el vendedor: ni el estado de la fila
    ni el usuario. Independiente de la primera: su propia transacción, su propio tope (140) y su propia copia del vendedor anterior
    (dbo.Sugerencia1691_VendedorAnteriorGruposNulos, con el Id de la fila). Se ejecuta aunque la primera no cambie nada o se pare.
    - También UNA sola sentencia UPDATE: el único disparador de esa tabla, trgVendedoresClienteGrupoProducto (volcado el 15/12/26), apunta
      el vendedor anterior en logmodificaciones y manda UN correo «Cambio de Vendedor por Grupo de Producto» por sentencia, a los
      vendedores afectados con correo y de alta (los anteriores y NV, si lo tiene) con copia a Carlos y a Manuel. Su bloque de «estado» no
      actúa (solo va Vendedor en el SET). Ojo, de hoy y sin tocar: ese disparador cruza inserted y deleted por empresa, cliente y
      contacto SIN el grupo, así que un contacto con dos filas de grupo deja 4 apuntes en logmodificaciones y sale repetido en la tabla
      del correo (comprobado en LocalDB). El vendedor anterior bueno está en la tabla de copia.
    - EN TOTAL SALEN DOS CORREOS: uno por parte («Cambio de Vendedor» y «Cambio de Vendedor por Grupo de Producto»), más los de deshacer si
      se deshace alguna.
*/
USE NV;
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

-- 0) Disparadores de dbo.Clientes (deberían salir cuatro: trgClientesIns, trgClientesUpd, trgClientesNestoViejoVendedor y trgClientesNestoViejoDirecciones)
SELECT name AS Disparador, is_disabled AS Desactivado
FROM sys.triggers WHERE parent_id = OBJECT_ID('dbo.Clientes') ORDER BY name;
GO

-- 1) Dónde se guarda el vendedor anterior (para poder deshacerlo)
IF OBJECT_ID('dbo.Sugerencia1691_VendedorAnteriorNulos') IS NULL
BEGIN
    CREATE TABLE dbo.Sugerencia1691_VendedorAnteriorNulos (
        Id int IDENTITY(1, 1) NOT NULL PRIMARY KEY,
        Empresa char(3) NOT NULL,
        Cliente char(10) NOT NULL,
        Contacto char(3) NOT NULL,
        VendedorAnterior char(3) NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_Sugerencia1691_VendedorAnteriorNulos_Fecha DEFAULT (GETDATE()),
        Usuario nvarchar(128) NOT NULL CONSTRAINT DF_Sugerencia1691_VendedorAnteriorNulos_Usuario DEFAULT (SUSER_SNAME())
    );
END
GO

DECLARE @TOPE int = 60;
DECLARE @lista TABLE (Empresa char(3) NOT NULL, Cliente char(10) NOT NULL, Contacto char(3) NOT NULL, VendedorAnterior char(3) NULL,
                      PRIMARY KEY (Empresa, Cliente, Contacto));

INSERT @lista (Empresa, Cliente, Contacto, VendedorAnterior)
SELECT c.Empresa, c.[Nº Cliente], c.Contacto, c.Vendedor
FROM dbo.Clientes AS c
WHERE c.Empresa = '1'
  AND c.Estado = -1
  AND c.Vendedor IS NOT NULL
  AND LTRIM(RTRIM(c.Vendedor)) <> ''
  AND LTRIM(RTRIM(c.Vendedor)) <> 'NV';

-- 2) Lo que va a cambiar
SELECT l.Empresa, l.Cliente, l.Contacto, l.VendedorAnterior, 'NV' AS VendedorNuevo, c.Nombre, c.Usuario AS UsuarioFicha
FROM @lista AS l
INNER JOIN dbo.Clientes AS c ON c.Empresa = l.Empresa AND c.[Nº Cliente] = l.Cliente AND c.Contacto = l.Contacto
ORDER BY l.VendedorAnterior, l.Cliente, l.Contacto;

DECLARE @cuantos int = (SELECT COUNT(*) FROM @lista);
IF @cuantos = 0
BEGIN
    PRINT N'No hay ningún contacto nulo de la empresa 1 con vendedor distinto de NV. No se cambia nada.';
    RETURN;
END
IF @cuantos > @TOPE
BEGIN
    RAISERROR(N'Salen %d contactos y el tope es %d (se esperaban unos 45). No se ha cambiado nada: mírelo antes (o suba el tope a propósito).', 16, 1, @cuantos, @TOPE);
    RETURN;
END

-- 3) Guardar el vendedor anterior y cambiar, en una transacción y con UNA sola sentencia UPDATE (= un solo correo)
BEGIN TRANSACTION;

INSERT dbo.Sugerencia1691_VendedorAnteriorNulos (Empresa, Cliente, Contacto, VendedorAnterior)
SELECT Empresa, Cliente, Contacto, VendedorAnterior FROM @lista;

UPDATE c
SET Vendedor = 'NV'
FROM dbo.Clientes AS c
INNER JOIN @lista AS l ON l.Empresa = c.Empresa AND l.Cliente = c.[Nº Cliente] AND l.Contacto = c.Contacto
WHERE c.Estado = -1
  AND LTRIM(RTRIM(ISNULL(c.Vendedor, ''))) NOT IN ('', 'NV');

DECLARE @cambiados int = @@ROWCOUNT;
IF @cambiados <> @cuantos
BEGIN
    ROLLBACK TRANSACTION;
    RAISERROR(N'Se iban a cambiar %d contactos y el UPDATE ha cambiado %d (alguien los ha tocado entre medias). Deshecho: no ha cambiado nada.', 16, 1, @cuantos, @cambiados);
    RETURN;
END

COMMIT TRANSACTION;
PRINT N'Hecho: ' + CAST(@cambiados AS nvarchar(10)) + N' contactos nulos pasados a NV. Vendedor anterior en dbo.Sugerencia1691_VendedorAnteriorNulos.';
GO

-- 4) Comprobación: tiene que salir 0.
SELECT COUNT(*) AS NulosConVendedorDistintoDeNV
FROM dbo.Clientes
WHERE Empresa = '1' AND Estado = -1 AND Vendedor IS NOT NULL AND LTRIM(RTRIM(Vendedor)) NOT IN ('', 'NV');
GO

-------------------------------------------------------------------------------------------------------------------------------------
-- SEGUNDA PARTE: las filas de vendedor por grupo de producto (peluquería) de los contactos nulos
-------------------------------------------------------------------------------------------------------------------------------------

-- 5) Disparadores de dbo.VendedoresClienteGrupoProducto (debería salir uno: trgVendedoresClienteGrupoProducto)
SELECT name AS Disparador, is_disabled AS Desactivado
FROM sys.triggers WHERE parent_id = OBJECT_ID('dbo.VendedoresClienteGrupoProducto') ORDER BY name;
GO

-- 6) Dónde se guarda el vendedor anterior de cada fila
IF OBJECT_ID('dbo.Sugerencia1691_VendedorAnteriorGruposNulos') IS NULL
BEGIN
    CREATE TABLE dbo.Sugerencia1691_VendedorAnteriorGruposNulos (
        Id int IDENTITY(1, 1) NOT NULL PRIMARY KEY,
        IdFila int NOT NULL,
        Empresa char(3) NOT NULL,
        Cliente char(10) NOT NULL,
        Contacto char(3) NOT NULL,
        GrupoProducto char(3) NOT NULL,
        VendedorAnterior char(3) NOT NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_Sugerencia1691_VendedorAnteriorGruposNulos_Fecha DEFAULT (GETDATE()),
        Usuario nvarchar(128) NOT NULL CONSTRAINT DF_Sugerencia1691_VendedorAnteriorGruposNulos_Usuario DEFAULT (SUSER_SNAME())
    );
END
GO

DECLARE @TOPE int = 140;
DECLARE @filas TABLE (IdFila int NOT NULL PRIMARY KEY, Empresa char(3) NOT NULL, Cliente char(10) NOT NULL, Contacto char(3) NOT NULL,
                      GrupoProducto char(3) NOT NULL, VendedorAnterior char(3) NOT NULL);

INSERT @filas (IdFila, Empresa, Cliente, Contacto, GrupoProducto, VendedorAnterior)
SELECT v.Id, v.Empresa, v.Cliente, v.Contacto, v.GrupoProducto, v.Vendedor
FROM dbo.VendedoresClienteGrupoProducto AS v
INNER JOIN dbo.Clientes AS c ON c.Empresa = v.Empresa AND c.[Nº Cliente] = v.Cliente AND c.Contacto = v.Contacto
WHERE v.Empresa = '1'
  AND c.Estado = -1
  AND LTRIM(RTRIM(v.Vendedor)) <> ''
  AND LTRIM(RTRIM(v.Vendedor)) <> 'NV';

-- 7) Lo que va a cambiar
SELECT f.IdFila, f.Cliente, f.Contacto, f.GrupoProducto, f.VendedorAnterior, 'NV' AS VendedorNuevo, c.Nombre
FROM @filas AS f
INNER JOIN dbo.Clientes AS c ON c.Empresa = f.Empresa AND c.[Nº Cliente] = f.Cliente AND c.Contacto = f.Contacto
ORDER BY f.VendedorAnterior, f.Cliente, f.Contacto, f.GrupoProducto;

DECLARE @cuantas int = (SELECT COUNT(*) FROM @filas);
IF @cuantas = 0
BEGIN
    PRINT N'No hay ninguna fila de grupo de producto de contactos nulos de la empresa 1 con vendedor distinto de NV. No se cambia nada.';
    RETURN;
END
IF @cuantas > @TOPE
BEGIN
    RAISERROR(N'Salen %d filas de grupo de producto y el tope es %d (se esperaban unas 117). No se ha cambiado nada: mírelo antes (o suba el tope a propósito).', 16, 1, @cuantas, @TOPE);
    RETURN;
END

-- 8) Guardar el vendedor anterior y cambiar, en su propia transacción y con UNA sola sentencia UPDATE (= un solo correo)
BEGIN TRANSACTION;

INSERT dbo.Sugerencia1691_VendedorAnteriorGruposNulos (IdFila, Empresa, Cliente, Contacto, GrupoProducto, VendedorAnterior)
SELECT IdFila, Empresa, Cliente, Contacto, GrupoProducto, VendedorAnterior FROM @filas;

UPDATE v
SET Vendedor = 'NV'
FROM dbo.VendedoresClienteGrupoProducto AS v
INNER JOIN @filas AS f ON f.IdFila = v.Id
WHERE LTRIM(RTRIM(v.Vendedor)) NOT IN ('', 'NV');

DECLARE @cambiadas int = @@ROWCOUNT;
IF @cambiadas <> @cuantas
BEGIN
    ROLLBACK TRANSACTION;
    RAISERROR(N'Se iban a cambiar %d filas y el UPDATE ha cambiado %d (alguien las ha tocado entre medias). Deshecho: no ha cambiado nada.', 16, 1, @cuantas, @cambiadas);
    RETURN;
END

COMMIT TRANSACTION;
PRINT N'Hecho: ' + CAST(@cambiadas AS nvarchar(10)) + N' filas de grupo de producto de contactos nulos pasadas a NV. Vendedor anterior en dbo.Sugerencia1691_VendedorAnteriorGruposNulos.';
GO

-- 9) Comprobación: tiene que salir 0.
SELECT COUNT(*) AS FilasGrupoDeNulosConVendedorDistintoDeNV
FROM dbo.VendedoresClienteGrupoProducto AS v
INNER JOIN dbo.Clientes AS c ON c.Empresa = v.Empresa AND c.[Nº Cliente] = v.Cliente AND c.Contacto = v.Contacto
WHERE v.Empresa = '1' AND c.Estado = -1 AND LTRIM(RTRIM(v.Vendedor)) NOT IN ('', 'NV');
GO

/*
-- DESHACER (solo si hace falta): devuelve su vendedor anterior a los que siguen nulos y en NV. Una sola sentencia = un solo correo.
-- Lanzar solo este bloque, con la fecha de la limpieza que se quiere deshacer.
DECLARE @desde datetime = '20261215';
UPDATE c
SET Vendedor = b.VendedorAnterior
FROM dbo.Clientes AS c
INNER JOIN dbo.Sugerencia1691_VendedorAnteriorNulos AS b
    ON b.Empresa = c.Empresa AND b.Cliente = c.[Nº Cliente] AND b.Contacto = c.Contacto
WHERE b.Fecha >= @desde AND c.Estado = -1 AND LTRIM(RTRIM(c.Vendedor)) = 'NV';
SELECT @@ROWCOUNT AS Devueltos;
*/

/*
-- DESHACER LA SEGUNDA PARTE (solo si hace falta): devuelve su vendedor anterior a las filas de grupo que siguen en NV. Una sola sentencia =
-- un solo correo. Lanzar solo este bloque, con la fecha de la limpieza que se quiere deshacer.
DECLARE @desdeGrupos datetime = '20261215';
UPDATE v
SET Vendedor = b.VendedorAnterior
FROM dbo.VendedoresClienteGrupoProducto AS v
INNER JOIN dbo.Sugerencia1691_VendedorAnteriorGruposNulos AS b ON b.IdFila = v.Id
WHERE b.Fecha >= @desdeGrupos AND LTRIM(RTRIM(v.Vendedor)) = 'NV';
SELECT @@ROWCOUNT AS FilasDevueltas;
*/
