/*
    Factura CV2600877 (18/12/26, cliente 17159; Carlos 21/12/26): ninguna factura a una ficha principal sin nombre fiscal.
    La API ya no factura si la ficha principal del cliente no tiene nombre (ReglaDatosFiscalesParaFacturar, antes de
    prdCrearFacturaVta). Nesto viejo llama a prdCrearFacturaVta por su cuenta: este script cubre ese camino.
    SIN LANZAR: lo lanza Carlos como sa en NV, desde SSMS. Se puede lanzar entero y repetir (idempotente).
    Requiere antes Issue590_fnEsNestoViejo.sql (fnEsNestoViejo, fnNestoViejoModo, fnNestoViejoPermitido y dbo.NestoViejoSombra).
    Si falta algo, para con un mensaje sin tocar nada.

    QUÉ CREA
    --------
    dbo.trgCabFacturaVtaSinNombreFiscalNestoViejo, AFTER INSERT en CabFacturaVta:
      - Primera línea: si la conexión no es Nesto viejo (fnEsNestoViejo() = 0: la API, SSMS, sa, jobs), RETURN. La API ya lo
        comprueba antes de crear la factura, con su mensaje; aquí no se le añade nada.
      - Si alguna factura insertada es de un cliente cuya ficha PRINCIPAL (empresa '1', donde viven los clientes, también para las
        facturas de la espejo) no tiene nombre (NULL o en blanco), y no es de los clientes de facturas simplificadas (los mismos de
        Constantes.ClientesEspeciales: 32624, 31517, 10458, 31794, 9500, que van sin destinatario):
          · modo Sombra (con el que EMPIEZA, decisión de Carlos de no meter bloqueos a Nesto viejo sin medir antes): se deja
            facturar y se apunta en dbo.NestoViejoSombra (Operacion 'FacturaSinNombreFiscal', Resultado 'Sombra');
          · modo Bloqueo: RAISERROR de usted y ROLLBACK (deshace toda la transacción de prdCrearFacturaVta: no queda nada a medias,
            la misma técnica que trgCabFacturaVtaNestoViejo de #590) y se apunta como 'Bloqueado';
          · usuario con excepción (fnNestoViejoPermitido('FacturaSinNombreFiscal')): se deja y queda 'Permitido'.
      - El NIF no se mira: hoy se factura legítimamente sin NIF y Administración la declara después como simplificada (#392).

    RELACIÓN CON trgCabFacturaVtaNestoViejo (Issue590_Facturas_BloqueoNestoViejo.sql)
    ------------------------------------------------------------------------------
    Aquel corta TODA la facturación de Nesto viejo cuando NestoViejo_Facturas_Modo = 'Bloqueo'. Si ya está en Bloqueo, este no
    añade nada (Nesto viejo no llega a crear facturas). Este sirve mientras aquel siga en Sombra: corta solo lo que Verifactu va a
    rechazar. Se pueden tener los dos: el orden entre ellos no importa (los dos solo leen y, si bloquean, ROLLBACK).

    CÓMO SE ENCIENDE EL BLOQUEO
        UPDATE ParametrosUsuario SET Valor = 'Bloqueo', [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_FacturaSinNombreFiscal_Modo';
    VOLVER A SOMBRA
        UPDATE ParametrosUsuario SET Valor = 'Sombra',  [Fecha Modificación] = GETDATE() WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'NestoViejo_FacturaSinNombreFiscal_Modo';
    APAGAR (ni rastro ni bloqueo)
        DISABLE TRIGGER dbo.trgCabFacturaVtaSinNombreFiscalNestoViejo ON dbo.CabFacturaVta;   (ENABLE TRIGGER … para volver)
    VUELTA ATRÁS completa: al final.

    RENDIMIENTO: para la API, una función que solo mira APP_NAME(). Para Nesto viejo, un EXISTS por clave (Clientes por Empresa +
    Nº Cliente) por sentencia que inserta facturas.
    PROBADO (21/12/26) en LocalDB con una copia mínima de CabFacturaVta, Clientes y ParametrosUsuario (fnEsNestoViejo forzada a 1):
    ficha sin nombre en Sombra → se inserta y queda 'Sombra'; con nombre o del 10458 → nada; en Bloqueo → el mensaje, nada insertado y
    'Bloqueado'; desde fuera de Nesto viejo → se inserta sin rastro. No se ha probado con el prdCrearFacturaVta real.
    SIN COMPROBAR (no se ha podido mirar producción): los nombres exactos de las columnas de CabFacturaVta ([Nº Cliente], Empresa,
    [Número], Serie) y de Clientes (Nombre, ClientePrincipal) salen del EDMX de la API; que no haya ya un desencadenador con este
    nombre. Probarlo antes en una copia o con la PRUEBA de abajo.

    PRUEBA (tras lanzarlo; no deja nada: ROLLBACK). Conexión de SSMS con «Parámetros de conexión adicionales»: Application Name=Nesto
        BEGIN TRAN;
        DECLARE @cliente char(10) = (SELECT TOP (1) [Nº Cliente] FROM dbo.Clientes WHERE Empresa = '1' AND ClientePrincipal = 1
                                     AND (Nombre IS NULL OR RTRIM(Nombre) = '') AND Estado >= 0);
        -- prdCrearFacturaVta de un pedido de ese cliente con albarán, o un INSERT mínimo en CabFacturaVta copiado de una factura real
        -- con su [Nº Cliente] cambiado: en Sombra, una fila nueva en NestoViejoSombra; en Bloqueo, el mensaje y nada insertado.
        SELECT TOP 5 * FROM dbo.NestoViejoSombra WHERE Operacion = 'FacturaSinNombreFiscal' ORDER BY Id DESC;
        IF @@TRANCOUNT > 0 ROLLBACK;
*/
USE NV;
GO
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO
IF OBJECT_ID(N'dbo.fnEsNestoViejo') IS NULL OR OBJECT_ID(N'dbo.fnNestoViejoModo') IS NULL
   OR OBJECT_ID(N'dbo.fnNestoViejoPermitido') IS NULL OR OBJECT_ID(N'dbo.NestoViejoSombra') IS NULL
