/*
    Medida 3 de los prepagos (Carlos, Dirección, 01/12/26) — DISPARADOR OPCIONAL trgPrepagosProteger. NO LANZAR SIN REVISAR (Carlos).

    QUÉ PROTEGE (y solo eso): un prepago AUTOMÁTICO (Origen NO nulo: APP, ENLACE_TPV, PAGO_PLAZOS, CANAL_EXTERNO) que aún NO está
    facturado (Factura NULL). Es dinero que está en el banco tal cual: «no dejar borrar un prepago con cobro real sin pasar por una
    devolución» y no cambiarle fecha, importe ni cuenta.
        - UPDATE: rechaza si cambia Importe, CuentaContable, FechaCobro (solo si ya tenía una: poner la primera se permite, porque la API
          la escribe justo después de crear la fila) u Origen (de un valor a otro o a NULL).
        - DELETE: rechaza si la fila tiene importe distinto de 0. Incluye el borrado EN CASCADA al borrar su pedido (FK de Prepagos a
          CabPedidoVta con ON DELETE CASCADE): un pedido con un prepago automático sin facturar ya no se puede borrar sin más.
    Lo que deja pasar SIEMPRE: INSERT; facturar (Factura NULL -> número, prdCrearFacturaVta) y deshacer la factura (prdDeshacerFacturaVta,
    Factura -> NULL: la fila vieja ya estaba facturada); mover de pedido (Pedido, medida 1); poner el origen por primera vez
    (Origen NULL -> valor, la API y Scripts/Prepagos_Origen.sql); Usuario, ConceptoAdicional, FechaModificacion; y todo lo de los
    prepagos a mano (Origen NULL).

    POR QUÉ ESE ALCANCE MÍNIMO EN EL BORRADO: los prepagos a mano (transferencias, efectivo) se ponen y se corrigen a mano todos los días
    (y Nesto viejo los borra); bloquearlos pararía el trabajo sin saber si el dinero es real. Los automáticos sí lo son siempre.

    CÓMO PASA LA API cuando hace lo permitido que este disparador sí bloquearía (cancelar o ajustar un pago a plazos, que es su propio
    camino automático): pone en SU sesión SESSION_CONTEXT(N'NestoAPI.PrepagoAutomatico') = 1 (sp_set_session_context, SQL Server 2016+,
    vale en 2017) con la conexión abierta a mano (PermisoPrepagosAutomaticos.ConPermisoAsync) y lo quita al terminar. Nadie más lo pone.

    CÓMO SE SALTA UN sa (limpiezas como OneShot_20261201_Prepagos_BorrarHuerfanosAnterioresNov26.sql o repuntes de cuentas como
    Issue390_Slice1_UpdatePrepagosPendientes.sql):
        DISABLE TRIGGER dbo.trgPrepagosProteger ON dbo.Prepagos;
        -- ... el script ...
        ENABLE TRIGGER dbo.trgPrepagosProteger ON dbo.Prepagos;
    o, en la misma sesión: EXEC sys.sp_set_session_context @key = N'NestoAPI.PrepagoAutomatico', @value = 1;

    ORDEN: 1) OneShot_20261201_Prepagos_BorrarHuerfanosAnterioresNov26.sql; 2) Prepagos_Origen.sql; 3) publicar la API con la medida 3;
    4) ESTE (opcional). Vuelta atrás: Prepagos_Disparador_Proteger_VueltaAtras.sql.

    RIESGOS (qué puede chocar):
        - Nesto viejo y cualquier pantalla que edite Prepagos directo: al tocar importe/cuenta/fecha de un automático o borrarlo, error
          de SQL (50051). Es lo que se quiere, pero el usuario verá un error técnico.
        - Borrar un PEDIDO con un prepago automático sin facturar (Nesto viejo; la API ya no deja borrar pedidos con prepagos): falla
          entero por la cascada.
        - ServicioTraspasoEmpresa (traspaso a la empresa espejo): si el pedido de origen se queda sin líneas, BORRA su cabecera y, por la
          cascada, sus prepagos (HOY se pierden sin rastro). Con el disparador, el traspaso de un pedido con prepago automático sin facturar
          fallará entero (se deshace). Hay que decidir qué hacer con esos prepagos antes de encenderlo.
        - Scripts de sa que repunten cuentas o importes de prepagos sin facturar: deshabilitar antes (ver arriba).
        - Si la API publicada NO lleva la medida 3, el pago a plazos no podrá cancelar ni ajustar su prepago: publicar antes.
        - Rendimiento: solo mira inserted/deleted (las filas tocadas); no lee otras tablas.

    Lanzar como sa en NV. Idempotente (CREATE OR ALTER). Requiere las columnas Origen y FechaCobro.
*/
SET NOCOUNT ON;
USE NV;
GO
IF COL_LENGTH(N'dbo.Prepagos', N'Origen') IS NULL OR COL_LENGTH(N'dbo.Prepagos', N'FechaCobro') IS NULL
BEGIN
    RAISERROR(N'Faltan Prepagos.Origen o Prepagos.FechaCobro: lance antes Prepagos_Origen.sql e Issue860_Prepagos_FechaCobro.sql. No se crea el disparador.', 16, 1);
    SET NOEXEC ON;
END
GO
CREATE OR ALTER TRIGGER dbo.trgPrepagosProteger ON dbo.Prepagos
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;

    IF NOT EXISTS (SELECT 1 FROM deleted)
        RETURN;

    -- La API, en lo que su propio camino automático puede hacer (cancelar/ajustar un pago a plazos)
    IF CONVERT(int, SESSION_CONTEXT(N'NestoAPI.PrepagoAutomatico')) = 1
        RETURN;

    IF EXISTS (SELECT 1 FROM inserted)
    BEGIN
        -- UPDATE
        IF EXISTS (
            SELECT 1
            FROM deleted d
            JOIN inserted i ON i.Id = d.Id
            WHERE d.Origen IS NOT NULL
              AND d.Factura IS NULL
              AND (    i.Importe <> d.Importe
                    OR i.CuentaContable <> d.CuentaContable
                    OR (d.FechaCobro IS NOT NULL AND (i.FechaCobro IS NULL OR i.FechaCobro <> d.FechaCobro))
                    OR i.Origen IS NULL
                    OR i.Origen <> d.Origen))
        BEGIN
            ROLLBACK TRANSACTION;
            THROW 50051, N'Este prepago viene de un cobro automático (tarjeta, enlace de pago, financiera o canal externo) y no se puede cambiar su importe, su cuenta ni su fecha de cobro: es lo que hay en el banco. Si hay que devolver el dinero, haga la devolución del cobro.', 1;
        END
        RETURN;
    END

    -- DELETE (también el de la cascada al borrar el pedido)
    IF EXISTS (
        SELECT 1
        FROM deleted d
        WHERE d.Origen IS NOT NULL
          AND d.Factura IS NULL
          AND d.Importe <> 0)
    BEGIN
        ROLLBACK TRANSACTION;
        THROW 50051, N'Este prepago viene de un cobro automático (tarjeta, enlace de pago, financiera o canal externo) y no se puede borrar (ni el pedido que lo tiene): es lo que hay en el banco. Si hay que devolver el dinero, haga la devolución del cobro.', 1;
    END
END
GO
SET NOEXEC OFF;
GO
-- Comprobación
SELECT t.name AS Disparador, t.is_disabled AS Deshabilitado, OBJECT_NAME(t.parent_id) AS Tabla
FROM sys.triggers t
WHERE t.name = N'trgPrepagosProteger';
GO
