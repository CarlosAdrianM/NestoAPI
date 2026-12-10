-- Sugerencia 1628 (Carlos 10/12/26): en «Lista de Rapports», la búsqueda por una palabra trae por defecto solo los rapports de los
-- clientes de quien busca. Quien puede ver los de todos tiene el interruptor «Ver rapports de todos los vendedores», y su posición se
-- recuerda en el parámetro de usuario RapportsVerTodosLosVendedores ("1" = todos; cualquier otro valor = solo los de sus clientes).
-- Fila «(defecto)» = '0' (solo los de sus clientes). Sin esta fila Nesto no falla (sale desmarcado), pero la API no puede crear la
-- fila de cada usuario al leerla ni guardarla al cambiar el interruptor.
-- No es un permiso: quién puede pedir «todos» lo decide la API (Administración, Dirección, Informática, PermitirVerClientesTodosLosVendedores
-- o PermitirVerTodosLosPedidos). Por eso la clave no empieza por «Permitir».
-- Sin GRANT: ParametrosUsuario ya lo lee y escribe NestoAPI. Idempotente: se puede repetir sin miedo.
-- Lanzar en la BD NV (NestoConnection). SIN LANZAR a 10/12/26.

-- Antes
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'RapportsVerTodosLosVendedores';

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'RapportsVerTodosLosVendedores')
BEGIN
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'RapportsVerTodosLosVendedores', '(defecto)', '0', 'Sugerencia1628', GETDATE());
END
GO

-- Después
SELECT Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'RapportsVerTodosLosVendedores';