BEGIN
    RAISERROR(N'Falta Issue590_fnEsNestoViejo.sql: lánzalo antes y vuelve a lanzar este. No se ha tocado nada.', 16, 1);
    SET NOEXEC ON;
END
GO
IF COL_LENGTH(N'dbo.CabFacturaVta', N'Nº Cliente') IS NULL OR COL_LENGTH(N'dbo.Clientes', N'ClientePrincipal') IS NULL
   OR COL_LENGTH(N'dbo.Clientes', N'Nombre') IS NULL
BEGIN
    RAISERROR(N'CabFacturaVta o Clientes no tienen las columnas esperadas ([Nº Cliente], ClientePrincipal, Nombre). No se ha tocado nada.', 16, 1);
    SET NOEXEC ON;
END
GO

-- ANTES
SELECT 'ANTES' Momento, t.name, t.is_disabled FROM sys.triggers t WHERE t.parent_id = OBJECT_ID(N'dbo.CabFacturaVta');
SELECT 'ANTES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]FacturaSinNombreFiscal%';
GO

-- 1) Filas «(defecto)»: modo SOMBRA y sin excepciones (si ya existen, NO se tocan)
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_FacturaSinNombreFiscal_Modo' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_FacturaSinNombreFiscal_Modo', '(defecto)', 'Sombra', 'Factura CV2600877', GETDATE());
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'NestoViejo_FacturaSinNombreFiscal' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'NestoViejo_FacturaSinNombreFiscal', '(defecto)', '0', 'Factura CV2600877', GETDATE());
GO

