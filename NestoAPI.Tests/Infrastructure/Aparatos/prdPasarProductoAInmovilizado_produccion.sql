CREATE PROCEDURE [dbo].[prdPasarProductoAInmovilizado] @Empresa as char (3),@Producto as char(15),@Almacen as char(3),@Delegacion as char(3),@CentroCoste as char(3),@Pasillo as char(3),@Fila as char(3),@Columna as char(3)  AS

/*
declare @Empresa as char (3)
declare @Producto as char(15)
declare @Almacen as char(3)
declare @Delegacion as char(3)
declare @CentroCoste as char(3)
declare @Pasillo as char(3)
declare @Fila as char(3)
declare @Columna as char(3)

set @Empresa='1'
set @Producto='11718'
set @Almacen='ALG'
set @Delegacion='ALG'
set @CentroCoste='DS'
set @Pasillo='008'
set @Fila='001'
set @Columna='004'
*/

declare @Cantidad as int
set @Cantidad=1
declare @grupoInmovilizado as char(3) = '019'
if @Empresa = '5'
	set @grupoInmovilizado = '001';

declare @Espejo as char(3)
set @Espejo=(select [iva por defecto] from empresas where numero=@espejo)

-- Buscamos si hay esa cantidad en esa ubicacion
-- en el caso de que el almacen tenga ubicaciones, si no buscamos si hay stock
declare @ConUbicacion as bit

set @ConUbicacion=(select ControlUbicaciones from almacenes where empresa=@empresa and numero=@almacen)

if @conubicacion=0 begin
	if (select isnull(sum(cantidad),0) as cantidad from extractoproducto where almacen=@Almacen and  (empresa=@empresa or empresa=@Espejo) and numero=@producto)<@Cantidad begin
		raiserror ('No hay stock suficiente',16,1)
		return -1
	end
end else begin
	if (select isnull(sum(cantidad),0) as cantidad from ubicaciones where almacen=@Almacen and  empresa=@empresa and numero=@producto and
		pasillo=@pasillo and fila=@fila and columna=@columna and estado between 0 and 2)<@Cantidad begin
	
		raiserror ('No hay suficiente cantidad en esa ubicación',16,1)
		return -1

	end
end


declare @GrupoProducto as char(3)
declare @DescripcionProducto as char(30)
declare @ImporteCompra as money
select  @GrupoProducto=grupo,@DescripcionProducto=nombre,@ImporteCompra=preciomedio from productos where empresa=@empresa and numero=@Producto
declare @Fecha as datetime
set @Fecha = str(day(getdate()))+'/'+str(month(getdate()))+'/'+str(year(getdate()))+' 00:00:00'

declare @DelegacionExtracto as char(3)
declare @Usuario as char(30)
set @Usuario = stuff(system_user,1,patindex('%\%',system_user),'')
set @DelegacionExtracto = (select valor from ParámetrosUsuario where empresa = @Empresa and Clave = 'DelegaciónDefecto' and usuario = @Usuario)

-- Carlos 31/01/19 esto antes iba más abajo
declare @EmpresaEnlazada as char(3)
set @EmpresaEnlazada=(select enlazada from empresasrelacionadas where inmovilizados=1 and empresa=@empresa)
if @@error!=0begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end
if @EmpresaEnlazada is null set @EmpresaEnlazada=@empresa
if @@error!=0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end

declare @NumInmovilizado as int
set @NumInmovilizado=(select max(numero) from inmovilizados where (empresa=@Empresa or empresa=@EmpresaEnlazada))
declare @textoInmovilizado as char(50) 
set @textoInmovilizado = 'Paso de producto a inmovilizado ' + cast(@NumInmovilizado+1 as char)


declare @DevueltoProc as int

