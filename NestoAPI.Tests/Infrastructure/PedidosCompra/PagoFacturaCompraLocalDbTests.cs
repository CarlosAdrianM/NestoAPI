using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.ExtractosProveedor;
using NestoAPI.Infraestructure.PedidosCompra;
using NestoAPI.Models;
using NestoAPI.Models.PedidosCompra;
using NestoAPI.Tests.Infraestructure;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.Entity.Core.EntityClient;
using System.Data.Entity.Core.Metadata.Edm;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NestoAPI.Tests.Infrastructure.PedidosCompra
{
    /// <summary>
    /// NestoAPI#939: el «todo o nada» de la factura de compra pagada por banco o liquidada, contra un SQL Server de verdad (LocalDB; sin ella,
    /// Inconclusive): el NVEntities y los servicios de verdad (pedido, albarán, factura, pago), las tablas del SSDL y prdLiquidarProv COPIADO TAL
    /// CUAL de producción. Son DOBLES los que no están en el repositorio: prdCrearAlbaránCmp, prdCrearFacturaCmp y prdContabilizar (al fallar
    /// hacen RAISERROR + ROLLBACK + RETURN −1, como los de verdad). Lo que hagan los de verdad por dentro NO se prueba aquí.
    /// EF en un AppDomain aparte, como <see cref="CaminosTodoONadaLocalDbTests"/>.
    /// </summary>
    [TestClass]
    public class PagoFacturaCompraLocalDbTests
    {
        private const string SERVIDOR = @"Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30";

        internal static readonly string[] TABLAS = { "ExtractoProveedor", "PreContabilidad", "Bancos", "PlanCuentas", "Proveedores", "CabPedidoCmp",
            "LinPedidoCmp", "CabFacturaCmp", "ContadoresGlobales", "PlazosPago", "GruposProducto", "Empresas", "ParámetrosIVA" };

        internal static readonly string[] OTRAS = { "LiquidacionesProveedores", "GruposProveedor", "EstadosExtracto", "FallosProvocados", "AsientosPrueba", "PedidosCompraAdjuntos", "Modificaciones" };

        private static string baseDatos;
        private static string motivoSinProbar;
        private static AppDomain dominio;
        private static EjecutorPagoFacturaCompraLocalDb ejecutor;

        private static IEnumerable<string> Objetos()
        {
            yield return "CREATE TABLE dbo.FallosProvocados (Que nvarchar(100) NOT NULL)";
            // Como la dejan Scripts/PedidosCompraAdjuntos_FacturasMeta.sql y DocumentosProveedor_Blob.sql
            yield return "CREATE TABLE dbo.PedidosCompraAdjuntos (Id int IDENTITY(1,1) NOT NULL PRIMARY KEY, Empresa char(3) NOT NULL, Pedido int NULL, Nombre nvarchar(200) NOT NULL, TipoContenido varchar(100) NOT NULL, " +
                "Tamano int NOT NULL, Huella char(64) NOT NULL, Contenido varbinary(max) NULL, Origen varchar(20) NOT NULL DEFAULT ('Manual'), NumeroFacturaProveedor nvarchar(50) NULL, Usuario nvarchar(50) NOT NULL, " +
                "Fecha datetime NOT NULL DEFAULT (GETDATE()), Contenedor varchar(63) NULL, RutaBlob varchar(400) NULL, Proveedor varchar(10) NULL, NumeroDocumentoProv nvarchar(50) NULL, FacturaCmp varchar(10) NULL, " +
                "Asiento int NULL, Tipo varchar(20) NULL, Ambito varchar(30) NOT NULL DEFAULT ('Administracion'), CorreoMensajeId nvarchar(400) NULL, Borrado bit NOT NULL DEFAULT (0), BorradoPor nvarchar(50) NULL, " +
                "FechaBorrado datetime NULL, MotivoBorrado nvarchar(300) NULL)";
            yield return "CREATE TABLE dbo.Modificaciones (Id int IDENTITY(1,1) NOT NULL, Tabla nvarchar(50) NOT NULL, Anterior nvarchar(max) NULL, Nuevo nvarchar(max) NULL, Usuario nvarchar(50) NULL)";
            yield return "CREATE TABLE dbo.LiquidacionesProveedores (Empresa char(3) NOT NULL, [Nº Orden] int NOT NULL, [Nº Orden Liq] int NOT NULL, Fecha datetime NOT NULL, Importe money NOT NULL, Asiento int NULL)";
            yield return "CREATE TABLE dbo.GruposProveedor (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, CtaCompras char(10) NULL, CtaCartera char(10) NULL)";
            yield return "CREATE TABLE dbo.EstadosExtracto (Empresa char(3) NOT NULL, [Número] char(3) NOT NULL, [Descripción] varchar(50) NULL, [BloquearLiquidación] bit NOT NULL)";
            yield return "CREATE TABLE dbo.AsientosPrueba (Asiento int IDENTITY(900,1) NOT NULL, Diario char(10) NOT NULL, Cuenta char(10) NOT NULL, Contrapartida char(10) NULL, Debe money NOT NULL, Haber money NOT NULL, Fecha datetime NOT NULL, Usuario varchar(30) NULL)";
            // «LiquidacionesProveedores»: la segunda fila de la liquidación falla (el procedimiento de verdad hace entonces su ROLLBACK)
            yield return @"CREATE TRIGGER dbo.trgPruebaLiquidaciones ON dbo.LiquidacionesProveedores AFTER INSERT AS
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'LiquidacionesProveedores') RAISERROR('Fallo provocado al liquidar', 16, 1)";
            yield return @"CREATE PROCEDURE dbo.[prdCrearAlbaránCmp] @Empresa char(3), @Pedido int, @FechaRecepción datetime, @ImporteMínimo money, @Contabiliza bit, @Usuario char(30) AS
UPDATE dbo.LinPedidoCmp SET Estado = 2 WHERE Empresa = @Empresa AND [Número] = @Pedido
RETURN 5000";
            // Dos vencimientos con el plazo «2P»; si no, uno. La factura, por la base de las líneas.
            yield return @"CREATE PROCEDURE dbo.prdCrearFacturaCmp @Empresa char(3), @Pedido int, @Fecha datetime, @NumFactura char(10), @Usuario char(30) AS
DECLARE @total money, @prov char(10), @doc char(20), @plazo char(10)
SELECT @total = SUM(BaseImponible) FROM dbo.LinPedidoCmp WHERE Empresa = @Empresa AND [Número] = @Pedido
SELECT @prov = [NºProveedor], @doc = [NºDocumentoProv], @plazo = PlazosPago FROM dbo.CabPedidoCmp WHERE Empresa = @Empresa AND [Número] = @Pedido
BEGIN TRANSACTION
INSERT INTO dbo.CabFacturaCmp (Empresa, [Número], Fecha, [NºProveedor], [NºDocumentoProv], Usuario) VALUES (@Empresa, '88130', @Fecha, @prov, @doc, @Usuario)
UPDATE dbo.LinPedidoCmp SET Estado = 4, [NºFactura] = '88130' WHERE Empresa = @Empresa AND [Número] = @Pedido
INSERT INTO dbo.ExtractoProveedor (Empresa, Asiento, [Número], Contacto, Fecha, TipoApunte, [NºDocumento], [NºDocumentoProv], Importe, ImportePdte, [Delegación], FormaVenta, FechaVto, Usuario)
VALUES (@Empresa, 77, @prov, '0', @Fecha, '1', '88130', @doc, @total, 0, 'ALG', 'VAR', @Fecha, @Usuario)
IF @plazo = '2P'
BEGIN
    INSERT INTO dbo.ExtractoProveedor (Empresa, Asiento, [Número], Contacto, Fecha, TipoApunte, [NºDocumento], [NºDocumentoProv], Importe, ImportePdte, [Delegación], FormaVenta, FechaVto, Usuario)
    VALUES (@Empresa, 77, @prov, '0', @Fecha, '2', '88130', @doc, @total / 2, @total / 2, 'ALG', 'VAR', DATEADD(DAY, 60, @Fecha), @Usuario)
    SET @total = @total - @total / 2
END
INSERT INTO dbo.ExtractoProveedor (Empresa, Asiento, [Número], Contacto, Fecha, TipoApunte, [NºDocumento], [NºDocumentoProv], Importe, ImportePdte, [Delegación], FormaVenta, FechaVto, Usuario)
VALUES (@Empresa, 77, @prov, '0', @Fecha, '2', '88130', @doc, @total, @total, 'ALG', 'VAR', DATEADD(DAY, 30, @Fecha), @Usuario)
COMMIT TRANSACTION
RETURN 88130";
            yield return PRD_LIQUIDAR_PROV;
            yield return @"CREATE PROCEDURE dbo.prdContabilizar @Empresa char(3), @Diario char(10), @Usuario char(30) = NULL AS
DECLARE @nuevo int, @liquidado int, @r int = 0, @asiento int
IF EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'prdContabilizar devuelve -1') RETURN -1
BEGIN TRANSACTION
IF @Usuario IS NULL OR EXISTS (SELECT 1 FROM dbo.FallosProvocados WHERE Que = 'prdContabilizar')
BEGIN
    RAISERROR('Fecha no permitida', 11, 1)
    ROLLBACK
    RETURN -1
END
INSERT INTO dbo.AsientosPrueba (Diario, Cuenta, Contrapartida, Debe, Haber, Fecha, Usuario)
SELECT Diario, [Nº Cuenta], Contrapartida, Debe, Haber, Fecha, @Usuario FROM dbo.PreContabilidad WHERE Empresa = @Empresa AND Diario = @Diario
SET @asiento = SCOPE_IDENTITY()
INSERT INTO dbo.ExtractoProveedor (Empresa, Asiento, [Número], Contacto, Fecha, TipoApunte, [NºDocumento], [NºDocumentoProv], Concepto, Importe, ImportePdte, [Delegación], FormaVenta, FechaVto, Usuario)
SELECT Empresa, @asiento, [Nº Cuenta], Contacto, Fecha, TipoApunte, [Nº Documento], [NºDocumentoProv], Concepto, Haber - Debe, Haber - Debe, [Delegación], FormaVenta, FechaVto, @Usuario
FROM dbo.PreContabilidad WHERE Empresa = @Empresa AND Diario = @Diario AND TipoCuenta = '3'
SET @nuevo = SCOPE_IDENTITY()
SELECT @liquidado = Liquidado FROM dbo.PreContabilidad WHERE Empresa = @Empresa AND Diario = @Diario
IF ISNULL(@liquidado, 0) <> 0 EXEC @r = dbo.prdLiquidarProv @Empresa, @nuevo, @liquidado
DELETE FROM dbo.PreContabilidad WHERE Empresa = @Empresa AND Diario = @Diario
COMMIT TRANSACTION
RETURN @asiento";
        }

        /// <summary>prdLiquidarProv de producción (29/12/26), sin tocar una coma.</summary>
        internal const string PRD_LIQUIDAR_PROV = @"/******************************************************************************************************************************************************
