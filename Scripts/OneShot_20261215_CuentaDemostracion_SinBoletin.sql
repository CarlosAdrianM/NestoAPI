/*
    Cuenta de demostración de la app (revisión de Apple): cliente 42246 de la empresa 1, creado por la API el 15/12/26.
    El alta por la API pone siempre EnviarBoletin = 1. Con vendedor NV (decisión de Carlos), así entraría en el embudo de correos de Odoo
    y en los candidatos a eventos, y su buzón no existe. Se le quita. Una fila. Idempotente.
*/
SET NOCOUNT ON;
UPDATE p
SET EnviarBoletin = 0
FROM dbo.PersonasContactoCliente AS p
INNER JOIN dbo.Clientes AS c ON c.Empresa = p.Empresa AND c.[Nº Cliente] = p.[NºCliente] AND c.Contacto = p.Contacto
WHERE p.Empresa = '1' AND p.[NºCliente] = '42246' AND c.Nombre LIKE 'CLIENTE DE DEMOSTRACI%' AND p.EnviarBoletin = 1;
SELECT @@ROWCOUNT AS Cambiadas;

-- Comprobación: EnviarBoletin tiene que ser 0
SELECT p.[NºCliente] AS Cliente, p.Contacto, p.Número, p.Cargo, p.EnviarBoletin
FROM dbo.PersonasContactoCliente AS p WHERE p.Empresa = '1' AND p.[NºCliente] = '42246';
