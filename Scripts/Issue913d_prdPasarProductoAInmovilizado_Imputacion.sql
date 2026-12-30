/*
    NestoAPI#913, segunda parte (30/12/26): que el alta de un inmovilizado desde la API deje también en el ASIENTO y en el EXTRACTO DE PRODUCTO
    la delegación del almacén del que sale el aparato, el centro de coste y el departamento (por defecto CA y ADM).

    Por qué: el procedimiento pone en los dos la DelegaciónDefecto de quien lo pide y no pone centro de coste ni departamento. Si alguien de
    Algete inmoviliza un aparato que está en Reina, la ficha dice REI y el asiento, ALG. Con este script, los dos dicen REI.

    Qué hace (se puede lanzar más de una vez): ALTER de prdPasarProductoAInmovilizado con TRES parámetros OPCIONALES más, al final:
    @DelegacionAsiento, @CentroCosteAsiento y @Departamento. Sin ellos, como lo llama Nesto viejo, deja EXACTAMENTE lo mismo que hoy (probado con
    AltaInmovilizadoLocalDbTests.ElScript913d_NoCambiaNadaSinSusParametros). Los permisos no cambian: ALTER conserva el GRANT de Issue913c.

    ANTES, comparar con el que hay en producción (solo lectura). Parte de Scripts/Issue913c_prdPasarProductoAInmovilizado_GrupoYUsuario.sql,
    lanzado el 30/12/26: el texto que devuelva esta consulta tiene que ser el de ese fichero, desde «ALTER PROCEDURE» (allí dirá CREATE) hasta
    «return @NumInmovilizado». Si alguien lo ha cambiado después, NO lo lance: se perdería su cambio.
        SELECT m.uses_ansi_nulls, m.uses_quoted_identifier, o.modify_date, m.definition
        FROM sys.sql_modules m INNER JOIN sys.objects o ON o.object_id = m.object_id WHERE m.object_id = OBJECT_ID('dbo.prdPasarProductoAInmovilizado');
    Los trozos cambiados llevan «Issue913d» o los parámetros nuevos. Si falta Issue913c, este script se para solo y no cambia nada.

    Mientras no se lance: la API crea el inmovilizado como ahora (ficha con su delegación y CA; asiento y extracto con la delegación de quien lo
    pide, sin centro ni departamento) y el ensayo lo avisa.

    Vuelta atrás: lanzar otra vez Issue913c. La API lo nota sola.
    Lanzar como sa en la BD NV.
*/
USE NV;
GO
SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO
IF (SELECT COUNT(*) FROM sys.parameters WHERE object_id = OBJECT_ID('dbo.prdPasarProductoAInmovilizado') AND name IN ('@Grupo', '@UsuarioApi')) <> 2
BEGIN
    RAISERROR('Falta Issue913c (o no existe el procedimiento): no se cambia nada.', 16, 1);
    SET NOEXEC ON;
END
GO
ALTER PROCEDURE [dbo].[prdPasarProductoAInmovilizado] @Empresa as char (3),@Producto as char(15),@Almacen as char(3),@Delegacion as char(3),@CentroCoste as char(3),@Pasillo as char(3),@Fila as char(3),@Columna as char(3),
	-- NestoAPI#913 (30/12/26): opcionales, para la API. Sin ellos (Nesto viejo), todo igual que antes.
	@Grupo as char(3) = NULL, @UsuarioApi as varchar(30) = NULL,
	-- NestoAPI#913, segunda parte (Issue913d): opcionales, la imputación del extracto de producto y del asiento. Sin ellos, todo igual que antes.
	@DelegacionAsiento as char(3) = NULL, @CentroCosteAsiento as char(3) = NULL, @Departamento as char(3) = NULL  AS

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
-- NestoAPI#913: el grupo de amortización elegido (con su cuenta y su coeficiente, que se leen más abajo)
if @Grupo is not null begin
	if not exists (select * from gruposinmovilizado where empresa=@Empresa and numero=@Grupo and CtaInmovilizado is not null and coeficientelineal is not null) begin
		raiserror ('El grupo de inmovilizado no existe o no tiene cuenta o coeficiente',16,1)
		return -1
	end
	set @grupoInmovilizado = @Grupo
end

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
-- NestoAPI#913: la persona que lo pide (la API se conecta con la cuenta del servidor)
if @UsuarioApi is not null
	set @Usuario = stuff(@UsuarioApi,1,patindex('%\%',@UsuarioApi),'')
set @DelegacionExtracto = (select valor from ParámetrosUsuario where empresa = @Empresa and Clave = 'DelegaciónDefecto' and usuario = @Usuario)
-- NestoAPI#913: por la API, si la persona no tiene DelegaciónDefecto, la del inmovilizado
if @UsuarioApi is not null and @DelegacionExtracto is null
	set @DelegacionExtracto = @Delegacion
