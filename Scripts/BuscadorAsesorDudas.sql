/*
    Buscador asesor: dudas técnicas para formadoras (29/12/26; docs/claude/buscador.md, «Dudas técnicas para formadoras»). Fuera del EDMX: la
    API lo lee y escribe por ADO.NET. Necesita antes Scripts/BuscadorAsesor.sql y Scripts/BuscadorAsesorJuego.sql.

      dbo.BuscadorAsesorDudas              dos criterios que se contradicen (o uno solo del que se duda), la pregunta para las formadoras, de
                                           dónde salía cada versión al crearla, y lo que se ha decidido. Estado Pendiente → Decidida, o
                                           EnDesacuerdo si dos formadoras contestan distinto y falta la decisión final. DesactivadoA/B = lo
                                           desactivó ESTA duda (solo eso se deshace si la decisión final es otra). CriterioNuevo = D{Id}, el
                                           criterio que nace de «No es una contradicción».
      dbo.BuscadorAsesorDudasRespuestas    una respuesta por formadora y duda (ValeA, ValeB, NingunaDeLasDos, NoEsContradiccion) con su
                                           explicación.

    Los puntos van al libro que ya hay (dbo.BuscadorAsesorPuntos), con claves D{duda}|Duda y D{duda}|DudaCorreccion|{criterio}.

    Lanzar este script no enciende nada: sin formadoras (parámetro de abajo) nadie ve dudas. Sin el script, las dudas contestan 503
    BUSCADOR_ASESOR_DUDAS_SIN_TABLAS y el resto del asesor sigue igual.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente; se para con un error si faltan los scripts anteriores o si
    dbo.BuscadorAsesorDudas existe SIN la columna DesactivadoA (la marca de este script).
    GRANT al usuario de la API sin DELETE: no se borra nada.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.BuscadorAsesorCriterios', 'U') IS NULL OR OBJECT_ID('dbo.BuscadorAsesorPuntos', 'U') IS NULL
BEGIN
    RAISERROR('Faltan las tablas del asesor o del juego: lance antes Scripts/BuscadorAsesor.sql y Scripts/BuscadorAsesorJuego.sql. No se ha hecho nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.BuscadorAsesorDudas', 'U') IS NOT NULL AND COL_LENGTH('dbo.BuscadorAsesorDudas', 'DesactivadoA') IS NULL
BEGIN
    RAISERROR('dbo.BuscadorAsesorDudas existe y no es la de este script (le falta la columna DesactivadoA). No se ha hecho nada.', 16, 1);
    SET NOEXEC ON;
END
GO

IF OBJECT_ID('dbo.BuscadorAsesorDudas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorDudas (
        Id int IDENTITY(1, 1) NOT NULL,
        CriterioA varchar(100) NOT NULL,
        CriterioB varchar(100) NULL,                -- NULL: la duda es sobre un solo criterio
        Pregunta nvarchar(1000) NOT NULL,
        OrigenA varchar(20) NULL,                   -- de dónde salía cada versión al crear la duda
        FuenteA nvarchar(200) NULL,
        AutorA nvarchar(200) NULL,
        OrigenB varchar(20) NULL,
        FuenteB nvarchar(200) NULL,
        AutorB nvarchar(200) NULL,
        Estado varchar(12) NOT NULL CONSTRAINT DF_BuscadorAsesorDudas_Estado DEFAULT ('Pendiente'),
        Decision varchar(20) NULL,                  -- lo que está aplicado
        Explicacion nvarchar(2000) NULL,
        DecididaPor varchar(50) NULL,               -- sin dominio
        EsFinal bit NOT NULL CONSTRAINT DF_BuscadorAsesorDudas_EsFinal DEFAULT (0),   -- la dio quien tiene la última palabra
        Decidida datetime NULL,
        DesactivadoA bit NOT NULL CONSTRAINT DF_BuscadorAsesorDudas_DesactivadoA DEFAULT (0),
        DesactivadoB bit NOT NULL CONSTRAINT DF_BuscadorAsesorDudas_DesactivadoB DEFAULT (0),
        CriterioNuevo varchar(100) NULL,
        UsuarioAlta varchar(50) NOT NULL,
        FechaAlta datetime NOT NULL CONSTRAINT DF_BuscadorAsesorDudas_FechaAlta DEFAULT (GETDATE()),
        FechaModificacion datetime NOT NULL CONSTRAINT DF_BuscadorAsesorDudas_FechaModificacion DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorDudas PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT CK_BuscadorAsesorDudas_Estado CHECK (Estado IN ('Pendiente', 'Decidida', 'EnDesacuerdo')),
        CONSTRAINT CK_BuscadorAsesorDudas_Decision CHECK (Decision IS NULL OR Decision IN ('ValeA', 'ValeB', 'NingunaDeLasDos', 'NoEsContradiccion'))
    );
    PRINT 'BuscadorAsesorDudas: creada.';
END
ELSE
    PRINT 'BuscadorAsesorDudas: ya existía (no se toca).';
GO

IF OBJECT_ID('dbo.BuscadorAsesorDudasRespuestas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.BuscadorAsesorDudasRespuestas (
        Id int IDENTITY(1, 1) NOT NULL,
        Duda int NOT NULL,
        Usuario varchar(50) NOT NULL,               -- sin dominio
        Respuesta varchar(20) NOT NULL,
        Explicacion nvarchar(2000) NULL,
        Fecha datetime NOT NULL CONSTRAINT DF_BuscadorAsesorDudasRespuestas_Fecha DEFAULT (GETDATE()),
        FechaModificacion datetime NOT NULL CONSTRAINT DF_BuscadorAsesorDudasRespuestas_FechaModificacion DEFAULT (GETDATE()),
        CONSTRAINT PK_BuscadorAsesorDudasRespuestas PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT UQ_BuscadorAsesorDudasRespuestas_DudaUsuario UNIQUE (Duda, Usuario),
        CONSTRAINT FK_BuscadorAsesorDudasRespuestas_Duda FOREIGN KEY (Duda) REFERENCES dbo.BuscadorAsesorDudas (Id),
        CONSTRAINT CK_BuscadorAsesorDudasRespuestas_Respuesta CHECK (Respuesta IN ('ValeA', 'ValeB', 'NingunaDeLasDos', 'NoEsContradiccion')),
        CONSTRAINT CK_BuscadorAsesorDudasRespuestas_Explicacion CHECK (Respuesta IN ('ValeA', 'ValeB') OR LEN(Explicacion) > 0)
    );
    PRINT 'BuscadorAsesorDudasRespuestas: creada.';
END
ELSE
    PRINT 'BuscadorAsesorDudasRespuestas: ya existía (no se toca).';
GO

GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorDudas TO [NUEVAVISION\RDS2016$];
GRANT SELECT, INSERT, UPDATE ON dbo.BuscadorAsesorDudasRespuestas TO [NUEVAVISION\RDS2016$];
GO

SET NOEXEC OFF;
GO

-- Comprobación: las dos tablas y la marca (columna DesactivadoA)
SELECT t.name AS Tabla, t.create_date AS Creada FROM sys.tables t WHERE t.name IN ('BuscadorAsesorDudas', 'BuscadorAsesorDudasRespuestas') ORDER BY t.name;
SELECT CASE WHEN COL_LENGTH('dbo.BuscadorAsesorDudas', 'DesactivadoA') IS NULL THEN 'NO' ELSE 'SÍ' END AS ConDesactivado;
GO

/*
    PARÁMETROS (aparte, cuando se quiera ENCENDER; idempotente). Sin la primera fila, la función está apagada para todos. Las formadoras tienen
    que poder usar el asesor: si Buscador.Asesor = 'Usuarios', también en la lista Buscador.Asesor.Usuarios.

      Buscador.Asesor.Dudas.Formadoras        quién contesta, sin dominio y separadas por comas (vacío o sin fila = apagado)
      Buscador.Asesor.Dudas.Decide            quién da la decisión final si dos formadoras no coinciden
      Buscador.Asesor.Dudas.PuntosResolver    20 si no hay fila
      Buscador.Asesor.Dudas.PuntosCorreccion  2 si no hay fila (en positivo: es lo que se RESTA al autor del criterio que pierde)
    La directora técnica (Buscador.Asesor.Juego.DirectoraTecnica) también contesta y también decide.

DECLARE @p TABLE (Clave varchar(50), Valor varchar(50));
INSERT @p VALUES ('Buscador.Asesor.Dudas.Formadoras', 'Pilar,Eva'), ('Buscador.Asesor.Dudas.Decide', 'Pilar');

UPDATE u SET Valor = p.Valor, [Fecha Modificación] = GETDATE()
FROM dbo.ParametrosUsuario u JOIN @p p ON p.Clave = u.Clave
WHERE u.Empresa = '1' AND u.Usuario = '(defecto)' AND RTRIM(u.Valor) <> p.Valor;

INSERT INTO dbo.ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
SELECT '1', p.Clave, '(defecto)', p.Valor, 'DudasAsesor', GETDATE() FROM @p p
WHERE NOT EXISTS (SELECT 1 FROM dbo.ParametrosUsuario u WHERE u.Empresa = '1' AND u.Usuario = '(defecto)' AND u.Clave = p.Clave);
*/
