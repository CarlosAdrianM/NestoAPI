-- Sugerencia 1787 (Santiago, 23/12/26; Carlos lo aprueba el 28/12/26): Santiago puede crear reposiciones a mano
-- (las puntuales de Algete a una tienda, desde Ariadna y Nesto) cuando no está Alfredo.
-- El permiso es la lista «UsuariosRellenarReposicionManual» de la fila «(defecto)» (PermisoRellenarReposicionManual).
-- OJO: la misma lista deja rellenar a mano la reposición automática y cambiar el calendario de reposiciones.
-- Se puede lanzar más de una vez: si Santiago ya está, no cambia nada.
SET NOCOUNT ON;

UPDATE dbo.ParametrosUsuario
SET Valor = RTRIM(Valor) + ', Santiago', [Fecha Modificación] = GETDATE()
WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'UsuariosRellenarReposicionManual'
  AND ', ' + REPLACE(RTRIM(Valor), ' ', '') + ',' NOT LIKE '%,Santiago,%'
  AND ',' + REPLACE(RTRIM(Valor), ' ', '') + ',' NOT LIKE '%,Santiago,%';

SELECT Clave, Usuario, Valor, [Fecha Modificación]
FROM dbo.ParametrosUsuario
WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'UsuariosRellenarReposicionManual';
