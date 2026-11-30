/*
    Fin de mes del 30/11/26 (sugerencia 1522 de Alfredo; Carlos 30/11/26): los clientes 40183, 40186, 40199 y 40211 no deben
    entrar en el fin de mes. El fin de mes de la API solo coge pedidos cuya CABECERA tiene Periodo Facturación = 'FDM'.
    PASO 1 (antes de lanzar el fin de mes): sus cinco pedidos en albarán pasan a 'NRM'.
    PASO 2 (nada más terminar el fin de mes): OneShot_20261130_FinDeMes_Excluir5Pedidos_2_VolverFDM.sql.

    OJO: mientras estén en 'NRM', NADIE debe lanzar «Facturar rutas»: los facturaría uno a uno (recoge albaranes sin factura de
    periodo normal). El «Fin de mes» sí se puede lanzar.
    Ejecutar en SSMS contra NV como sa. Solo toca los que siguen en FDM; repetirlo no hace nada.
*/
SET NOCOUNT ON;
USE NV;
GO
UPDATE CabPedidoVta
   SET [Periodo Facturación] = 'NRM'
 WHERE Empresa = '1'
   AND Número IN (929273, 930949, 930979, 931293, 931671)
   AND [Nº Cliente] IN ('40183', '40186', '40199', '40211')
   AND RTRIM([Periodo Facturación]) = 'FDM';
PRINT CONCAT('Pedidos pasados a NRM: ', @@ROWCOUNT, ' (se esperan 5)');

SELECT Número, RTRIM([Nº Cliente]) Cliente, RTRIM([Periodo Facturación]) Periodo
  FROM CabPedidoVta
 WHERE Empresa = '1' AND Número IN (929273, 930949, 930979, 931293, 931671);
GO
