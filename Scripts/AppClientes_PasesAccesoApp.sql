/*
    App de clientes (Carlos 09/12/26): dbo.PasesAccesoApp, los PASES DE ACCESO de los enlaces de los correos.

    Un pase es lo que va en el referrer del enlace de Google Play de los correos (…&referrer=utm_source%3D<correo>%26utm_medium%3Demail
    %26nv_pase%3D<pase>): la app lo lee al instalarse y entra sin pedir el correo (POST api/auth/pase). 30 días, UN SOLO USO, atado al
    cliente y a la persona de contacto con ese correo. Aquí NO se guarda el pase, sino su HUELLA (SHA-256 del identificador aleatorio, en
    hexadecimal): quien lea esta tabla no puede fabricar un pase que valga (además hace falta la firma con el secreto de la API).

    Fuera del EDMX. Sin el script la API funciona igual que antes: los correos salen con el enlace SIN pase y POST api/auth/pase contesta
    PASE_NO_VALIDO. Interruptor (ParametrosUsuario empresa '1', «(defecto)», Clientes.PasesAccesoApp): sin fila = encendido; «0» = apagado
    (los enlaces salen sin pase y no se canjea ninguno).

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces.
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    GRANT: SELECT, INSERT (al mandar un correo) y UPDATE (al canjearlo). Sin DELETE: lo caducado se queda como rastro (limpieza a mano si
    algún día pesa: DELETE … WHERE Caduca < DATEADD(MONTH, -6, GETDATE())).
    Vuelta atrás: DROP TABLE dbo.PasesAccesoApp (la API vuelve a mandar los enlaces sin pase en menos de 5 minutos).

    El paso 3 (opcional) crea VACÍA la fila de la dirección a la que van las peticiones de ayuda para entrar que no llevan a ninguna ficha
    (POST api/auth/ayuda-acceso). Vacía = no se mandan. Las que llevan a una ficha van a su vendedor, haya fila o no.
*/

SET NOCOUNT ON;
USE NV;
GO

-- 1. La tabla
IF OBJECT_ID('dbo.PasesAccesoApp', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.PasesAccesoApp (
        Huella char(64) NOT NULL,                       -- SHA-256 (hex) del identificador del pase; nunca el pase
        Empresa char(3) NOT NULL,
        Cliente char(10) NOT NULL,
        Contacto char(3) NOT NULL,
        Correo nvarchar(200) NOT NULL,                  -- la persona de contacto con la que entra (el JWT lleva este correo)
        Nif varchar(20) NOT NULL,                       -- el de la ficha al crear el pase: si cambia, el pase ya no vale
        Origen varchar(50) NULL,                        -- el utm_source del correo que lo llevaba (correo_factura, correo_envio…)
        Creado datetime NOT NULL,
        Caduca datetime NOT NULL,                       -- Creado + 30 días
        Usado datetime NULL,                            -- al canjearlo (un solo uso)
        UsadoIp varchar(50) NULL,
        CONSTRAINT PK_PasesAccesoApp PRIMARY KEY CLUSTERED (Huella)
    );
    PRINT 'PasesAccesoApp: creada.';
END
ELSE
    PRINT 'PasesAccesoApp: ya existía.';
GO

-- 2. Para medir: cuántos pases salen y se canjean por cliente
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PasesAccesoApp_Cliente' AND object_id = OBJECT_ID('dbo.PasesAccesoApp'))
    CREATE INDEX IX_PasesAccesoApp_Cliente ON dbo.PasesAccesoApp (Empresa, Cliente, Creado);
GO

GRANT SELECT, INSERT, UPDATE ON dbo.PasesAccesoApp TO [NUEVAVISION\RDS2016$];
GO

-- 3. (Opcional) La dirección de las peticiones de ayuda sin ficha, VACÍA (= no se mandan). Para encenderla:
--    UPDATE ParametrosUsuario SET Valor = 'tiendaonline@nuevavision.es' WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Clientes.AyudaAccesoAppCorreo';
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Clientes.AyudaAccesoAppCorreo' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Clientes.AyudaAccesoAppCorreo', '(defecto)', '', 'AppClientes', GETDATE());
GO

-- Comprobación
SELECT Origen, COUNT(*) AS Pases, SUM(CASE WHEN Usado IS NOT NULL THEN 1 ELSE 0 END) AS Canjeados, MIN(Creado) AS Desde, MAX(Creado) AS Hasta
FROM dbo.PasesAccesoApp GROUP BY Origen ORDER BY Origen;
SELECT Clave, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave IN ('Clientes.PasesAccesoApp', 'Clientes.AyudaAccesoAppCorreo');
GO
