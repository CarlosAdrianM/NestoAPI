/*
    PASO 2 del fin de mes del 30/11/26 (sugerencia 1522): devuelve a 'FDM' los cinco pedidos que se pasaron a 'NRM' para que el
    fin de mes no los cogiera (OneShot_20261130_FinDeMes_Excluir5Pedidos_1_PonerNRM.sql). Lanzar NADA MÁS terminar el fin de mes
    y antes de que nadie lance «Facturar rutas».
    Ejecutar en SSMS contra NV como sa. Solo toca los que están en NRM y siguen sin facturar; repetirlo no hace nada.
*/
SET NOCOUNT ON;
USE NV;
GO
UPDATE c
   SET [Periodo Facturación] = 'FDM'
  FROM CabPedidoVta c
 WHERE c.Empresa = '1'
   AND c.Número IN (929273, 930949, 930979, 931293, 931671)
   AND c.[Nº Cliente] IN ('40183', '40186', '40199', '40211')
   AND RTRIM(c.[Periodo Facturación]) = 'NRM';
PRINT CONCAT('Pedidos devueltos a FDM: ', @@ROWCOUNT, ' (se esperan 5)');

-- Comprobación: los cinco en FDM y sus líneas siguen en albarán (Estado 2), sin factura.
SELECT c.Número, RTRIM(c.[Nº Cliente]) Cliente, RTRIM(c.[Periodo Facturación]) Periodo,
       MIN(l.Estado) EstadoMin, MAX(l.Estado) EstadoMax, MAX(RTRIM(ISNULL(l.[Nº Factura], ''))) Factura
  FROM CabPedidoVta c
  JOIN LinPedidoVta l ON l.Empresa = c.Empresa AND l.Número = c.Número
 WHERE c.Empresa = '1' AND c.Número IN (929273, 930949, 930979, 931293, 931671)
 GROUP BY c.Número, c.[Nº Cliente], c.[Periodo Facturación];
GO
