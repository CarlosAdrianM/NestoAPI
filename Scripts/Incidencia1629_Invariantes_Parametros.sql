-- Incidencia 1629 (Carlos 10/12/26): red de seguridad contra datos a medias, capa 3. El vigilante nocturno de invariantes
-- (job Hangfire «invariantes-vigilante», 0:50 de Madrid, SOLO LECTURA) lee dos filas «(defecto)» de ParametrosUsuario:
--   Diagnostico.Invariantes        = 'Apagado' | 'Sombra' | 'Avisos'   (sin fila o cualquier otro valor = Sombra)
--   Diagnostico.Invariantes.Correo = destinatarios del correo en modo Avisos, separados por ';' (vacío = no se envía nada)
-- Estas filas NO hacen falta para que funcione (sin ellas está en Sombra y no envía nada): sirven para cambiarlo después sin script,
-- con PUT api/ParametrosUsuario (Dirección o Informática con token) o con los UPDATE de abajo.
-- Sin GRANT: ParametrosUsuario ya lo lee y escribe NestoAPI. Idempotente: se puede repetir sin miedo.
-- Lanzar en la BD NV (NestoConnection). SIN LANZAR a 10/12/26.

-- Antes
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave IN ('Diagnostico.Invariantes', 'Diagnostico.Invariantes.Correo');

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Diagnostico.Invariantes')
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Diagnostico.Invariantes', '(defecto)', 'Sombra', 'Incidencia1629', GETDATE());
END

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Diagnostico.Invariantes.Correo')
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Diagnostico.Invariantes.Correo', '(defecto)', '', 'Incidencia1629', GETDATE());
END
GO

-- Para pasar a AVISOS tras la semana en sombra (no lanzar todavía): poner antes el destinatario.
-- UPDATE ParametrosUsuario SET Valor = '<correo de Informática>', Usuario2 = 'Incidencia1629', [Fecha Modificación] = GETDATE()
-- WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Diagnostico.Invariantes.Correo';
-- UPDATE ParametrosUsuario SET Valor = 'Avisos', Usuario2 = 'Incidencia1629', [Fecha Modificación] = GETDATE()
-- WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Diagnostico.Invariantes';

-- Para APAGARLO (no lanzar salvo que haga falta):
-- UPDATE ParametrosUsuario SET Valor = 'Apagado', Usuario2 = 'Incidencia1629', [Fecha Modificación] = GETDATE()
-- WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Diagnostico.Invariantes';

-- Después
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave IN ('Diagnostico.Invariantes', 'Diagnostico.Invariantes.Correo');