-- 2) El desencadenador
CREATE OR ALTER TRIGGER dbo.trgCabFacturaVtaSinNombreFiscalNestoViejo ON dbo.CabFacturaVta
AFTER INSERT
AS
BEGIN
    -- Factura CV2600877 (21/12/26): Nesto viejo no factura a una ficha principal sin nombre fiscal (Verifactu la rechaza).
    IF dbo.fnEsNestoViejo() = 0 RETURN;     -- API, SSMS, sa, jobs: nada más (primera línea a propósito)
    SET NOCOUNT ON;

    DECLARE @casos TABLE (Clave nvarchar(100), Detalle nvarchar(2000));
    INSERT @casos (Clave, Detalle)
    SELECT TOP (50)
           LEFT(RTRIM(i.Empresa) + N'/' + RTRIM(i.[Número]), 100),
           N'Factura ' + RTRIM(i.[Número]) + N' serie ' + ISNULL(RTRIM(i.Serie), N'') + N', cliente ' + RTRIM(i.[Nº Cliente])
             + N': su ficha principal no tiene nombre fiscal'
             + CASE WHEN @@NESTLEVEL > 1 THEN N' (por procedimiento)' ELSE N' (sentencia directa)' END
    FROM inserted i
    WHERE RTRIM(i.[Nº Cliente]) NOT IN ('32624', '31517', '10458', '31794', '9500')   -- facturas simplificadas: sin destinatario
      AND EXISTS (SELECT 1 FROM dbo.Clientes c
                  WHERE c.Empresa = '1' AND c.[Nº Cliente] = i.[Nº Cliente] AND c.ClientePrincipal = 1
                    AND (c.Nombre IS NULL OR RTRIM(c.Nombre) = ''));

    IF NOT EXISTS (SELECT 1 FROM @casos) RETURN;

    DECLARE @modo varchar(10) = dbo.fnNestoViejoModo('FacturaSinNombreFiscal');
    DECLARE @permitido bit = dbo.fnNestoViejoPermitido('FacturaSinNombreFiscal');

    IF @modo = 'Bloqueo' AND @permitido = 0
    BEGIN
        DECLARE @cliente nvarchar(20) = (SELECT TOP (1) RTRIM(i.[Nº Cliente]) FROM inserted i);
        RAISERROR (N'No se ha creado la factura: la ficha principal del cliente %s no tiene nombre fiscal y Verifactu la rechazaría. Escríbalo en la ficha del cliente y vuelva a facturar.', 16, 1, @cliente);
        ROLLBACK TRANSACTION;
        -- Tras el ROLLBACK del desencadenador, esto ya no se deshace: queda el rastro del intento.
        INSERT INTO dbo.NestoViejoSombra (Operacion, Resultado, Tabla, Clave, Detalle)
        SELECT 'FacturaSinNombreFiscal', 'Bloqueado', 'CabFacturaVta', Clave, Detalle FROM @casos;
        RETURN;
    END

    INSERT INTO dbo.NestoViejoSombra (Operacion, Resultado, Tabla, Clave, Detalle)
    SELECT 'FacturaSinNombreFiscal', CASE WHEN @modo = 'Bloqueo' THEN 'Permitido' ELSE 'Sombra' END, 'CabFacturaVta', Clave, Detalle FROM @casos;
END
GO

-- DESPUÉS
SELECT 'DESPUES' Momento, t.name, t.is_disabled, t.modify_date FROM sys.triggers t WHERE t.parent_id = OBJECT_ID(N'dbo.CabFacturaVta');
SELECT 'DESPUES' Momento, Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave LIKE 'NestoViejo[_]FacturaSinNombreFiscal%';
GO
SET NOEXEC OFF;
GO

-- SEGUIMIENTO (lo que se pararía en Bloqueo es Resultado = 'Sombra'):
--   SELECT Fecha, Usuario, Resultado, Clave, Detalle FROM dbo.NestoViejoSombra WHERE Operacion = 'FacturaSinNombreFiscal' ORDER BY Id DESC;
-- Facturas de la empresa 1 sin nombre fiscal desde el 01/10/26 (lo mismo que mira el invariante «factura-sin-datos-fiscales»):
--   SELECT Empresa, [Número], Fecha, [Nº Cliente], Usuario FROM dbo.CabFacturaVta WHERE Empresa = '1' AND Fecha >= '20261001'
--     AND (NombreFiscal IS NULL OR RTRIM(NombreFiscal) = '') ORDER BY Fecha DESC;

/* VUELTA ATRÁS completa:
DROP TRIGGER IF EXISTS dbo.trgCabFacturaVtaSinNombreFiscalNestoViejo;
DELETE FROM ParametrosUsuario WHERE Empresa = '1' AND Clave IN ('NestoViejo_FacturaSinNombreFiscal', 'NestoViejo_FacturaSinNombreFiscal_Modo');
*/
