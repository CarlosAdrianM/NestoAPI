/*
    NestoAPI#877 (sugerencia 1618, Carlos 09/12/26): ofertas N+M de Nesto en el carrito de la tienda online.

    Columna nueva OfertasPermitidas.Audiencia (tinyint, por defecto 0): a quién se publica la oferta en la tienda.
        0 = no se publica en la web (lo de siempre)
        1 = solo profesionales
        2 = todos
    La decide Manuel (Compras) desde la pantalla de Ofertas (api/OfertasPermitidasProducto y api/OfertasPermitidasFamilia).

    Lanzar como sa en la BD de Nesto (NestoConnection). Idempotente: se puede lanzar dos veces.
    - La columna va en su propio lote y con EXEC (un lote se compila entero antes de ejecutarse).
    - La restricción CHECK, en otro lote, solo si no existe (marca: su nombre CK_OfertasPermitidas_Audiencia).
    - Sin GRANT: la API ya escribe en OfertasPermitidas (INSERT/UPDATE/DELETE desde la pantalla de Ofertas y el UPDATE de
      AcumulaPrecioEspecial de Novedades 1263); una columna nueva no es un verbo nuevo.
    - La API sin esta columna funciona como siempre: todas las ofertas cuentan con audiencia 0 y no se publica ninguna.

    La publicación en la tienda va además con su interruptor, APAGADO hasta que la tienda esté lista:
    ParametrosUsuario empresa 1, usuario «(defecto)», clave Tienda.PublicarOfertas; SOLO «1» enciende, sin fila = apagado.
    Este script crea la fila con '0' (apagado, sección 4) si no existe; si existe no la toca. Encenderla es la sección 5, comentada.
*/

SET NOCOUNT ON;
GO

-- 1. La columna
IF COL_LENGTH('dbo.OfertasPermitidas', 'Audiencia') IS NULL
    EXEC(N'ALTER TABLE dbo.OfertasPermitidas ADD Audiencia tinyint NOT NULL
        CONSTRAINT DF_OfertasPermitidas_Audiencia DEFAULT (0);');
GO

-- 2. Solo 0, 1 o 2
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_OfertasPermitidas_Audiencia'
               AND parent_object_id = OBJECT_ID('dbo.OfertasPermitidas'))
    EXEC(N'ALTER TABLE dbo.OfertasPermitidas WITH CHECK ADD CONSTRAINT CK_OfertasPermitidas_Audiencia CHECK (Audiencia IN (0, 1, 2));');
GO

-- 3. Comprobación: la columna, su restricción y cuántas ofertas tienen audiencia
SELECT c.name AS Columna, t.name AS Tipo, c.is_nullable AS AdmiteNulos,
       (SELECT COUNT(*) FROM sys.check_constraints WHERE name = 'CK_OfertasPermitidas_Audiencia') AS RestriccionCheck
FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID('dbo.OfertasPermitidas') AND c.name = 'Audiencia';

EXEC(N'SELECT Audiencia, COUNT(*) AS Ofertas FROM dbo.OfertasPermitidas WHERE Cliente IS NULL GROUP BY Audiencia ORDER BY Audiencia;');
GO

-- 4. El interruptor, APAGADO ('0'). Sin fila también estaría apagado: la fila es para que se vea y baste un UPDATE.
IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Tienda.PublicarOfertas' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Tienda.PublicarOfertas', '(defecto)', '0', 'Issue877', GETDATE());
GO

SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(Valor) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Tienda.PublicarOfertas';
GO

/*
    5. (NO lanzar hasta que la tienda esté lista, y Odoo ignore la tabla «Ofertas») Encender la publicación:

        UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = SUSER_SNAME(), [Fecha Modificación] = GETDATE()
        WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Tienda.PublicarOfertas';

    La carga inicial de audiencias (Manuel, 09/12/26: las ofertas vigentes que terminan el 31/12/2026) NO va aquí: se hace por la API,
    con ensayo primero, para ver cuántas y cuáles:
        POST api/OfertasTienda/Audiencia/Bloque?ensayo=true   {"FechaHasta": "2026-12-31", "Audiencia": 1}
        POST api/OfertasTienda/Audiencia/Bloque?ensayo=false  {"FechaHasta": "2026-12-31", "Audiencia": 1}
    y después, con el interruptor encendido, el reenvío completo:
        POST api/OfertasTienda/Reenviar?ensayo=true  /  ?ensayo=false
*/
