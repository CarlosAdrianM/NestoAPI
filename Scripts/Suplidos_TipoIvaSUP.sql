/*
    Suplidos (Carlos 22/12/26), SIN LANZAR. IGIC de importación pagado en nombre y por cuenta de un organismo de Canarias (cliente 40736,
    IVA «EX»), art. 78.Tres.3º LIVA: fuera de la base imponible y sin IVA. El suplido se marca LÍNEA A LÍNEA por su tipo de IVA «SUP»
    (LinPedidoVta.IVA), que la línea de cuenta contable hereda de la cuenta puente (PlanCuentas.IVA). La API lo lee con
    ReglaSuplidoFactura y en el Facturae lo saca de la base (InvoiceTotals/ReimbursableExpenses). Ver docs/claude/facturacion-contabilidad.md,
    «Suplidos en la factura y en el Facturae».

    Tres pasos, en este orden, cada uno idempotente (se puede lanzar dos veces; dice «ya aplicado»):

    (a) ParámetrosIVA: una fila [IVA Producto] = 'SUP' al 0 % y RE 0 para CADA [IVA Cliente/Prov] que ya exista en la empresa (1 y 3).
        Cuentas y país copiados de la fila 'EX' del mismo IVA de cliente; si no la hay, 47700000 / 47200000 (solo si existen en el plan de
        cuentas de esa empresa; si no, NULL: al 0 % prdCrearFacturaVta no exige cuenta de IVA). HACE FALTA ANTES de meter la primera línea
        «SUP»: el POST de pedidos (ValidarIvaLineas) rechaza un tipo de IVA de línea que no exista para el IVA del cliente.

    (b) La cuenta puente con IVA 'SUP' (Concepto «Suplidos por cuenta de clientes»). Por defecto la 44000004 (Carlos 22/12/26: una 440 de deudores,
        la primera libre en todas las empresas); @CuentaPuente a NULL = no se crea. Se copia DebeHaber, SóloAuto, Bloqueada y Estado de la primera 440000xx viva de cada empresa. Si ya existe, no se toca
        (y si tiene otro IVA, se avisa). Vale cualquier cuenta de balance que el cuadre de IVA no sume (p. ej. una 440 de deudores o una 555): NO de los grupos 2, 6 o 7, que prdInformeCuadreIvaBaseImponible suma del lado contable.
        NO usar la 55500000 «Abonos Cargos Clientes» (IVA GN), que es otra cosa.

    (c) vstLibroIVA (libro de IVA repercutido, de la que bebe prdLibroIVAResumido): hoy suma TODAS las líneas facturadas con tipolinea <> 0
        por PorcentajeIVA y el IVA de la cabecera, sin mirar el IVA de la línea: un suplido al 0 % engordaría la base del 0 % (exentas).
        Se añade en la rama 'R' (LinPedidoVta) «AND ISNULL(l.IVA, '') <> 'SUP'».
        Como no tenemos el texto literal completo de la vista, NO se reescribe a mano: se lee con OBJECT_DEFINITION y se cambia SOLO el
        fragmento «(tipolinea > 0 OR tipolinea < 0)», comprobando que aparece UNA sola vez, que está en la parte de LinPedidoVta (antes de
        LinPedidoCmp), que la definición empieza por CREATE … VIEW y que la vista no tiene índices (un ALTER los borraría). Si algo no
        cuadra, no cambia nada y lo dice. Por defecto es un ENSAYO (@Aplicar = 0): enseña el trozo cambiado; con @Aplicar = 1, lo aplica.
        Los permisos de la vista se conservan con ALTER.
        Consecuencia: el libro de IVA deja de llevar el suplido en la base del 0 % y en su «Total» (la factura sí lo lleva). Confirmarlo
        con el asesor. El lado contable del cuadre no suma la cuenta puente (si no es de los grupos 2, 6 o 7), así que el cuadre de IVA sigue cuadrando.

    Ejecutar en SSMS contra NV como sa. No toca vstContabilizarFacturaVta (prdCrearFacturaVta la necesita tal cual para el total del 430)
    ni la prorrata (no hay ningún objeto en la BD que la calcule; se revisa con Carlos).
*/
SET NOCOUNT ON;
USE NV;
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ---------- (a) ParámetrosIVA: «SUP» al 0 % para cada IVA de cliente ---------- */
BEGIN TRANSACTION;
DECLARE @UsuarioA varchar(30) = 'Suplidos_TipoIvaSUP';
-- Antes que nada, el tipo en dbo.TiposIVA: ParámetrosIVA y PlanCuentas tienen clave ajena a (Empresa, Número) (visto en la base el 22/12/26).
INSERT INTO dbo.TiposIVA (Empresa, [Número], [Descripción], Usuario, [Fecha Modificación])
SELECT e.Empresa, 'SUP', 'Suplido (0%, fuera de la base)', @UsuarioA, GETDATE()
FROM (SELECT DISTINCT Empresa FROM dbo.TiposIVA WHERE Empresa IN ('1', '3')) e
WHERE NOT EXISTS (SELECT 1 FROM dbo.TiposIVA t WHERE t.Empresa = e.Empresa AND t.[Número] = 'SUP');
INSERT INTO dbo.ParámetrosIVA (Empresa, [IVA Producto], [IVA Cliente/Prov], [% IVA], [% RE], CtaRepercutido, CtaSoportado,
                               CtaRecargoRepercutido, CtaRecargoSoportado, Usuario, [Fecha Modificación], Pais)