-- NestoAPI#913 (Issue913d): la que se indique (la del almacén del que sale) manda sobre la DelegaciónDefecto de quien lo pide
if @DelegacionAsiento is not null
	set @DelegacionExtracto = @DelegacionAsiento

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
	if @CentroCosteAsiento is null and @Departamento is null
		insert into preextrproducto (Empresa,Diario,Número,Fecha,Texto,Almacén,Grupo,Cantidad,Delegación,[Forma Venta],[Asiento Automático])
			values (@empresa,'_AltaInmov',@Producto,@Fecha,@textoInmovilizado,@Almacen,@grupoproducto,-@cantidad,@DelegacionExtracto,'VAR',1)
	else -- NestoAPI#913 (Issue913d)
		insert into preextrproducto (Empresa,Diario,Número,Fecha,Texto,Almacén,Grupo,Cantidad,Delegación,[Forma Venta],[Asiento Automático],CentroCoste,Departamento)
			values (@empresa,'_AltaInmov',@Producto,@Fecha,@textoInmovilizado,@Almacen,@grupoproducto,-@cantidad,@DelegacionExtracto,'VAR',1,@CentroCosteAsiento,@Departamento)
	if @@error!=0 begin
		raiserror ('No se pudo crear el inmovilizado',16,1)
		rollback transaction
		return -1
	end 	

end else begin
	if @CentroCosteAsiento is null and @Departamento is null
		insert into preextrproducto (Empresa,Diario,Número,Fecha,Texto,Almacén,Grupo,Cantidad,Delegación,[Forma Venta],[Asiento Automático],Pasillo,Fila,Columna)
			values (@empresa,'_AltaInmov',@Producto,@Fecha,@textoInmovilizado,@Almacen,@grupoproducto,-@cantidad,@DelegacionExtracto,'VAR',1,@Pasillo,@Fila,@Columna)
	else -- NestoAPI#913 (Issue913d)
		insert into preextrproducto (Empresa,Diario,Número,Fecha,Texto,Almacén,Grupo,Cantidad,Delegación,[Forma Venta],[Asiento Automático],Pasillo,Fila,Columna,CentroCoste,Departamento)
			values (@empresa,'_AltaInmov',@Producto,@Fecha,@textoInmovilizado,@Almacen,@grupoproducto,-@cantidad,@DelegacionExtracto,'VAR',1,@Pasillo,@Fila,@Columna,@CentroCosteAsiento,@Departamento)
	if @@error!=0 begin
		raiserror ('No se pudo crear el inmovilizado',16,1)
		rollback transaction
		return -1
	end 	
end 

--select * from PreExtrProducto where diario = '_AltaInmov'

-- contabilizamos el extracto del producto
if @UsuarioApi is null
	exec @DevueltoProc = prdExtrProducto @empresa,'_AltaInmov'
else
	exec @DevueltoProc = prdExtrProducto @empresa,'_AltaInmov',@UsuarioApi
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

if @CentroCosteAsiento is null and @Departamento is null
	insert into precontabilidad (empresa,tipoapunte,tipocuenta,[nº cuenta],concepto,debe,fecha,asiento,diario,delegacion,formaventa,contrapartida,origen)
	 	values (@empresa,0,1,@CtaInmovilizado,ltrim(rtrim(@Concepto)),@ImporteCompra,@fecha,1,'_AltaInmov',@DelegacionExtracto,'VAR',@ctaTrabajosRealizados,@empresa)
else -- NestoAPI#913 (Issue913d)
	insert into precontabilidad (empresa,tipoapunte,tipocuenta,[nº cuenta],concepto,debe,fecha,asiento,diario,delegacion,formaventa,contrapartida,origen,centrocoste,departamento)
	 	values (@empresa,0,1,@CtaInmovilizado,ltrim(rtrim(@Concepto)),@ImporteCompra,@fecha,1,'_AltaInmov',@DelegacionExtracto,'VAR',@ctaTrabajosRealizados,@empresa,@CentroCosteAsiento,@Departamento)

if @@error!=0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end

--select * from PreContabilidad where diario = '_AltaInmov'

set @Devueltoproc=0
-- NestoAPI#913: con la cuenta del servidor y sin usuario, prdFechaEsVálida rechaza la fecha
if @UsuarioApi is null
	exec @DevueltoProc = prdContabilizar @Empresa,'_AltaInmov'
else
	exec @DevueltoProc = prdContabilizar @Empresa,'_AltaInmov',@UsuarioApi
if @DevueltoProc<0 begin
	raiserror('No se han podido crear el inmovilizado',11,1)
	rollback
	return -1
end


commit transaction

return @NumInmovilizado
GO
-- Comprobación: los trece parámetros
SELECT p.parameter_id AS Orden, p.name AS Parametro FROM sys.parameters p WHERE p.object_id = OBJECT_ID('dbo.prdPasarProductoAInmovilizado') ORDER BY p.parameter_id;
GO
SET NOEXEC OFF;
GO
