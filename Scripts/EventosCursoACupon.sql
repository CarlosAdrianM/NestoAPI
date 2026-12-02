/*
    Pasar el curso a cupón con IVA (Carlos 02/12/26): POST api/Eventos/Inscripciones/{id}/PasarCursoACupon.

    Una clienta que pagó la señal de un evento quiere desgravarse el IVA: se abona la factura EXENTA del curso (rectificativa en
    su serie, CV → RC, por CopiarFactura) y se le factura en NV el producto del cupón en positivo por su base, con el IVA de su
    ficha. Las dos se liquidan entre sí en el extracto. El cupón NO se toca.

    Ejecutar en SSMS contra NV como sa (CREATE TABLE: el login nuevavision no puede). Idempotente: se puede lanzar dos veces. Se
    puede lanzar ANTES o DESPUÉS de publicar la API: la tabla NO está en el EDMX (SQL directo). Sin ella, el endpoint contesta 503
    («Falta la tabla dbo.EventosCursoACupon…») y no hace nada; la lista de inscripciones sale igual, sin el botón.

    EventosCursoACupon: lo hecho en cada inscripción, para seguir desde donde se quedó si algo falla (prdCrearAlbaránVta y
    prdCrearFacturaVta abren su propia transacción y las facturas salen a Verifactu: no cabe todo en una transacción). Una fila por
    inscripción.
      - FacturaCurso: la factura exenta del curso que se abona.
      - PedidoRectificativa / FacturaRectificativa: la rectificativa (RC).
      - PedidoCupon / FacturaCupon: la factura del cupón en NV. El pedido se apunta en la misma transacción en que se crea.
      - BaseCupon, IvaCupon, RecargoCupon, TotalCupon: lo calculado (el ensayo los enseña antes).
      - EstadoLiquidacion: Pendiente, Liquidada (los dos efectos, liquidados entre sí con prdLiquidar) o SinLiquidar (no se
        encontraron los dos efectos: lo hace Administración, que recibe un correo).
      - Estado: EnCurso, Hecho o Error (al volver a pulsar se sigue desde ahí; lo hecho no se repite).
      - ProcesandoDesde: candado para que dos personas no lo hagan a la vez (caduca a los 15 min).
    El rastro de quién y cuándo, además, en Modificaciones (Tabla 'CursoPasadoACupon').

    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas.
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.EventosCursoACupon') IS NULL
BEGIN
    CREATE TABLE dbo.EventosCursoACupon (
        InscripcionId int NOT NULL,
        Empresa char(3) NOT NULL,
        FacturaCurso char(10) NULL,
        Estado varchar(20) NOT NULL CONSTRAINT DF_EventosCursoACupon_Estado DEFAULT ('EnCurso'),
        EmpresaRectificativa char(3) NULL,
        PedidoRectificativa int NULL,
        FacturaRectificativa char(10) NULL,
        EmpresaFacturaCupon char(3) NULL,
        PedidoCupon int NULL,
        FacturaCupon char(10) NULL,
        BaseCupon decimal(10, 2) NULL,
        IvaCupon decimal(10, 2) NULL,
        RecargoCupon decimal(10, 2) NULL,
        TotalCupon decimal(10, 2) NULL,
        EstadoLiquidacion varchar(20) NULL,
        NumOrdenRectificativa int NULL,                 -- ExtractoCliente.[Nº Orden] del efecto de la rectificativa
        NumOrdenFacturaCupon int NULL,                  -- ExtractoCliente.[Nº Orden] del efecto de la factura del cupón
        Mensaje nvarchar(1000) NULL,
        Intentos int NOT NULL CONSTRAINT DF_EventosCursoACupon_Intentos DEFAULT (0),
        ProcesandoDesde datetime NULL,
        Usuario varchar(50) NOT NULL CONSTRAINT DF_EventosCursoACupon_Usuario DEFAULT (SUSER_SNAME()),
        FechaCreacion datetime NOT NULL CONSTRAINT DF_EventosCursoACupon_FechaCreacion DEFAULT (GETDATE()),
        FechaModificacion datetime NOT NULL CONSTRAINT DF_EventosCursoACupon_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_EventosCursoACupon PRIMARY KEY (InscripcionId),
        CONSTRAINT FK_EventosCursoACupon_Inscripciones FOREIGN KEY (InscripcionId) REFERENCES dbo.EventosInscripciones (Id),
        CONSTRAINT CK_EventosCursoACupon_Estado CHECK (Estado IN ('EnCurso', 'Hecho', 'Error')),
        CONSTRAINT CK_EventosCursoACupon_Liquidacion CHECK (EstadoLiquidacion IS NULL OR EstadoLiquidacion IN ('Pendiente', 'Liquidada', 'SinLiquidar'))
    );
END
GO

-- BD de negocio: la API corre con la cuenta de máquina de RDS2016
GRANT SELECT, INSERT, UPDATE ON dbo.EventosCursoACupon TO [NUEVAVISION\RDS2016$];
GO

SELECT CASE WHEN OBJECT_ID('dbo.EventosCursoACupon') IS NULL THEN 'FALTA dbo.EventosCursoACupon' ELSE 'dbo.EventosCursoACupon lista' END AS Comprobacion;
GO