SELECT c.Empresa, 'SUP', c.Cliente, 0, 0,
       COALESCE(ex.CtaRepercutido, (SELECT pc.[Nº Cuenta] FROM dbo.PlanCuentas pc WHERE pc.Empresa = c.Empresa AND pc.[Nº Cuenta] = '47700000')),
       COALESCE(ex.CtaSoportado,   (SELECT pc.[Nº Cuenta] FROM dbo.PlanCuentas pc WHERE pc.Empresa = c.Empresa AND pc.[Nº Cuenta] = '47200000')),
       ex.CtaRecargoRepercutido, ex.CtaRecargoSoportado,
       @UsuarioA, GETDATE(), COALESCE(ex.Pais, c.Pais)
FROM (SELECT Empresa, [IVA Cliente/Prov] AS Cliente, MAX(Pais) AS Pais
      FROM dbo.ParámetrosIVA
      WHERE Empresa IN ('1', '3')
      GROUP BY Empresa, [IVA Cliente/Prov]) c
LEFT JOIN dbo.ParámetrosIVA ex ON ex.Empresa = c.Empresa AND ex.[IVA Cliente/Prov] = c.Cliente AND ex.[IVA Producto] = 'EX'
WHERE NOT EXISTS (SELECT 1 FROM dbo.ParámetrosIVA p
                  WHERE p.Empresa = c.Empresa AND p.[IVA Producto] = 'SUP' AND p.[IVA Cliente/Prov] = c.Cliente);
DECLARE @insertadas int = @@ROWCOUNT;
IF EXISTS (SELECT 1 FROM dbo.ParámetrosIVA WHERE [IVA Producto] = 'SUP' AND ([% IVA] <> 0 OR [% RE] <> 0))
BEGIN
    ROLLBACK TRANSACTION;
    RAISERROR('(a) Hay filas «SUP» con IVA o recargo distinto de 0 (puestas a mano antes): no se ha insertado nada. Revíselas: un suplido va al 0 %%.', 16, 1);
END
ELSE
BEGIN
    COMMIT TRANSACTION;
    IF @insertadas = 0
        PRINT '(a) ParámetrosIVA: ya aplicado (ya había «SUP» para todos los IVA de cliente). No se toca.';
    ELSE
        PRINT '(a) ParámetrosIVA: insertadas ' + CAST(@insertadas AS varchar(10)) + ' filas «SUP» al 0 %.';
END
GO

