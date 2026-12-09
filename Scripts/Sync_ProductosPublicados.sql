/*
    Sincronización sin repetidos (Carlos 09/12/26): no mandar a la tienda ni a Odoo lo que no ha cambiado.

    Medido por los receptores la semana del 2 al 8/12/26: ~13.350 mensajes de Productos de ~5.400 productos; en la tienda el 85 % no
    cambiaba nada (2,2 s cada uno) y en Odoo solo 18 eran cambios reales. Con estas tablas, NestoAPI guarda la huella (SHA-256 de la
    forma canónica del mensaje, sin Usuario ni Source) de lo último ENVIADO de cada producto y de cada oferta.

      dbo.ProductosPublicados          una fila por producto: la huella de lo último enviado, cuándo (FechaEnvio cuenta para la red de
                                       seguridad de 7 / 3 días), cuándo cambió por última vez, cuántos mensajes y si Republicar lo ha
                                       marcado para forzar el siguiente envío.
      dbo.ProductosPublicadosResumen   el contador por día, Source y motivo (Nuevo, Cambio, Forzado, RedSeguridad, Identico): enviados y
                                       omitidos. Lo lee GET api/ProductosPublicados/Resumen (Dirección e Informática).
      dbo.OfertasTiendaEnviadas        una fila por oferta N+M (#877): estado y huella de lo último enviado. La usa el repaso nocturno
                                       «ofertas-tienda-repaso» (1:15), que solo manda lo que difiere y retira lo que consta activo y ya no sale.

    Fuera del EDMX. Sin el script la API funciona como hoy: se manda todo y no se calcula nada.

    El interruptor (ParametrosUsuario empresa 1, usuario «(defecto)»):
      Tienda.HuellaProductos                    Apagado | Sombra | Encendido. SIN FILA = Sombra: se manda TODO como hoy, pero se
                                                calcula la huella y se cuenta lo que se habría ahorrado. Encendido = lo idéntico no se manda.
      Tienda.HuellaProductos.DiasRed            7 (sin fila): aunque sea idéntico, se manda si han pasado N días desde el último envío.
      Tienda.HuellaProductos.DiasRedBajaOStock  3 (sin fila): lo mismo para productos dados de baja (Estado negativo) o con stock.
    Este script crea la fila del interruptor con 'Sombra' (si no existe; si existe, no la toca). Encender es la sección 5, comentada.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces (si una tabla ya existe, no se toca).
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    GRANT: SELECT, INSERT y UPDATE en las tres (sin DELETE: no se borra nada).
    Tras lanzarlo, la API lo ve sola en 5 minutos como mucho (no hace falta reciclar).
*/

SET NOCOUNT ON;
USE NV;
GO

-- 1. La huella de lo último enviado de cada producto
IF OBJECT_ID('dbo.ProductosPublicados', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductosPublicados (
        Empresa char(3) NOT NULL,
        Producto varchar(15) NOT NULL,
        Huella char(64) NOT NULL,                   -- SHA-256 en hexadecimal (mayúsculas) del mensaje sin Usuario, Source ni Tabla
        FechaEnvio datetime NOT NULL,               -- último envío que cuenta para la red de seguridad
        FechaUltimoCambio datetime NOT NULL,        -- última vez que la huella cambió
        FechaUltimoMensaje datetime NOT NULL,       -- último mensaje que salió de verdad (en sombra salen también los idénticos)
        Mensajes int NOT NULL CONSTRAINT DF_ProductosPublicados_Mensajes DEFAULT (0),
        ForzarEnvio bit NOT NULL CONSTRAINT DF_ProductosPublicados_ForzarEnvio DEFAULT (0),  -- Republicar: el siguiente sale sí o sí
        UltimoMotivo varchar(20) NULL,              -- Nuevo | Cambio | Forzado | RedSeguridad | Identico
        UltimoSource varchar(50) NULL,
        CONSTRAINT PK_ProductosPublicados PRIMARY KEY CLUSTERED (Empresa, Producto)
    );
    PRINT 'ProductosPublicados: creada.';
END
ELSE
    PRINT 'ProductosPublicados: ya existía (no se toca).';
GO

-- 2. El contador por día
IF OBJECT_ID('dbo.ProductosPublicadosResumen', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductosPublicadosResumen (
        Fecha date NOT NULL,
        Source varchar(50) NOT NULL,
        Motivo varchar(20) NOT NULL,
        Enviados int NOT NULL CONSTRAINT DF_ProductosPublicadosResumen_Enviados DEFAULT (0),
        Omitidos int NOT NULL CONSTRAINT DF_ProductosPublicadosResumen_Omitidos DEFAULT (0),
        CONSTRAINT PK_ProductosPublicadosResumen PRIMARY KEY CLUSTERED (Fecha, Source, Motivo)
    );
    PRINT 'ProductosPublicadosResumen: creada.';
END
ELSE
    PRINT 'ProductosPublicadosResumen: ya existía (no se toca).';
GO

-- 3. Lo último enviado de cada oferta (#877)
IF OBJECT_ID('dbo.OfertasTiendaEnviadas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.OfertasTiendaEnviadas (
        Empresa char(3) NOT NULL,
        Tipo varchar(5) NOT NULL,                   -- NM
        Id int NOT NULL,                            -- NºOrden de OfertasPermitidas
        Estado varchar(10) NOT NULL,                -- activa | retirada
        Huella char(64) NOT NULL,                   -- sin Usuario, Source, Tabla ni FechaModificacion
        FechaEnvio datetime NOT NULL,
        CONSTRAINT PK_OfertasTiendaEnviadas PRIMARY KEY CLUSTERED (Empresa, Tipo, Id)
    );
    PRINT 'OfertasTiendaEnviadas: creada.';
END
ELSE
    PRINT 'OfertasTiendaEnviadas: ya existía (no se toca).';
GO

GRANT SELECT, INSERT, UPDATE ON dbo.ProductosPublicados TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.ProductosPublicadosResumen TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.OfertasTiendaEnviadas TO [NUEVAVISION\RDS2016$];
GO

-- 4. El interruptor, en SOMBRA ('Sombra'). Sin fila también sería Sombra: la fila es para que se vea y baste un UPDATE.
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Tienda.HuellaProductos' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Tienda.HuellaProductos', '(defecto)', 'Sombra', 'SyncHuella', GETDATE());
GO

SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(Valor) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave LIKE 'Tienda.HuellaProductos%';

SELECT name AS Tabla FROM sys.tables WHERE name IN ('ProductosPublicados', 'ProductosPublicadosResumen', 'OfertasTiendaEnviadas');
GO

/*
    5. (NO lanzar hasta ver unos días de GET api/ProductosPublicados/Resumen en sombra) Encender la huella:

        UPDATE ParametrosUsuario SET Valor = 'Encendido', Usuario2 = SUSER_SNAME(), [Fecha Modificación] = GETDATE()
        WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Tienda.HuellaProductos';

    Volver a como antes (sin calcular nada): Valor = 'Apagado'. Cambiar los días de la red de seguridad (por defecto 7 y 3):

        INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
        VALUES ('1', 'Tienda.HuellaProductos.DiasRed', '(defecto)', '7', SUSER_SNAME(), GETDATE()),
               ('1', 'Tienda.HuellaProductos.DiasRedBajaOStock', '(defecto)', '3', SUSER_SNAME(), GETDATE());
*/
