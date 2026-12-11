-- Pago de un efecto ya liquidado, corte A6 (Carlos 11/12/26): el enlace de pago que paga un recibo YA LIQUIDADO (PagosTPV.EfectoLiquidado,
-- el Nº Orden del recibo en ExtractoCliente). SIN LANZAR. Lanzar como sa en NV DESPUÉS de Scripts/CobrosReservados.sql.
-- La API funciona sin la columna: POST api/Pagos con EfectoLiquidado devuelve 503 COBROS_RESERVADOS_SIN_TABLA y los enlaces de siempre
-- no cambian. Idempotente. Sin GRANT: PagosTPV ya los tiene (RDS2016$ SELECT/INSERT/UPDATE).

SET NOCOUNT ON;
GO

IF COL_LENGTH(N'dbo.PagosTPV', N'EfectoLiquidado') IS NULL
    ALTER TABLE dbo.PagosTPV ADD EfectoLiquidado int NULL;
GO

-- Comprobación
SELECT CASE WHEN COL_LENGTH(N'dbo.PagosTPV', N'EfectoLiquidado') IS NULL THEN 'FALTA la columna' ELSE 'Columna EfectoLiquidado creada' END AS Resultado;
GO
