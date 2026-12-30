# Tablas maestras: sus códigos

Documentación de NestoAPI para Claude, por temas (el índice está en `CLAUDE.md`). Los códigos de las tablas maestras que se eligen o se
comprueban en las ventanas de Nesto. Lo nuevo de este tema se apunta aquí; en `CLAUDE.md` solo se toca su línea del índice.

## Los códigos de las tablas maestras, varios campos de una vez (Nesto#669, 30/12/26)
- `GET api/CodigosMaestros?empresa=1&campos=CentroCoste,Delegacion,Departamento` (`CodigosMaestrosController`, `[Authorize]`, cerrado a clientes de
  la tienda) → {Empresa, Campos: [{Campo, Codigos: [{Codigo, Descripcion, Anulado, Rellena, DependeDe}]}], NoConocidos}. CONTRATO CERRADO con Nesto.
- `campos`: separados por comas, sin importar mayúsculas, en el orden pedido y sin repetir; los que no están en el catálogo van en `NoConocidos`
  (sigue siendo 200). Sin empresa o sin campos, 400.
- `Codigo` y `Descripcion` sin relleno y con las mayúsculas EXACTAS de la tabla. `Rellena` (lo que se rellena solo al elegirlo) y `DependeDe` (con
  qué valor de otro campo vale) son campo → código, null si no hay; en `Rellena`, solo las claves con valor.
- Catálogo CERRADO en `ReglaCodigosMaestros.CAMPOS`; la consulta de cada uno es fija (`LectorCodigosMaestrosSql`), de fuera nunca llega una tabla:

| Campo | Tabla | Notas |
|---|---|---|
| CentroCoste | CentrosCoste (EF) | Estado < 0 = Anulado; rellena Delegacion y Departamento |
| Delegacion | Delegaciones (SQL) | |
| Departamento | Departamentos (SQL) | una entrada por delegación, con DependeDe Delegacion |
| FormaVenta, FormaPago, Ruta | FormasVenta, FormasPago, Rutas (EF) | |
| Vendedor | Vendedores (EF) | Anulado siempre false: su Estado es otra cosa |
| TipoRuta | TiposRuta (SQL) | |
| TipoApunte | TiposApunte (SQL) | la tabla no tiene empresa |
| Diario | Diarios (SQL) | Estado < 0 = Anulado |
| IvaProducto, IvaClienteProveedor | ParámetrosIVA (EF), distintos | sin descripción (""): en ParámetrosIVA no la hay |

- Caché en memoria de 10 minutos por empresa y campo (`ServicioCodigosMaestros`): un código nuevo tarda ese rato en salir. Consultas SIN MEDIR (en la medición nocturna, «au»).
- Para añadir un campo: su nombre en `CAMPOS` y su lectura en `LectorCodigosMaestrosSql.LECTURAS` (un test exige que casen).
- Tests: `CodigosMaestrosControllerTests` (regla, JSON del contrato, caché, 400, permisos) y `CaminosTodoONadaLocalDbTests.CodigosMaestros_*`
  (LocalDB: las doce consultas; las tablas que no están en el EDMX, creadas a mano en el test).
