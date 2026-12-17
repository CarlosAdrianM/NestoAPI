/*
    Envíos que pierde la agencia (Carlos 17/12/26): «este asunto siempre es un descontrol».

    Cuando una agencia (casi siempre GLS) pierde un envío, hoy salen hasta doce documentos (abono, factura nueva, recibos…). LA REGLA:
      1. La factura del cliente NO se toca.
      2. Se le repone la mercancía SIN facturar: una NOTA DE ENTREGA con las líneas ya facturadas (YaFacturado), y el coste de lo
         perdido va al GASTO de la agencia (asiento Debe 624… de la agencia / Haber variación de existencias del grupo), en el diario
         propio _PerdAgen, con la agencia y el envío en el concepto.
      3. NO se reclama: las agencias no pagan nunca (o años después y por importes que no merecen la pena). El coste se queda en el gasto.
      4. El coste solo lo ven Dirección, Informática y Compras (la API lo quita a los demás); el número de asiento, cualquiera.

    dbo.EnviosAgenciaPerdidos: una fila por envío perdido (Envio = EnviosAgencia.Numero, clave). La API la lee y escribe por SQL
    (fuera del EDMX) y comprueba que existe: SIN EL SCRIPT, registrar y «ha aparecido» contestan 503 SIN_SCRIPT, las listas de perdidos
    salen vacías y nada de lo que ya existe cambia (Retrasados, Incidentados, Devueltos, propuesta de envío, KPI…). Se puede lanzar
    antes o después del deploy. Sus Lineas (JSON) son el control de productos perdidos por agencia (GET api/EnviosAgencias/Perdidos/Productos):
    la baja de stock de la nota sigue en el diario de productos _EntregFac (prdExtrProducto, los invariantes y la guardia de las notas a
    medias lo tratan aparte), con «Reposición envío N perdido por X» en el texto.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces (marca «ya existía» / «ya estaba»).
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
    Sin FK a EnviosAgencia a propósito (incidencia 1191: no bloquear el borrado de un envío por una tabla fuera del EDMX).
    GRANT: SELECT, INSERT y UPDATE a la cuenta con la que corre la API ([NUEVAVISION\RDS2016$], ver feedback_scripts_sql_grants_por_bd).
    Sin DELETE: lo anulado se queda como rastro (Estado «Anulada»).

    El diario contable _PerdAgen (9 caracteres, cabe en PreContabilidad.Diario char(10)) se da de alta en dbo.Diarios para las empresas 1
    y 3 (Sistema = 1, Caja = 0, Predefinido = 0, Estado = 0), de donde lo lee prdContabilizar. Sin esa fila, la API contesta 503 SIN_SCRIPT
    igual que sin la tabla, antes de escribir nada.

    Parámetros en ParametrosUsuario (empresa '1', usuario «(defecto)»), los mismos que la API usa por defecto si faltan:
      Agencias.CuentaPerdidas.{agencia}       la cuenta de gasto de lo que pierde cada agencia (sin fila: 62400000)
    Nadie los pisa si ya están (IF NOT EXISTS): para cambiar uno, UPDATE a mano.
*/

SET NOCOUNT ON;
USE NV;
GO

