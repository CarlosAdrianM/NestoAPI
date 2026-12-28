/*
    Anular una ficha de cliente cuando deje de tener deuda (Carlos 28/12/26). Doc: docs/claude/clientes.md.

    Un cliente con deuda (o con productos sin servir) no se puede anular. Hasta hoy se apuntaba en un papel y se revisaba de vez en cuando.
    Ahora se apunta aquí y el job «clientes-anulacion-pendiente» (0:30 de Madrid) la anula él solo la noche en que ya nada lo impide.

    dbo.ClientesAnulacionPendiente: una fila por petición. Una petición es de UN contacto, porque anular es por contacto (el estado está en
    cada fila de Clientes); lo que lo impide se mira en toda la cuenta. Mientras la fila está «Pendiente» la ficha NO está anulada: se le
    puede vender, facturar y cobrar como siempre.
    La API la lee y escribe por SQL (fuera del EDMX) y comprueba que existe: SIN EL SCRIPT los endpoints nuevos contestan 503
    ANULACION_PENDIENTE_SIN_TABLA, el error al anular es el de siempre (no ofrece nada) y el job no hace nada.
    Se puede lanzar antes o después del deploy.

    Ejecutar en SSMS contra NV como sa (CREATE y GRANT). Idempotente: se puede lanzar dos veces (dice «ya existía»).
    PRECAUCIÓN (#542, #294): nada de índices filtrados ni de columnas calculadas indexadas. Que no haya dos «Pendiente» de la misma ficha lo
    garantiza el INSERT de la API (UPDLOCK, HOLDLOCK). Sin FK a Clientes a propósito (incidencia 1191).
    GRANT: SELECT, INSERT y UPDATE a la cuenta con la que corre la API ([NUEVAVISION\RDS2016$]). Sin DELETE: nada se borra, se cancela.

    El interruptor (no hace falta crearlo): ParametrosUsuario empresa '1', usuario «(defecto)», clave Clientes.AnulacionPendiente.
    Sin fila = encendido. «0» = no se ofrece, no se admiten peticiones nuevas y el job no anula (las apuntadas se quedan esperando).
*/

SET NOCOUNT ON;
USE NV;
GO

IF OBJECT_ID('dbo.ClientesAnulacionPendiente', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClientesAnulacionPendiente (
        Id int IDENTITY(1,1) NOT NULL,
        Empresa char(3) NOT NULL,
        Cliente char(10) NOT NULL,
        Contacto char(3) NOT NULL,
        Motivo varchar(30) NULL,                             -- catálogo MotivoCambioEstadoCliente (el mismo que al anular a mano)
        Comentario nvarchar(200) NULL,
        Usuario varchar(50) NOT NULL,                        -- quien la pidió
        FechaPeticion datetime NOT NULL CONSTRAINT DF_ClientesAnulacionPendiente_FechaPeticion DEFAULT (GETDATE()),
        Estado varchar(10) NOT NULL CONSTRAINT DF_ClientesAnulacionPendiente_Estado DEFAULT ('Pendiente'),   -- Pendiente, Anulado, Cancelada
        FechaResolucion datetime NULL,
        UsuarioResolucion varchar(50) NULL,                  -- quien canceló, quien anuló a mano o «Sistema (anulación pendiente)»
        Detalle nvarchar(500) NULL,
        CONSTRAINT PK_ClientesAnulacionPendiente PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT CK_ClientesAnulacionPendiente_Estado CHECK (Estado IN ('Pendiente', 'Anulado', 'Cancelada'))
    );
    CREATE NONCLUSTERED INDEX IX_ClientesAnulacionPendiente_Ficha ON dbo.ClientesAnulacionPendiente (Empresa, Cliente, Contacto, Estado);
    PRINT 'ClientesAnulacionPendiente: creada.';
END
ELSE
    PRINT 'ClientesAnulacionPendiente: ya existía (no se toca).';
GO

GRANT SELECT, INSERT, UPDATE ON dbo.ClientesAnulacionPendiente TO [NUEVAVISION\RDS2016$];
GO
PRINT 'ClientesAnulacionPendiente: permisos SELECT, INSERT y UPDATE dados.';
GO