/* ---------- (b) La cuenta puente con IVA «SUP» (solo si se pone @CuentaPuente) ---------- */
DECLARE @CuentaPuente char(10) = '44000004';   -- Carlos 22/12/26: una 440 de deudores, la primera libre en todas las empresas (sin fila en PlanCuentas ni apuntes, mirado ese día). NULL = no se crea nada.
DECLARE @UsuarioB varchar(30) = 'Suplidos_TipoIvaSUP';
IF @CuentaPuente IS NULL
    PRINT '(b) Cuenta puente: SALTADO (@CuentaPuente a NULL).';
ELSE IF LEFT(@CuentaPuente, 1) IN ('2', '6', '7')
    RAISERROR('(b) La cuenta puente no puede ser de los grupos 2, 6 o 7 (el cuadre de IVA los suma). No se ha creado nada.', 16, 1);
ELSE
BEGIN
    IF EXISTS (SELECT 1 FROM dbo.PlanCuentas WHERE [Nº Cuenta] = @CuentaPuente AND Empresa IN ('1', '3') AND ISNULL(IVA, '') <> 'SUP')
        PRINT '(b) AVISO: la cuenta ' + RTRIM(@CuentaPuente) + ' ya existe con otro IVA. No se cambia: si es la de suplidos, póngale IVA SUP a mano.';
    -- De una en una: trgPlanCuentasUpd solo admite UNA fila por INSERT (22/12/26: con las dos empresas a la vez dio el error 512).
    DECLARE @creadas int = 0, @emp char(3);
    DECLARE empresas CURSOR LOCAL FAST_FORWARD FOR SELECT e FROM (VALUES ('1'), ('3')) v(e);
    OPEN empresas;
    FETCH NEXT FROM empresas INTO @emp;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        INSERT INTO dbo.PlanCuentas (Empresa, [Nº Cuenta], Concepto, IVA, DebeHaber, SóloAuto, Bloqueada, Estado, Usuario, [Fecha Modificación])
        SELECT m.Empresa, @CuentaPuente, 'Suplidos por cuenta de clientes', 'SUP', m.DebeHaber, m.SóloAuto, m.Bloqueada, m.Estado, @UsuarioB, GETDATE()
        FROM dbo.PlanCuentas m
        WHERE m.Empresa = @emp
          AND m.[Nº Cuenta] = (SELECT MIN(d.[Nº Cuenta]) FROM dbo.PlanCuentas d WHERE d.Empresa = m.Empresa AND d.[Nº Cuenta] LIKE '440000__' AND d.Estado >= 0)   -- modelo: la primera 440 viva de esa empresa
          AND NOT EXISTS (SELECT 1 FROM dbo.PlanCuentas x WHERE x.Empresa = m.Empresa AND x.[Nº Cuenta] = @CuentaPuente);
        SET @creadas = @creadas + @@ROWCOUNT;
        FETCH NEXT FROM empresas INTO @emp;
    END
    CLOSE empresas; DEALLOCATE empresas;
    IF @creadas = 0
        PRINT '(b) Cuenta puente: ya existía (o no hay ninguna 440000xx viva de modelo). No se toca.';
    ELSE
        PRINT '(b) Cuenta puente ' + RTRIM(@CuentaPuente) + ': creada con IVA SUP en ' + CAST(@creadas AS varchar(5)) + ' empresa(s).';
END
GO