* Liquida los importes pendientes entre origen y destino y rellena la tabla liquidaciones con la información correspondiente	*
* [CARLOS] 04/03/02													*
******************************************************************************************************************************************************/
CREATE PROCEDURE prdLiquidarProv @Empresa char(3),@Origen int, @Destino int AS
declare curOrigen cursor for select [ImportePdte],[NºDocumento],Número,TipoApunte,fecha from extractoProveedor where empresa=@Empresa and [nºorden] = @Origen
declare curDestino cursor for select [ImportePdte],[NºDocumento],Número,TipoApunte,fecha from extractoProveedor where empresa=@Empresa and [nºorden] = @Destino
declare @ImpPendienteOrigen as money
declare @ImpPendienteDestino as money
--declare @NumRemesaOrigen as char (10)
--declare @NumRemesaDestino as char(10)
declare @NumDocumentoOrigen as char(10)
declare @NumDocumentoDestino as char(10)
declare @ImporteLiquidación as money -- Para devolver a la tabla LiquidacionesProveedores
declare @Exito as bit -- Para ver si hay que hacer el rollback o no
declare @Asiento as int -- el asiento contable, para poder ponerlo en LiquidacionesProveedores y luego desliquidar
declare @NumProv as char(10) -- número de cliente
declare @NumProvDestino as char(10) -- sólo se usa para comprobar que los dos movimientos sean del mismo cliente
declare @GrupoProv as char(3) -- grupo al que pertenece el cliente
declare @CtaCompras as char(10) -- la cuenta contable a la que vuelca sus movimientos este cliente (sale del grupo cliente)
declare @CtaCartera as char(10) -- la cuenta a la que vuelca la cartera de este cliente (sale del grupo cliente)
--declare @CtaImpagados as char(10) -- [CARLOS] 24/06/02 Cuenta de impagados del cliente
declare @CtaOrigen as char(10) -- [CARLOS] 24/06/02. Se usan CtaOrigen y CtaDestino para copiar la CtaCartera, CtaVentas o CtaImpagado que harán
declare @CtaDestino as char(10) 					-- de origen y destino, dependiendo del TipoApunte.
declare @CtaIntercambio as char(10) -- [Carlos] 25/06/02 Para usar como variable intermedia si @TipoApunteOrigen > @TipoApunteDestino
declare @Fecha as datetime
declare @FechaOrigen as datetime -- David Sanchez... 03/02/06...
declare @FechaDestino as datetime
declare @TipoApunteOrigen as tinyint -- Para saber si hay que hacer apunte contable (la cartera no genera apunte contable)
declare @TipoApunteDestino as tinyint -- Para saber si hay que hacer apunte contable (la cartera no genera apunte contable)
declare @blnCambiarOrden as int -- [CARLOS] 25/06/02 Booleana que nos indica si debemos intercambiar entre CtaOrigen y CtaDestino
/*
if @empresa = 4
	return 1
*/
-- Inicializo las variables
set @Exito = 1 -- 1 = Exito; 0 = Fallo.

-- Abro los cursores
open curOrigen
open curDestino
-- Cargo datos en los cursores Origen y Destino
fetch from curOrigen into @ImpPendienteOrigen,@NumDocumentoOrigen,@NumProv,@TipoApunteOrigen,@FechaOrigen
if @@error!=0 begin
	raiserror('No se encuentra el movimiento origen',1,1)
	set @Exito = 0
	goto Fin
end
fetch from curDestino into @ImpPendienteDestino,@NumDocumentoDestino,@NumProvDestino,@TipoApunteDestino,@FechaDestino
if @@error!=0 begin
	raiserror('No se encuentra el movimiento destino',1,1)
	set @Exito = 0
	goto Fin
