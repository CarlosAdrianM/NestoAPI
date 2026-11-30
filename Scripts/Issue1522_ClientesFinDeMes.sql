/*
    Sugerencia 1522 (Alfredo y Manuel, Facturación; Carlos 30/11/26): cómo factura el fin de mes de la API
    (POST api/FacturacionRutas/FinDeMes) a un cliente con varios contactos.
      - Sin fila, o JuntarContactos = 0: UNA FACTURA POR CONTACTO (cada contacto con sus albaranes, su dirección y sus
        condiciones de pago), como el fin de mes de Nesto viejo. Es el valor POR DEFECTO.
      - JuntarContactos = 1: todos sus contactos en una factura a la ficha principal (lo que hacía la API desde NestoAPI#727).
    Tabla aparte para no tocar Clientes (triggers de Nesto viejo, sincronización con Odoo, EDMX). La API la lee y la escribe
    (GET/PUT api/FacturacionRutas/FinDeMes/Clientes/{cliente}). Sin la tabla, la API funciona con el valor por defecto y lo
    avisa (ELMAH una vez, y en «Avisos» de la respuesta del fin de mes y de su vista previa).
    GRANT: SELECT, INSERT y UPDATE (la API no borra filas: para volver al defecto pone JuntarContactos = 0).
    Lanzar como sa en NV. Idempotente.
*/
SET NOCOUNT ON;
USE NV;
GO
IF OBJECT_ID('dbo.ClientesFinDeMes', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClientesFinDeMes (
        Empresa char(3) NOT NULL,
        Cliente char(10) NOT NULL,
        JuntarContactos bit NOT NULL CONSTRAINT DF_ClientesFinDeMes_JuntarContactos DEFAULT (0),
        Usuario nvarchar(50) NOT NULL,                  -- quien lo cambió por última vez
        Fecha datetime NOT NULL CONSTRAINT DF_ClientesFinDeMes_Fecha DEFAULT (GETDATE()),
        CONSTRAINT PK_ClientesFinDeMes PRIMARY KEY CLUSTERED (Empresa, Cliente)
    );
    PRINT 'Creada dbo.ClientesFinDeMes.';
END
ELSE
    PRINT 'dbo.ClientesFinDeMes ya existía: no se cambia.';
GO
GRANT SELECT, INSERT, UPDATE ON dbo.ClientesFinDeMes TO [NUEVAVISION\RDS2016$];
GO
-- Clientes que deben seguir juntando sus contactos en una factura (los decide Dirección; mejor por la API o desde Nesto):
-- INSERT INTO dbo.ClientesFinDeMes (Empresa, Cliente, JuntarContactos, Usuario) VALUES ('1', '12345', 1, 'NUEVAVISION\Carlos');
