/*
    «Facturar lo servido» (Carlos 01/12/26, Dirección): facturar lo que ya está en albarán de un pedido que no está completo (modo de
    facturación «Al completar el pedido» o plazos de pago distintos de los de la ficha), con POST api/Facturas/FacturarLoServido.

    Parámetro de usuario nuevo PermitirFacturarLoServido ("1" = puede). La API lo lee SOLO de la fila del propio usuario
    (LeerParametroSinDefecto): la de «(defecto)» no da permiso a nadie. Aun así se crea con "0" para que Nesto no falle si algún día lo
    lee con leerParametro. Empieza por «Permitir», así que solo Dirección o Informática pueden cambiarlo por la API
    (ReglaCambioParametroUsuario). Se le da a Alfredo y a Santiago (usuario sin dominio, como en el resto de ParametrosUsuario).

    Para dárselo a alguien más:
        INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
        VALUES ('1', 'PermitirFacturarLoServido', 'Fulano', '1', 'FacturarLoServido', GETDATE());

    Lanzar en SSMS contra NV. Idempotente: se puede lanzar dos veces (la marca «ya aplicado» es la fila de «(defecto)» y el valor de
    cada usuario; si ya están, no cambia nada). Se puede lanzar antes o después del deploy: sin él, nadie tiene el permiso (403).
    Sin GRANT nuevo: ParametrosUsuario ya lo lee NestoAPI.
*/

SET NOCOUNT ON;
USE NV;
GO

IF EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'PermitirFacturarLoServido' AND Usuario = '(defecto)')
    PRINT 'Ya aplicado: la fila «(defecto)» de PermitirFacturarLoServido ya existe (se revisan los usuarios igualmente).';
ELSE
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'PermitirFacturarLoServido', '(defecto)', '0', 'FacturarLoServido', GETDATE());

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'PermitirFacturarLoServido' AND Usuario = 'Alfredo')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'PermitirFacturarLoServido', 'Alfredo', '1', 'FacturarLoServido', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = 'FacturarLoServido', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'PermitirFacturarLoServido' AND Usuario = 'Alfredo' AND RTRIM(Valor) <> '1';

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'PermitirFacturarLoServido' AND Usuario = 'Santiago')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'PermitirFacturarLoServido', 'Santiago', '1', 'FacturarLoServido', GETDATE());
ELSE
    UPDATE ParametrosUsuario SET Valor = '1', Usuario2 = 'FacturarLoServido', [Fecha Modificación] = GETDATE()
    WHERE Empresa = '1' AND Clave = 'PermitirFacturarLoServido' AND Usuario = 'Santiago' AND RTRIM(Valor) <> '1';
GO

-- VERIFICACIÓN: tres filas ((defecto) = 0, Alfredo = 1, Santiago = 1)
SELECT Empresa, Clave, Usuario, Valor FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'PermitirFacturarLoServido';
GO
