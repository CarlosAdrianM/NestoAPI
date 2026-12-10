-- Incidencia 1629 (Carlos 10/12/26): red de seguridad contra datos a medias, capa 1. El detector «[Escritura a medias]» solo REGISTRA en
-- ELMAH (no cambia ninguna respuesta). Su interruptor es la fila «(defecto)» de Diagnostico.EscrituraAMedias en ParametrosUsuario:
--   sin fila o cualquier valor distinto de '0' = ENCENDIDO;  '0' = apagado. La API lo lee con 5 minutos de caché.
-- Esta fila NO hace falta para que funcione (sin fila ya está encendido): sirve para poder apagarlo después sin script, con
-- PUT api/ParametrosUsuario (Dirección o Informática con token) o con el UPDATE de abajo.
-- Sin GRANT: ParametrosUsuario ya lo lee y escribe NestoAPI. Idempotente: se puede repetir sin miedo.
-- Lanzar en la BD NV (NestoConnection). SIN LANZAR a 10/12/26.

-- Antes
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Diagnostico.EscrituraAMedias';

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Diagnostico.EscrituraAMedias')
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Diagnostico.EscrituraAMedias', '(defecto)', '1', 'Incidencia1629', GETDATE());
END
GO

-- Para APAGARLO (no lanzar salvo que haga falta):
-- UPDATE ParametrosUsuario SET Valor = '0', Usuario2 = 'Incidencia1629', [Fecha Modificación] = GETDATE()
-- WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Diagnostico.EscrituraAMedias';

-- Después
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Diagnostico.EscrituraAMedias';
