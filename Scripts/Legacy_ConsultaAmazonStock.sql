-- NestoAPI#917 corte 1 (03/12/26): copia LITERAL, solo para tener a mano las reglas, de la consulta con la que se sube a mano
-- el stock de Amazon (fichero «ConsultasActualizacionTiempoEntregaDiferenteSiSoloEnReina (4).sql» que pegó Carlos el 02/12/26;
-- la variante de Amazon de Scripts/Legacy_ConsultaPrestashopConClasificacion.sql). NO se lanza desde la API ni hay que lanzarla.
-- Sus reglas, una a una y con la recomendación de cada una: docs/claude/canales-amazon.md.


--update PrestashopProductos set VistoBueno=1 where VistoBueno is null
 
 
-- Para ver los productos
--select * from ##prodps where id = '34507'
 
if exists (select * from tempdb..sysobjects where id = object_id('tempdb..##ProdPS') ) drop table [dbo].[##ProdPS]
CREATE TABLE [##ProdPS] 
       ([ID] [char] (15) not null,
       [DescripcionBreve] text,
       [Nombre] [char] (100),
       [Categorias] [char] (1000),
       PVP [money],
       PVP_Mayorista [money],
       Referencia [char] (15),
       Impuestos char(50),
       ReferenciaProv [char] (30),
       Proveedor [char] (15),
       EAN [char] (20),
       Cantidad [int] not null default(0),
       Descripcion text,
       URL [char] (200),
       Fabricante [char] (50),
       Activo [bit],
       Borrar [bit],
       MetaTitulo [char] (128),
       MetaPalabrasClave [char] (255),
       MetaDescripcion [char] (255),
       Rebajado bit not null default(0),
       Descuento decimal(5,2),
                   TiempoEntrega int not null default(1)
                   )
            ON [PRIMARY]
 
 
-- preparación previa: Carlos -> 28/03/16. Añadimos los kits
------------------------------------------------------------
declare @kits as table (
       numero varchar(15) not null,
       numeroAsociado varchar(15) not null,
       stock int not null default(0),
       stockAsociado int not null default(0),
       cantidadKit int not null default(0)
)
 
insert into @kits (numero, numeroAsociado, cantidadKit)
select k.Número, k.NúmeroAsociado, k.Cantidad
from Productos as p inner join Kits as k
on p.Empresa = k.Empresa and p.Número = k.Número
where p.Empresa = '1' and p.Estado = 0
 
delete @kits 
from @kits as k inner join Productos as p
on p.Empresa = '1' and p.Número = k.numeroAsociado and p.Estado<0
 
update @kits set stock = e.stock
from (
select Número, SUM(cantidad) as stock from ExtractoProducto where Almacén in ('ALG') and Número in (select numero from @kits) group by Número
) as e inner join @kits as k
on e.Número = k.numero
 
update @kits set stockAsociado = e.stock
from (
select Número, SUM(cantidad) as stock from ExtractoProducto where Almacén in ('ALG') and Número in (select numeroAsociado from @kits) group by Número
) as e inner join @kits as k
on e.Número = k.numeroAsociado
 
 
-- 1º INSERTAMOS TODOS LOS PRODUCTOS
------------------------------------
insert into ##ProdPS
select p.número as 'ID', 
       left(max(replace(p.nombre,'#','')),400) as DescripciónBreve, 
       nombre as Nombre, 
       s.descripcion as Categorías, 
       pvp/.7 as PVP, 
       pvp as PVP_Mayorista, 
       p.número as Referencia,
       max(replace(replace(replace([IVA Repercutido], 'R10', 'ES Reduced Rate (10%)'),'G21','ES Standard rate (21%)'),'SR','ES Super Reduced Rate (4%)')) as Impuestos,
       r.referenciaprov as ReferenciaProv, 
       r.[nº proveedor] as Proveedor, 
       p.codbarras as EAN, 
--     1 as cantidad,
       isnull(sum(e.cantidad),0) as Cantidad, 
       nombre as Descripción,
       max('F:\DATOS2\Fotos Web\'+rtrim(ltrim(p.número))+'.jpg') as URL,
       f.descripcion as Fabricante, 
       '1' as Activo, 
       1 as Borrar, 
       rtrim(rtrim(max(replace(p.nombre,'#','')))) as Metatitulo, 
       replace(rtrim(max(replace(p.nombre,'#',''))+' '+rtrim(s.descripcion)+' '+rtrim(f.descripcion)),' ',',') as MetaPalabrasClave, 
       rtrim(max(replace(p.nombre,'#',''))) as MetaDescripcion,
       Rebajado = 0,
       Descuento = 0.0,
                   1 -- Tiempo de entrega
from productos as p inner join subgruposproducto as s
on p.empresa = s.empresa and p.grupo = s.grupo and p.subgrupo = s.número
left join proveedoresproducto as r
on p.empresa = r.empresa and p.número = r.[nº producto]
left join extractoproducto as e
on (e.empresa = '1' or e.empresa = '3') and e.número = p.número and (e.almacén in ('ALG'))
inner join familias as f
on f.empresa = p.empresa and f.número = p.familia
where p.empresa = '1' and p.estado >= 0 and (r.orden = 1 or r.orden is null) and ficticio = 0
 
-- Carlos 10/06/16: quitamos los recambios de aparatología
and not (p.Grupo='APA' and p.SubGrupo='010')
-- (07/06/21) Quitamos el grupo MTP
and not p.Grupo='MTP'
-- Quitamos el cortapuntas
and not p.Número='36486'
-- Quitamos referencias Starsoft
and not p.Número='37150'
and not p.Número='37151'
and not p.Número='37152'
and not p.Número='37153'
and not p.Número='37154'
 
-- Laura 24/01/22: quitamos Química Alemana
and not p.Número='32755'
and not p.Número='40789'
 
-- Carlos 25/04/17: quitamos el material promocional de Anubis, Paraiso, Faby y Lisap
and not (p.Familia = 'Anubis' and p.SubGrupo = '999')
and not (p.Familia = 'Paraiso' and p.SubGrupo = '999')
and not (p.Familia = 'Faby' and p.SubGrupo = '999')
and not (p.Familia = 'Lisap' and p.SubGrupo = '999')
 
 
 
-- Carlos 01/06/17: Quitamos Essie
--and (p.Familia <> 'Essie')
 
-- Carlos 01/04/15: solo estado 0
and (
p.estado in ('0','4','1') 
or (p.Estado ='7' and p.Familia='LOréal') 
or (
p.Grupo = 'APA' and p.SubGrupo in ('008','006','007','002','003','001','004','005','009') and p.estado in ('0','1')
)
or (p.Estado >='0' and p.Familia='Schwarzkop') 
or (p.Estado >='0' and p.Familia='Eurostill') 
 
-- Carlos 01/03/17: forzamos el estado 3 de algunas familias
or (p.Estado = 3 and Familia in ('Essie','Eurostil','Fama','Klimt','Lisap','Thuya', 'Sabrina', 'agv','anubis'))
 
-- Carlos 30/06/17: fuerzo que coja Paraiso aunque no tenga stock. ¡Ojo! También más abajo donde se borran los que tienen stock 0
--or (Familia = 'Paraiso')
 
-- Carlos 24/02/16: estos entran tengamos stock o no
or p.Número in (
'41928',
'28762',
'27739',
'19466',
'23876',
'11601',
'24350',
'16163',
'27972',
'14654',
'22072',
'31458',
'33027',
'34038',
'19270',
'20997',
'31889',
'31875',
'31876',
'20887',
'32264',
'32014',
'33375',
'24073',
'34859',
'34860',
'29983',
'34260',
'20997',
'31875',
'31876'
 
)
 
 
or p.Número in (
select numero from @kits
union
select numeroAsociado from @kits
)
 
)
 
group by p.número, s.descripcion, pvp/.7, pvp, p.número,
       r.referenciaprov, r.[nº proveedor], f.descripción, p.codbarras, nombre, nombre
 
 
 
/*
-- Carlos 08/03/19: No entran por tener el campo orden mal
select * from Productos p where empresa = '1' and estado >= 0 and exists
(
select * from ProveedoresProducto where [Nº Producto] = p.Número
) and not exists (
select * from ProveedoresProducto where [Nº Producto] = p.Número and (Orden = 1 or Orden is null)
)
*/
 
-- Carlos 23/06/23: los que tienen stock en Reina, pero no en Algete, los rellenamos con el stock de Reina y 3 días de tiempo de entrega
-- Laura 30/11/23: incluímos el stock de Alcobendas, con las mismas condiciones que Reina
;with cte as (
       select número Id, sum(cantidad) StockREI from ExtractoProducto e1 where e1.Almacén in ('ALC','REI') group by Número having sum(cantidad) > 0
)

update ##ProdPS set Cantidad = c.StockREI, TiempoEntrega = 3
from ##ProdPS t inner join cte c
on t.id = c.Id
where t.Cantidad = 0 and c.StockREI > 0
 
 
 
-- Carlos: 25/04/17
update ##ProdPS set PVP = PVP_Mayorista * 1.55 where Fabricante = 'Anubis Cosmetics'
 
-- 1º bis: Carlos -> 28/03/16. Actualizamos los stocks de los kits
update ##ProdPS set Cantidad = Cantidad + stock
from ##ProdPS as p inner join 
(
select numero, MIN(FLOOR(stockAsociado / cantidadKit)) as stock from @kits group by numero
)
as k
on p.ID = k.numero
 
update ##ProdPS set Cantidad = Cantidad + stock
from ##ProdPS as p inner join 
(
select numeroAsociado, MIN(FLOOR(stock * cantidadKit)) as stock from @kits group by numeroAsociado
)
as k
on p.ID = k.numeroAsociado
 
 
-- 2º Borramos los productos que no podemos vender por la web
-------------------------------------------------------------
--delete ##prodps where fabricante in ('smellsphere') --,'PBSerum'
delete ##prodps where id  in ('22072','24211')-- Cartílago de tiburón: Google no admite nada de especies protegidas
delete ##prodps where fabricante in ('Maystar','Depil ok','Eva Visnú') and categorías = 'Otros aparatos'
--delete ##prodps where fabricante = 'Alissi Brontë' and id not in ('24970','20921','31458','28636','34169','33053')
 
 
-- 3º Ponemos Activo = 0 en los que estén nulos
update ##prodps set Activo = 0 from ##prodps as t inner join productos as p
on p.empresa = '1' and p.número = t.id
where p.empresa = '1' and p.estado < 0
 
 
-- 4º Ponemos el tamaño en el nombre
update ##prodps set nombre = rtrim(t.nombre) + ' ' + isnull(rtrim(cast(p.tamaño as char)),'') + isnull(rtrim(p.unidadmedida),'') from ##prodps as t inner join productos as p
on p.empresa = '1' and p.número = t.id
where p.empresa = '1'
 
-- 5º Pongo descuentos especiales en algunas familias (Carlos -> 23/08/12)
--update ##prodps set pvp = pvp*.55, rebajado = 1 from ##prodps where fabricante = 'Schwarzkopf'
update ##prodps set Descuento=70, rebajado = 1 from ##prodps where fabricante = 'Schwarzkopf'
--update ##prodps set pvp = pvp*.6, rebajado = 1 from ##prodps where fabricante = 'LOréal'
update ##prodps set Descuento=25, rebajado = 1 from ##prodps where fabricante = 'Revlon'
update ##prodps set Descuento=70, rebajado = 1 from ##prodps where fabricante = 'LOréal'
--update ##prodps set pvp = pvp*.7*1.9/1.21 from ##prodps where fabricante = 'Alissi Brontë' and categorías <> 'Línea de color'
--update ##prodps set pvp = pvp*.7*1.5/1.21 from ##prodps where fabricante = 'Alissi Brontë' and categorías = 'Línea de color'
 
-- 6º Actualizamos el precio en los que lleven descuento
--update ##prodps set pvp = (pvp * (1-d.descuento)), rebajado = 1 from descuentosproducto as d inner join ##prodPs as p
update ##prodps set Descuento = round(d.descuento*100, 0), rebajado = 1 from descuentosproducto as d inner join ##prodPs as p
on d.empresa = '1' and d.[nº producto] = p.id
where empresa = '1' and nºproveedor is null and [nº cliente] is null and d.descuento > 0 and cantidadmínima < 2
 
-- 7º Actualizamos el descuento en los que lleven precio fijo en la tabla de descuentos
--update ##prodps set pvp = precio / .7, pvp_mayorista = precio, rebajado = 1 from descuentosproducto as d inner join ##prodPs as p
update ##prodps set Descuento = round((1.0-(Precio/PVP_Mayorista))*100,0), rebajado = 1 from descuentosproducto as d inner join ##prodPs as p
on d.empresa = '1' and d.[nº producto] = p.id
where empresa = '1' and nºproveedor is null and [nº cliente] is null and precio > 0 and cantidadmínima < 2
 
-- 8º Actualizamos el precio en los que lo tienen fijo en PrestashopProductos
update ##prodps set pvp = s.pvp_iva_incluido/1.21, pvp_mayorista = s.pvp_iva_incluido/1.21*.7 from ##prodps as p inner join prestashopproductos as s
on s.empresa = '1' and p.id = s.número
where s.pvp_iva_incluido <> 0 and s.empresa = '1' and s.VistoBueno = 1
 
-- 9º Actualizamos el nombre en los que lo tienen fijo en PrestashopProductos
update ##prodps set nombre = s.nombre from ##prodps as p inner join prestashopproductos as s
on s.empresa = '1' and p.id = s.número
where s.nombre <> '' and s.empresa = '1' and s.VistoBueno=1
 
-- 10º Actualizamos la descripción desde PrestashopProductos
update ##prodps set descripción = s.descripción from ##prodps as p inner join prestashopproductos as s
on s.empresa = '1' and p.id = s.número
where cast(s.descripción  as char) <> '' and s.empresa = '1' and s.VistoBueno=1
 
-- Carlos 11/06/21: ponemos la clasificación
update ##ProdPS set Descripcion = rtrim(convert(varchar(max), p.Descripcion)) + '<br/><pre>Clasificación en los más vendidos de Nueva Visión: '+rtrim(CAST(c.posicion as char))+'</pre>'
from ##ProdPS p inner join ClasificacionMasVendidos c
on c.Empresa = '1' and c.Producto = p.ID
 
-- 11º Actualizamos la descripción breve desde PrestashopProductos
update ##prodps set descripciónbreve = left(cast(s.descripciónbreve as char(400)),400) from ##prodps as p inner join prestashopproductos as s
on s.empresa = '1' and p.id = s.número
where cast(s.descripciónbreve as char) <> '' and s.empresa = '1' and s.VistoBueno=1
 
-- 12º Cambiamos el nombre a las categorías
update ##prodps set categorias = 'Varios' where categorías = 'Otros aparatos'
update ##prodps set categorias = 'Accesorios Depilación' where categorías = 'Productos depilación acc.varios'
update ##prodps set categorias = 'Agujas para Depilación Eléctrica' where categorías = 'Productos depilación agujas'
update ##prodps set categorias = 'Ampollas y Lociones Depilación' where categorías = 'Productos depilación ampollas y lociones'
update ##prodps set categorias = 'Ceras Depilatorias' where categorías = 'Productos depilación ceras'
update ##prodps set categorias = 'Esmaltes' where categorías in ('Pedicura','Manicura','Aparatología manicura','Línea de color', 'Maquillaje') 
       and (nombre like '%esmalte%' or nombre like '%esmaltado%') and nombre not like '%quita%' and nombre not like '%diluyente%' and nombre not like '%secante%' and nombre not like '%rectificador%'
update ##prodps set categorias = 'Esmalte Permanente' where categorias = 'Esmaltes' and 
       (nombre like '%permanente%' or nombre like '%on-off%' or nombre like '%b-gel%' or nombre like '%essie gel%')
 
update ##prodps set categorias = 'Esmalte Permanente' where categorias = 'Manicura' and 
       nombre like '%gelosophy%' 
 
-- 13º Carlos 29/05/13: quitamos la letra de la marca a los esmaltes
update ##prodps set nombre = left(SUBSTRING(nombre,1,8)+SUBSTRING(nombre,11,len(nombre)),100) where categorías in ('Esmaltes','Esmalte Permanente') and nombre like 'esmalte %' and SUBSTRING(nombre,9,1)<>' ' and SUBSTRING(nombre,10,1)=' ' 
--update ##prodps set nombre = left(SUBSTRING(nombre,1,8)+SUBSTRING(nombre,11,len(nombre)),100) where categorías in ('Esmaltes','Esmalte Permanente') and nombre like 'esmalte permanente%' and SUBSTRING(nombre,20,1)<>' ' and SUBSTRING(nombre,31,1)=' ' 
--select * from ##ProdPS where id = '34523'
--select id, nombre, left(SUBSTRING(nombre,1,19)+SUBSTRING(nombre,22,len(nombre)),100) from ##ProdPS where  categorías in ('Esmaltes','Esmalte Permanente') and nombre like 'esmalte permanente%' and SUBSTRING(nombre,20,1)<>' ' and SUBSTRING(nombre,31,1)=' ' 
 
/*
-- Ponemos el descuento a los estado 7 y 9
update ##prodps set PVP = t.PVP *.85, rebajado = 1
from ##prodps as t inner join productos as p
on p.empresa = '1' and t.id = p.número
where p.empresa = '1' and p.estado in ('7','9') and rebajado = 0
 
-- Creamos la zona Outlet
update ##prodps set categorias = rtrim(Categorias)+'||Zona Outlet' from ##prodps where rebajado = 1
*/
 
 
-- 14º Carlos 01/04/15: creamos las ofertas
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Ofertas Estética' 
where id in (
'42344',
'43147',
'43156',
'43157',
'23637',
'39597',
'24066',
'24096',
'24111',
'23531',
'23604',
'23534',
'24092',
'33896',
'43147'
 
)
 
 
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Ofertas Peluquería' 
where id in (
'43155',
'39848',
'39847',
'39845',
'39844',
'40854',
'39670',
'41211',
'32618',
'31919',
'32617',
'38331',
'41142',
'41146',
'36888'
 
)
 
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Ofertas Maquillaje y Uñas' 
where id in (
'42783',
'42192',
'42314'
  
)
 
 
-- or nombre like 'IBD ESMALTE PERMANENTE%'
 
 
-- 15º bis Packs Regalo
--update ##prodps set categorias ='Pack Regalo' 
update ##prodps set categorias ='Pack Regalo' 
from ##prodps 
where id in (
'42285',
'42394',
'42395',
'42396',
'42397',
'42398',
'42398',
'42409',
'42408',
'42373',
'42374',
'42375',
'42376',
'42292',
'42291',
'42290',
'42289',
'42287',
'42286',
'41516',
'41515',
'41514',
'41513',
'41512',
'41511',
'41535',
'36260',
'36971',
'37660',
'37672',
'37999',
'39979',
'40210',
'40211',
'40212',
'40213',
'40214',
'40216',
'40258',
'40279',
'40280',
'40281',
'40282',
'40283',
'40285',
'40640',
'40642',
'40649',
'40700',
'40701',
'40706',
'40707',
'40708',
'40709',
'40710',
'40776',
'40777',
'40930',
'40964',
'40969',
'40970',
'40971',
'40972',
'40973',
'40974',
'40975',
'40976',
'40977',
'40978',
'40979',
'40986',
'40987',
'40989',
'40992',
'41598',
'41595',
'41594',
'41604',
'41606',
'41613',
'41600',
'40979',
'41174',
'41642',
'41643',
'40801',
'40800',
'40799',
'40710',
'40708',
'40640',
'40200',
'41298',
'41362',
'41361',
'41360',
'41359',
'41358',
'41357',
'41356',
'41355',
'41699',
'41704',
'41703',
'41702',
'41844',
'41843',
'41925',
'41931',
'41932',
'41982',
'42174',
'42288',
'41434',
'42399',
'41435',
'42433',
'42388',
'38150',
'42820',
'42821',
'42822',
'42823',
'42824',
'42825',
'42826',
'42691',
'42288',
'42691',
'42690'
)
 
-- CATEGORÍAS EXCLUSIVAS PROFESIONAL
update ##prodps set categorias ='Corporales Exclusivos Profesional'
from ##prodps 
where id in (
'41945',
'41944',
'41943',
'38085',
'38066',
'38061',
'38060',
'38053'
)              
update ##prodps set categorias ='Cremas Faciales Exclusivas Profesional' 
from ##prodps 
where id in (
'38113',
'37677',
'38115',
'38114',
'38112',
'38119',
'38117',
'38116',
'41279',
'41277',
'41280',
'41289',
'41626',
'41815',
'41285',
'38178',
'38177'
)              
update ##prodps set categorias ='Aceites y serums exclusivo profesionales' 
from ##prodps 
where id in (
'41292',
'41291',
'41290',
'41926',
'41927',
'41928',
'41929',
'41930',
'38006',
'39666'
)
update ##prodps set categorias ='Mascarillas uso exclusivo profesionales' 
from ##prodps 
where id in (
'38863',
'37681',
'38136',
'37992',
'38138',
'38140',
'41263',
'41268',
'41273',
'41815',
'41904',
'41902',
'41900',
'41898',
'41896',
'41894',
'41892',
'38055',
'38179'
)
update ##prodps set categorias ='Ampollas uso exclusivo profesional'
from ##prodps 
where id in (
'40452',
'38039',
'38039',
'38032',
'38033',
'38027',
'38173',
'38026',
'42336',
'41937',
'41824',
'41278',
'41274',
'41276',
'40505',
'40504',
'38902',
'38174',
'38173',
'38172',
'38171',
'38170',
'38026',
'38038'
)
 
--Exfoliantes exclusivos profesionales 
update ##prodps set categorias ='Exfoliantes exclusivos profesional' 
from ##prodps 
where id in (
'42510',
'42511',
'42383',
'41285',
'40454'
)
 
-- Maystar Profesional
update ##prodps set categorias ='Maystar Profesional' 
from ##prodps 
where id in (
'41293',
'41289',
'41279',
'41277',
'41273',
'41272',
'41268',
'41263',
'41285',
'41281',
'41278',
'41276',
'41274',
'41280',
'41815',
'41281'
)
 
-- Limpiador Profesional
update ##prodps set categorias ='Limpiadores exclusivos profesional'
from ##prodps 
where id in (
'38121',
'38131',
'38123',
'38159',
'41275',
'41306'
)
-- Tónico Profesional
update ##prodps set categorias ='Tónico uso exclusivo profesional' 
from ##prodps 
where id in (
'38163',
'38160',
'38162',
'40928'
 
)
 
-- Aparatología
update ##prodps set categorias = 'Aparatologia Exclusiva Profesional'
from ##prodps 
where id in (
'38176',
'40287',
'38175',
'41851'
)
update ##prodps set categorias ='Tratamientos exclusivos profesionales' 
from ##prodps 
where id in (
'41197',
'38165',
'40919',
'39904',
'38167',
'41527',
'41293',
'42383',
'41463',
'41848',
'38152',
-- Corporales 
'38060',
'38053',
'41945',
'41944',
'41943',
'38085',
'38068'
)
-- Peluquería Exclusivo Profesional
update ##prodps set categorias ='Exclusivo Profesional' 
from ##prodps 
where id in (
'42432',
'42457',
'42458',
'42459',
'39784',
'39790',
'39792'
)
 
-- 15Últimas unidades a precio especial
update ##prodps set categorias = rtrim(Categorias)+'||Promoción' 
from ##prodps 
where id in (
'40917',
'41751',
'42947',
'42178',
'40427',
'39750',
'36395',
'15201',
'40917',
'35894',
'42950',
'42948'
 
)
 
-- 15º ZONA OUTLET ESPECIAL
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Zona Outlet' 
from ##prodps 
where id in (
'27739'
)
 
-- Zona Outlet Estética
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Outlet Estética' 
from ##prodps 
where id in (
'41198',
'37832',
'42174',
'23597',
'38587',
'34229',
'40776',
'41473',
'41472',
'26333',
'38139',
'42189',
'38588',
'33912',
'23533',
'34396',
'41286',
'38087',
'38086',
'35785',
'39550',
'37677',
'35785',
'39553',
'39554',
'39551',
'39552',
'36458',
'34881',
'36961',
'39596',
'39354',
'41283',
'39354',
'35648',
'35647',
'35650',
'11183',
'38036',
'41844',
'35649',
'36982',
'37548',
'35461',
'39273',
'40257',
'32222',
'39399',
'33943',
'37535',
'24170'
 
 
)
-- Zona Outlet Peluquería
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Outlet Peluquería' 
from ##prodps 
where id in (
'36532',
'37181',
'34062',
'31944',
'38513',
'31950',
'31919',
'35591',
'34153',
'32856',
'31999',
'32000',
'32003',
'31998',
'33568',
'34256',
'32075',
'37719',
'34463',
'26266',
'27247',
'27246',
'39854',
'40664',
'39851',
'40100',
'37363',
'37362',
'37360',
'33271',
'39847',
'32618',
'31999',
'32391',
'39846',
'39843',
'36591',
'33096',
'37919',
'39755',
'36480',
'32078',
'31994',
'29486',
'29487',
'31918',
'32856',
'36816',
'39840',
'39841',
'37181',
'37180',
'36454'
 
)
 
 
 
-- Zona Outlet Maquillaje y Uñas
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Outlet Maquillaje y Uñas' 
from ##prodps 
where id in (
'39227',
'42213',
'39030',
'39228',
'39224',
'38447',
'40439',
'38530',
'36996',
'37787',
'41758',
'38464',
'36261',
'42208',
'36572',
'35671',
'14663',
'35329',
'35443',
'37642',
'36502',
'38463',
'34734',
'35805',
'18064',
'36457',
'39559',
'12422',
'38546',
'36583',
'12469',
'29988',
'25919',
'25907',
'31909',
'39859',
'39824',
'39088',
'39837',
'38893',
'39143',
'39936',
'37899',
'34030',
'39356',
'39965',
'34021',
'34028',
'40828',
'42551',
'42359',
'42356',
'39893',
'34764',
'29577',
'35175',
'37351',
'37359',
'37751',
'39181',
'40790',
'39895',
'39182',
'38643'
)
-- Bronceadores y Protectores Solares
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Bronceadores y Protectores Solares' 
where id in (
'39284',
'15851',
'31864',
'25478',
'41271',
'16754',
'37827',
'39828',
'40662',
'41822',
'32073',
'37530',
'39000',
'14774',
'38042',
'35943',
'32073',
'41852',
'39495',
'25478',
'15851',
'38042',
'41982',
'41950',
'41985',
'41986',
'41992',
'42187',
'41465',
'40583',
'15922',
'16967',
'42115',
'42116',
'42117',
'42119',
'41891',
'40583',
'35943',
'39496',
'42647'
 
 
 
)
-- Serums de pestañas y cejas
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Serum de pestañas y cejas' 
where id in (
'39813',
'27095',
'40051',
'31959',
'35490',
'37788',
'32081',
'39479',
'39477'
)
 
-- 15º bis bis COLECCIONES ANTERIORES DE ESSIE
update ##ProdPS set categorias = rtrim(Categorias)+'||Colecciones Anteriores Essie' 
from ##ProdPS as p inner join Productos as r
on r.Empresa = '1' and p.ID = r.Número
where r.Empresa = '1' and r.Familia = 'Essie' and r.Estado = 4
 
-- 15º bis 3 BLACK FRIDAY
/*update ##ProdPS set categorias = rtrim(Categorias)+'||Promoción destacada' 
from ##ProdPS as p inner join Productos as r
on r.Empresa = '1' and p.ID = r.Número
where r.Empresa = '1' and (r.Familia in ('Belclinic','Lisap','Eva Visnú','agv')) */
 
 
--select * from ##ProdPS where id='36866'
 
-- 16º Carlos 24/07/15. Quitamos el estado 4 que no estén en Outlet, para que solo haya productos de estado 0 o Outlet
delete ##prodps 
from ##prodps as t inner join productos as p
on p.empresa = '1' and p.número = t.id
--where ((t.Categorias not like '%Zona Outlet%' and p.Estado = '4' and p.Familia not in ('LOréal','Schwarzkop')) or Cantidad < 1) and not t.Categorias like '%Ofertas%'
where Cantidad < 1 and not t.Categorias like '%Ofertas%' and not t.Categorias like '%Nueva Colección Essie%' --and Fabricante <> 'Paraíso Cosmetics'
 
--select * from ##prodps where fabricante = 'Faby'
 
-- 17º Ponemos palabras clave
update ##prodps set metapalabrasclave = left('aloe vera comprar,aloe vera puro,aloe vera hidratante,compra aloe vera,aloe vera venta,gel de aloe,RIGENERARE,geles,Eva Visnú',255) where id = '23510'
update ##prodps set metapalabrasclave = left('tinte 8.34,antiage,coloracion,cobertura cana',255) where id = '29704'
 
-- 18º Carlos 22/05/13: Actualizamos el metatitulo
update ##prodps set metatitulo = left(rtrim(nombre) +' de '+ rtrim(fabricante), 128) where fabricante <> 'Productos Genéricos'
 
-- 19º Creamos los productos destacados
update ##prodps set categorias = rtrim(Categorias)+'||Inicio'
where id in (
'14783'
)
 
-- 20º Borramos los productos que tengan PVP = 0
-- delete ##prodps where pvp = 0 and Fabricante <> 'Paraíso Cosmetics' 
 
-- 21º Restamos a la cantidad lo que está pendiente de servir
if exists (select * from tempdb..sysobjects where id = object_id('tempdb..#PuentePS') ) drop table [dbo].[#PuentePS]
CREATE TABLE [#PuentePS] 
       ([ID] [char] (15) not null,
       Cantidad [int] not null default(0))
            ON [PRIMARY]
insert into #PuentePS select producto, sum(cantidad) from linpedidovta where tipolinea = 1 and (empresa = '1' or empresa = '3') and estado between -1 and 1 and producto is not null group by producto 
update ##prodps set cantidad = s.cantidad - p.cantidad from #PuentePS as p inner join ##prodps as s on p.id = s.id 
--delete ##prodps where cantidad <= 0 -- and id not in('33072','33071') -- Esta línea hay que descomentarla cuando se meten productos sin stock
update ##ProdPS set cantidad = 0 where cantidad < 0
 
 
 
-- 22º Quitamos las comillas dobles porque dan error en Google Shopping y las transformamos a HTML
update ##prodps set descripcionbreve = replace(SUBSTRING(descripcionbreve,1,DATALENGTH(descripcionbreve)), '“', '"') where descripcionbreve like '%“%'
update ##prodps set descripcionbreve = replace(SUBSTRING(descripcionbreve,1,DATALENGTH(descripcionbreve)), '”', '"') where descripcionbreve like '%”%'
 
-- 23º Carlos 17/05/13: Pisamos la metadescripción con la descripción breve
update ##prodps set metadescripcion = rtrim(SUBSTRING(descripcionbreve,1,255)) where descripcionbreve is not null and rtrim(SUBSTRING(descripcionbreve,1,255)) <> ''
 
-- Escapamos las comillas dobles
--update ##prodps set descripcion = replace(SUBSTRING(descripcion,1,DATALENGTH(descripcion)), '"', ' ') where descripcion like '%"%'
 
-- 24º Quitamos los códigos de barras que no son numéricos, porque dan error en Google Shopping
update ##prodps set ean = null where ean is not null and isnumeric(ean)<>1
 
-- 25º Laura 06/10/22: PROMOCIONES ESPECIALES
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Promoción Especial' 
-- HIDRATACION
where id in (
'41348',
'40680',
'40679',
'40141',
'40140',
'40116',
'39971',
'39609',
'38651',
'37772'
 
)
 
-- OFERTA DEL DÍA
update ##prodps set rebajado = 0, categorias = rtrim(Categorias)+'||Destacados' 
where id in (
'31882'
 
)
 
update ##prodps set rebajado = 0, categorias = rtrim(Categorias)+'||Promoción peluquería' 
where id in (
'38957',
'40386',
'38956',
'38958',
'42205',
'38955',
'38954',
'40387',
'38953',
'38952',
'40385'
)
 
-- Carlos 22/11/16: ampliamos los códigos de barras reducidos de Essie (salvo Gel Couture)
update ##ProdPS set EAN = SUBSTRING(EAN, 1, len(ean)-1) + '0000' + SUBSTRING(EAN, len(ean), 1) from ##ProdPS where Fabricante = 'Essie' and len(EAN)=6 and left(ean, 4)<> '3013'
update ##ProdPS set EAN = SUBSTRING(EAN, 1, len(ean)-2) + '0000' + SUBSTRING(EAN, len(ean)-1, 2) from ##ProdPS where Fabricante = 'Essie' and len(EAN)>6 and len(EAN)<=8 and left(ean, 4)<> '3013'
update ##ProdPS set EAN = '0' + EAN where len(ean) = 10 and left(ean, 1) = '8'
update ##ProdPS set EAN = '0' + EAN where len(ean) = 11 and left(ean, 1) = '8'
--select ean, Nombre from ##ProdPS where Fabricante = 'Essie'
 
/*
-- Carlos 18/06/19: para Amazon metemos todas las referencias
insert into ##ProdPS (id, referencia, Cantidad, PVP, Fabricante)
select Número, Número, 0, (p.PVP / .7 ), Fabricante
from Productos p left join ##ProdPS s
on p.Número = s.ID
where p.Empresa = '1' and s.ID is null and len(p.Número) = 5
 
delete ##ProdPS
from ##ProdPS s inner join Productos p 
on p.Empresa = '1' and p.Número = s.ID
where (s.Nombre like '%acetona%' or s.Nombre like '%quitaesmalte%') and p.Tamaño >= 500 and Categorias like '%Manicura%'
*/
 
 
-- Laura 13/12/17: incluimos las referencias en la categoria de Regalos
 
update ##prodps set rebajado = 1, categorias = rtrim(Categorias)+'||Presents' 
where id in (
'30195',
'30196',
'31859',
'32044',
'40240',
'40248',
'38323',
'40051',
'40502'
 
)
 
 
 
--delete ##prodps where descripción like '%"%'
 
 
--select pvp, PVP_Mayorista, Impuestos, ID, nombre, rebajado, descuento from ##prodps where id in ('27813','33896')
--select * from ##prodps where id in ('35894')
--select * from ##prodps where descuento <> 0
--select * from ##prodps
--select * from ##prodps where Fabricante = 'Schwarzkopf'
--select * from ##prodps where descripcionbreve like '%"%'
--delete ##prodps where DATALENGTH(DescripcionBreve)>15
--delete ##prodps where id not in ('20992','22045','23956','27973','32261','28858','23997','32450','20921','11969','27095','24970')
--select * from ##prodps where fabricante like '%essie%' order by id
--select * from ##prodps where categorias = 'esmaltes'
--delete ##prodps where categorías not like '%Productos corporales PP%'
 
/* -- Comprobar en MySql que no queda nada "colgado"
SELECT * 
FROM `nv_product_lang` AS l
RIGHT JOIN `nv_product` AS p ON l.id_product = p.id_product
WHERE `name` IS NULL 
OR `name` = ""
*/
 
--select * from ##ProdPS where ID = '10228'
--select * from ##ProdPS where Fabricante = 'Paraíso Cosmetics'
 
 
 
/*
-- Carlos 26/04/17: productos con stock que no están entrando
select e.Número, p.Nombre, p.Familia, p.Estado, sum(cantidad) as Stock 
from extractoproducto as e inner join productos as p 
on (e.empresa = '1' or e.empresa = '3') and (p.empresa = '1') and e.número = p.numero 
where (e.empresa = 1 or e.empresa = 3) and p.ficticio = 0 and e.Número not in
(
                select Referencia from ##ProdPS
)
group by e.Número , p.Nombre, p.Familia, p.Estado
having sum(cantidad) <> 0 
order by familia
*/
 
 
 
