/*
    Carlos, 14/12/26: registro ÚNICO de entrenamientos de los modelos de IA, nota real por semana y boletín de los lunes.
    Detalle en docs/claude/modelos-ia.md.

    Qué crea (todo fuera del EDMX):
      - dbo.ModelosEntrenamientos: una fila por entrenamiento (no las simulaciones) de los modelos que no tenían registro propio:
        llamadas («llamadas»), llamadas por subgrupo («llamadas-subgrupo»), sugerencias de productos («sugerencias-productos») y
        aceptación de sugerencias («aceptacion-sugerencias»). Resultado = Promovido / NoPromovido / SinExamen / DatosInsuficientes / Error
        (SIN CHECK: puede haber otros), el motivo en palabras, los cortes (el del activo y el del examen), los ejemplos y las métricas del
        activo y del candidato (principal y secundaria) y el Detalle en JSON. ModeloActivo = 1 en la fila cuyo modelo quedó en uso (una por
        Modelo: la API pone a 0 las demás del mismo Modelo en la misma transacción). Impagados, plazos de proveedores y tiempos de parada
        siguen con SUS tablas (RemesasModeloEntrenamientos, PlazosProveedoresModeloEntrenamientos, RepartoTiemposModeloEntrenamientos):
        el boletín las lee como están.
      - dbo.ModelosNotaSemanal: la nota REAL de cada modelo en cada semana cerrada (lo que predijo frente a lo que pasó). La rellena el
        job «modelos-nota-semanal» (lunes 6:50), que solo LEE las tablas de negocio (una consulta por modelo, NOLOCK) y es idempotente
        (una fila por Modelo, Semana y Metrica; solo calcula las que faltan).
      - En ParametrosUsuario (empresa '1', '(defecto)') 'Modelos.BoletinCorreo' = '' si no existe: con direcciones (separadas por ';'), el
        boletín de los lunes (job «modelos-boletin», 8:35) además sale por correo; vacío, solo a la campana de Nesto.

    Sin este script la API hace EXACTAMENTE lo de hoy: los entrenamientos y sus avisos siguen igual; el registro avisa UNA vez en ELMAH
    («Todavía no existe dbo.ModelosEntrenamientos») y sigue; la nota semanal no calcula nada; el boletín sale igual, pero con «sin
    entrenamientos apuntados» en los cuatro modelos nuevos y sin nota real.

    ORDEN: da igual antes o después de publicar la API. Lanzar como sa en NV. Idempotente: se puede relanzar.
*/
SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID(N'dbo.ModelosEntrenamientos', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ModelosEntrenamientos (
        Id int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_ModelosEntrenamientos PRIMARY KEY CLUSTERED,
        Fecha datetime NOT NULL,                       -- cuándo empezó el entrenamiento
        Modelo varchar(40) NOT NULL,                   -- clave estable: llamadas, llamadas-subgrupo, sugerencias-productos, aceptacion-sugerencias
        Origen nvarchar(100) NULL,                     -- «job semanal», «a mano (NUEVAVISION\Carlos)»...
        Resultado varchar(30) NOT NULL,                -- Promovido / NoPromovido / SinExamen / DatosInsuficientes / Error (sin CHECK)
        Motivo nvarchar(1000) NULL,                    -- en palabras, el mismo del aviso
        ModeloActivo bit NOT NULL CONSTRAINT DF_ModelosEntrenamientos_ModeloActivo DEFAULT (0),
        CorteActivo date NULL,                         -- primer día que el modelo activo no vio
        CorteExamen date NULL,                         -- primer día del examen (lo que no vio ninguno de los dos)
        EjemplosEntrenamiento int NULL,
        EjemplosExamen int NULL,
        PositivosExamen int NULL,
        MetricaPrincipal varchar(30) NULL,             -- AUC, P@3...
        ValorActivo float NULL,
        ValorCandidato float NULL,
        MetricaSecundaria varchar(30) NULL,            -- P@20, NDCG@3...
        ValorActivo2 float NULL,
        ValorCandidato2 float NULL,
        ValorReferencia float NULL,                    -- la regla o la base, si la hay (métrica principal)
        Version varchar(40) NULL,
        Segundos int NULL,
        Detalle nvarchar(max) NULL                     -- JSON con el resto
    );
    CREATE NONCLUSTERED INDEX IX_ModelosEntrenamientos_Modelo ON dbo.ModelosEntrenamientos (Modelo, Id DESC) INCLUDE (ModeloActivo, Fecha, Resultado);
    PRINT 'Creada dbo.ModelosEntrenamientos';
END
ELSE
    PRINT 'dbo.ModelosEntrenamientos ya existía (ya aplicado)';
GO
GRANT SELECT, INSERT, UPDATE ON dbo.ModelosEntrenamientos TO [NUEVAVISION\RDS2016$];
GO

IF OBJECT_ID(N'dbo.ModelosNotaSemanal', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ModelosNotaSemanal (
        Modelo varchar(40) NOT NULL,
        Semana date NOT NULL,                          -- el lunes de la semana
        Metrica varchar(30) NOT NULL,                  -- AUC, P@20, Acierto, ErrorMedioDias, PctTarde
        Valor float NULL,                              -- NULL = no se puede calcular (un AUC sin positivos, por ejemplo)
        Casos int NOT NULL,
        Positivos int NULL,
        FechaCalculo datetime NOT NULL CONSTRAINT DF_ModelosNotaSemanal_FechaCalculo DEFAULT (GETDATE()),
        CONSTRAINT PK_ModelosNotaSemanal PRIMARY KEY CLUSTERED (Modelo, Semana, Metrica)
    );
    PRINT 'Creada dbo.ModelosNotaSemanal';
END
ELSE
    PRINT 'dbo.ModelosNotaSemanal ya existía (ya aplicado)';
GO
GRANT SELECT, INSERT ON dbo.ModelosNotaSemanal TO [NUEVAVISION\RDS2016$];
GO

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Modelos.BoletinCorreo' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Modelos.BoletinCorreo', '(defecto)', '', 'ModelosIA', GETDATE());
GO

-- Comprobación (solo lectura)
SELECT OBJECT_ID(N'dbo.ModelosEntrenamientos', N'U') AS ModelosEntrenamientos, OBJECT_ID(N'dbo.ModelosNotaSemanal', N'U') AS ModelosNotaSemanal;
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Modelos.BoletinCorreo';
GO
