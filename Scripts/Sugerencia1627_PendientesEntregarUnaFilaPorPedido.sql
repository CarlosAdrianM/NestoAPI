-- Sugerencia 1627 (Paloma, Carlos 10/12/26): en «Pendientes de entregar» de Nesto, la casilla «Una fila por pedido» (desmarcada por
-- defecto) agrupa las líneas pendientes por pedido. Su posición se recuerda en el parámetro de usuario PendientesEntregarUnaFilaPorPedido
-- ("1" = una fila por pedido; cualquier otro valor = una fila por línea, como siempre).
-- Fila «(defecto)» = '0'. Sin esta fila Nesto no falla (sale desmarcada), pero la API no puede crear la fila de cada usuario al leerla
-- ni guardarla al cambiar la casilla.
-- No es un permiso: es una preferencia de pantalla.
-- Sin GRANT: ParametrosUsuario ya lo lee y escribe NestoAPI. Idempotente: se puede repetir sin miedo.
-- Lanzar en la BD NV (NestoConnection). SIN LANZAR a 10/12/26.

-- Antes
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'PendientesEntregarUnaFilaPorPedido';

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'PendientesEntregarUnaFilaPorPedido')
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'PendientesEntregarUnaFilaPorPedido', '(defecto)', '0', 'Sugerencia1627', GETDATE());
END
GO

-- Después
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'PendientesEntregarUnaFilaPorPedido';
