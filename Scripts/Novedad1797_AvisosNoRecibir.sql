-- Novedad 1797 (Carlos 28/12/26): un empleado puede dejar de recibir algunos avisos que van a todo su grupo, con el parámetro de usuario
-- Avisos.NoRecibir (tipos separados por coma o punto y coma: SinEtiquetaReposicion, RecepcionReposicion, RecordatorioDiferenciasReposicion).
-- Fila «(defecto)» vacía = todos reciben todo. Sin ella no cambia nada, pero PUT api/ParametrosUsuario no puede crear la de cada usuario.
-- Sin GRANT: ParametrosUsuario ya lo lee y escribe NestoAPI. Idempotente: se puede repetir sin miedo.
-- Lanzar en la BD NV (NestoConnection). SIN LANZAR a 28/12/26.

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Avisos.NoRecibir')
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Avisos.NoRecibir', '(defecto)', '', 'Novedad1797', GETDATE());
END
GO

-- Después
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Avisos.NoRecibir';
