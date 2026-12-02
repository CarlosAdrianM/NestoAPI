/*
    NestoAPI#896, corte gestiones (02/12/26): apuntar lo que Administración hace DE VERDAD con cada recibo antes de girar y el GRUPO DE
    CONTROL. Sin esto, al reentrenar, el modelo aprendería que «se equivocó» con los recibos que se llamaron y se pagaron (predicción
    performativa). El reentrenamiento y las métricas no cambian todavía.

    Qué crea (todo fuera del EDMX):
      - dbo.RemesasGestionesImpago: una fila por efecto y gestión de POST api/Remesas/ModeloImpagados/Gestiones (una llamada vale para
        todos los recibos del cliente: mismas Fecha y Usuario). Canal (Llamada / WhatsApp / Correo), Resultado (NoContesta,
        LeidoSinRespuesta, HabraSaldo, PagaOtroMedio, PideAplazar, Disconforme, Otro), Nota, y lo que enseñaba la pantalla: probabilidad,
        acción recomendada, si estaba en el grupo de control y la versión del modelo. Varias gestiones del mismo efecto = su historial.
        GET api/Remesas/ModeloImpagados/Candidatos enseña la última de cada recibo.
      - En dbo.RemesasPrediccionesImpago (la sombra), si no existen: GrupoControl bit NULL y AccionRecomendada varchar(20) NULL. La sombra
        las rellena al crear la remesa (la acción FINAL y si el cliente estaba en control); las filas anteriores se quedan a NULL.
      - En ParametrosUsuario (empresa '1', '(defecto)') 'Remesas.ImpagosControlPorcentaje' = '50' si no existe: el porcentaje de clientes
        del grupo de control (entero de 0 a 50; 0 = sin control). Nace a 50 (Carlos, 02/12/26: «empezar con un porcentaje alto, sacar
        conclusiones pronto e ir reduciéndolo»): al 50 % hasta tener unos 40 recibos de llamar resueltos en cada grupo (abril-mayo de
        2027); entonces al 20 % y después fijo al 10 %. Se baja con un UPDATE de esta fila, sin publicar.

    ORDEN: después de Scripts/Issue896_RemesasModeloImpagos.sql (necesita dbo.RemesasPrediccionesImpago para las columnas). Puede ir antes
    o después de publicar la API: sin este script la API hace lo de hoy (Candidatos sin gestiones, la sombra sin acción ni control y el
    POST de gestiones da 503).

    Lanzar como sa en NV. Idempotente.
*/
SET NOCOUNT ON;
USE NV;
GO
IF OBJECT_ID(N'dbo.RemesasGestionesImpago', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RemesasGestionesImpago (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_RemesasGestionesImpago PRIMARY KEY CLUSTERED,
        Empresa char(3) NOT NULL,                      -- mismos tipos que dbo.RemesasPrediccionesImpago
        NumOrden int NOT NULL,                         -- [Nº Orden] del efecto (cartera) en ExtractoCliente
        Cliente char(10) NOT NULL,
        Contacto char(3) NULL,
        Documento char(10) NOT NULL,
        Efecto char(3) NULL,
        Importe decimal(18,2) NOT NULL,                -- el importe pendiente que enseñaba la pantalla
        Fecha datetime NOT NULL,                       -- hora de Madrid
        Usuario nvarchar(50) NOT NULL,                 -- sin dominio
        Canal varchar(20) NOT NULL,                    -- Llamada / WhatsApp / Correo
        Resultado varchar(30) NOT NULL,                -- NoContesta, LeidoSinRespuesta, HabraSaldo, PagaOtroMedio, PideAplazar, Disconforme, Otro
        Nota nvarchar(500) NULL,                       -- obligatoria con «Otro»
        Probabilidad float NULL,                       -- la que enseñaba la pantalla, de 0 a 1
        AccionRecomendada varchar(20) NULL,            -- la que enseñaba la pantalla (la final): Llamar / WhatsApp / Correo
        GrupoControl bit NOT NULL CONSTRAINT DF_RemesasGestionesImpago_GrupoControl DEFAULT (0),
        VersionModelo varchar(40) NULL
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RemesasGestionesImpago_Efecto' AND object_id = OBJECT_ID(N'dbo.RemesasGestionesImpago'))
    CREATE NONCLUSTERED INDEX IX_RemesasGestionesImpago_Efecto ON dbo.RemesasGestionesImpago (Empresa, NumOrden);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RemesasGestionesImpago_Cliente' AND object_id = OBJECT_ID(N'dbo.RemesasGestionesImpago'))
    CREATE NONCLUSTERED INDEX IX_RemesasGestionesImpago_Cliente ON dbo.RemesasGestionesImpago (Empresa, Cliente, Fecha);
GO
GRANT SELECT, INSERT ON dbo.RemesasGestionesImpago TO [NUEVAVISION\RDS2016$];
GO
-- La sombra: acción recomendada y grupo de control (las filas anteriores se quedan a NULL).
IF OBJECT_ID(N'dbo.RemesasPrediccionesImpago', N'U') IS NOT NULL AND COL_LENGTH('dbo.RemesasPrediccionesImpago', 'GrupoControl') IS NULL
    ALTER TABLE dbo.RemesasPrediccionesImpago ADD GrupoControl bit NULL;
GO
IF OBJECT_ID(N'dbo.RemesasPrediccionesImpago', N'U') IS NOT NULL AND COL_LENGTH('dbo.RemesasPrediccionesImpago', 'AccionRecomendada') IS NULL
    ALTER TABLE dbo.RemesasPrediccionesImpago ADD AccionRecomendada varchar(20) NULL;
GO
-- Porcentaje del grupo de control, al 50 % (Carlos, 02/12/26). Si la fila ya existe no se toca.
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Remesas.ImpagosControlPorcentaje' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Remesas.ImpagosControlPorcentaje', '(defecto)', '50', 'Impagos896g', GETDATE());
GO
-- Comprobación
SELECT CASE WHEN OBJECT_ID(N'dbo.RemesasGestionesImpago', N'U') IS NOT NULL
             AND COL_LENGTH('dbo.RemesasPrediccionesImpago', 'GrupoControl') IS NOT NULL
             AND COL_LENGTH('dbo.RemesasPrediccionesImpago', 'AccionRecomendada') IS NOT NULL
            THEN N'OK: NestoAPI#896 corte gestiones (RemesasGestionesImpago y columnas de control en RemesasPrediccionesImpago)'
            ELSE N'FALTA algo (¿se lanzó antes Issue896_RemesasModeloImpagos.sql?)' END AS Resultado;
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(Valor) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Remesas.ImpagosControlPorcentaje';
GO