--En primer lugar tendremos que dar de baja en el extracto de producto la cantidad que nos pasen
-- en el almacen que nos pasen
begin transaction
if @conubicacion=0 begin
	insert into preextrproducto (Empresa,Diario,Número,Fecha,Texto,Almacén,Grupo,Cantidad,Delegación,[Forma Venta],[Asiento Automático])
		values (@empresa,'_AltaInmov',@Producto,@Fecha,@textoInmovilizado,@Almacen,@grupoproducto,-@cantidad,@DelegacionExtracto,'VAR',1)
	if @@error!=0 begin
		raiserror ('No se pudo crear el inmovilizado',16,1)
		rollback transaction
		return -1
	end 	

end else begin
	insert into preextrproducto (Empresa,Diario,Número,Fecha,Texto,Almacén,Grupo,Cantidad,Delegación,[Forma Venta],[Asiento Automático],Pasillo,Fila,Columna)
		values (@empresa,'_AltaInmov',@Producto,@Fecha,@textoInmovilizado,@Almacen,@grupoproducto,-@cantidad,@DelegacionExtracto,'VAR',1,@Pasillo,@Fila,@Columna)
	if @@error!=0 begin
		raiserror ('No se pudo crear el inmovilizado',16,1)
		rollback transaction
		return -1
	end 	
end 

--select * from PreExtrProducto where diario = '_AltaInmov'

-- contabilizamos el extracto del producto
exec @DevueltoProc = prdExtrProducto @empresa,'_AltaInmov'
if @DevueltoProc < 0 begin
	raiserror('No se han podido dar de baja el producto para crear el inmovilizado',11,1)
	rollback
	return -1
end


-- Una vez dado de baja tenemos que crear el inmovilizado
-- Carlos 31/01/19 aquí venía antes el cálculo del número de inmovilizado
if @@error!=0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end
set @NumInmovilizado=@NumInmovilizado+1


insert into inmovilizados(Empresa,Número,Descripción,Grupo,Delegación,CentroCoste,Amortizable,Estado)
	values (@empresa,@NumInmovilizado,@DescripcionProducto,@grupoInmovilizado,@Delegacion,@centrocoste,1,0)

if @@error!=0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end

-- insertamos el inmovilizado inicial

-- Buscamos las variables
declare @Couta as decimal (5,4)
set @Couta=(select coeficientelineal from gruposinmovilizado where empresa=@Empresa and numero=@grupoInmovilizado)
if @@error!=0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end

-- Insertamos el inmovilizado inicial.
exec @DevueltoProc = prdInsertarInmovilizadoInicial @Empresa, @NumInmovilizado, @Fecha, @ImporteCompra, @Couta, 0, @Fecha
if @DevueltoProc<0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end

-- Hacemos el apunte en contabilidad
declare @CtaInmovilizado as char(10)
set @CtaInmovilizado=(select CtaInmovilizado from gruposinmovilizado where empresa=@Empresa and numero=@grupoInmovilizado)
if @@error!=0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end
declare @CtaTrabajosRealizados as char(10)
set @CtaTrabajosRealizados=(select ctatrabajosrealizados from empresas where numero=@empresa)
if @@error!=0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end
declare @Concepto as char(50)
set @Concepto='Paso de producto ' +ltrim(rtrim(@Producto)) +' a inmovilizado '+ltrim(rtrim(@NumInmovilizado))

insert into precontabilidad (empresa,tipoapunte,tipocuenta,[nº cuenta],concepto,debe,fecha,asiento,diario,delegacion,formaventa,contrapartida,origen)
 	values (@empresa,0,1,@CtaInmovilizado,ltrim(rtrim(@Concepto)),@ImporteCompra,@fecha,1,'_AltaInmov',@DelegacionExtracto,'VAR',@ctaTrabajosRealizados,@empresa)

if @@error!=0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end

--select * from PreContabilidad where diario = '_AltaInmov'

set @Devueltoproc=0
exec @DevueltoProc = prdContabilizar @Empresa,'_AltaInmov'
if @DevueltoProc<0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end


commit transaction

return @NumInmovilizado
