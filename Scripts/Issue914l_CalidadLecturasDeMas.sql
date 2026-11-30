/*
    NestoAPI#914 (Carlos 30/11/26): dbo.CalidadLecturasDeMas, lo que mide el job nocturno de las LECTURAS DE MÁS.

    El problema: dos PDA preparan la misma recogida (picking o reposición), leen las mismas unidades de una parada y una de ellas sube tarde
    (cola sin red, o la ventana de 1-2 s). Desde el 30/11/26 la API lo detecta al subir y avisa a la PDA que ha subido tarde (Excesos en
    POST api/Almacen/Escaneos, evento LecturaDeMas en dbo.CalidadEventos). Esta tabla es para medir lo PASADO (desde el 01/10/2026): una fila
    por recogida y producto en que lo leído neto pasa de lo esperado, clasificada (Carrera de dos PDA, UnSoloDispositivo o Descartado) y con
    lo que pasó después (CorregidoEnPacking, SalioDeMas, SobraEnTienda…). La escribe el job «calidad-lecturas-de-mas» (Hangfire, cola
    «indicadores», de noche); medir otra vez un periodo lo sustituye (DELETE + INSERT por fecha de la primera lectura).
    Se consulta con GET api/Calidad/Almacen/LecturasDeMas?desde=2026-10-01.

    Fuera del EDMX. Sin el script la API funciona igual: el job no guarda nada y deja su resumen en ELMAH; el GET dice que falta el script.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces.
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    GRANT: SELECT, INSERT y DELETE (medir otra vez un periodo borra lo de antes). Sin UPDATE.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.CalidadLecturasDeMas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CalidadLecturasDeMas (
        Id int IDENTITY(1,1) NOT NULL,
        Empresa char(3) NOT NULL,
        TipoOrigen char(4) NOT NULL,                    -- PICK o REPO
        NumeroOrigen int NOT NULL,                      -- picking o traspaso
        Producto varchar(20) NOT NULL,
        Descripcion nvarchar(100) NULL,
        FechaPrimeraLectura datetime NOT NULL,          -- la primera lectura del recorrido de la recogida
        Esperado int NULL,                              -- lo que se espera hoy (NULL: nada)
        Cogidas int NOT NULL,                           -- lo leído neto (sin faltas)
        DeMas int NOT NULL,
        Faltas int NOT NULL,
        Clase varchar(20) NOT NULL,                     -- Carrera, UnSoloDispositivo, Descartado
        MotivoDescarte varchar(40) NULL,                -- ProductoFueraDelPicking, ProductoFueraDeLaReposicion, EsperadoCambiadoDespues
        Usuarios nvarchar(200) NULL,                    -- quién leyó algo («Pedro y Andre»)
        Personas int NOT NULL,
        Dispositivos int NOT NULL,
        RetrasoMaximoSegundos int NULL,                 -- lo más que tardó en subir una lectura (FechaRegistro - FechaEscaneo)
        SubioTarde varchar(50) NULL,
        SegundosEntreLecturas int NULL,                 -- las lecturas más cercanas de dos personas o PDA distintas
        Despues varchar(30) NULL,                       -- CorregidoEnPacking, SalioDeMas, SinPackingConAriadna, SobraEnTienda, SinSobraApuntada, SinDatosDeLaTienda
        UnidadesDespues int NULL,
        MedidoEl datetime NOT NULL,
        CONSTRAINT PK_CalidadLecturasDeMas PRIMARY KEY CLUSTERED (Id)
    );
    PRINT 'CalidadLecturasDeMas: creada.';
END
ELSE
    PRINT 'CalidadLecturasDeMas: ya existía.';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CalidadLecturasDeMas_Fecha' AND object_id = OBJECT_ID('dbo.CalidadLecturasDeMas'))
    CREATE INDEX IX_CalidadLecturasDeMas_Fecha ON dbo.CalidadLecturasDeMas (Empresa, FechaPrimeraLectura);
GO

GRANT SELECT, INSERT, DELETE ON dbo.CalidadLecturasDeMas TO [NUEVAVISION\RDS2016$];
GO

-- Comprobación
SELECT Clase, COUNT(*) AS Casos, SUM(DeMas) AS Unidades, MIN(FechaPrimeraLectura) AS Desde, MAX(MedidoEl) AS MedidoEl
FROM dbo.CalidadLecturasDeMas GROUP BY Clase ORDER BY Clase;
GO
