/**************************************************************************************************************
 * Contabilizar										*
 * ------------------										*
 * Este procedimiento pasa los registros de PreContabilidad a Contabilidad y ExtractoCliente	*
 *											*
 * Carlos Adrián Martínez (31/10/01)							*
 **************************************************************************************************************/
CREATE PROCEDURE [dbo].[prdContabilizar] @Empresa char(3),@Diario char(10), @Usuario varchar(30) = NULL AS

/*
if SYSTEM_USER like '%carlos%' begin
	--select * from PreContabilidad where diario = @diario and empresa = @Empresa
	raiserror('Este es el texto del error que quiero mostrar',11,1)
	return -1 -- sale del procedimiento con error
end
*/

-- Ver si el diario es de caja o normal
-- [CARLOS] 25/07/02
declare @SóloLiquidado as bit -- para saber si hay que contabilizar todas las líneas del diario o sólo las liquidadas
declare @Predefinido as bit -- David para saber si hay que borrar el diario de precontabilidad o no 
declare @Estado as smallint
declare @Sistema as bit -- Carlos 21/12/23
select	@SóloLiquidado = Caja,
		@Predefinido = Predefinido,
		@Estado=estado, 
		@Sistema = Sistema 
from Diarios 
where Empresa = @Empresa and Número = @Diario

-- Comprobamos que el diario no esta anulado -- David Sanchez 28/05/03
if @estado<0 begin
	raiserror('Esta intentando contabilizar en un diario anulado',11,1)
	return -1 -- sale del procedimiento con error
end

-- Carlos 27/12/23: si no pasan el parámetro usuario ponemos el del sistema
if @Usuario is null OR CHARINDEX('$', SUSER_NAME()) = 0 begin
	set @Usuario = SYSTEM_USER
end

-- Carlos 10/11/21: creamos una tabla temporal con la PreContabilidad para refactorizar
select *
into #PreContabilidad
from PreContabilidad
where Empresa = @Empresa and Diario = @Diario and not ((Debe = 0 and Haber = 0) and TipoCuenta = 1)
if @SóloLiquidado = 1 begin
  delete #PreContabilidad where CajaLiquidada = 0
end