-- 1. La tabla
IF OBJECT_ID('dbo.EnviosAgenciaPerdidos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.EnviosAgenciaPerdidos (
        Envio int NOT NULL,                                  -- EnviosAgencia.Numero del envío perdido
        Empresa char(3) NOT NULL,                            -- la del pedido (la de la nota de reposición y los asientos)
        Pedido int NOT NULL,                                 -- el pedido del envío perdido
        Cliente varchar(10) NOT NULL,
        Contacto varchar(3) NOT NULL,
        Agencia int NOT NULL,                                -- la que lo perdió
        Solucion varchar(10) NOT NULL,                       -- Reponer (Abonar hoy bloqueado: ABONAR_PENDIENTE)
        Estado varchar(12) NOT NULL,                         -- Registrado | Anulada (apareció antes de reponer)
        FechaEnvio datetime NULL,                            -- la fecha del ENVÍO perdido (la que cuenta para el KPI por agencia)
        Coste decimal(18, 2) NOT NULL CONSTRAINT DF_EnviosAgenciaPerdidos_Coste DEFAULT (0),   -- coste de lo perdido (a precio de coste)
        CuentaCoste varchar(10) NULL,                        -- la cuenta de gasto usada (para deshacer con la misma)
        NotaReposicion int NULL,                             -- el pedido NOTA DE ENTREGA con la reposición
        AsientoCoste int NULL,                               -- asiento del coste (Debe gasto agencia / Haber variación de existencias)
        AsientoDeshecho int NULL,                            -- contraasiento del coste («ha aparecido» antes de reponer)
        Rectificativa varchar(10) NULL,                      -- con Solucion = Abonar (hoy bloqueado)
        EfectosRetenidos nvarchar(max) NULL,                 -- JSON: recibos pasados a RTN con su estado anterior
        EfectosLiberados datetime NULL,                      -- cuándo se devolvieron a su estado anterior
        Lineas nvarchar(max) NULL,                           -- JSON: las líneas perdidas (orden, producto, cantidad, coste, grupo)
        Aparecido varchar(16) NULL,                          -- NULL | Entregado | HaVuelto | AntesDeReponer
        Motivo nvarchar(255) NULL,                           -- el último motivo escrito
        UsuarioRegistro varchar(50) NOT NULL,
        FechaRegistro datetime NOT NULL CONSTRAINT DF_EnviosAgenciaPerdidos_FechaRegistro DEFAULT (GETDATE()),
        UsuarioAparecido varchar(50) NULL,
        FechaAparecido datetime NULL,
        CONSTRAINT PK_EnviosAgenciaPerdidos PRIMARY KEY CLUSTERED (Envio),
        CONSTRAINT CK_EnviosAgenciaPerdidos_Solucion CHECK (Solucion IN ('Reponer', 'Abonar')),
        CONSTRAINT CK_EnviosAgenciaPerdidos_Estado CHECK (Estado IN ('Registrado', 'Anulada')),
        CONSTRAINT CK_EnviosAgenciaPerdidos_Aparecido CHECK (Aparecido IS NULL OR Aparecido IN ('Entregado', 'HaVuelto', 'AntesDeReponer'))
    );
    CREATE NONCLUSTERED INDEX IX_EnviosAgenciaPerdidos_NotaReposicion ON dbo.EnviosAgenciaPerdidos (NotaReposicion);
    CREATE NONCLUSTERED INDEX IX_EnviosAgenciaPerdidos_FechaEnvio ON dbo.EnviosAgenciaPerdidos (FechaEnvio, Agencia);
    PRINT 'EnviosAgenciaPerdidos: creada.';
END
ELSE
    PRINT 'EnviosAgenciaPerdidos: ya existía.';
GO

GRANT SELECT, INSERT, UPDATE ON dbo.EnviosAgenciaPerdidos TO [NUEVAVISION\RDS2016$];
GO

-- 2. Cuenta de gasto de cada agencia (lo que la API usa por defecto si falta la fila)
DECLARE @cuentas TABLE (Agencia int, Cuenta varchar(10));
INSERT INTO @cuentas VALUES (1, '62400016'), (5, '62400016'), (4, '62400015'), (6, '62400015'), (8, '62400005'), (10, '62400006'), (12, '62400019'), (13, '62400020');
INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
SELECT '1', 'Agencias.CuentaPerdidas.' + CAST(c.Agencia AS varchar(5)), '(defecto)', c.Cuenta, 'EnviosPerdidos', GETDATE()
FROM @cuentas c
WHERE NOT EXISTS (SELECT 1 FROM ParametrosUsuario p WHERE p.Empresa = '1' AND p.Usuario = '(defecto)'
                  AND p.Clave = 'Agencias.CuentaPerdidas.' + CAST(c.Agencia AS varchar(5)));
PRINT 'Cuentas de gasto: ' + CAST(@@ROWCOUNT AS varchar(5)) + ' filas nuevas (las que ya estaban no se tocan).';
GO