end

-- David Sanchez... 03/02/05... cogemos la fecha mayor de los dos asientos
if @FechaOrigen>=@FechaDestino begin
	set @Fecha=@FechaOrigen
end else begin
	set @Fecha=@FechaDestino
end
-- Compruebo que los dos movimientos sean del mismo cliente
if @NumProvDestino != @NumProv begin
	raiserror('Los dos movimientos deben ser del mismo cliente',11,1)
	set @Exito = 0
	goto Fin
end
if @ImpPendienteOrigen * @ImpPendienteDestino >= 0 begin -- Compruebo que tengan signos diferentes
	raiserror('Importes con mismo signo o importe 0',1,1)
	set @Exito = 0
	goto Fin
end
/*
if @NumRemesaOrigen<>'' and @NumRemesaDestino<>'' begin -- Compruebo que al menos uno de los movimientos no esté remesado
	raiserror('Ambos movimientos están ya remesados',1,1)
	set @Exito = 0
	goto Fin
end
*/
-- Cojo la cuenta de cartera y de cliente
select @GrupoProv = Grupo from Proveedores where Empresa = @Empresa and Número = @NumProv
select @CtaCompras = CtaCompras,@CtaCartera= CtaCartera from gruposproveedor where empresa= @Empresa and Número = @GrupoProv
-- David Sanchez 04/08/03.. Compruebo el estado de las lineas a liquidar 
-- Primero del origen
if (select bloquearliquidación from estadosextracto as e inner join
	extractoproveedor as p 
		on e.empresa=p.empresa and e.número=p.estado
			where p.[nºorden]=@Origen)=1 begin
	raiserror('No se puede liquidar. Estado bloqueado',1,1)
	set @Exito = 0
	goto Fin
end
-- Primero del origen
if (select bloquearliquidación from estadosextracto as e inner join
	extractoproveedor as p 
		on e.empresa=p.empresa and e.número=p.estado
			where p.[nºorden]=@Destino)=1 begin
	raiserror('No se puede liquidar. Estado bloqueado',1,1)
	set @Exito = 0
	goto Fin
end
begin transaction -- COMIENZA TRANSACCIÓN -----------------------------------------------------------------------------------------------------------------------------------
-- MODIFICO EXTRACTO CLIENTE
/*
if @NumRemesaOrigen is not NULL begin-- Actualizo el campo Remesa en el registro destino
	update extractocliente set Remesa = @NumRemesaOrigen where current of curDestino
	if @@error!=0 begin
		raiserror('No se puede actualizar la remesa en el efecto destino',1,1)
		set @Exito = 0
	end
end else if @NumRemesaDestino is not NULL begin -- Actualizo el campo Remesa en el registro Origen
	update extractocliente set remesa = @NumRemesaDestino where current of curOrigen
	if @@error!=0 begin
		raiserror('No se puede actualizar la remesa en el efecto origen',1,1)
		set @Exito = 0
	end
end 
*/
--print cast(@origen as char)+' origen'
--print cast(@destino as char)+' destino'
if abs(@ImpPendienteOrigen)>abs(@ImpPendienteDestino) begin
	set @ImporteLiquidación = @ImpPendienteDestino
	update ExtractoProveedor set ImportePdte = @ImpPendienteOrigen + @ImpPendienteDestino where current of curOrigen
	if @@error!=0 begin
		raiserror('No se puede actualizar el importe pendiente en el efecto Origen',1,1)
		set @Exito = 0
	end
	update ExtractoProveedor set ImportePdte = 0 where current of curDestino
	if @@error!=0 begin
		raiserror('No se puede actualizar el importe pendiente en el efecto Destino',1,1)
		set @Exito = 0
	end
end else begin
	set @ImporteLiquidación = @ImpPendienteOrigen
	update ExtractoProveedor set importepdte = @ImpPendienteDestino + @ImpPendienteOrigen where current of curDestino
	if @@error!=0 begin
		raiserror('No se puede actualizar el importe pendiente en el efecto Destino',1,1)
		set @Exito = 0
	end
	update ExtractoProveedor set importepdte = 0 where current of curOrigen
	if @@error!=0 begin
		raiserror('No se puede actualizar el importe pendiente en el efecto Origen',1,1)
		set @Exito = 0
	end
end
-- INTRODUZCO PRECONTABILIDAD
-- Busco la cuenta contable de origen (donde se encuentra el movimiento)
if @TipoApunteOrigen = 2 or @TipoApunteOrigen = 3 -- Cartera o Pago
	set @CtaOrigen=@CtaCartera
/*else if @TipoApunteOrigen = 4 -- impagado
	set @CtaOrigen =@CtaImpagados*/
else if @TipoApunteOrigen = 1 or @TipoApunteOrigen=0 -- factura o blanco
	set @CtaOrigen = @CtaCompras
else begin
	raiserror ('No se encuentra el tipo de apunte origen',11,1)
	set @exito = 0
end
-- Busco la cuenta contable destino (donde va a acabar el movimiento)
if @TipoApunteDestino = 2 or @TipoApunteDestino = 3 -- Cartera o Pago
	set @CtaDestino=@CtaCartera
/*else if @TipoApunteDestino = 4 -- impagado
	set @CtaDestino =@CtaImpagados*/
else if @TipoApunteDestino = 1 or @TipoApunteDestino = 0 -- factura o blanco
	set @CtaDestino = @CtaCompras
else begin
	raiserror ('No se encuentra el tipo de apunte destino',11,1)
	set @exito = 0
end
if @CtaOrigen != @CtaDestino begin
/*print 'O: ' + @ctaorigen
print 'D: ' + @ctadestino
print 'IL: ' + str(@importeliquidación)*/
--	set @blnCambiarOrden = 1
/*
	if @TipoApunteOrigen < @TipoApunteDestino begin
		set @blnCambiarOrden = 1
		print 'Pongo a uno'
	end
*/
/*
 else begin
		if 	(@TipoApunteOrigen = 0 and @TipoApunteDestino = 2) or -- Si la @CtaOrigen es 430 y la @CtaDestino es 431 no hay que cambiar el orden
			(@TipoApunteOrigen = 0 and @TipoApunteDestino = 3) or
			(@TipoApunteOrigen = 1 and @TipoApunteDestino = 2) or
			(@TipoApunteOrigen = 1 and @TipoApunteDestino = 3) 
			set @blnCambiarOrden=1
	end
	if	(@TipoApunteOrigen = 2 and @TipoApunteDestino = 0) or -- Si la @CtaOrigen es 430 y la @CtaDestino es 431 no hay que cambiar el orden
		(@TipoApunteOrigen = 2 and @TipoApunteDestino = 1) or
		(@TipoApunteOrigen = 3 and @TipoApunteDestino = 0) or
		(@TipoApunteOrigen = 3 and @TipoApunteDestino = 1) begin
		set @blnCambiarOrden = 0
		print 'Pongo a cero'
	end
*/
/*if @blncambiarorden =1 
	print 'Después de comprobar tipoapunte CO: 1'
else
	print 'Después de comprobar tipoapunte CO: 0'*/