/* ---------- (c) vstLibroIVA: los suplidos fuera del libro de IVA repercutido ---------- */
DECLARE @Aplicar bit = 0;   -- 0 = ENSAYO (enseña el cambio); 1 = lo aplica.
DECLARE @def nvarchar(max) = OBJECT_DEFINITION(OBJECT_ID('dbo.vstLibroIVA'));
-- El ancla es el final del filtro de la rama «R» tal como está en la base (visto el 22/12/26): solo esa rama lleva la lista de facturas.
DECLARE @ancla nvarchar(100) = N'tipolinea < 0) AND [nº factura] NOT IN';
DECLARE @nueva nvarchar(400) = N'tipolinea < 0) AND ISNULL(l.IVA, '''') <> ''SUP'' /* Suplidos-SUP (22/12/26): los suplidos no son base del libro de IVA */ AND [nº factura] NOT IN';
DECLARE @veces int, @posAncla int, @posCmp int, @posCreate int, @inicio nvarchar(60);
IF @def IS NULL
    RAISERROR('(c) No existe dbo.vstLibroIVA o no se puede leer su definición. No se ha cambiado nada.', 16, 1);
ELSE IF CHARINDEX(N'Suplidos-SUP', @def) > 0
    PRINT '(c) dbo.vstLibroIVA: ya aplicado (Suplidos-SUP). No se toca.';
ELSE
BEGIN
    SET @veces = (LEN(@def) - LEN(REPLACE(@def, @ancla, N''))) / LEN(@ancla);
    SET @posAncla = CHARINDEX(@ancla, @def);
    SET @posCmp = CHARINDEX(N'LinPedidoCmp', @def);
    SET @posCreate = PATINDEX(N'%CREATE%', @def);
    SET @inicio = REPLACE(REPLACE(REPLACE(SUBSTRING(@def, @posCreate, 60), NCHAR(13), N' '), NCHAR(10), N' '), NCHAR(9), N' ');
    IF @veces <> 1
        RAISERROR('(c) El fragmento «tipolinea < 0) AND [nº factura] NOT IN» aparece %d veces en vstLibroIVA (tiene que ser 1). No se ha cambiado nada: hay que hacerlo a mano.', 16, 1, @veces);
    ELSE IF CHARINDEX(N'LinPedidoVta', @def) = 0 OR CHARINDEX(N'LinPedidoVta', @def) > @posAncla OR (@posCmp > 0 AND @posCmp < @posAncla)
        RAISERROR('(c) El fragmento no está en la parte de LinPedidoVta (rama «R»). No se ha cambiado nada: hay que hacerlo a mano.', 16, 1);
    ELSE IF @posCreate = 0 OR @inicio NOT LIKE N'CREATE%VIEW%'
        RAISERROR('(c) La definición no empieza por CREATE … VIEW. No se ha cambiado nada: hay que hacerlo a mano.', 16, 1);
    ELSE IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.vstLibroIVA') AND index_id > 0)
        RAISERROR('(c) vstLibroIVA tiene índices: un ALTER VIEW los borraría. No se ha cambiado nada: hay que hacerlo a mano.', 16, 1);
    ELSE
    BEGIN
        SET @def = STUFF(@def, @posCreate, 6, N'ALTER');
        SET @def = REPLACE(@def, @ancla, @nueva);
        IF @Aplicar = 0
        BEGIN
            PRINT '(c) ENSAYO: así quedaría la rama «R» de vstLibroIVA (ponga @Aplicar = 1 para aplicarlo):';
            SELECT SUBSTRING(@def, CASE WHEN CHARINDEX(N'Suplidos-SUP', @def) > 400 THEN CHARINDEX(N'Suplidos-SUP', @def) - 400 ELSE 1 END, 800) AS TrozoCambiado;
        END
        ELSE
        BEGIN
            EXEC sys.sp_executesql @def;
            PRINT '(c) dbo.vstLibroIVA: aplicado (Suplidos-SUP).';
        END
    END
END
GO

/* ---------- Estado ---------- */
SELECT Empresa, COUNT(*) AS FilasSUP, SUM(CASE WHEN [% IVA] <> 0 OR [% RE] <> 0 THEN 1 ELSE 0 END) AS ConIva
FROM dbo.ParámetrosIVA WHERE [IVA Producto] = 'SUP' GROUP BY Empresa;
SELECT Empresa, [Nº Cuenta], Concepto, IVA FROM dbo.PlanCuentas WHERE IVA = 'SUP';
SELECT CASE WHEN OBJECT_DEFINITION(OBJECT_ID('dbo.vstLibroIVA')) LIKE N'%Suplidos-SUP%' THEN 'aplicado' ELSE 'SIN APLICAR' END AS vstLibroIVA;
GO
