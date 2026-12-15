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