--	print 'O: '+ str(@tipoapunteorigen)
--	print 'D: '+ str(@tipoapuntedestino)
	if (abs(@ImpPendienteOrigen)>abs(@ImpPendienteDestino)) --and (@ImporteLiquidación >0) -- para que no meta al revés el apunte cuando sea menos el importe origen que el destino
		if @blnCambiarOrden = 1 -- @blnCambiarOrden = Not @blnCambiarOrden
			set @blnCambiarOrden=0
		else
			set @blnCambiarOrden=1
/*if @blncambiarorden =1 
	print 'Después de comprobar @importeliquidación CO: 1'
else
	print 'Después de comprobar @importeliquidación CO: 0'*/
	if @blnCambiarOrden = 1 begin -- intercambio @CtaOrigen con @CtaDestino
		set @CtaIntercambio = @CtaOrigen
		set @CtaOrigen = @CtaDestino
		set @CtaDestino = @CtaIntercambio
--		print 'He cambiado'
	end -- if @TipoApunteOrigen > @TipoApunteDestino
/*print '2O: ' + @ctaorigen
print '2D: ' + @ctadestino*/
	insert into PreContabilidad (empresa,tipoapunte,tipocuenta,[nº cuenta],concepto,Debe,fecha,[nº documento],asiento,diario,[asiento automático],fechavto,origen)
		values (@Empresa,0,1,@CtaOrigen,'Liquidación Prov.'+@NumDocumentoOrigen,@ImporteLiquidación,@Fecha,@NumDocumentoOrigen,1,'_LIQ',1,'01/01/01',@empresa)
	insert into PreContabilidad (empresa,tipoapunte,tipocuenta,[nº cuenta],concepto,Debe,fecha,[nº documento],asiento,diario,[asiento automático],fechavto,origen)
		values (@Empresa,0,1,@CtaDestino,'Liquidación Prov.'+@NumDocumentoOrigen,-@ImporteLiquidación,@Fecha,@NumDocumentoOrigen,1,'_LIQ',1,'01/01/01',@empresa)
	-- Contabilizo
	exec @Asiento = prdContabilizar @Empresa, '_LIQ'
	if (@@error !=0) or @Asiento < 0 begin
		raiserror('No se puede contabilizar el diario _LIQ',1,1)
		rollback transaction
		close curOrigen
		close curDestino
		deallocate curOrigen
		deallocate curDestino
		return -1
	end
end -- TipoApunte=1
-- INTRODUZCO LIQUIDACIONES
if abs(@ImpPendienteOrigen)>abs(@ImpPendienteDestino) -- Cambio el signo para que siempre entre con su signo origen y con signo cambiado el destino
	set @ImporteLiquidación = -@ImporteLiquidación
insert LiquidacionesProveedores (Empresa, [Nº Orden], [Nº Orden Liq], Fecha, Importe, Asiento) values (@Empresa,@Origen,@Destino,@Fecha,@ImporteLiquidación,@Asiento)
if @@error!=0 begin
	raiserror('No se puede insertar el registro primero correspondiente a Liquidaciones Clientes',11,1)
	rollback transaction
	close curOrigen
	close curDestino
	deallocate curOrigen
	deallocate curDestino

	return -1

end
insert LiquidacionesProveedores (Empresa, [Nº Orden], [Nº Orden Liq], Fecha, Importe, Asiento) values (@Empresa,@Destino,@Origen,@Fecha,-@ImporteLiquidación,@Asiento)
if @@error!=0 begin
	raiserror('No se puede insertar el registro segundo correspondiente a Liquidaciones Clientes',11,1)
	rollback transaction
	close curOrigen
	close curDestino
	deallocate curOrigen
	deallocate curDestino

	return -1

end
if @Exito = 1 -- No se han producido errores
	commit transaction -- FIN DE LA TRANSACCIÓN --------------------------------------------------------------------------------------------------------------
else -- Sí se han producido errores
	rollback transaction
--Cierro todos los cursores
Fin:
close curOrigen
close curDestino
deallocate curOrigen
deallocate curDestino
if @Exito = 1
	return 0 -- Finalizado sin errores
