/*
    Fin de mes: clientes retenidos con nombre y tope el día 15 del mes siguiente (Carlos 01/12/26, con Facturación y el jefe de ventas).
    Contexto legal (BOE): lo entregado a un profesional se factura antes del día 16 del mes siguiente (RD 1619/2012, art. 11) y una
    factura que agrupa albaranes solo junta los de un mismo mes natural (art. 13).
    El jefe de ventas aparta cada mes algunos clientes del fin de mes por motivos comerciales (albarán a 0 €, resto pequeño, espera al
    siguiente pedido). Hasta ahora se cambiaba a mano el periodo de los pedidos. Ahora queda aquí, con quién, por qué y para qué mes:
      - Mes: el de los albaranes que se retienen (SIEMPRE el día 1 del mes).
      - Viva mientras FechaFin sea NULL (DELETE api/FacturacionRutas/FinDeMes/Retenciones/{cliente} la levanta: UsuarioFin y FechaFin).
      - Como mucho una viva por empresa, cliente y mes (índice único filtrado).
    La API la lee y la escribe (GET/PUT/DELETE api/FacturacionRutas/FinDeMes/Retenciones). El fin de mes de la API excluye a los
    retenidos (en Saltados con «Retenido por X hasta el DD/MM: motivo» y en Retenidos de la vista previa). El job
    fin-de-mes-albaranes-pendientes avisa los laborables del 8 al 15. Sin la tabla, la API funciona sin retenciones y lo avisa.
    GRANT: SELECT, INSERT y UPDATE (la API no borra filas).
    Lanzar como sa en NV. Idempotente.
*/
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
USE NV;
GO
IF OBJECT_ID('dbo.RetencionesFinDeMes', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.RetencionesFinDeMes (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_RetencionesFinDeMes PRIMARY KEY CLUSTERED,
        Empresa char(3) NOT NULL,
        Cliente char(10) NOT NULL,
        Mes date NOT NULL,                              -- primer día del mes de los albaranes
        Motivo nvarchar(500) NOT NULL,
        Usuario nvarchar(50) NOT NULL,                  -- quien lo retuvo (o cambió el motivo por última vez)
        Fecha datetime NOT NULL CONSTRAINT DF_RetencionesFinDeMes_Fecha DEFAULT (GETDATE()),
        UsuarioFin nvarchar(50) NULL,                   -- quien la levantó
        FechaFin datetime NULL,
        CONSTRAINT CK_RetencionesFinDeMes_Mes CHECK (DAY(Mes) = 1)
    );
    PRINT 'Creada dbo.RetencionesFinDeMes.';
END
ELSE
    PRINT 'dbo.RetencionesFinDeMes ya existía: no se cambia.';
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_RetencionesFinDeMes_Viva' AND object_id = OBJECT_ID('dbo.RetencionesFinDeMes'))
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX UX_RetencionesFinDeMes_Viva ON dbo.RetencionesFinDeMes (Empresa, Cliente, Mes) WHERE FechaFin IS NULL;
    PRINT 'Creado el índice UX_RetencionesFinDeMes_Viva.';
END
ELSE
    PRINT 'El índice UX_RetencionesFinDeMes_Viva ya existía.';
GO
GRANT SELECT, INSERT, UPDATE ON dbo.RetencionesFinDeMes TO [NUEVAVISION\RDS2016$];
GO
