/*
    01/12/26: siete globos de Nesto para la versión 1.10.71.0 (lo nuevo que nadie ha visto todavía).
      1) Ventana «Facturar fin de mes», lista de grupos (ancla FacturarFinDeMes.Lista): la vista previa, cliente a cliente, con las
         empresas 1 y 3 juntas; no se factura nada hasta confirmar. La ventana es un diálogo que no bloquea Nesto: su pantalla se
         llama FacturarFinDeMes (Globo.Pantalla en su raíz, porque el tipo no acaba en «View»).
      2) Misma ventana, fila de filtros de arriba (ancla FacturarFinDeMes.Filtros): las acciones de cada fila y los colores (naranja =
         más de 60 días; azul = sin completar). Los botones de cada fila están dentro de la rejilla y no pueden llevar ancla: el globo
         apunta a los filtros «Solo los que superan los 60 días» / «Solo sin completar», que son los de esos colores.
         Los dos del fin de mes, solo para quien puede abrir la ventana: Administración, Facturación, Dirección e Informática.
      3) Detalle del pedido, botón «Más» de la botonera (ancla DetallePedido.Mas): «Enviar valorado al correo de facturación» y
         «Facturar lo servido» (este, solo con el permiso). Para todos.
      4) Detalle del pedido, desplegable «Facturación» de la pestaña Entrega (ancla DetallePedido.ModoFacturacion): el motivo de los
         modos que no se pueden elegir y la diferencia entre «Servir» y «Facturación». Para todos. Está en otra pestaña (y no se
         enseña con «Todo junto»): el globo espera y sale al llegar a él.
      5) Detalle del pedido, rejilla de prepagos de la pestaña Pago (ancla DetallePedido.Prepagos): los cobros automáticos no se
         tocan. Para todos. También espera a que se abra la pestaña Pago.
      6) Barra de menú (cinta), Informes › «Ventas» (ancla MenuBar.Ventas): la flecha nueva con el resumen con Unión Láser aparte.
         Solo quien ve ese botón: Dirección y Alfredo (MenuBarViewModel.InicializarVisibilidad). Espera a que se abra la pestaña
         Informes. Con el menú lateral la cinta está colapsada y este globo no sale (allí la variante ya es un botón aparte).
      7) Remesas, pestaña Cartera viva, línea «Esta remesa: N llamadas (X € en riesgo), M WhatsApp…» (ancla Remesas.QueHacer): el
         riesgo de que vuelva cada recibo y la columna «Qué hacer» (llamar, WhatsApp o solo el correo). La pantalla se llama Remesas
         (Globo.Pantalla en su raíz, porque el tipo no acaba en «View»); una columna de la rejilla no puede llevar ancla, así que
         apunta a esa línea, que solo se ve cuando la API manda qué hacer (hasta entonces el globo espera). Para Administración,
         Dirección e Informática (NestoAPI#896, Carlos 01/12/26).
    Las anclas van en Nesto 1.10.71.0: con un Nesto anterior no hay ancla. Lanzar DESPUÉS de publicar Nesto 1.10.71.0; si la versión
    que se publica es otra, cámbiela aquí ANTES de lanzarlo.
    Orden: los siguientes al mayor que haya para Nesto. Duran 45 días. Grupos: separados por «;» (grupos de dominio o roles, sin
    dominio y sin distinguir mayúsculas ni tildes, o nombres de usuario); NULL = todos.
    Ejecutar en SSMS contra NV como sa. Idempotente: no repite un globo con la misma Aplicación + Ancla.
*/
SET NOCOUNT ON;
USE NV;

DECLARE @hoy date = CAST(GETDATE() AS date);
DECLARE @fin date = DATEADD(day, 45, @hoy);
DECLARE @orden int = ISNULL((SELECT MAX(Orden) FROM dbo.Globos WHERE Aplicacion = 'Nesto'), 0);

DECLARE @g TABLE (Aplicacion varchar(20), VersionDesde varchar(23), Pantalla varchar(100), Ancla varchar(200),
                  Titulo nvarchar(200), Texto nvarchar(1000), Grupos nvarchar(500), Orden int);