else
	return -1 -- Finalizado con errores";

        [ClassInitialize]
        public static void CrearBase(TestContext contextoPrueba)
        {
            string proveedor = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EntityFramework.SqlServer.dll"),
                Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "NestoAPI", "bin", "EntityFramework.SqlServer.dll"))
            }.FirstOrDefault(File.Exists);
            if (proveedor == null)
            {
                motivoSinProbar = "No se encuentra EntityFramework.SqlServer.dll (hay que compilar NestoAPI antes).";
                return;
            }
            try
            {
                baseDatos = "NestoApiTest_PagoCmp_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                Ejecutar("master", $"CREATE DATABASE [{baseDatos}]");
                XDocument ssdl = EsquemaDesdeSsdl.Leer();
                foreach (string tabla in TABLAS)
                {
                    Ejecutar(baseDatos, EsquemaDesdeSsdl.CrearTabla(ssdl, tabla));
                }
                foreach (string sql in Objetos())
                {
                    Ejecutar(baseDatos, sql);
                }
            }
            catch (Exception ex)
            {
                motivoSinProbar = "Sin LocalDB ((localdb)\\MSSQLLocalDB) no se puede probar contra SQL de verdad: " + ex.Message;
                baseDatos = null;
                return;
            }
            var setup = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
            };
            dominio = AppDomain.CreateDomain("PagoFacturaCompraLocalDb", null, setup);
            ejecutor = (EjecutorPagoFacturaCompraLocalDb)dominio.CreateInstanceAndUnwrap(
                typeof(EjecutorPagoFacturaCompraLocalDb).Assembly.FullName, typeof(EjecutorPagoFacturaCompraLocalDb).FullName);
            ejecutor.Preparar(SERVIDOR + ";Initial Catalog=" + baseDatos, proveedor);
        }

        [ClassCleanup]
        public static void BorrarBase()
        {
            if (dominio != null)
            {
                AppDomain.Unload(dominio);
            }
            if (baseDatos != null)
            {
                SqlConnection.ClearAllPools();
                Ejecutar("master", $"ALTER DATABASE [{baseDatos}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{baseDatos}]");
            }
        }

        private static void Ejecutar(string catalogo, string sql)
        {
            using (var conexion = new SqlConnection(SERVIDOR + ";Initial Catalog=" + catalogo))
            using (var comando = new SqlCommand(sql, conexion))
            {
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }

        private static void Escenario(string nombre)
        {
            if (motivoSinProbar != null)
            {
                Assert.Inconclusive(motivoSinProbar);
            }
            string fallo = ejecutor.Escenario(nombre);
            if (!string.IsNullOrEmpty(fallo))
            {
                Assert.Fail(fallo);
            }
        }

        [TestMethod]
        public void PorBanco_FacturaPagoYLiquidacionEnUnPaso() => Escenario(nameof(PorBanco_FacturaPagoYLiquidacionEnUnPaso));

        [TestMethod]
        public void PorBanco_DosVencimientos_UnSoloApunteYLosDosLiquidados() => Escenario(nameof(PorBanco_DosVencimientos_UnSoloApunteYLosDosLiquidados));

        [TestMethod]
        public void PorBanco_FallaElPago_NoQuedaNiLaFactura() => Escenario(nameof(PorBanco_FallaElPago_NoQuedaNiLaFactura));

        [TestMethod]
        public void PorBanco_ElPagoDevuelveMenosUnoSinLanzar_NoQuedaNiLaFactura() => Escenario(nameof(PorBanco_ElPagoDevuelveMenosUnoSinLanzar_NoQuedaNiLaFactura));

        [TestMethod]
        public void ConMovimiento_LiquidaSinContabilizarOtroPago() => Escenario(nameof(ConMovimiento_LiquidaSinContabilizarOtroPago));

        [TestMethod]
        public void ConMovimiento_MasGrandeQueLaFactura_ConservaElResto() => Escenario(nameof(ConMovimiento_MasGrandeQueLaFactura_ConservaElResto));

        [TestMethod]
        public void ConMovimiento_FallaLaLiquidacionASuManera_NoQuedaNiLaFactura() => Escenario(nameof(ConMovimiento_FallaLaLiquidacionASuManera_NoQuedaNiLaFactura));

        [TestMethod]
        public void ConMovimiento_EstadoBloqueado_409YNoQuedaNada() => Escenario(nameof(ConMovimiento_EstadoBloqueado_409YNoQuedaNada));

        [TestMethod]
        public void ConMovimiento_ProcedimientoSeNiegaEnSilencio_NoQuedaNada() => Escenario(nameof(ConMovimiento_ProcedimientoSeNiegaEnSilencio_NoQuedaNada));

        [TestMethod]
        public void Ensayo_PorBancoYConMovimiento_NoEscribe() => Escenario(nameof(Ensayo_PorBancoYConMovimiento_NoEscribe));

        [TestMethod]
        public void PendientesDelProveedor_LaConsultaDeVerdad() => Escenario(nameof(PendientesDelProveedor_LaConsultaDeVerdad));

        [TestMethod]
        public void SinPago_ComoSiempre() => Escenario(nameof(SinPago_ComoSiempre));

        [TestMethod]
        public void YaRegistradaPidiendoPago_409() => Escenario(nameof(YaRegistradaPidiendoPago_409));

        [TestMethod]
        public void PedidoConAlbaran_PorBanco_TodoONada() => Escenario(nameof(PedidoConAlbaran_PorBanco_TodoONada));

        [TestMethod]
        public void PedidoConAlbaran_Ensayo_NoEscribe() => Escenario(nameof(PedidoConAlbaran_Ensayo_NoEscribe));

        [TestMethod]
        public void Documentos_AlFacturarSeEnlazanLosYaGuardados() => Escenario(nameof(Documentos_AlFacturarSeEnlazanLosYaGuardados));

        [TestMethod]
        public void Documentos_UnirElPdfALaFactura_SinRepetirlo() => Escenario(nameof(Documentos_UnirElPdfALaFactura_SinRepetirlo));

        [TestMethod]
        public void Documentos_SiFallaElEnlace_LaFacturaSeQueda() => Escenario(nameof(Documentos_SiFallaElEnlace_LaFacturaSeQueda));
    }

    /// <summary>Lo que corre dentro del AppDomain aparte: el NVEntities de verdad contra la base de prueba.</summary>
    public sealed class EjecutorPagoFacturaCompraLocalDb : MarshalByRefObject
    {
        private sealed class ConfiguracionProveedor : DbConfiguration
        {
            public ConfiguracionProveedor(Assembly proveedor)
            {
                Type tipo = proveedor.GetType("System.Data.Entity.SqlServer.SqlProviderServices", true);
                SetProviderServices("System.Data.SqlClient", (System.Data.Entity.Core.Common.DbProviderServices)tipo.GetProperty("Instance").GetValue(null));
            }
        }

        private const string EMPRESA = "1";
        private string cadena;
        private MetadataWorkspace metadatos;
        private readonly List<Exception> registradas = new List<Exception>();

        public override object InitializeLifetimeService() => null;

        public void Preparar(string cadenaConexion, string rutaProveedor)
        {
            cadena = cadenaConexion;
            DbConfiguration.SetConfiguration(new ConfiguracionProveedor(Assembly.LoadFrom(rutaProveedor)));
            Database.SetInitializer<NVEntities>(null);
            metadatos = new MetadataWorkspace(
                new[] { "res://*/Models.NestoEntities.csdl", "res://*/Models.NestoEntities.ssdl", "res://*/Models.NestoEntities.msl" },
                new[] { typeof(NVEntities).Assembly });
            UnidadDeTrabajo.Registrador = e => registradas.Add(e);
        }

        private NVEntities Contexto()
        {
            var db = new NVEntities(new EntityConnection(metadatos, new SqlConnection(cadena), true), true);
            db.Configuration.LazyLoadingEnabled = false;
            db.Configuration.ProxyCreationEnabled = false;
            return db;
        }

        /// <summary>"" si va bien; si no, el motivo.</summary>
        public string Escenario(string nombre)
        {
            registradas.Clear();
            try
            {
                foreach (string tabla in PagoFacturaCompraLocalDbTests.TABLAS.Concat(PagoFacturaCompraLocalDbTests.OTRAS))
                {
                    Sql($"DELETE FROM dbo.[{tabla}]");
                }
                Datos();
                MethodInfo metodo = GetType().GetMethod(nombre, BindingFlags.NonPublic | BindingFlags.Instance);
                object r = metodo.Invoke(this, null);
                if (r is Task t)
                {
                    t.GetAwaiter().GetResult();
                }
                return string.Empty;
            }
            catch (TargetInvocationException ex)
            {
                return ex.InnerException?.GetType().Name + ": " + ex.InnerException?.Message;
            }
            catch (Exception ex)
            {
                return ex.GetType().Name + ": " + ex.Message;
            }
        }

        // ---- utilidades (por OTRA conexión: lo confirmado) ----

        private void Sql(string sql, params object[] valores)
        {
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand(sql, conexion))
            {
                for (int i = 0; i < valores.Length; i++)
                {
                    _ = comando.Parameters.AddWithValue("@p" + i.ToString(CultureInfo.InvariantCulture), valores[i] ?? DBNull.Value);
                }
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }

        private object Valor(string sql, params object[] valores)
        {
            using (var conexion = new SqlConnection(cadena))
            using (var comando = new SqlCommand(sql, conexion))
            {
                for (int i = 0; i < valores.Length; i++)
                {
                    _ = comando.Parameters.AddWithValue("@p" + i.ToString(CultureInfo.InvariantCulture), valores[i] ?? DBNull.Value);
                }
                conexion.Open();
                object v = comando.ExecuteScalar();
                return v is DBNull ? null : v;
            }
        }

        private int Contar(string sql, params object[] valores) => Convert.ToInt32(Valor(sql, valores), CultureInfo.InvariantCulture);

        private static readonly DateTime DIA = new DateTime(2026, 12, 29);

        private void Datos()
        {
            Sql("INSERT INTO dbo.ContadoresGlobales (PedidosCmp) VALUES (221000)");
            Sql("INSERT INTO dbo.PlazosPago (Empresa, [Número], [Nº Plazos]) VALUES ('1', 'CONTADO', 1), ('1', '2P', 2)");
            Sql("INSERT INTO dbo.PlanCuentas (Empresa, [Nº Cuenta], Estado) VALUES ('1', '57200013', 0), ('1', '62900000', 0)");
            Sql("INSERT INTO dbo.Bancos (Empresa, [Número], [Descripción], [Cuenta Contable]) VALUES ('1', '5', 'CaixaBank', '57200013')");
            Sql("INSERT INTO dbo.Proveedores (Empresa, [Número], Contacto, Grupo) VALUES ('1', '433', '0', 'ACR')");
            Sql("INSERT INTO dbo.GruposProveedor (Empresa, [Número], CtaCompras, CtaCartera) VALUES ('1', 'ACR', '41000000', '41100000')");
            Sql("INSERT INTO dbo.EstadosExtracto (Empresa, [Número], [Descripción], [BloquearLiquidación]) VALUES ('1', 'RTN', 'Retenido', 1)");
        }

        private int Pago(decimal pendiente, string estado = null) => Convert.ToInt32(Valor(
            "INSERT INTO dbo.ExtractoProveedor (Empresa, Asiento, [Número], Contacto, Fecha, TipoApunte, [NºDocumento], Concepto, Importe, ImportePdte, [Delegación], FormaVenta, Estado, Usuario) " +
            "OUTPUT inserted.[NºOrden] VALUES ('1', 50, '433', '0', '20261201', '3', 'TRANSF', 'Pago a cuenta', @p0, @p0, 'ALG', 'VAR', @p1, 'prueba')", pendiente, estado), CultureInfo.InvariantCulture);

        private void Fallar(string que) => Sql("INSERT INTO dbo.FallosProvocados (Que) VALUES (@p0)", que);

        private sealed class FechasAbiertas : IFechasPermitidasCompras
        {
            public Task<bool> EsFechaCompraValida(string empresa, DateTime fecha, string usuario, NVEntities db) => Task.FromResult(true);
            public Task<FechasPermitidasCompra> LeerFechasCompra(string empresa, string usuario, NVEntities db) => Task.FromResult<FechasPermitidasCompra>(null);
        }

        private Task<CrearFacturaCmpResponse> Crear(Action<CrearFacturaCmpRequest> pago, string plazos = "CONTADO", bool ensayo = false)
        {
            var request = new CrearFacturaCmpRequest
            {
                Pedido = new PedidoCompraDTO
                {
                    Empresa = "1", Proveedor = "433", Contacto = "0", Fecha = DIA, PrimerVencimiento = DIA, FormaPago = "TRN", PlazosPago = plazos, CodigoIvaProveedor = "EX",
                    PeriodoFacturacion = "NRM", FacturaProveedor = "F-77", Usuario = "Aida"
                }
            };
            request.Pedido.Lineas.Add(new LineaPedidoCompraDTO { TipoLinea = "2", Producto = "62900000", Texto = "Luz", Cantidad = 1, PrecioUnitario = 121M,
                CodigoIvaProducto = "EX", FechaRecepcion = DIA, Estado = 1 });
            pago?.Invoke(request);
            var creador = new CreadorFacturaCompra(new PedidosCompraService(), new ComprobadorFechaFacturaCompra(new FechasAbiertas())) { CrearContexto = Contexto };
            FechasFacturaCompra fechas = FechasFacturaCompra.Calcular(DIA, null);
            return ensayo ? creador.Ensayar(request, fechas) : creador.CrearUnaVez(request, fechas);
        }

        private static void PorBanco(CrearFacturaCmpRequest r)
        {
            r.Banco = "5";
            r.FechaApunte = DIA.AddDays(1);
        }

        private static async Task<Exception> Falla(Func<Task> accion)
        {
            try
            {
                await accion();
            }
            catch (Exception ex)
            {
                return ex;
            }
            throw new AssertFailedException("Tenía que fallar.");
        }

        private static string Entera(Exception ex) => ex == null ? string.Empty : ex.Message + " | " + Entera(ex.InnerException);

        /// <summary>Ni pedido, ni factura, ni extracto nuevo, ni líneas en el diario, ni liquidaciones, ni el contador.</summary>
        private void NoQuedaNada(int movimientosDeAntes = 0)
        {
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.CabPedidoCmp"), "Pedido");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.LinPedidoCmp"), "Líneas");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.CabFacturaCmp"), "Factura");
            Assert.AreEqual(movimientosDeAntes, Contar("SELECT COUNT(*) FROM dbo.ExtractoProveedor"), "Extracto");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.PreContabilidad"), "Diario");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.AsientosPrueba"), "Asientos");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.LiquidacionesProveedores"), "Liquidaciones");
            Assert.AreEqual(221000, Contar("SELECT PedidosCmp FROM dbo.ContadoresGlobales"), "Contador");
        }

        // ---- escenarios ----

        private async Task PorBanco_FacturaPagoYLiquidacionEnUnPaso()
        {
            CrearFacturaCmpResponse r = await Crear(PorBanco);

            Assert.IsTrue(r.Exito);
            Assert.AreEqual(88130, r.Factura);
            Assert.AreEqual(r.AsientoPago, r.Pago.AsientoPago);
            Assert.IsTrue(r.AsientoPago > 0);
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.ExtractoProveedor WHERE ImportePdte <> 0"));
            Assert.AreEqual(2, Contar("SELECT COUNT(*) FROM dbo.LiquidacionesProveedores"));
            Assert.AreEqual("_ConcBanco|433|57200013|121.00|0.00|20261230|Aida", Convert.ToString(Valor("SELECT RTRIM(Diario) + '|' + RTRIM(Cuenta) + '|' + RTRIM(Contrapartida) + '|' + " +
                "CONVERT(varchar, Debe) + '|' + CONVERT(varchar, Haber) + '|' + CONVERT(char(8), Fecha, 112) + '|' + RTRIM(Usuario) FROM dbo.AsientosPrueba")));
            Assert.AreEqual("N/Pago S/Fra.F-77 - 88130", Convert.ToString(Valor("SELECT RTRIM(Concepto) FROM dbo.ExtractoProveedor WHERE TipoApunte = '3'")));
        }

        private async Task PorBanco_DosVencimientos_UnSoloApunteYLosDosLiquidados()
        {
            CrearFacturaCmpResponse r = await Crear(PorBanco, "2P");

            Assert.IsTrue(r.Exito);
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.AsientosPrueba"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.ExtractoProveedor WHERE ImportePdte <> 0"));
            Assert.AreEqual(4, Contar("SELECT COUNT(*) FROM dbo.LiquidacionesProveedores"));
        }

        private async Task PorBanco_FallaElPago_NoQuedaNiLaFactura()
        {
            Fallar("prdContabilizar");

            Exception ex = await Falla(() => Crear(PorBanco));

            StringAssert.Contains(Entera(ex), "Fecha no permitida");
            NoQuedaNada();
        }

        private async Task PorBanco_ElPagoDevuelveMenosUnoSinLanzar_NoQuedaNiLaFactura()
        {
            Fallar("prdContabilizar devuelve -1");

            Exception ex = await Falla(() => Crear(PorBanco));

            StringAssert.Contains(Entera(ex), "No se ha podido contabilizar el pago");
            NoQuedaNada();
        }

        private async Task ConMovimiento_LiquidaSinContabilizarOtroPago()
        {
            int orden = Pago(-100M);

            CrearFacturaCmpResponse r = await Crear(x => x.LiquidarConOrden = orden, "2P");

            Assert.IsTrue(r.Exito);
            Assert.AreEqual(0, r.AsientoPago);
            Assert.AreEqual(21M, r.Pago.PendienteFactura);
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.AsientosPrueba"), "Ni otro pago ni un asiento _LIQ");
            Assert.AreEqual(0M, Convert.ToDecimal(Valor("SELECT ImportePdte FROM dbo.ExtractoProveedor WHERE [NºOrden] = @p0", orden)));
            Assert.AreEqual(21M, Convert.ToDecimal(Valor("SELECT SUM(ImportePdte) FROM dbo.ExtractoProveedor")));
            Assert.AreEqual(4, Contar("SELECT COUNT(*) FROM dbo.LiquidacionesProveedores"));
        }

        private async Task ConMovimiento_MasGrandeQueLaFactura_ConservaElResto()
        {
            int orden = Pago(-150M);

            CrearFacturaCmpResponse r = await Crear(x => x.LiquidarConOrden = orden);

            Assert.AreEqual(0M, r.Pago.PendienteFactura);
            Assert.AreEqual(-29M, Convert.ToDecimal(Valor("SELECT ImportePdte FROM dbo.ExtractoProveedor WHERE [NºOrden] = @p0", orden)));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.ExtractoProveedor WHERE ImportePdte <> 0"));
        }

        private async Task ConMovimiento_FallaLaLiquidacionASuManera_NoQuedaNiLaFactura()
        {
            int orden = Pago(-121M);
            Fallar("LiquidacionesProveedores");

            Exception ex = await Falla(() => Crear(x => x.LiquidarConOrden = orden));

            StringAssert.Contains(Entera(ex), "Fallo provocado al liquidar");
            NoQuedaNada(1);
            Assert.AreEqual(-121M, Convert.ToDecimal(Valor("SELECT ImportePdte FROM dbo.ExtractoProveedor WHERE [NºOrden] = @p0", orden)));
        }

        private async Task ConMovimiento_EstadoBloqueado_409YNoQuedaNada()
        {
            int orden = Pago(-121M, "RTN");

            var ex = (NestoBusinessException)await Falla(() => Crear(x => x.LiquidarConOrden = orden));

            StringAssert.Contains(ex.Message, "Retenido");
            NoQuedaNada(1);
        }

        /// <summary>Un −1 con aviso de severidad 1 no llega como excepción: lo caza el valor devuelto.</summary>
        private async Task ConMovimiento_ProcedimientoSeNiegaEnSilencio_NoQuedaNada()
        {
            int uno = Pago(-10M);
            int otro = Pago(-20M);
            using (NVEntities db = Contexto())
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                Exception ex = await Falla(() => new RepositorioPagoFacturaCompraSql(db).Liquidar("1", uno, otro));
                StringAssert.Contains(ex.Message, "resultado -1");
                transaccion.Rollback();
            }
            NoQuedaNada(2);
        }

        private async Task Ensayo_PorBancoYConMovimiento_NoEscribe()
        {
            int orden = Pago(-100M);

            PrevisualizacionFacturaCompraDTO banco = (await Crear(PorBanco, ensayo: true)).Previsualizacion;
            PrevisualizacionFacturaCompraDTO movimiento = (await Crear(x => x.LiquidarConOrden = orden, ensayo: true)).Previsualizacion;
            PrevisualizacionFacturaCompraDTO sinPago = (await Crear(null, ensayo: true)).Previsualizacion;

            Assert.AreEqual(121M, banco.Pago.Importe);
            Assert.AreEqual("57200013", banco.Pago.Asiento.Last().Cuenta);
            Assert.AreEqual(21M, movimiento.Pago.PendienteFactura);
            Assert.IsNull(sinPago.Pago);
            NoQuedaNada(1);
        }

        /// <summary>Nesto#668: la consulta de GET api/ExtractoProveedores/Pendientes, contra las tablas del SSDL.</summary>
        private async Task PendientesDelProveedor_LaConsultaDeVerdad()
        {
            int segundo = Pago(-100M, "RTN");
            _ = Pago(0);
            int primero = Pago(-20M);
            Sql("UPDATE dbo.ExtractoProveedor SET Fecha = '20261101', FechaVto = '20261115', Empresa = '3' WHERE [NºOrden] = @p0", primero);
            int deLaCuatro = Pago(-30M);
            Sql("UPDATE dbo.ExtractoProveedor SET Empresa = '4' WHERE [NºOrden] = @p0", deLaCuatro);
            int deOtro = Pago(-40M);
            Sql("UPDATE dbo.ExtractoProveedor SET [Número] = '999' WHERE [NºOrden] = @p0", deOtro);

            using (NVEntities db = Contexto())
            {
                var lector = new LectorPendientesProveedorSql(db);
                List<MovimientoPendienteProveedorDTO> todas = await lector.Leer("433", null);

                CollectionAssert.AreEqual(new[] { primero, segundo }, todas.Select(m => m.Id).ToArray());
                Assert.AreEqual("3", todas[0].Empresa);
                Assert.AreEqual(new DateTime(2026, 11, 15), todas[0].Vencimiento);
                Assert.IsNull(todas[1].Vencimiento);
                Assert.AreEqual("433|TRANSF|Pago a cuenta|3|RTN|ALG|VAR", string.Join("|", todas[1].Proveedor, todas[1].Documento, todas[1].Concepto,
                    todas[1].TipoApunte, todas[1].Estado, todas[1].Delegacion, todas[1].FormaVenta));
                Assert.AreEqual(-100M, todas[1].ImportePendiente);
                Assert.AreEqual(50, todas[1].Asiento);
                CollectionAssert.AreEqual(new[] { segundo }, (await lector.Leer("433", "1")).Select(m => m.Id).ToArray());
                Assert.AreEqual(0, (await lector.Leer("12345", null)).Count);
            }
        }

        private async Task SinPago_ComoSiempre()
        {
            CrearFacturaCmpResponse r = await Crear(null);

            Assert.IsTrue(r.Exito);
            Assert.IsNull(r.Pago);
            Assert.AreEqual(0, r.AsientoPago);
            Assert.AreEqual(121M, Convert.ToDecimal(Valor("SELECT SUM(ImportePdte) FROM dbo.ExtractoProveedor")));
            Assert.IsTrue((await Crear(null)).YaExistia, "La idempotencia de siempre");
        }

        private async Task YaRegistradaPidiendoPago_409()
        {
            _ = await Crear(null);

            var ex = (NestoBusinessException)await Falla(() => Crear(PorBanco));

            Assert.AreEqual(ReglaPrevisualizacionFacturaCompra.FACTURA_YA_REGISTRADA, ex.Context.ErrorCode);
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.AsientosPrueba"));
        }

        private async Task<ResultadoFacturaCompraDTO> Facturar(PeticionFacturaCompraDTO peticion)
        {
            using (NVEntities db = Contexto())
            {
                var repositorio = new RepositorioFacturaPedidoCompraSql(db, new PedidosCompraService(), new ComprobadorFechaFacturaCompra(new FechasAbiertas()));
                return await new ServicioFacturaPedidoCompra(repositorio, () => DIA).Crear("1", 221022, peticion, "Aida");
            }
        }

        private void PedidoConAlbaran()
        {
            Sql("INSERT INTO dbo.CabPedidoCmp (Empresa, [Número], [NºProveedor], Contacto, Fecha, FormaPago, PlazosPago, IVA, Usuario) VALUES ('1', 221022, '433', '0', '20261229', 'TRN', '2P', 'EX', 'x')");
            Sql("INSERT INTO dbo.LinPedidoCmp (Empresa, [Número], [NºProveedor], [TipoLínea], Producto, Texto, Cantidad, Estado, Bruto, BaseImponible, IVA, Usuario) VALUES ('1', 221022, '433', '2', '62900000', 'Luz', 1, 2, 121, 121, 'EX', 'x')");
        }

        private async Task PedidoConAlbaran_PorBanco_TodoONada()
        {
            PedidoConAlbaran();
            var peticion = new PeticionFacturaCompraDTO { Ensayo = false, NumeroFactura = "F-77", Banco = "5", FechaApunte = DIA };
            Fallar("prdContabilizar");

            Exception ex = await Falla(() => Facturar(peticion));

            StringAssert.Contains(Entera(ex), "Fecha no permitida");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.CabFacturaCmp"));
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.ExtractoProveedor"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.LinPedidoCmp WHERE Estado = 2"), "El pedido sigue con su albarán");

            Sql("DELETE FROM dbo.FallosProvocados");
            ResultadoFacturaCompraDTO r = await Facturar(peticion);

            Assert.AreEqual(88130, r.Factura);
            Assert.IsTrue(r.Pago.AsientoPago > 0);
            StringAssert.Contains(r.Mensaje, "por el banco 5 (CaixaBank)");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.ExtractoProveedor WHERE ImportePdte <> 0"));
        }

        private async Task PedidoConAlbaran_Ensayo_NoEscribe()
        {
            PedidoConAlbaran();
            int orden = Pago(-150M);

            ResultadoFacturaCompraDTO r = await Facturar(new PeticionFacturaCompraDTO { NumeroFactura = "F-77", LiquidarConOrden = orden });

            Assert.IsTrue(r.PuedeCrearse, r.Mensaje);
            Assert.AreEqual(121M, r.Previsualizacion.Pago.Importe);
            Assert.AreEqual(-29M, r.Previsualizacion.Pago.PendienteMovimientoDespues);
            StringAssert.Contains(r.Mensaje, "es mayor que la factura");
            Assert.AreEqual(0, Contar("SELECT COUNT(*) FROM dbo.CabFacturaCmp"));
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.ExtractoProveedor"));
        }

        // ---- NestoAPI#934: los documentos

        private void Documento(string nombre, string numero, string tipo, bool borrado = false, string factura = null) => Sql(
            "INSERT INTO dbo.PedidosCompraAdjuntos (Empresa, Nombre, TipoContenido, Tamano, Huella, Contenido, Usuario, Proveedor, NumeroDocumentoProv, Tipo, Borrado, FacturaCmp) " +
            "VALUES ('1', @p0, 'application/pdf', 3, 'x', 0x01, 'Aida', '433', @p1, @p2, @p3, @p4)", nombre, numero, tipo, borrado, factura);

        private string Enlace(string nombre) => Convert.ToString(Valor("SELECT ISNULL(FacturaCmp, '-') + '|' + ISNULL(CONVERT(varchar, Asiento), '-') + '|' + " +
            "CASE WHEN Pedido IS NULL THEN '-' ELSE 'pedido' END FROM dbo.PedidosCompraAdjuntos WHERE Nombre = @p0", nombre));

        private async Task Documentos_AlFacturarSeEnlazanLosYaGuardados()
        {
            Documento("buena", "F-77", "Factura");
            Documento("sin tipo", "F-77", null);
            Documento("albaran", "F-77", "Albaran");
            Documento("otra", "F-78", "Factura");
            Documento("quitada", "F-77", "Factura", borrado: true);
            Documento("de otra factura", "F-77", "Factura", factura: "70000");

            _ = await Crear(null);

            Assert.AreEqual("88130|77|pedido", Enlace("buena"));
            Assert.AreEqual("88130|77|pedido", Enlace("sin tipo"));
            Assert.AreEqual("-|-|-", Enlace("albaran"));
            Assert.AreEqual("-|-|-", Enlace("otra"));
            Assert.AreEqual("-|-|-", Enlace("quitada"));
            Assert.AreEqual("70000|-|-", Enlace("de otra factura"));
        }

        private async Task Documentos_UnirElPdfALaFactura_SinRepetirlo()
        {
            _ = await Crear(null);
            var repositorio = new RepositorioDocumentosFacturaCompraSql(Contexto);
            FacturaCompraDocumento factura = repositorio.LeerFactura("1", "88130");
            Assert.IsNull(repositorio.LeerFactura("1", "11111"));
            Assert.AreEqual("433|F-77|77", $"{factura.Proveedor}|{factura.NumeroDocumentoProv}|{factura.Asiento}");
            Assert.IsNotNull(factura.Pedido);
            AdjuntoPedidoCompraNuevo Nuevo() => new AdjuntoPedidoCompraNuevo
            {
                Empresa = "1", Nombre = "f.pdf", TipoContenido = "application/pdf", Contenido = new byte[] { 1, 2, 3 }, RutaBlob = "1/2026/x.pdf", Contenedor = "documentos-proveedor", Usuario = "Carlos",
                Origen = "Manual", Ambito = "Compras", Proveedor = factura.Proveedor, NumeroDocumentoProv = factura.NumeroDocumentoProv, Tipo = "Factura", FacturaCmp = factura.Factura, Asiento = factura.Asiento, Pedido = factura.Pedido
            };

            (FilaDocumentoProveedor primera, bool creada) = repositorio.CrearOEnlazar(Nuevo(), factura);
            Sql("UPDATE dbo.PedidosCompraAdjuntos SET FacturaCmp = NULL, Asiento = NULL, NumeroDocumentoProv = 'mal leído'"); // como si viniera del buzón
            (FilaDocumentoProveedor segunda, bool otra) = repositorio.CrearOEnlazar(Nuevo(), factura);

            Assert.IsTrue(creada);
            Assert.IsFalse(otra);
            Assert.AreEqual(primera.Id, segunda.Id);
            Assert.AreEqual("88130|77|F-77", $"{segunda.FacturaCmp}|{segunda.Asiento}|{segunda.NumeroDocumentoProv}");
            Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.Modificaciones WHERE Tabla = 'PedidoCompraAdjunto'"));
            Assert.AreEqual(1, repositorio.ListarPorFactura("1", "88130").Count);
            Assert.AreEqual(1, repositorio.ListarPorAsiento("1", 77).Count);
            Assert.AreEqual(0, repositorio.ListarPorAsiento("1", 78).Count);
        }

        private async Task Documentos_SiFallaElEnlace_LaFacturaSeQueda()
        {
            Documento("buena", "F-77", "Factura");
            Sql("CREATE TRIGGER dbo.trgPruebaAdjuntos ON dbo.PedidosCompraAdjuntos AFTER UPDATE AS RAISERROR('Fallo provocado al enlazar', 16, 1); ROLLBACK");
            try
            {
                CrearFacturaCmpResponse r = await Crear(null);
                Assert.IsTrue(r.Exito);
                Assert.AreEqual(1, Contar("SELECT COUNT(*) FROM dbo.CabFacturaCmp"));
                Assert.AreEqual("-|-|-", Enlace("buena"));
            }
            finally
            {
                Sql("DROP TRIGGER dbo.trgPruebaAdjuntos");
            }
        }
    }
}
