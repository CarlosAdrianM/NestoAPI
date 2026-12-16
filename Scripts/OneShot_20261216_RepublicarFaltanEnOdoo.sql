-- OneShot 16/12/26: republicar hacia Odoo los 69 clientes (86 fichas) y los 2 productos que Odoo dice que le faltan.
--
-- Qué hace: los encola en Nesto_sync, como si se hubieran modificado. El job de sincronización (cada 5 minutos) publica CADA cliente con
-- todos sus contactos, el principal primero (da igual que no sea el 0). No toca ninguna ficha. No duplica lo que ya esté pendiente.
-- También los recibe la tienda online, que escucha lo mismo.
--
-- Ojo, a 16/12/26: 23494/1 y 35014/2 no existen en Nesto (no saldrán); 22 fichas de la lista están a nulo (-1); los kits 43388 y 44716
-- están a nulo, así que no se activan. Sus componentes van delante en la cola, por si a Odoo le falta alguno.
-- LANZAR SOLO con el OK de Carlos. Como sa en NV.
USE NV;
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

DECLARE @clientes TABLE (Cliente varchar(10) PRIMARY KEY);
INSERT INTO @clientes VALUES
    ('411'), ('469'), ('3111'), ('3878'), ('3986'), ('4380'), ('4424'), ('5797'), ('8671'), ('9162'), ('10889'), ('11677'), 
    ('12910'), ('14023'), ('15122'), ('15364'), ('15379'), ('16540'), ('16810'), ('17146'), ('17581'), ('18159'), ('18342'), ('18528'), 
    ('18953'), ('19048'), ('19976'), ('20892'), ('20897'), ('22139'), ('23494'), ('23944'), ('25005'), ('25521'), ('26007'), ('26707'), 
    ('26717'), ('27524'), ('28612'), ('29066'), ('29201'), ('29578'), ('29595'), ('30161'), ('30167'), ('30422'), ('31223'), ('31469'), 
    ('31868'), ('31929'), ('32196'), ('32356'), ('32658'), ('32680'), ('32842'), ('33050'), ('33177'), ('34569'), ('35014'), ('35772'), 
    ('36286'), ('37025'), ('37060'), ('37117'), ('37242'), ('38167'), ('38239'), ('38351'), ('38492');

IF EXISTS (SELECT 1 FROM ClientesEmbudo e JOIN @clientes c ON LTRIM(RTRIM(e.Cliente)) = c.Cliente AND e.FechaEnviado IS NULL)
BEGIN RAISERROR('Alguno tiene un bloque del embudo pendiente: saldría como lead del embudo. No se ha encolado nada.', 16, 1); RETURN; END

DECLARE @productos TABLE (Orden int IDENTITY PRIMARY KEY, Producto varchar(15));
INSERT INTO @productos (Producto) SELECT DISTINCT LTRIM(RTRIM([NúmeroAsociado])) FROM Kits WHERE Empresa = '1' AND [Número] IN ('43388', '44716');
INSERT INTO @productos (Producto) VALUES ('43388'), ('44716');

BEGIN TRAN;
INSERT INTO Nesto_sync (Tabla, ModificadoId)
SELECT 'Clientes', c.Cliente FROM @clientes c
WHERE NOT EXISTS (SELECT 1 FROM Nesto_sync s WHERE s.Tabla = 'Clientes' AND s.Sincronizado IS NULL AND LTRIM(RTRIM(s.ModificadoId)) = c.Cliente);
PRINT N'Clientes encolados: ' + CAST(@@ROWCOUNT AS nvarchar(10));
INSERT INTO Nesto_sync (Tabla, ModificadoId)
SELECT 'Productos', p.Producto FROM @productos p
WHERE NOT EXISTS (SELECT 1 FROM Nesto_sync s WHERE s.Tabla = 'Productos' AND s.Sincronizado IS NULL AND LTRIM(RTRIM(s.ModificadoId)) = p.Producto)
ORDER BY p.Orden;
PRINT N'Productos encolados (componentes y los 2 kits): ' + CAST(@@ROWCOUNT AS nvarchar(10));
COMMIT;
GO
