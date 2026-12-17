-- Club Oro y Platino (NestoAPI#918): quién da el visto bueno. OK de Carlos el 17/12/26. Como sa en NV. Idempotente.
--   Clientas de vendedores de calle → Alberto Sancho (usuario Sancho). Clientas de vendedor telefónico → Manuel.
-- No enciende el club (Club.Activo no se toca) ni avisa a nadie. Dirección puede aprobar siempre, esté o no en las listas.
-- Para quitar a alguien: el mismo UPDATE con Valor = ''. Varios usuarios, separados por comas.
USE NV;
GO
SET NOCOUNT ON;
DECLARE @Aprobadores TABLE (Clave varchar(50), Valor varchar(50));
INSERT INTO @Aprobadores VALUES ('Club.AprobadoresCalle', 'Sancho'), ('Club.AprobadoresTelefono', 'Manuel');

UPDATE p SET Valor = a.Valor, [Fecha Modificación] = GETDATE()
FROM dbo.ParametrosUsuario p JOIN @Aprobadores a ON a.Clave = p.Clave
WHERE p.Empresa = '1' AND p.Usuario = '(defecto)' AND RTRIM(p.Valor) <> a.Valor;

INSERT INTO dbo.ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
SELECT '1', a.Clave, '(defecto)', a.Valor, 'Issue918', GETDATE()
FROM @Aprobadores a
WHERE NOT EXISTS (SELECT 1 FROM dbo.ParametrosUsuario p WHERE p.Empresa = '1' AND p.Usuario = '(defecto)' AND p.Clave = a.Clave);

SELECT RTRIM(Clave) Clave, RTRIM(Valor) Valor, [Fecha Modificación] FROM dbo.ParametrosUsuario
WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave LIKE 'Club.%';
GO