-- El diario contable propio de los asientos del coste (_PerdAgen), en las empresas 1 y 3. prdContabilizar lee de dbo.Diarios
-- @SóloLiquidado (Caja), @Predefinido, @Estado y @Sistema: con Sistema = 1 respeta el usuario de PreContabilidad. Idempotente.
-- Sin él la API no registra nada: 503 SIN_SCRIPT, igual que sin la tabla.
INSERT INTO dbo.Diarios (Empresa, [Número], [Descripción], Sistema, Caja, Predefinido, Estado, Usuario, [Fecha Modificación])
SELECT e.Empresa, '_PerdAgen', N'Envíos perdidos por la agencia', 1, 0, 0, 0, LEFT(SYSTEM_USER, COLUMNPROPERTY(OBJECT_ID('dbo.Diarios'), 'Usuario', 'CharMaxLen')), GETDATE()
FROM (VALUES ('1'), ('3')) e (Empresa)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Diarios d WHERE d.Empresa = e.Empresa AND d.[Número] = '_PerdAgen');
PRINT 'Diario _PerdAgen: ' + CAST(@@ROWCOUNT AS varchar(5)) + ' filas nuevas (las que ya estaban no se tocan).';
GO

-- 17/12/26: el diario de PRODUCTOS _PerdAgen, para la entrada de stock cuando la caja perdida vuelve al almacén («Ha aparecido» › «Ha vuelto»).
-- Sistema = 1 (lo escribe la API y lo contabiliza en el acto con prdExtrProducto), sin recalcular el precio medio. Idempotente.
-- Sin él, «Ha vuelto» contesta 503 SIN_SCRIPT (y PuedeHaVuelto = false); lo demás funciona igual.
INSERT INTO DiariosProducto (Empresa, [Número], [Descripción], Sistema, RecalculaPrecioMedio, Usuario, [Fecha Modificación])
SELECT e.Empresa, '_PerdAgen', 'Envío perdido que vuelve (API)', 1, 0, 'Perdidos', GETDATE()
FROM (VALUES ('1'), ('3')) e (Empresa)
WHERE NOT EXISTS (SELECT 1 FROM DiariosProducto d WHERE d.Empresa = e.Empresa AND d.[Número] = '_PerdAgen');
PRINT 'Diario de productos _PerdAgen: ' + CAST(@@ROWCOUNT AS varchar(5)) + ' filas nuevas (las que ya estaban no se tocan).';
GO

-- Comprobación
SELECT COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, IS_NULLABLE
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_NAME = 'EnviosAgenciaPerdidos'
ORDER BY ORDINAL_POSITION;
SELECT Clave, Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave LIKE 'Agencias.CuentaPerdidas.%'
ORDER BY Clave;
SELECT Empresa, [Número], [Descripción], Sistema, Caja, Predefinido, Estado FROM dbo.Diarios WHERE [Número] = '_PerdAgen';
SELECT Empresa, [Número], [Descripción], Sistema, RecalculaPrecioMedio FROM DiariosProducto WHERE [Número] = '_PerdAgen';
GO

/*
    Consultas útiles:

    -- Perdidos por agencia este año (número y coste), por la fecha del envío:
    SELECT p.Agencia, COUNT(*) AS Perdidos, SUM(p.Coste) AS Coste
    FROM dbo.EnviosAgenciaPerdidos p
    WHERE p.Estado <> 'Anulada' AND p.FechaEnvio >= DATEFROMPARTS(YEAR(GETDATE()), 1, 1)
    GROUP BY p.Agencia ORDER BY Coste DESC;

    -- Los asientos del diario propio:
    SELECT Empresa, Asiento, Fecha, [Nº Cuenta], Concepto, Debe, Haber FROM dbo.Contabilidad WHERE Diario = '_PerdAgen' ORDER BY Fecha DESC;

    -- El rastro:
    SELECT NumeroEnvio, Campo, ValorAnterior, Observaciones, Usuario, FechaModificacion
    FROM dbo.EnviosHistoria WHERE Campo = 'Perdido' ORDER BY FechaModificacion DESC;
    SELECT Tabla, Anterior, Nuevo, Usuario, Fecha FROM dbo.Modificaciones WHERE Tabla LIKE 'EnvioPerdido%' ORDER BY Fecha DESC;
*/
