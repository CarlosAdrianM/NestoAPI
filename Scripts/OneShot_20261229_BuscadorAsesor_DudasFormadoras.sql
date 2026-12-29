/*
    Asesor del buscador: dudas técnicas para formadoras (29/12/26). Doc: docs/claude/buscador.md.
    Decisión de Carlos del 29/12/26: las formadoras que resuelven dudas son Pilar y Eva, y la decisión final es de Pilar.
    SIN LANZAR: lo lanza Carlos, después de Scripts/BuscadorAsesorDudas.sql (ya lanzado el 29/12/26).
    Sin estas filas el sistema de dudas está APAGADO (nadie ve la carta «Duda técnica»). Idempotente.
    Para apagarlo otra vez: dejar Buscador.Asesor.Dudas.Formadoras con el valor vacío.
*/
SET NOCOUNT ON;
USE NV;
GO
DECLARE @p TABLE (Clave varchar(50), Valor varchar(200));
INSERT @p VALUES ('Buscador.Asesor.Dudas.Formadoras', 'Pilar,Eva'), ('Buscador.Asesor.Dudas.Decide', 'Pilar');

UPDATE u SET Valor = p.Valor, Usuario2 = 'OneShot20261229', [Fecha Modificación] = GETDATE()
FROM ParametrosUsuario u INNER JOIN @p p ON p.Clave = u.Clave
WHERE u.Empresa = '1' AND u.Usuario = '(defecto)' AND RTRIM(ISNULL(u.Valor, '')) <> p.Valor;

INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
SELECT '1', p.Clave, '(defecto)', p.Valor, 'OneShot20261229', GETDATE()
FROM @p p
WHERE NOT EXISTS (SELECT 1 FROM ParametrosUsuario u WHERE u.Empresa = '1' AND u.Clave = p.Clave AND u.Usuario = '(defecto)');
GO
-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave LIKE 'Buscador.Asesor.Dudas%';
GO