INSERT INTO @g VALUES
('Nesto', '1.10.71.0', 'FacturarFinDeMes', 'FacturarFinDeMes.Lista', N'Nuevo: vista previa del fin de mes',
 N'Ahora primero ve lo que se va a facturar, cliente a cliente: cada fila es una factura, con las empresas 1 y 3 juntas. Marque lo que quiera facturar y pulse «Facturar lo marcado». No se factura nada hasta que usted lo confirme.',
 N'Administración;Facturación;Dirección;Informática', @orden + 10),
('Nesto', '1.10.71.0', 'FacturarFinDeMes', 'FacturarFinDeMes.Filtros', N'Lo que puede hacer en cada fila',
 N'Desde cada fila puede cambiar la forma y los plazos de pago, retener al cliente hasta el día 15 o excluirlo solo de esta pasada. Las filas en naranja superan los 60 días de pago y hay que aceptarlas una a una; las azules son pedidos sin completar y salen sin marcar. Con estas casillas puede ver solo unas u otras.',
 N'Administración;Facturación;Dirección;Informática', @orden + 20),
('Nesto', '1.10.71.0', 'DetallePedido', 'DetallePedido.Mas', N'Nuevo en este menú',
 N'«Enviar valorado al correo de facturación»: manda el pedido con precios solo a la persona de facturación del cliente, aunque su ficha sea «sin valorar». Y, si tiene el permiso, «Facturar lo servido»: factura lo que ya está en albarán aunque el pedido no esté completo, y antes le enseña qué entra y qué se queda.',
 NULL, @orden + 30),
('Nesto', '1.10.71.0', 'DetallePedido', 'DetallePedido.ModoFacturacion', N'Nuevo: por qué no se puede elegir un modo',
 N'Ahora, si un modo de facturación no se puede elegir, aquí debajo se explica por qué. Y recuerde: «Servir» decide cómo sale del almacén; «Facturación», cuándo se factura.',
 NULL, @orden + 40),
('Nesto', '1.10.71.0', 'DetallePedido', 'DetallePedido.Prepagos', N'Nuevo: los cobros automáticos no se tocan',
 N'Los cobros automáticos (tarjeta, enlace de pago, Amazon, tienda online, pago a plazos) llevan su origen y no se pueden modificar ni borrar: son lo que hay en el banco. Los que usted apunta a mano se siguen editando como siempre.',
 NULL, @orden + 50),
('Nesto', '1.10.71.0', 'MenuBar', 'MenuBar.Ventas', N'Nuevo: ventas con Unión Láser aparte',
 N'En la flecha de este botón tiene el «Resumen de ventas con Unión Láser aparte». El clic normal sigue sacando el informe de siempre.',
 N'Dirección;Alfredo', @orden + 60),
('Nesto', '1.10.71.0', 'Remesas', 'Remesas.QueHacer', N'Nuevo: el riesgo de que vuelva cada recibo',
 N'Nesto calcula para cada recibo la probabilidad de que el banco lo devuelva, con lo que ha pasado antes con ese cliente. Es una estimación: de cada dos recibos marcados para llamar, vuelve uno. La columna «Qué hacer» le dice lo mínimo para evitar el mayor importe de impagados: LLAMAR antes de girar a los de riesgo alto (30 % o más, o recibos de más de 1.000 € con un 10 % o más): son muy pocos, menos de uno al día. Mandar un WHATSAPP con confirmación de lectura a los intermedios (del 5 al 30 %). Y a los demás, solo el correo de siempre, que se envía a todos. Si al llamar el cliente no puede pagar, saque el recibo de la remesa y acuerde con él otra fecha.',
 N'Administración;Dirección;Informática', @orden + 70);

INSERT INTO dbo.Globos (Aplicacion, VersionDesde, Pantalla, Ancla, Titulo, Texto, Grupos, FechaDesde, FechaHasta, Orden)
SELECT g.Aplicacion, g.VersionDesde, g.Pantalla, g.Ancla, g.Titulo, g.Texto, g.Grupos, @hoy, @fin, g.Orden
FROM @g g
WHERE NOT EXISTS (SELECT 1 FROM dbo.Globos x WHERE x.Aplicacion = g.Aplicacion AND x.Ancla = g.Ancla);
SELECT @@ROWCOUNT AS GlobosInsertadosAhora;

SELECT Id, Aplicacion, VersionDesde, Pantalla, Ancla, Orden, FechaDesde, FechaHasta, Activo FROM dbo.Globos
WHERE Aplicacion = 'Nesto' ORDER BY Pantalla, Orden;
