using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Clientes
{
    public interface IServicioDejarDeVisitar
    {
        /// <summary>
        /// Los otros contactos del cliente que lleva <paramref name="vendedor"/> (y que el PUT quitaría también si se piden). Vacía si el
        /// vendedor no lleva el contacto del rapport o no lleva ninguno más. Null si el contacto del rapport no existe.
        /// </summary>
        Task<List<OtroContactoDejarDeVisitarDTO>> OtrosContactos(string empresa, string cliente, string contacto, string vendedor);

        /// <summary>
        /// El contacto del rapport y los de <see cref="ClienteCrear.OtrosContactos"/>, con el mismo tratamiento y guardado todo o nada.
        /// Devuelve las fichas modificadas. <see cref="ValidationException"/> (400) si algún contacto pedido no se puede quitar;
        /// <see cref="NotFoundException"/> (404) si el del rapport no existe.
        /// </summary>
        Task<List<Cliente>> DejarDeVisitarConOtros(ClienteCrear peticion);
    }

    /// <summary>
    /// Sugerencia 752 (Carlos 14/12/26): el servicio fino de «Quitar de mi listado» con otros contactos de la misma ficha. La decisión es de
    /// <see cref="ReglaOtrosContactosDejarDeVisitar"/>; el tratamiento de cada contacto es EL de siempre (<see cref="IGestorClientes.DejarDeVisitar(NVEntities, ClienteCrear, string)"/>),
    /// primero el del rapport y luego los demás, sobre el mismo contexto; nada se escribe hasta el final, y se escribe en UNA unidad de
    /// trabajo (<see cref="UnidadDeTrabajo.TodoONadaAsync(System.Data.Entity.DbContext, string, Func{IUnidadDeTrabajo, Task}, Func{Task{string}})"/>).
    /// </summary>
    public class ServicioDejarDeVisitar : IServicioDejarDeVisitar
    {
        private readonly NVEntities db;
        private readonly IGestorClientes gestor;

        public ServicioDejarDeVisitar(NVEntities db, IGestorClientes gestor)
        {
            this.db = db;
            this.gestor = gestor;
            LeerFichas = LeerFichasDeLaBaseDeDatos;
            BuscarSeguido = BuscarSeguidoEnElContexto;
            Cargar = CargarDeLaBaseDeDatos;
            Guardar = GuardarTodoONada;
        }

        /// <summary>
        /// Un contacto con su fila de peluquería, si el contexto aún no lo sigue (DejarDeVisitar ya carga los demás contactos, así que en la
        /// práctica no hace falta). Sustituible en los tests.
        /// </summary>
        internal Func<string, string, string, Task<Cliente>> Cargar { get; set; }

        /// <summary>Todos los contactos del cliente (una consulta, sin seguimiento). Sustituible en los tests.</summary>
        internal Func<string, string, Task<List<FichaContactoDejarDeVisitar>>> LeerFichas { get; set; }

        /// <summary>La ficha que ya sigue el contexto (la ha cargado o tocado el tratamiento de otro contacto); null si no. Sustituible en los tests.</summary>
        internal Func<string, string, string, Cliente> BuscarSeguido { get; set; }

        /// <summary>Marca y guarda las fichas modificadas. Sustituible en los tests.</summary>
        internal Func<string, List<Cliente>, Task> Guardar { get; set; }

        public async Task<List<OtroContactoDejarDeVisitarDTO>> OtrosContactos(string empresa, string cliente, string contacto, string vendedor)
        {
            List<FichaContactoDejarDeVisitar> fichas = await LeerFichas(empresa, cliente).ConfigureAwait(false);
            if (ReglaOtrosContactosDejarDeVisitar.Buscar(fichas, contacto) == null)
            {
                return null;
            }
            return ReglaOtrosContactosDejarDeVisitar.OtrosDelVendedor(fichas, contacto, vendedor)
                .Select(ReglaOtrosContactosDejarDeVisitar.ADto)
                .ToList();
        }

        public async Task<List<Cliente>> DejarDeVisitarConOtros(ClienteCrear peticion)
        {
            if (peticion == null)
            {
                throw new ValidationException("Falta la petición.");
            }
            List<FichaContactoDejarDeVisitar> fichas = await LeerFichas(peticion.Empresa, peticion.Cliente).ConfigureAwait(false);
            FichaContactoDejarDeVisitar fichaRapport = ReglaOtrosContactosDejarDeVisitar.Buscar(fichas, peticion.Contacto);
            if (fichaRapport == null)
            {
                throw new NotFoundException($"No existe el cliente {peticion.Empresa}/{peticion.Cliente}/{peticion.Contacto}");
            }
            // Todo se comprueba con la ficha como la vio el usuario, ANTES de tocar nada.
            string motivo = ReglaOtrosContactosDejarDeVisitar.MotivoNoSePuede(fichas, peticion, peticion.OtrosContactos);
            if (motivo != null)
            {
                throw new ValidationException(motivo);
            }
            string vendedor = ReglaOtrosContactosDejarDeVisitar.VendedorQueSeLoQuita(fichaRapport, peticion);
            List<string> otros = ReglaOtrosContactosDejarDeVisitar.Normalizar(peticion.OtrosContactos, peticion.Contacto);

            var modificados = new List<Cliente>();
            // El del rapport, exactamente como siempre.
            modificados.AddRange(await gestor.DejarDeVisitar(db, peticion, peticion.Contacto).ConfigureAwait(false) ?? new List<Cliente>());
            Cliente rapportTratado = modificados.LastOrDefault(c => MismoContacto(c?.Contacto, peticion.Contacto));

            foreach (string otro in otros)
            {
                if (ReglaOtrosContactosDejarDeVisitar.EsSoloVendedor(ReglaOtrosContactosDejarDeVisitar.Buscar(fichas, otro)))
                {
                    // Estado 7 (comisiona sin visita): SOLO el vendedor que le ha quedado al del rapport; el estado no se toca.
                    Cliente contacto7 = modificados.LastOrDefault(c => MismoContacto(c?.Contacto, otro))
                        ?? BuscarSeguido(peticion.Empresa, peticion.Cliente, otro)
                        ?? await Cargar(peticion.Empresa, peticion.Cliente, otro).ConfigureAwait(false);
                    if (ReglaOtrosContactosDejarDeVisitar.AplicarSoloVendedor(contacto7, rapportTratado, vendedor, peticion.Usuario))
                    {
                        modificados.Add(contacto7);
                    }
                    continue;
                }
                // Con la ficha como esté AHORA: el tratamiento de un contacto anterior puede haberla movido ya.
                Cliente seguido = modificados.LastOrDefault(c => MismoContacto(c?.Contacto, otro)) ?? BuscarSeguido(peticion.Empresa, peticion.Cliente, otro);
                FichaContactoDejarDeVisitar actual = seguido != null
                    ? ReglaOtrosContactosDejarDeVisitar.FichaDe(seguido)
                    : ReglaOtrosContactosDejarDeVisitar.Buscar(fichas, otro);
                ClienteCrear peticionOtro = ReglaOtrosContactosDejarDeVisitar.PeticionParaContacto(peticion, actual, vendedor);
                if (peticionOtro == null)
                {
                    continue;
                }
                modificados.AddRange(await gestor.DejarDeVisitar(db, peticionOtro, peticion.Contacto).ConfigureAwait(false) ?? new List<Cliente>());
            }

            await Guardar($"Dejar de visitar el cliente {peticion.Cliente?.Trim()} (contacto {peticion.Contacto?.Trim()} y {string.Join(", ", otros)})", modificados).ConfigureAwait(false);
            return modificados;
        }

        private static bool MismoContacto(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        private async Task<List<FichaContactoDejarDeVisitar>> LeerFichasDeLaBaseDeDatos(string empresa, string cliente)
        {
            string grupoPeluqueria = Constantes.Productos.GRUPO_PELUQUERIA;
            return await db.Clientes.AsNoTracking()
                .Where(c => c.Empresa == empresa && c.Nº_Cliente == cliente)
                .Select(c => new FichaContactoDejarDeVisitar
                {
                    Contacto = c.Contacto,
                    Nombre = c.Nombre,
                    Direccion = c.Dirección,
                    Poblacion = c.Población,
                    Estado = c.Estado,
                    Vendedor = c.Vendedor,
                    VendedorPeluqueria = c.VendedoresClienteGrupoProductoes
                        .Where(v => v.GrupoProducto == grupoPeluqueria)
                        .Select(v => v.Vendedor)
                        .FirstOrDefault()
                })
                .ToListAsync().ConfigureAwait(false);
        }

        private Cliente BuscarSeguidoEnElContexto(string empresa, string cliente, string contacto)
        {
            return db.ChangeTracker.Entries<Cliente>()
                .Select(e => e.Entity)
                .FirstOrDefault(c => MismoContacto(c.Empresa, empresa) && MismoContacto(c.Nº_Cliente, cliente) && MismoContacto(c.Contacto, contacto));
        }

        private Task<Cliente> CargarDeLaBaseDeDatos(string empresa, string cliente, string contacto)
        {
            return db.Clientes.Include(c => c.VendedoresClienteGrupoProductoes)
                .SingleOrDefaultAsync(c => c.Empresa == empresa && c.Nº_Cliente == cliente && c.Contacto == contacto);
        }

        private Task GuardarTodoONada(string operacion, List<Cliente> modificados)
        {
            return UnidadDeTrabajo.TodoONadaAsync(db, operacion, async u =>
            {
                // 29/12/26 (cliente 41035, contactos 0 y 2): dos fichas que se apuntan una a otra como entrega por defecto no se
                // pueden escribir en el MISMO SaveChanges («Circular relationships with referential integrity constraints
                // detected»: la empresa y el cliente son a la vez clave y clave ajena). Se escriben de una en una, dentro de
                // la misma transacción: sigue siendo todo o nada. Lo que no son fichas (filas de peluquería) va con la primera.
                db.ChangeTracker.DetectChanges();
                List<Cliente> fichas = modificados.Where(c => c != null)
                    .Concat(db.ChangeTracker.Entries<Cliente>().Where(e => e.State == EntityState.Modified).Select(e => e.Entity))
                    .Distinct()
                    .ToList();
                // Pasar una ficha de Modified a Unchanged le DEVUELVE los valores leídos (DbContext lo trata como «rechazar
                // cambios»): se guardan antes los que lleva y se le vuelven a poner al escribirla.
                var valores = new Dictionary<Cliente, System.Data.Entity.Infrastructure.DbPropertyValues>();
                foreach (Cliente ficha in fichas)
                {
                    System.Data.Entity.Infrastructure.DbEntityEntry<Cliente> entrada = db.Entry(ficha);
                    if (entrada.State == EntityState.Detached)
                    {
                        _ = db.Clientes.Attach(ficha);
                    }
                    valores[ficha] = entrada.CurrentValues.Clone();
                    entrada.State = EntityState.Unchanged;
                }
                if (fichas.Count == 0)
                {
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                }
                foreach (Cliente ficha in fichas)
                {
                    System.Data.Entity.Infrastructure.DbEntityEntry<Cliente> entrada = db.Entry(ficha);
                    entrada.CurrentValues.SetValues(valores[ficha]);
                    entrada.State = EntityState.Modified;
                    _ = await db.SaveChangesAsync().ConfigureAwait(false);
                }
            });
        }
    }
}