-- Carlos 23/11/21: si no hay nada que contabilizar, salimos directamente
if not exists (select * from #PreContabilidad) 
	return 0


-- Carlos 21/12/23. Para que coja el usuario que haya en la PreContabilidad cuando contabilizamos diarios de sistema (por NestoAPI)
if @Sistema = 0 begin
	--ALTER TABLE #PreContabilidad
	--ALTER COLUMN Usuario VARCHAR(30) NULL;
	update #PreContabilidad set Usuario = @Usuario
end

-- David Sanchez Lopez 07/07//03
-- tenemos que ver si hay algun gasto  sin centro de coste
-- Para ello nos vamos a ver la tabla campos necesarios 
-- y si hay alguna formula para centro de coste lo comprobamos
-- david SAnchez Se comprueba si el diaro no es de cierre ni regularizacion 28/02/04
-- Carlos 10/11/21 refactorizo
if @diario<>'_ASIENTCIE' and @diario<>'_ASIENTREG' begin
	declare @FormulaCentroCoste as varchar(500)
	declare @FormulaContrapartida as varchar(500)
	declare @FormulaCentroCosteEjecutar as varchar(500)
	set @FormulaCentroCoste=(select formula from camposnecesarios where centrocoste=1)
	if @FormulaCentroCoste is not null begin -- si no es nulo es que hay alguna formula
		set @FormulaContrapartida=replace(@FormulaCentroCoste,'[nº cuenta]','contrapartida')
		set @FormulaCentroCosteEjecutar='if exists (select * from #PreContabilidad where tipocuenta=1 and (centrocoste is null or delegacion is null or departamento is null) and '  
		+ '('+ ltrim(rtrim(@FormulaCentroCoste))+ ' or '+ltrim(rtrim(@FormulaContrapartida)) + ')' +
		') begin raiserror(''Está intentando contabilizar un gasto sin centro de coste, delegación o departamento'',16,1) with nowait  end'
		EXEC (@FormulaCentroCosteEjecutar)
		if @@error!=0 begin
			return -4 -- sale del procedimiento con error (el raiseerror está en el SQL dinámico)
		end
	end
end

-- david sanchez 10/09/03.. Miramos a ver si esta contabilizando a un centro de coste anulado
-- Carlos 10/11/21 refactorizo
if exists (
	select *
	FROM #PreContabilidad AS P INNER JOIN centrosCoste AS C
	ON P.Empresa=C.Empresa AND P.Centrocoste=C.Numero
	WHERE C.Estado<0 AND P.CentroCoste IS NOT NULL
) begin
	 -- Si devuelve algo es que existe un centro de coste nulo con una cuenta de gastos
	raiserror('Esta intentando contabilizar en un centro de coste con estado nulo',16,1)
	return -9 -- sale del procedimiento con error
end 


-- Comprobar que todos los asientos estén cuadrados
--print 'Comprobando asientos ...'


-- Carlos 10/11/21 Refactorizo
declare @Exito bit -- Para saber si se han insertado las filas
declare @SaldoAsiento money,@AsientoAnterior int,@Asiento int, @ImporteApunte money,@Contrapartida char(10), @FechaAsiento as datetime, @FechaAsientoAnterior as datetime
set @Exito = 0
set @SaldoAsiento = 0
set @ImporteApunte = 0
set @AsientoAnterior = -1
set @Asiento = 0
set @Contrapartida = null
-- David Sanchez 03/04/03... Comprueba las fechas
-- Para ello comprobamos que la fecha maxima o la ficha minima del diario coincida
declare @FechaEsVálida as int 
declare @FechaMaxima as datetime
declare @FechaMinima as datetime

-- Carlos 10/11/21 refactorizo
set @fechaminima=(select min(fecha) as fecha from #PreContabilidad)
set @fechaMaxima=(select max(fecha) as fecha from #PreContabilidad)

exec @FechaEsVálida = prdFechaEsVálida @Empresa, @FechaMinima, 1, @Usuario --Contabilizar
if @FechaEsVálida<>1 begin
	declare @FechaMinimaText varchar(30) = CONVERT(VARCHAR, @FechaMinima, 103)
	raiserror('Fecha %s no permitida (anterior a la permitida) para %s',11,1, @FechaMinimaText, @Usuario)
	return -5 -- sale del procedimiento con error
end else begin -- Si vale comprobamos la fecha maxima
	exec @FechaEsVálida = prdFechaEsVálida @Empresa, @FechaMaxima, 1, @Usuario --Contabilizar
	if @FechaEsVálida<>1 begin
		declare @FechaMaximaText varchar(30) = CONVERT(VARCHAR, @FechaMaxima, 103)
		raiserror('Fecha %s no permitida (posterior a la permitida) para %s',11,1, @FechaMaximaText, @Usuario)
		return -5 -- sale del procedimiento con error
	end 
end
-----------------------------------------------
---------------------------------------------- DAVID SANCHEZ LOPEZ 24/07/03 ----------------------------------------------------------
---------------------------------------------- COMPROBAMOS LAS FECHAS PARA LAS CUENTAS DE BANCO ------------
set @fechaminima=null
set @fechamaxima=null
-- Carlos 10/11/21 refactorizo
set @fechaminima=(select min(fecha) as fecha from #PreContabilidad where tipocuenta=1 and  ( [nº cuenta] like '572%'  or contrapartida like '572%' )  )
set @fechaMaxima=(select max(fecha) as fecha from #PreContabilidad where tipocuenta=1 and  ( [nº cuenta] like '572%'  or contrapartida like '572%' )  )

-- tendremos que ver si la fecha es nula no no q es si hay asientos de banco
if @fechaminima is not null begin
--Primero miramos la fecha minima
	if @Diario<>'_AsientReg' and @Diario <> '_AsientCie' begin
		exec @FechaEsVálida = prdFechaEsVálida @Empresa, @FechaMinima, 6, @Usuario --- banco
		
		if @FechaEsVálida<>1 begin
			--select *  from  precontabilidad where  Empresa = @Empresa and Diario = @Diario 
			declare @FechaMinimaBancoText varchar(30) = CONVERT(VARCHAR, @fechaMinima, 103)
			raiserror('Fecha %s no permitida en la cuenta de banco para %s',11,1, @FechaMinimaBancoText, @Usuario) 
			return -6 -- sale del procedimiento con error
		end else begin -- Si vale comprobamos la fecha maxima
			exec @FechaEsVálida = prdFechaEsVálida @Empresa, @FechaMaxima, 6, @Usuario --- banco
			if @FechaEsVálida<>1 begin
				declare @FechaMaximaBancoText varchar(30) = CONVERT(VARCHAR, @fechaMinima, 103)
				--select *  from  precontabilidad where  Empresa = @Empresa and Diario = @Diario 
				raiserror('Fecha %s no permitida en la cuenta de banco para el usuario %s',11,1, @FechaMaximaBancoText, @Usuario)
				return -6 -- sale del procedimiento con error
			end 
		end
	end
end
-------------------------------------------------------------------------------------------------------------------------------------------------------------------------
----------------------DAVID SANCHEZ LOPEZ 25/07/03   COMPROBAMOS PARA LOS PAGARES --------------------
-------------------------------------  COMPROBAREMOS LAS FECHAS DE VTO ----------------------------------------------------------
-- primero miramos si la empresa tiene pagare
declare @Pagare as char(3)
set @Pagare=(select formapagopagare from empresas where número=@empresa)
if @pagare is not null begin
	-- Carlos 10/11/21 refactorizo
	set @fechaminima=(select min(fechavto) as fecha from #PreContabilidad where TipoApunte=3 and TipoCuenta=3 and formaPago=@pagare )
	set @fechaMaxima=(select max(fechavto) as fecha from #PreContabilidad where TipoApunte=3 and TipoCuenta=3 and formaPago=@pagare )
	-- tendremos que ver si la fecha es nula no no q es si hay asientos de banco
	if @fechaminima is not null begin
		--Primero miramos la fecha minima
		exec @FechaEsVálida = prdFechaEsVálida @Empresa, @FechaMinima, 7, @Usuario -- pagare
		if @FechaEsVálida<>1 begin
			raiserror('Fecha no permitida en el pagaré',11,1)
			return -7 -- sale del procedimiento con error
		end else begin -- Si vale comprobamos la fecha maxima	
			exec @FechaEsVálida = prdFechaEsVálida @Empresa, @FechaMaxima, 7, @Usuario -- pagare
			if @FechaEsVálida<>1 begin
				raiserror('Fecha no permitida en el pagaré',11,1)
				return -7 -- sale del procedimiento con error
			end 
		end
	end
end
------------------------------------------------------------------------------------------------------------------------------------------------------------------------
----------- -------------------------------------------------------------------------------------------------------------------------------------------------------------

-- Carlos 10/11/21: refactorizo para quitar el cursor al comprobar si hay asientos descuadrados y fechas diferentes
declare @asientoDescuadradoError int
declare @descuadreAsiento money
select top 1 @asientoDescuadradoError = Asiento, @descuadreAsiento = SUM(importeapunte) 
	from #PreContabilidad 
	where asiento is not null and ISNULL(contrapartida,'') = ''  
	group by diario, asiento 
	having sum(importeapunte) != 0
if @asientoDescuadradoError is not null begin
	declare @textoError varchar(150) = 'El Asiento '+cast(@asientoDescuadradoError as varchar(30))+' está descuadrado en ' +convert(varchar(30), @descuadreAsiento, 1)+ ' euros'
	raiserror(@textoError,11,1)
	return -1
end

declare @asientoFechasDiferentes int
select top 1 @asientoFechasDiferentes = Asiento from (
	select Diario, Asiento, Fecha
	from #PreContabilidad 
	group by diario, Asiento, Fecha
) as a
group by Diario, Asiento
having COUNT(*)>1
if @asientoFechasDiferentes is not null begin
	raiserror('El Asiento %d tiene diferentes fechas.',11,1,@asientoFechasDiferentes)
	return -1
end

-- Busca la longitud de las cuentas en esa empresa
-- Carlos Adrián Martínez - 29/05/02 -> Refactorizado 09/11/21
declare @LongitudCuenta as tinyint
select @LongitudCuenta = [longitudcuenta] from empresas where número=@empresa
-- Pasa los registros a Contabilidad
-- Carlos 10/11/21 refactorizo
declare crsPreContab cursor local fast_forward for select [nº cuenta],contacto,concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipocuenta,tipoapunte,delegación,formaventa,fechavto,formapago,importeiva,[iva cliente/prov],[iva producto],efecto,Vendedor,Contrapartida,[Nº Remesa],Liquidado,CCC,Ruta, NºDocumentoProv, Origen,centrocoste,departamento,fechaProveedor from #PreContabilidad order by asiento

open crsPreContab
declare @NumCta char(10),@Contacto char(3),@Concepto char(50),@Fecha datetime,@AsientoAuto bit,@NumDocumento char(10),@TipoCuenta char(3),@TipoApunte char(3),@CtaContable char(10),
	@Delegación char(3),@FormaVenta char(3),@FechaVto datetime,@FormaPago char(3),@GrupoCliente char(3),@CIF varchar(9),@debe money,@haber money,@ImporteIVA money,
	@CtaIVA char(10),@IVAClienteProv char(3),@IVAProducto char(3),@Efecto char(3),@Vendedor char(3),@Remesa int,@Liquidado int,@CCC as char(3),@Ruta as char(3),@NumDocProv char(20), @Origen char(3), @DevuelveLiquidado as int,@CentroCoste as char(3),@Departamento as char(3),@FechaProveedor as datetime
fetch next from crsPreContab into @NumCta,@Contacto,@Concepto,@debe,@haber,@fecha,@Asiento,@AsientoAuto,@NumDocumento,@TipoCuenta,@TipoApunte,@Delegación,@FormaVenta,@FechaVto,@FormaPago,@ImporteIVA,@IvaClienteProv,@IvaProducto,@Efecto,@Vendedor,@Contrapartida,@Remesa,@Liquidado,@CCC,@Ruta,@NumDocProv, @Origen,@CentroCoste,@Departamento,@FechaProveedor -- al añadir algo hay que añadirlo en el fetch de abajo también
set @AsientoAnterior = @asiento

declare @CuentaEsVálida int -- para usar el prdCuentaEsVálida [CARLOS] 03/07/02
-- COMIENZO TRANSACCIÓN --------------------------------------------------------------------------------------------------------------------------------------------------------------
begin transaction
-- Carlos Adrián Martínez: ahora buscamos en la tabla ContadoresEmpresa
declare @UltAsiento int
update ContadoresEmpresa
    set @UltAsiento = UltAsientoContable,
        UltAsientoContable = UltAsientoContable + 1
    where Empresa = @empresa
if @@error != 0 or @@rowcount = 0 begin
    raiserror('No se ha podido actualizar el último asiento en ContadoresEmpresa',16,1)
    rollback
    close crsPreContab
    deallocate crsPreContab
    return(-2)
end
while @@fetch_status = 0 begin
	set @Debe=round(@Debe,2)
	set @Haber=round(@Haber,2)
--	print 'Otro asiento más. ' + str(@Asiento) + 'c: ' + @contrapartida
	if @AsientoAnterior != @asiento begin
		update ContadoresEmpresa
		   set @UltAsiento = UltAsientoContable,
			   UltAsientoContable = UltAsientoContable + 1
		 where Empresa = @empresa
		if @@error != 0 or @@rowcount = 0 begin
			raiserror('No se ha podido actualizar el último asiento en ContadoresEmpresa',16,1)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return(-2)
		end
	end
	-- Dependiendo del TipoCuenta hago diferentes operaciones
	if @TipoCuenta = 1 begin -- *** C U E N T A     C O N T A B L E ***
		set @CtaContable = @NumCta
		-- Comprueba que la cuenta sea auxiliar
		-- Carlos Adrián Martínez 29/05/02
		if (len(rtrim(ltrim(@CtaContable)))<>@LongitudCuenta)  or
			((len(rtrim(ltrim(@Contrapartida)))<>@LongitudCuenta) and (@Contrapartida is not null))
		begin			
			raiserror('No se puede contabilizar a una cuenta de mayor',16,1)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return(-2)
		end
		if @diario<>'_ASIENTCIE' and @diario<>'_ASIENTREG' begin
			exec @CuentaEsVálida = prdCuentaEsVálida @Empresa,@CtaContable,@AsientoAuto
			if @CuentaEsVálida <>1 begin
				raiserror('Cuenta %s no es válida',16,1,@CtaContable)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
		end 
		insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,centroCoste,departamento, Usuario)
			values (@Empresa,@CtaContable,@Concepto,@debe,@haber,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@Diario,@Origen,@CentroCoste,@departamento, @Usuario)
		if @@error = 0
			set @Exito = 1
		else begin
			raiserror('No se ha podido insertar el apunte en contabilidad',16,1)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return(-2)
		end
		if @ImporteIVA != 0 begin
			exec @CuentaEsVálida = prdCuentaEsVálida @Empresa,@CtaIVA,@AsientoAuto
			if @CuentaEsVálida <>1 begin
				raiserror('Cuenta %s no es válida',16,1,@CtaIVA)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
			select @CtaIVA = ctarepercutido from parámetrosIVA where [iva cliente/prov] = @ivaclienteprov and [iva producto] = @ivaproducto
			if @ImporteIVA < 0
				insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,centroCoste,departamento, Usuario)
					values (@Empresa,@CtaIVA,@Concepto,0,-@ImporteIVA,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@Diario, @Origen,@CentroCoste,@departamento, @Usuario)
			else
				insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,centrocoste,departamento, Usuario)
					values (@Empresa,@CtaIVA,@Concepto,@ImporteIVA,0,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@diario, @Origen,@CentroCoste,@departamento, @Usuario)
			if @@error = 0
				set @Exito = 1
			else begin
				raiserror('No se ha podido insertar el apunte en contabilidad',16,1)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
		end
	end else if @TipoCuenta = 2 begin -- *** C L I E N T E ***
		-- Carlos 19/11/21: no permitimos el concepto por defecto
		if exists (
			select * 
			from Clientes c inner join #PreContabilidad p
			on p.TipoCuenta = '2' and c.Empresa = p.Empresa and c.[Nº Cliente] = p.[Nº Cuenta] and c.Contacto = p.Contacto 
			where c.Nombre = p.Concepto
		) begin
			raiserror('En los apuntes de clientes no se puede dejar el concepto por defecto',16,1)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return(-2)
		end
		-- Dependiendo del TipoApunte hago diferentes operaciones
		if @TipoApunte <= 1 begin -- Factura
			select @GrupoCliente = Grupo,@CIF = [CIF/NIF] from Clientes where empresa = @Empresa and [nº cliente] = @NumCta
			select @CtaContable = CtaVentas from GruposCliente where empresa = @Empresa and número = @GrupoCliente
			exec @CuentaEsVálida = prdCuentaEsVálida @Empresa,@CtaContable,@AsientoAuto
			if @CuentaEsVálida <>1 begin
				raiserror('Cuenta %s no es válida',16,1,@CtaContable)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
			insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,CentroCoste,departamento, Usuario) 
					values (@Empresa,@CtaContable,@Concepto,@debe,@haber,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@Diario, @Origen,@CentroCoste,@departamento, @Usuario)
			if @@error = 0
				set @Exito = 1
			else begin
				raiserror('No se ha podido insertar el apunte de factura en contabilidad',16,1)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end			
			insert into ExtractoCliente (Empresa,Asiento,Número,Contacto,Fecha,TipoApunte,[Nº Documento],Concepto,Importe,ImportePdte,Delegación,FormaVenta,Vendedor,FechaVto,FormaPago,[CIF/NIF],CCC,Ruta,Origen, Usuario) 
					values(@empresa,@UltAsiento+1,@NumCta,@Contacto,@fecha,@tipoapunte,@NumDocumento,@Concepto,@debe-@haber,@debe-@haber,@Delegación,@FormaVenta,@Vendedor,@FechaVto,@FormaPago,@CIF,@CCC,@Ruta,@Origen, @Usuario)
			if @@error = 0
				set @Exito = 1
			else begin
				raiserror('No se ha podido insertar el apunte de factura en el extracto del cliente',16,1)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
		end else if @TipoApunte = 2 begin -- Cartera
			select @GrupoCliente = Grupo,@CIF = [CIF/NIF] from Clientes where Empresa = @empresa and [nº cliente] = @NumCta
			select @CtaContable = CtaCartera from GruposCliente where empresa = @Empresa and número = @GrupoCliente
			exec @CuentaEsVálida = prdCuentaEsVálida @Empresa,@CtaContable,@AsientoAuto
			if @CuentaEsVálida <>1 begin
				raiserror('Cuenta %s no es válida',16,1,@CtaContable)
				rollback
				close crsPreContab

				deallocate crsPreContab
				return(-2)
			end
			insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,CentroCoste,departamento, Usuario) 
				values (@Empresa,@CtaContable,@Concepto,@debe,@haber,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@Diario, @Origen,@CentroCoste,@departamento, @Usuario)
			if @@error = 0
				set @Exito = 1
			else begin
				raiserror('No se ha podido insertar el apunte de cartera en contabilidad',16,1)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
			insert into ExtractoCliente (Empresa,Asiento,Número,Contacto,Fecha,TipoApunte,[Nº Documento],Concepto,Importe,ImportePdte,Delegación,FormaVenta,Vendedor,FechaVto,FormaPago,[CIF/NIF],efecto,CCC,Ruta, Origen, Usuario) 
					values(@empresa,@UltAsiento+1,@NumCta,@Contacto,@fecha,@tipoapunte,@NumDocumento,@Concepto,@debe-@haber,@debe-@haber,@Delegación,@FormaVenta,@Vendedor,@FechaVto,@FormaPago,@CIF,@efecto,@CCC,@Ruta, @Origen, @Usuario)
			if @@error = 0
				set @Exito = 1
			else begin
				raiserror('No se ha podido insertar el apunte de cartera en el extracto del cliente. Cliente %s',16,1,@NumCta)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
		end else if @TipoApunte = 3 begin -- Pago
--			print 'C: '+str(@NumCta)
			select @GrupoCliente = Grupo,@CIF = [CIF/NIF] from Clientes where Empresa = @empresa and [nº cliente] = @NumCta
--			print 'E: '+@empresa
--			print 'G: '+@Grupocliente
			select @CtaContable = CtaCartera from GruposCliente where empresa = @Empresa and número = @GrupoCliente
			exec @CuentaEsVálida = prdCuentaEsVálida @Empresa,@CtaContable,@AsientoAuto
			if @CuentaEsVálida <>1 begin
				raiserror('Cuenta %s no es válida',16,1,@CtaContable)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
			insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,CentroCoste,departamento, Usuario) 
				values (@Empresa,@CtaContable,@Concepto,@debe,@haber,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@diario, @Origen,@CentroCoste,@departamento, @Usuario)
			if @@error = 0
				set @Exito = 1
			else begin
				raiserror('No se ha podido insertar el apunte de pago en contabilidad',16,1)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
			insert into ExtractoCliente (Empresa,Asiento,Número,Contacto,Fecha,TipoApunte,[Nº Documento],Concepto,Importe,ImportePdte,Delegación,FormaVenta,Vendedor,FechaVto,FormaPago,[CIF/NIF],efecto,CCC,Remesa,Ruta, Origen, Usuario) 
					values(@empresa,@UltAsiento+1,@NumCta,@Contacto,@fecha,@tipoapunte,@NumDocumento,@Concepto,@debe-@haber,@debe-@haber,@Delegación,@FormaVenta,@Vendedor,@FechaVto,@FormaPago,@CIF,@efecto,@CCC,@Remesa,@Ruta, @Origen, @Usuario)
			if @@error = 0
				set @Exito = 1
			else begin
				raiserror('No se ha podido insertar el apunte de pago en el extracto del cliente',16,1)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
		end else if @TipoApunte = 4 begin -- Impagado
			select @GrupoCliente = Grupo,@CIF = [CIF/NIF] from Clientes where Empresa = @empresa and [nº cliente] = @NumCta
			select @CtaContable = CtaImpagados from GruposCliente where empresa = @Empresa and número = @GrupoCliente
			exec @CuentaEsVálida = prdCuentaEsVálida @Empresa,@CtaContable,@AsientoAuto
			if @CuentaEsVálida <>1 begin
				raiserror('Cuenta %s no es válida',16,1,@CtaContable)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
			insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,CentroCoste,departamento, Usuario) 
				values (@Empresa,@CtaContable,@Concepto,@debe,@haber,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@Diario, @Origen,@CentroCoste,@departamento, @Usuario)
			if @@error = 0
				set @Exito = 1
			else begin
				raiserror('No se ha podido insertar el apunte de impagado en contabilidad',16,1)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
			insert into ExtractoCliente (Empresa,Asiento,Número,Contacto,Fecha,TipoApunte,[Nº Documento],Concepto,Importe,ImportePdte,Delegación,FormaVenta,Vendedor,FechaVto,FormaPago,[CIF/NIF],efecto,CCC,Ruta, Origen, Usuario) 
					values(@empresa,@UltAsiento+1,@NumCta,@Contacto,@fecha,@tipoapunte,@NumDocumento,@Concepto,@debe-@haber,@debe-@haber,@Delegación,@FormaVenta,@Vendedor,@FechaVto,@FormaPago,@CIF,@efecto,@CCC,@Ruta, @Origen, @Usuario)
			if @@error = 0
				set @Exito = 1
			else begin
				raiserror('No se ha podido insertar el apunte de impagado en el extracto del cliente. Cliente %s',16,1,@NumCta)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
		end else begin
			raiserror('Tipo de apunte %d no reconocido',16,1,@TipoApunte)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return -1
		end
		if isnull(@Liquidado,0) != 0 begin
			exec @DevuelveLiquidado = prdLiquidar @Empresa, @@Identity, @Liquidado, @Usuario
			if @DevuelveLiquidado < 0 begin
				raiserror('No se ha podido liquidar el movimiento del extracto del cliente. Cliente %s',16,1,@NumCta)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-10)
			end
		end
	end else if @TipoCuenta = 3 begin -- *** P R O V E E D O R ***
		declare @NombreTipoApunte varchar(50)
		declare @GrupoProveedor char(3)
		select @GrupoProveedor = Grupo,@CIF = [CIF/NIF] from Proveedores where empresa = @Empresa and número = @NumCta
		if @TipoApunte > '3' begin
			raiserror('Tipo de apunte %s no reconocido',16,1,@TipoApunte)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return -1
		end
		select @CtaContable = case when @TipoApunte <= '1' then CtaCompras else CtaCartera end
			from GruposProveedor where empresa = @Empresa and número = @GrupoProveedor
		exec @CuentaEsVálida = prdCuentaEsVálida @Empresa,@CtaContable,@AsientoAuto
		if @CuentaEsVálida <>1 begin
			raiserror('Cuenta %s no es válida',16,1,@CtaContable)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return(-2)
		end
		-- Carlos 19/11/21: no permitimos el concepto por defecto
		if exists (
			select * 
			from Proveedores c inner join #PreContabilidad p
			on p.TipoCuenta = '3' and c.Empresa = p.Empresa and c.Número = p.[Nº Cuenta] and c.Contacto = p.Contacto 
			where c.Nombre = p.Concepto
		) begin
			raiserror('En los apuntes de proveedores no se puede dejar el concepto por defecto',16,1)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return(-2)
		end
		-- Carlos 18/11/21: lo pongo así porque antes no se ponían estos campos en el insert de ExtractoProveedor
		if @TipoApunte <= 1 begin -- Factura
			set @Efecto = null
			set @Remesa = null
		end else if @TipoApunte = 2 begin -- Cartera
			set @Remesa = null
		end

		insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,CentroCoste,departamento, Usuario) 
			values (@Empresa,@CtaContable,@Concepto,@debe,@haber,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@diario, @Origen,@CentroCoste,@departamento, @Usuario)
		if @@error = 0
			set @Exito = 1
		else begin
			select @NombreTipoApunte = lower(rtrim(Descripción)) from TiposApunte where Número = @TipoApunte
			raiserror('No se ha podido insertar el apunte de %s en contabilidad',16,1, @NombreTipoApunte)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return(-2)
		end
		insert into ExtractoProveedor (Empresa,Asiento,Número,Contacto,Fecha,TipoApunte,[NºDocumento],Concepto,Importe,ImportePdte,Delegación,FormaVenta,FechaVto,FormaPago,[CIF/NIF],efecto,NºDocumentoProv, Origen,Remesa,FechaProveedor, Usuario) 
				values(@empresa,@UltAsiento+1,@NumCta,@Contacto,@fecha,@tipoapunte,@NumDocumento,@Concepto,@haber-@Debe,@haber-@Debe,@Delegación,@FormaVenta,@FechaVto,@FormaPago,@CIF,@efecto,@NumDocProv, @Origen,@Remesa,@FechaProveedor, @Usuario)
		if @@error = 0
			set @Exito = 1
		else begin
			select @NombreTipoApunte = lower(rtrim(Descripción)) from TiposApunte where Número = @TipoApunte
			raiserror('No se ha podido insertar el apunte de %s en el extracto del Proveedor. Proveedor %s',16, 1, @NombreTipoApunte, @NumCta)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return(-2)
		end
		-- Carlos 22/04/03 -> Liquidación Proveedor
		if isnull(@Liquidado, 0) != 0 begin
			exec @DevuelveLiquidado = prdLiquidarProv @Empresa,@@Identity,@Liquidado
			if @DevuelveLiquidado < 0 begin
				raiserror('No se ha podido liquidar el movimiento del extracto del Proveedor %s',16,1,@NumCta)
				rollback
				close crsPreContab
				deallocate crsPreContab
				return(-2)
			end
		end
	end else begin
		raiserror('Tipo de cuenta %s no reconocido',16,1,@TipoCuenta)
		rollback
		close crsPreContab
		deallocate crsPreContab
		return -1
	end
	set @asientoanterior = @asiento
	-- Escribo Contrapartida
	if (@Contrapartida is not null) and (@Contrapartida != '') begin		
		exec @CuentaEsVálida = prdCuentaEsVálida @Empresa,@Contrapartida,@AsientoAuto
		if @CuentaEsVálida <>1 begin
			raiserror('Cuenta %s no es válida',16,1,@Contrapartida)
			rollback
			close crsPreContab
			deallocate crsPreContab
			return(-2)
		end
		if @debe >= 0 -- Cambio el orden del debe y el haber porque va con el signo cambiado
			insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,CentroCoste,departamento, Usuario) 
				values (@Empresa,@Contrapartida,@Concepto,@haber,@debe+@importeiva,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@Diario, @Origen,@CentroCoste,@departamento, @Usuario)
		else
			insert into contabilidad (Empresa,[nº cuenta],concepto,debe,haber,fecha,asiento,[asiento automático],[nº documento],tipoapunte,delegación,formaventa,diario, Origen,CentroCoste,departamento, Usuario) 
				values (@Empresa,@Contrapartida,@Concepto,@haber-@importeiva,@debe,@fecha,@UltAsiento+1,@AsientoAuto,@numdocumento,@TipoApunte,@Delegación,@FormaVenta,@Diario, @Origen,@CentroCoste,@departamento, @Usuario)		
		if @@error = 0
			set @Exito = 1
		else begin
			raiserror('No se ha podido insertar la contrapartida en contabilidad',16,1)
			rollback
			close crsPreContab			
			deallocate crsPreContab
			return(-2)
		end
	end
