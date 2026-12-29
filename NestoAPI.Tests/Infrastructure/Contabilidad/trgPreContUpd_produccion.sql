CREATE TRIGGER trgPreContUpd ON dbo.PreContabilidad 
FOR INSERT, UPDATE
AS
if update([iva cliente/prov]) or update([iva producto]) or update(debe) or update(haber) or update(tipocuenta) begin
	declare @TipoCuenta char(3),@IVA1 char(3),@IVA2 char(3),@PorcIVA tinyint
	select @TipoCuenta = [tipocuenta] from inserted
	select @IVA1 = [iva cliente/prov] from inserted
	select @IVA2 = [iva producto] from inserted
	set @PorcIVA = 0
	select @PorcIVA = [% iva] from ParámetrosIVA where [iva cliente/prov] = @IVA1 and [iva producto] = @IVA2
	if @PorcIVA = 0 or @TipoCuenta != 1 begin
		update precontabilidad set importeiva = 0 from inserted where precontabilidad.[nº orden] = inserted.[nº orden]
		UPDATE precontabilidad SET importeapunte = inserted.debe - inserted.haber FROM inserted where precontabilidad.[nº orden] = inserted.[nº orden]
	end else begin
		update precontabilidad set importeiva = round(((inserted.debe - inserted.haber) * @PorcIVA / 100),2) from inserted where precontabilidad.[nº orden] = inserted.[nº orden]
		UPDATE precontabilidad SET importeapunte = inserted.debe - inserted.haber + round(((inserted.debe - inserted.haber) * @PorcIVA / 100),2) FROM inserted where precontabilidad.[nº orden] = inserted.[nº orden]
	end
end

