-- Carlos 30/12/26: el globo de Nesto «Tiene N avisos sin leer de esta semana» apunta aquí cuándo lo vio o cerró cada usuario
-- («2026-12-30|1234|1»: día, última notificación y veces ese día), para no repetirlo al reabrir Nesto el mismo día.
-- Fila «(defecto)» vacía = no lo ha visto. Sin ella el globo sale igual, pero en cada arranque (la API no puede crear la de cada usuario).
-- No es un permiso ni una preferencia: lo escribe Nesto.
-- Sin GRANT: ParametrosUsuario ya lo lee y escribe NestoAPI. Idempotente: se puede repetir sin miedo.
-- Lanzar en la BD NV (NestoConnection), antes de publicar la versión de Nesto que lo lleva. SIN LANZAR a 30/12/26.

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'GloboAvisosSinLeerVisto')
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'GloboAvisosSinLeerVisto', '(defecto)', '', 'GloboAvisos', GETDATE());
END
GO

-- Después
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'GloboAvisosSinLeerVisto';
