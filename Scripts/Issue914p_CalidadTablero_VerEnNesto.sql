/*
    NestoAPI#914, tablero de KPI en Nesto (Carlos 30/11/26): «El tablero de dirección lo ponemos solo para mí, si puede ser. Y cuando
    los datos estén más finos, ya pondremos a dirección y a cada usuario los suyos.»

    La pantalla «Calidad: tablero de KPI» de Nesto solo se ofrece a quien tenga el parámetro de usuario «Calidad.VerTableroKpi» = «1».
    Este script crea la fila «(defecto)» a «0» (nadie la ve) y la del usuario Carlos a «1». Para dársela más adelante a otra persona:
    una fila con su usuario y «1» (o PUT api/ParametrosUsuario, que ya la crea a partir de la «(defecto)»).

    Los endpoints de la API no cambian (api/Calidad/Tablero sigue siendo de Dirección e Informática): esto solo decide quién ve la entrada
    en Nesto. Idempotente: no pisa filas que ya existan. Se puede lanzar con la cuenta de siempre (no crea objetos).
    Vuelta atrás: poner a «0» la fila del usuario.
*/

SET NOCOUNT ON;
GO

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Calidad.VerTableroKpi' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Calidad.VerTableroKpi', '(defecto)', '0', 'Issue914p', GETDATE());

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Calidad.VerTableroKpi' AND Usuario = 'Carlos')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Calidad.VerTableroKpi', 'Carlos', '1', 'Issue914p', GETDATE());
GO

-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Calidad.VerTableroKpi';
GO
