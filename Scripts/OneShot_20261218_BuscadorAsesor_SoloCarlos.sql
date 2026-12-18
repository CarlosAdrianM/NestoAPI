-- OneShot 18/12/26: el asesor del buscador SOLO para Carlos (modo «Usuarios»), para ir abriéndolo poco a poco, y Yolanda como
-- directora técnica del juego. Da de alta las tres filas «(defecto)»; a partir de aquí se cambian por la API (PUT api/ParametrosUsuario).
-- Lanzar como sa. Se puede repetir: lo que ya existe se actualiza.
USE NV;
SET NOCOUNT ON;
DECLARE @p TABLE (Clave varchar(50), Valor varchar(162));
INSERT @p VALUES ('Buscador.Asesor.Usuarios', 'Carlos'),
                 ('Buscador.Asesor.Juego.DirectoraTecnica', 'Yolanda'),
                 ('Buscador.Asesor', 'Usuarios');
BEGIN TRAN;
UPDATE u SET Valor = p.Valor, Usuario2 = 'BuscadorAsesor', [Fecha Modificación] = GETDATE()
FROM dbo.ParametrosUsuario u JOIN @p p ON u.Clave = p.Clave WHERE u.Empresa = '1' AND u.Usuario = '(defecto)';
INSERT dbo.ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
SELECT '1', p.Clave, '(defecto)', p.Valor, 'BuscadorAsesor', GETDATE() FROM @p p
WHERE NOT EXISTS (SELECT 1 FROM dbo.ParametrosUsuario u WHERE u.Empresa = '1' AND u.Usuario = '(defecto)' AND u.Clave = p.Clave);
COMMIT;
SELECT RTRIM(Clave) Clave, RTRIM(Valor) Valor, [Fecha Modificación] FROM dbo.ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave LIKE 'Buscador.Asesor%';
