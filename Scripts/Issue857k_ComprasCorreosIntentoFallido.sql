/*
    NestoAPI#857 (30/11/26): intento de entrega fallido de la agencia (caso SEUR PV26-58844 de Postquam: «hemos intentado entregar tu envío el
    27-11-2026 pero no ha sido posible por AUSENCIA»).

    Añade a dbo.ComprasCorreosSeguimiento (la de Scripts/Issue857_ComprasCorreosSeguimiento.sql):
      - IntentoFallidoDia date NULL: con EstadoEnvio «IntentoFallido», el día en que la agencia intentó entregarlo. El nuevo intento (el
        próximo día hábil de Algete) va, como siempre, en EntregaEstimadaDia.
      - MotivoIntentoFallido nvarchar(50) NULL: el motivo que da la agencia, tal cual («AUSENCIA»).

    OPCIONAL: sin estas columnas la API reconoce igual el intento fallido, pone el nuevo intento y retrasa la fecha (EstadoEnvio ya cabe en
    nvarchar(20)); solo no guarda el día ni el motivo. Lo vuelve a comprobar cada 10 minutos, sin reiniciar. Puede ir antes o después de publicar.
    Tras lanzarlo y publicar, POST api/Compras/AgenciasEntrada/Correos/Reanalizar?dias=N para repasar los correos de estos días.

    Lanzar como sa en NV. Idempotente. Cada columna en su lote. Los permisos ya los tiene la tabla (Issue857): no hace falta ninguno nuevo.
*/
SET NOCOUNT ON;
USE NV;
GO
IF OBJECT_ID(N'dbo.ComprasCorreosSeguimiento', N'U') IS NULL
    RAISERROR(N'No existe dbo.ComprasCorreosSeguimiento: lance antes Scripts/Issue857_ComprasCorreosSeguimiento.sql. No se ha cambiado nada.', 16, 1);
GO
IF OBJECT_ID(N'dbo.ComprasCorreosSeguimiento', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.ComprasCorreosSeguimiento', N'IntentoFallidoDia') IS NULL
    ALTER TABLE dbo.ComprasCorreosSeguimiento ADD IntentoFallidoDia date NULL;
GO
IF OBJECT_ID(N'dbo.ComprasCorreosSeguimiento', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.ComprasCorreosSeguimiento', N'MotivoIntentoFallido') IS NULL
    ALTER TABLE dbo.ComprasCorreosSeguimiento ADD MotivoIntentoFallido nvarchar(50) NULL;
GO
-- Comprobación (la misma que hace la API)
SELECT CASE WHEN COL_LENGTH(N'dbo.ComprasCorreosSeguimiento', N'IntentoFallidoDia') IS NOT NULL
             AND COL_LENGTH(N'dbo.ComprasCorreosSeguimiento', N'MotivoIntentoFallido') IS NOT NULL
            THEN N'OK: columnas IntentoFallidoDia y MotivoIntentoFallido en dbo.ComprasCorreosSeguimiento'
            ELSE N'FALTA: no están las dos columnas (¿existe la tabla?)' END AS Resultado;
GO
