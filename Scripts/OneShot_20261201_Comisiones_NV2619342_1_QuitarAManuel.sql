/*
    Comisiones de noviembre de 2026: la factura NV2619342 (cliente 36458, pedido 931886, una línea: PRESOTERAPIA DIGITAL LIBIS,
    3.020,00 € de base, Nº Orden 330789700) comisionó a Manuel (vendedor MR) y va a venir devuelta en diciembre. Carlos, 01/12/26:
    que pase al vendedor NV, para no pagar una comisión que luego hay que descontar ni subir la cifra de noviembre (presupuesto
    del año que viene).

    Las comisiones de noviembre YA están cerradas (proceso del 01/12/26 a las 07:43): cambiar solo VendedorLinPedidoVta arreglaría
    la venta, pero no lo guardado en ComisionesAnualesResumenMes ni en ComisionesAnualesDetalle.

    Se hace en TRES pasos, solo para Manuel (no se borra ni se reprocesa el mes de nadie más):
      PASO 1 (este script, sa): copia de seguridad, la línea pasa a NV y se quitan las seis filas del resumen de noviembre de MR
              y la fila del detalle de esa línea. Con el resumen de MR quitado, la API calcula su noviembre EN VIVO.
      PASO 2 (Claude, solo lectura): GET api/Comisiones?vendedor=MR&anno=2026&mes=11 → las cifras que habría guardado el proceso
              sin esa línea. Comprobación: «General» y «Familias Especiales» tienen que salir IGUAL que antes
              (11.663,33 € y 775,01 €); si no, se para y se restaura con el script de vuelta atrás.
      PASO 3 (sa): OneShot_20261201_Comisiones_NV2619342_3_GuardarResumen.sql, que Claude genera con las cifras del paso 2.

    Vuelta atrás (en cualquier momento): OneShot_20261201_Comisiones_NV2619342_9_Deshacer.sql.

    Ejecutar en SSMS contra NV como sa. Todo o nada (transacción). Repetirlo no hace nada: solo actúa si la línea sigue en MR.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
USE NV;
GO

IF NOT EXISTS (SELECT 1 FROM VendedorLinPedidoVta WHERE Id = 330789700 AND RTRIM(Vendedor) = 'MR')
BEGIN
    PRINT 'La línea 330789700 ya no es del vendedor MR: este paso ya está aplicado (o la línea ha cambiado). No se hace nada.';
    RETURN;
END

-- Guardas: lo que se va a tocar tiene que ser exactamente lo que se vio el 01/12/26
IF (SELECT COUNT(*) FROM ComisionesAnualesResumenMes WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11) <> 6
   OR NOT EXISTS (SELECT 1 FROM ComisionesAnualesResumenMes
                   WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11 AND Etiqueta LIKE N'Uni_n L_ser' AND Venta = 3020.00 AND Comision = 392.60)
   OR NOT EXISTS (SELECT 1 FROM ComisionesAnualesDetalle
                   WHERE Id = 330789700 AND RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11 AND BaseImponible = 3020.00)
BEGIN
    RAISERROR('El resumen o el detalle de noviembre de MR no están como se esperaba (6 filas, Unión Láser 3.020,00 / 392,60 y la línea 330789700). No se toca nada.', 16, 1);
    RETURN;
END

BEGIN TRANSACTION;

-- Copia de seguridad (se queda en la BD; la usa el script de vuelta atrás)
IF OBJECT_ID('dbo.Copia_20261201_ComisionesResumen_MR') IS NULL
    SELECT * INTO dbo.Copia_20261201_ComisionesResumen_MR
      FROM ComisionesAnualesResumenMes WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11;
IF OBJECT_ID('dbo.Copia_20261201_ComisionesDetalle_MR') IS NULL
    SELECT * INTO dbo.Copia_20261201_ComisionesDetalle_MR
      FROM ComisionesAnualesDetalle WHERE Id = 330789700;
IF OBJECT_ID('dbo.Copia_20261201_VendedorLinPedidoVta') IS NULL
    SELECT * INTO dbo.Copia_20261201_VendedorLinPedidoVta
      FROM VendedorLinPedidoVta WHERE Id = 330789700;

-- 1. La línea pasa al vendedor NV (venta, rankings y presupuesto dejan de contarla para Manuel)
UPDATE VendedorLinPedidoVta
   SET Vendedor = 'NV', Usuario = SUSER_SNAME(), FechaModificacion = GETDATE()
 WHERE Id = 330789700 AND RTRIM(Vendedor) = 'MR';
PRINT CONCAT('VendedorLinPedidoVta: ', @@ROWCOUNT, ' fila (se espera 1)');

-- 2. El detalle guardado de esa línea (NV no comisiona: el proceso no habría guardado esta fila)
DELETE FROM ComisionesAnualesDetalle WHERE Id = 330789700 AND RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11;
PRINT CONCAT('ComisionesAnualesDetalle: ', @@ROWCOUNT, ' fila borrada (se espera 1)');

-- 3. El resumen de noviembre de MR (se vuelve a guardar en el paso 3 con las cifras recalculadas)
DELETE FROM ComisionesAnualesResumenMes WHERE RTRIM(Vendedor) = 'MR' AND Anno = 2026 AND Mes = 11;
PRINT CONCAT('ComisionesAnualesResumenMes: ', @@ROWCOUNT, ' filas borradas (se esperan 6)');

COMMIT TRANSACTION;

SELECT 'Copia del resumen' Que, Id, RTRIM(Vendedor) Vendedor, Anno, Mes, RTRIM(Etiqueta) Etiqueta, Venta, Tipo, Comision
  FROM dbo.Copia_20261201_ComisionesResumen_MR ORDER BY Id;
PRINT 'Paso 1 hecho. Avise a Claude para el paso 2 (lectura de las cifras nuevas) ANTES de lanzar el paso 3.';
GO