fetch next from crsPreContab into @NumCta,@Contacto,@Concepto,@debe,@haber,@fecha,@Asiento,@AsientoAuto,@NumDocumento,@TipoCuenta,@TipoApunte,@Delegación,@FormaVenta,@FechaVto,@FormaPago,@ImporteIVA,@IvaClienteProv,@IvaProducto,@Efecto,@Vendedor,@Contrapartida,@Remesa,@Liquidado,@CCC,@Ruta,@NumDocProv, @Origen,@CentroCoste,@departamento,@FechaProveedor -- al añadir aqui algo hay que hacerlo también arriba
end
close crsPreContab
deallocate crsPreContab
if @Exito = 1 begin
--	print('Aqui borraría')
	if @Predefinido=0 begin
		if @SóloLiquidado = 1
			delete from precontabilidad where empresa = @Empresa and diario = @diario and CajaLiquidada = 1
		else
			delete from precontabilidad where empresa = @Empresa and diario = @diario
		if @@error != 0 begin
			raiserror('No se ha podido eliminar las lineas originales de precontabilidad',16,1,@NumCta)
			rollback
			return(-2)
		end
	end else begin -- si es predefinido dejamos las fechas a nulo David Sanchez 24/09/03... como la fecha no permite nulos le ponemos el principio de los tiempos
		if @SóloLiquidado = 1
			update precontabilidad set fecha=-53690,fechavto=null where  empresa = @Empresa and diario = @diario and CajaLiquidada = 1
		else			
			update precontabilidad set fecha=-53690,fechavto=null where  empresa = @Empresa and diario = @diario
		if @@error != 0 begin
			raiserror('No se ha podido eliminar las lineas originales de precontabilidad',16,1,@NumCta)
			rollback
			return(-2)
		end
	end 
end else begin
	raiserror('No se contabilizó ninguna línea',16,1)
	rollback
	return -2

end
	

commit transaction
-- Fin de la transacción --------------------------------------------------------------------------------------------------
-- Devuelvo el valor del último asiento
return @UltAsiento + 1
