using System;
using System.Collections.Generic;

namespace NestoAPI.Models.Proyectos
{
    /// <summary>NestoAPI#901: un proyecto (curso del SEPE, evento, feria, campaña…) con sus totales imputados.</summary>
    public class ProyectoDTO
    {
        public int Id { get; set; }
        public string Empresa { get; set; }
        /// <summary>Único por empresa, ≤ 20, en mayúsculas (IMPE0210-2026-1).</summary>
        public string Codigo { get; set; }
        public string Nombre { get; set; }
        /// <summary>CursoSEPE, Evento, Feria, Campana u Otro.</summary>
        public string Tipo { get; set; }
        public DateTime? FechaDesde { get; set; }
        /// <summary>Null = abierto sin fecha de fin.</summary>
        public DateTime? FechaHasta { get; set; }
        /// <summary>Solo lectura: Abierto o Cerrado (se cambia con Cerrar y Reabrir).</summary>
        public string Estado { get; set; }
        /// <summary>La referencia del curso (IMPE0210), opcional.</summary>
        public string Producto { get; set; }
        /// <summary>Evento de Nesto, opcional (sin relación dura).</summary>
        public int? EventoId { get; set; }
        public decimal? PresupuestoIngresos { get; set; }
        public decimal? PresupuestoGastos { get; set; }
        public string Comentarios { get; set; }
        public string Usuario { get; set; }
        public DateTime? FechaAlta { get; set; }
        public string UsuarioModificacion { get; set; }
        public DateTime? FechaModificacion { get; set; }
        /// <summary>Solo lectura: ingresos imputados (abonos restados).</summary>
        public decimal TotalIngresos { get; set; }
        /// <summary>Solo lectura: gastos imputados (abonos restados).</summary>
        public decimal TotalGastos { get; set; }
        /// <summary>Solo lectura: ingresos − gastos.</summary>
        public decimal Resultado { get; set; }
        public int NumeroImputaciones { get; set; }

        // Corte 2a (Carlos 02/12/26): ingreso reconocido por horas ejecutadas.
        /// <summary>Horas totales del curso (base de la regla de tres). En el PUT, null = no tocar.</summary>
        public decimal? HorasTotales { get; set; }
        /// <summary>En el PUT, null = no tocar.</summary>
        public int? SesionesTotales { get; set; }
        /// <summary>Delegación de los asientos (ALC si no se pone). En el PUT, null = no tocar.</summary>
        public string Delegacion { get; set; }
        /// <summary>Solo lectura: suma de las horas de las ejecuciones.</summary>
        public decimal HorasEjecutadas { get; set; }
        /// <summary>Solo lectura: suma de los importes de las ejecuciones (ingreso reconocido).</summary>
        public decimal ImporteReconocido { get; set; }
        /// <summary>Solo lectura: horas ejecutadas / horas totales en % (0-100, 2 decimales); null sin horas totales.</summary>
        public decimal? PorcentajeEjecutado { get; set; }

        // Corte 2b (Carlos 03/12/26): la concesión. Todo solo lectura y null si no hay concesión registrada (o sin Scripts/Issue901c).
        /// <summary>«2026/9543».</summary>
        public string Expediente { get; set; }
        public decimal? ImporteConcedido { get; set; }
        public DateTime? FechaConcesion { get; set; }
        /// <summary>Null también si está reservada sin asiento.</summary>
        public int? AsientoConcesion { get; set; }
        /// <summary>Concedido − ingreso reconocido (lo que queda en la 52200000 de este curso).</summary>
        public decimal? PendienteEjecutar { get; set; }
        /// <summary>Haber − Debe de la 47080001 con el expediente en el documento.</summary>
        public decimal? Cobrado { get; set; }
        /// <summary>Concedido − cobrado (lo que queda en la 47080001 de este curso).</summary>
        public decimal? PendienteCobrar { get; set; }

        // Corte 2c (Carlos 09/12/26): el coste de la profesora en nómina. Sin Scripts/Issue901d, null.
        /// <summary>La profesora del curso (como se escribe en el resumen de nómina). En el PUT, null = no tocar y "" = quitarla.</summary>
        public string Profesora { get; set; }
        /// <summary>La delegación de la nómina de la profesora (null = la del proyecto). En el PUT, null = no tocar y "" = quitarla.</summary>
        public string DelegacionProfesora { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2c: un curso y sus horas en POST api/Proyectos/CostesProfesora.</summary>
    public class ProyectoCosteProfesoraPedidoDTO
    {
        public int ProyectoId { get; set; }
        /// <summary>Horas de curso del mes. Null = las de las ejecuciones registradas de ese mes.</summary>
        public decimal? HorasCurso { get; set; }
    }

    /// <summary>
    /// NestoAPI#901 corte 2c: cuerpo de POST api/Proyectos/CostesProfesora (y de POST api/Proyectos/{id}/CostesProfesora, que pone ese
    /// proyecto si la lista viene vacía). Las cifras, del «Resumen Nómina» del mes.
    /// </summary>
    public class PeticionCosteProfesoraDTO
    {
        /// <summary>Por defecto, la 1.</summary>
        public string Empresa { get; set; }
        /// <summary>Cualquier día del mes de la nómina (se toma el mes).</summary>
        public DateTime? Mes { get; set; }
        /// <summary>Null = la del proyecto.</summary>
        public string Profesora { get; set; }
        /// <summary>Null = la de la profesora del proyecto o, si no, la del proyecto (ALC si no hay).</summary>
        public string DelegacionProfesora { get; set; }
        /// <summary>«Coste Cargo E»: sueldo + Seguridad Social de la empresa.</summary>
        public decimal CosteCargoEmpresa { get; set; }
        /// <summary>«Coste SS Emp».</summary>
        public decimal CosteSSEmpresa { get; set; }
        /// <summary>«Prorrata Mes» (0 si cobra por horas y no la tiene).</summary>
        public decimal Prorrata { get; set; }
        /// <summary>«Hor. Trabajada»: horas del mes en esa nómina.</summary>
        public decimal HorasTrabajadas { get; set; }
        public List<ProyectoCosteProfesoraPedidoDTO> Proyectos { get; set; } = new List<ProyectoCosteProfesoraPedidoDTO>();
        /// <summary>El apunte de sueldo elegido a mano (Contabilidad.[Nº Orden]); null = el que encuentre la API.</summary>
        public int? NumeroOrdenSueldo { get; set; }
        public int? NumeroOrdenProrrata { get; set; }
        public int? NumeroOrdenSS { get; set; }
        /// <summary>Si ese curso ya tiene el coste de esa profesora ese mes, reemplazarlo (si no, 409 COSTE_YA_IMPUTADO).</summary>
        public bool? Sustituir { get; set; }
        /// <summary>Imputar aunque el apunte ya tenga algo imputado a ese curso que no viene de aquí (409 APUNTE_YA_IMPUTADO_AL_PROYECTO).</summary>
        public bool? Confirmar { get; set; }
        /// <summary>Por defecto (y con null) TRUE: devuelve el reparto sin escribir nada.</summary>
        public bool? Ensayo { get; set; } = true;
    }

    /// <summary>NestoAPI#901 corte 2c: un apunte de nómina (el elegido, o un candidato en el 409 APUNTES_NOMINA_DUDOSOS).</summary>
    public class ApunteNominaDTO
    {
        /// <summary>«Sueldo», «Prorrata» o «SS».</summary>
        public string Parte { get; set; }
        public int NumeroOrden { get; set; }
        public string Cuenta { get; set; }
        public string Concepto { get; set; }
        public DateTime Fecha { get; set; }
        public string Documento { get; set; }
        public string Delegacion { get; set; }
        public int? Asiento { get; set; }
        /// <summary>|Debe − Haber|.</summary>
        public decimal ImporteApunte { get; set; }
        /// <summary>Lo imputado antes de esta operación (a cualquier proyecto).</summary>
        public decimal ImputadoAntes { get; set; }
        /// <summary>Lo que va a los cursos pedidos desde este apunte en esta operación.</summary>
        public decimal Importe { get; set; }
        /// <summary>Lo que quedará sin imputar en el apunte.</summary>
        public decimal PendienteDespues { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2c: lo que va a un curso.</summary>
    public class RepartoCosteProfesoraDTO
    {
        public int ProyectoId { get; set; }
        public string Codigo { get; set; }
        public decimal HorasCurso { get; set; }
        /// <summary>Las horas de las ejecuciones registradas ese mes (lo que se propone).</summary>
        public decimal HorasEjecuciones { get; set; }
        /// <summary>Coste hora × horas de curso.</summary>
        public decimal Importe { get; set; }
        public decimal ImporteSueldo { get; set; }
        public decimal ImporteProrrata { get; set; }
        public decimal ImporteSS { get; set; }
        /// <summary>Reemplaza un coste de esa profesora y mes ya registrado.</summary>
        public bool Sustituye { get; set; }
        public string Comentario { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2c: respuesta de POST api/Proyectos/CostesProfesora.</summary>
    public class ResultadoCosteProfesoraDTO
    {
        public bool Ensayo { get; set; }
        public string Empresa { get; set; }
        /// <summary>El día 1 del mes.</summary>
        public DateTime Mes { get; set; }
        public string Profesora { get; set; }
        public string DelegacionProfesora { get; set; }
        public decimal CosteCargoEmpresa { get; set; }
        public decimal CosteSSEmpresa { get; set; }
        public decimal Prorrata { get; set; }
        public decimal HorasTrabajadas { get; set; }
        /// <summary>Coste Cargo E + prorrata.</summary>
        public decimal CosteMes { get; set; }
        /// <summary>Coste Cargo E − SS.</summary>
        public decimal Sueldo { get; set; }
        /// <summary>Coste del mes / horas trabajadas, con 4 decimales (el cálculo usa la división sin redondear).</summary>
        public decimal CosteHora { get; set; }
        public List<ApunteNominaDTO> Apuntes { get; set; } = new List<ApunteNominaDTO>();
        public List<RepartoCosteProfesoraDTO> Proyectos { get; set; } = new List<RepartoCosteProfesoraDTO>();
        public decimal Total { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2c: un coste de profesora registrado (dbo.ProyectosCostesProfesora).</summary>
    public class CosteProfesoraDTO
    {
        public int Id { get; set; }
        public int ProyectoId { get; set; }
        public DateTime Mes { get; set; }
        public string Profesora { get; set; }
        public string DelegacionProfesora { get; set; }
        public decimal CosteCargoEmpresa { get; set; }
        public decimal CosteSSEmpresa { get; set; }
        public decimal Prorrata { get; set; }
        public decimal HorasTrabajadas { get; set; }
        public decimal HorasCurso { get; set; }
        public decimal CosteHora { get; set; }
        public decimal Importe { get; set; }
        public decimal ImporteSueldo { get; set; }
        public decimal ImporteProrrata { get; set; }
        public decimal ImporteSS { get; set; }
        public int? NumeroOrdenSueldo { get; set; }
        public int? NumeroOrdenProrrata { get; set; }
        public int? NumeroOrdenSS { get; set; }
        public string Usuario { get; set; }
        public DateTime? FechaAlta { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2c: horas de las ejecuciones de un mes.</summary>
    public class HorasMesProyectoDTO
    {
        public DateTime Mes { get; set; }
        public decimal Horas { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2c: GET api/Proyectos/{id}/CostesProfesora.</summary>
    public class CostesProfesoraProyectoDTO
    {
        public int ProyectoId { get; set; }
        public string Codigo { get; set; }
        public string Profesora { get; set; }
        /// <summary>La que se usaría por defecto (la de la profesora, la del proyecto o ALC).</summary>
        public string DelegacionProfesora { get; set; }
        public decimal? HorasTotales { get; set; }
        public List<CosteProfesoraDTO> Costes { get; set; } = new List<CosteProfesoraDTO>();
        /// <summary>Horas de las ejecuciones registradas, por mes (para proponer las horas de curso).</summary>
        public List<HorasMesProyectoDTO> HorasPorMes { get; set; } = new List<HorasMesProyectoDTO>();
        public decimal TotalImputado { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2b: cuerpo de POST api/Proyectos/{id}/Concesion.</summary>
    public class PeticionConcesionProyectoDTO
    {
        /// <summary>Obligatorio: «2026/9543» (también vale «FCCC/2026/9543»).</summary>
        public string Expediente { get; set; }
        /// <summary>Obligatorio: la fecha del asiento (la de la resolución).</summary>
        public DateTime? Fecha { get; set; }
        /// <summary>Lo concedido; null = el presupuesto de ingresos del proyecto. Pasa a ser el presupuesto de ingresos.</summary>
        public decimal? Importe { get; set; }
        /// <summary>Null = no tocar las del proyecto.</summary>
        public decimal? HorasTotales { get; set; }
        /// <summary>Null = no tocar las del proyecto.</summary>
        public int? SesionesTotales { get; set; }
        /// <summary>Null = no tocar la del proyecto.</summary>
        public DateTime? FechaDesde { get; set; }
        /// <summary>Null = no tocar la del proyecto.</summary>
        public DateTime? FechaHasta { get; set; }
        /// <summary>«Nº Documento» del asiento; null = el del proyecto sin la «I» del certificado (IMPE0210 → MPE0210).</summary>
        public string Curso { get; set; }
        /// <summary>Null = «Subvención MPE0210 2026». Como mucho 50.</summary>
        public string Concepto { get; set; }
        /// <summary>Por defecto TRUE (también si llega null): calcula y devuelve el asiento sin escribir nada.</summary>
        public bool? Ensayo { get; set; } = true;
        /// <summary>Contabilizar aunque haya en la 47080001 una concesión a mano del mismo curso e importe sin proyecto. Null = no.</summary>
        public bool? Confirmar { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2b: cuerpo de POST api/Proyectos/{id}/Concesion/Adoptar.</summary>
    public class PeticionAdoptarConcesionDTO
    {
        /// <summary>Contabilidad.[Nº Orden] del apunte de la 47080001 al Debe contabilizado a mano.</summary>
        public int NumeroOrdenApunte { get; set; }
        /// <summary>«2026/9543».</summary>
        public string Expediente { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2b: una línea del asiento (la que se haría en el ensayo y la que se ha hecho).</summary>
    public class LineaAsientoProyectoDTO
    {
        public string Cuenta { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        public string Concepto { get; set; }
        public string Documento { get; set; }
        public DateTime Fecha { get; set; }
        public string Delegacion { get; set; }
        public string FormaVenta { get; set; }
        public string Diario { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2b: respuesta de POST api/Proyectos/{id}/Concesion (y de …/Adoptar).</summary>
    public class ResultadoConcesionProyectoDTO
    {
        public bool Ensayo { get; set; }
        /// <summary>Ya estaba registrada igual: no se ha escrito ni contabilizado nada (repetir la petición no duplica el asiento).</summary>
        public bool YaRegistrada { get; set; }
        public int ProyectoId { get; set; }
        public string Codigo { get; set; }
        public string Expediente { get; set; }
        public string Curso { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        public string Delegacion { get; set; }
        /// <summary>47080001.</summary>
        public string CuentaDebe { get; set; }
        /// <summary>52200000.</summary>
        public string CuentaHaber { get; set; }
        /// <summary>Las líneas del asiento (vacío al adoptar o si ya estaba registrada).</summary>
        public List<LineaAsientoProyectoDTO> Lineas { get; set; } = new List<LineaAsientoProyectoDTO>();
        /// <summary>El proyecto como queda.</summary>
        public decimal? PresupuestoIngresos { get; set; }
        public decimal? HorasTotales { get; set; }
        public int? SesionesTotales { get; set; }
        public DateTime FechaDesde { get; set; }
        public DateTime? FechaHasta { get; set; }
        /// <summary>Se cambian (o se cambiarían) datos del proyecto.</summary>
        public bool CambiaProyecto { get; set; }
        /// <summary>«Contabilizada» o «Adoptada».</summary>
        public string Origen { get; set; }
        /// <summary>Null en ensayo.</summary>
        public int? Asiento { get; set; }
        /// <summary>Null en ensayo.</summary>
        public int? ConcesionId { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2b: un cobro (o devolución, en negativo) del expediente en la 47080001.</summary>
    public class CobroConcesionDTO
    {
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public string Concepto { get; set; }
        public int? Asiento { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2b: GET api/Proyectos/{id}/Concesion.</summary>
    public class ConcesionProyectoDTO
    {
        public int ProyectoId { get; set; }
        public string Codigo { get; set; }
        /// <summary>False: el proyecto no tiene concesión registrada (el resto de datos de la concesión, null).</summary>
        public bool Registrada { get; set; }
        public int? Id { get; set; }
        public string Expediente { get; set; }
        public string Curso { get; set; }
        public DateTime? Fecha { get; set; }
        public decimal? Importe { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        public int? Asiento { get; set; }
        public string Origen { get; set; }
        public string Usuario { get; set; }
        public DateTime? FechaAlta { get; set; }
        public string CuentaDeuda { get; set; }
        public string CuentaSubvencionPendiente { get; set; }
        public decimal? PresupuestoIngresos { get; set; }
        public decimal ImporteReconocido { get; set; }
        public decimal? PendienteEjecutar { get; set; }
        public decimal? Cobrado { get; set; }
        public decimal? PendienteCobrar { get; set; }
        public List<CobroConcesionDTO> Cobros { get; set; } = new List<CobroConcesionDTO>();
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>NestoAPI#901 corte 2a: una ejecución (horas de un periodo y su ingreso reconocido).</summary>
    public class EjecucionProyectoDTO
    {
        public int Id { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Horas { get; set; }
        public int? Sesiones { get; set; }
        public decimal Importe { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        /// <summary>Null = reservada sin asiento (contabilizándose, o se quedó a medias: avise a Informática).</summary>
        public int? Asiento { get; set; }
        /// <summary>«Contabilizada» (asiento de la API) o «Adoptada» (apunte hecho a mano).</summary>
        public string Origen { get; set; }
        public string Usuario { get; set; }
        public DateTime? FechaAlta { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2a: GET api/Proyectos/{id}/Ejecuciones.</summary>
    public class EjecucionesProyectoDTO
    {
        public int ProyectoId { get; set; }
        public string Codigo { get; set; }
        public string Nombre { get; set; }
        public decimal? PresupuestoIngresos { get; set; }
        public decimal? HorasTotales { get; set; }
        public int? SesionesTotales { get; set; }
        public decimal HorasEjecutadas { get; set; }
        public decimal ImporteReconocido { get; set; }
        public decimal? PorcentajeEjecutado { get; set; }
        /// <summary>Null sin horas totales.</summary>
        public decimal? HorasPendientes { get; set; }
        /// <summary>Null sin presupuesto de ingresos.</summary>
        public decimal? ImportePendiente { get; set; }
        public List<EjecucionProyectoDTO> Ejecuciones { get; set; } = new List<EjecucionProyectoDTO>();
    }

    /// <summary>NestoAPI#901 corte 2a: cuerpo de POST api/Proyectos/{id}/Ejecuciones.</summary>
    public class PeticionEjecucionProyectoDTO
    {
        /// <summary>Fecha del asiento (fin del periodo; lo normal, el último día del mes).</summary>
        public DateTime? Fecha { get; set; }
        public decimal Horas { get; set; }
        public int? Sesiones { get; set; }
        /// <summary>Opcional: por defecto «IMPP0108 31/10/26 4 sesiones (20 horas)».</summary>
        public string Concepto { get; set; }
        /// <summary>Opcional: por defecto «SUBV_» + MMAA de la fecha.</summary>
        public string Documento { get; set; }
        /// <summary>Por defecto TRUE (también si llega null): calcula sin escribir nada.</summary>
        public bool? Ensayo { get; set; } = true;
        /// <summary>Contabilizar aunque ya haya una ejecución idéntica (mismo proyecto, fecha y horas). Null = no.</summary>
        public bool? Confirmar { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2a: cuerpo de POST api/Proyectos/{id}/Ejecuciones/Adoptar.</summary>
    public class PeticionAdoptarEjecucionDTO
    {
        /// <summary>Contabilidad.[Nº Orden] del apunte de la 74000005 contabilizado a mano.</summary>
        public int NumeroOrdenApunte { get; set; }
        public decimal Horas { get; set; }
        public int? Sesiones { get; set; }
    }

    /// <summary>NestoAPI#901 corte 2a: respuesta de POST api/Proyectos/{id}/Ejecuciones (y de …/Adoptar).</summary>
    public class ResultadoEjecucionProyectoDTO
    {
        public bool Ensayo { get; set; }
        public int ProyectoId { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Horas { get; set; }
        public int? Sesiones { get; set; }
        /// <summary>Las ya ejecutadas + estas.</summary>
        public decimal HorasAcumuladas { get; set; }
        public decimal? HorasTotales { get; set; }
        /// <summary>Con estas horas.</summary>
        public decimal? PorcentajeEjecutado { get; set; }
        /// <summary>El ingreso de este periodo.</summary>
        public decimal Importe { get; set; }
        /// <summary>El ingreso reconocido con este periodo.</summary>
        public decimal ImporteAcumulado { get; set; }
        public decimal? PresupuestoIngresos { get; set; }
        /// <summary>Lo que quedará por reconocer después de este periodo.</summary>
        public decimal? ImportePendiente { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        public string CuentaDebe { get; set; }
        public string CuentaHaber { get; set; }
        public string Delegacion { get; set; }
        /// <summary>Null en ensayo.</summary>
        public int? Asiento { get; set; }
        /// <summary>Null en ensayo.</summary>
        public int? EjecucionId { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
        public string Mensaje { get; set; }
    }

    /// <summary>NestoAPI#901: una parte del apunte imputada a un proyecto.</summary>
    public class ImputacionApunteDTO
    {
        public int Id { get; set; }
        public int ProyectoId { get; set; }
        public string CodigoProyecto { get; set; }
        public string NombreProyecto { get; set; }
        public string EstadoProyecto { get; set; }
        /// <summary>Siempre positivo.</summary>
        public decimal Importe { get; set; }
        /// <summary>Del importe del apunte, con 2 decimales.</summary>
        public decimal Porcentaje { get; set; }
        public string Comentario { get; set; }
        public string Usuario { get; set; }
        public DateTime? Fecha { get; set; }
    }

    /// <summary>NestoAPI#901: un apunte de Contabilidad con lo imputado y lo pendiente.</summary>
    public class ApunteProyectoDTO
    {
        public string Empresa { get; set; }
        public int NumeroOrden { get; set; }
        public DateTime Fecha { get; set; }
        public string Cuenta { get; set; }
        public string NombreCuenta { get; set; }
        public string Concepto { get; set; }
        public string Documento { get; set; }
        public int? Asiento { get; set; }
        public string Diario { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        /// <summary>|Debe − Haber|: lo que se puede repartir (y lo que se manda como ImporteApunte en el PUT).</summary>
        public decimal ImporteApunte { get; set; }
        /// <summary>«Gasto» (6xx) o «Ingreso» (7xx).</summary>
        public string Naturaleza { get; set; }
        /// <summary>Apunte al lado contrario del natural: lo imputado RESTA (abono de compra, rectificativa de venta).</summary>
        public bool EsAbono { get; set; }
        public string Tercero { get; set; }
        /// <summary>«Proveedor», «Cliente» o null.</summary>
        public string TipoTercero { get; set; }
        public string NombreTercero { get; set; }
        public decimal Imputado { get; set; }
        /// <summary>ImporteApunte − Imputado (negativo si el apunte bajó después de imputarlo).</summary>
        public decimal Pendiente { get; set; }
        public decimal PorcentajeImputado { get; set; }
        public List<ImputacionApunteDTO> Imputaciones { get; set; } = new List<ImputacionApunteDTO>();
    }

    /// <summary>NestoAPI#901: GET api/Proyectos/ApuntesPorImputar.</summary>
    public class ApuntesPorImputarDTO
    {
        public string Empresa { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public int Pagina { get; set; }
        public int Tope { get; set; }
        /// <summary>Hay más apuntes con ese filtro (pedir la página siguiente o afinar el filtro).</summary>
        public bool HayMas { get; set; }
        public List<ApunteProyectoDTO> Apuntes { get; set; } = new List<ApunteProyectoDTO>();
    }

    /// <summary>NestoAPI#901: GET/PUT api/Proyectos/Apuntes/{numeroOrden}/Imputaciones.</summary>
    public class ImputacionesApunteDTO
    {
        public string Empresa { get; set; }
        public int NumeroOrden { get; set; }
        /// <summary>Null si el apunte ya no está en la contabilidad (y quedan imputaciones huérfanas).</summary>
        public ApunteProyectoDTO Apunte { get; set; }
        public List<ImputacionApunteDTO> Imputaciones { get; set; } = new List<ImputacionApunteDTO>();
        /// <summary>Solo en el PUT: se ha escrito algo.</summary>
        public bool Cambiado { get; set; }
        public List<string> Avisos { get; set; } = new List<string>();
    }

    /// <summary>NestoAPI#901: cuerpo del PUT api/Proyectos/Apuntes/{numeroOrden}/Imputaciones (SUSTITUYE el reparto; lista vacía = quitar).</summary>
    public class PeticionImputacionesApunteDTO
    {
        public string Empresa { get; set; }
        /// <summary>Opcional: el importe del apunte que vio quien reparte; si ya no es ese, 409 APUNTE_CAMBIADO.</summary>
        public decimal? ImporteApunte { get; set; }
        public List<ImputacionPedidaDTO> Imputaciones { get; set; } = new List<ImputacionPedidaDTO>();
    }

    public class ImputacionPedidaDTO
    {
        public int ProyectoId { get; set; }
        /// <summary>Positivo: la parte del apunte (el signo lo da el apunte).</summary>
        public decimal Importe { get; set; }
        public string Comentario { get; set; }
    }

    /// <summary>NestoAPI#901: una cuenta en la cuenta de explotación.</summary>
    public class LineaCuentaExplotacionDTO
    {
        public string Cuenta { get; set; }
        public string NombreCuenta { get; set; }
        /// <summary>Con los abonos restados.</summary>
        public decimal Importe { get; set; }
        public int NumeroApuntes { get; set; }
    }

    /// <summary>NestoAPI#901: un apunte imputado en el detalle de la cuenta de explotación.</summary>
    public class DetalleCuentaExplotacionDTO
    {
        public int IdImputacion { get; set; }
        public int NumeroOrdenApunte { get; set; }
        public DateTime Fecha { get; set; }
        public string Cuenta { get; set; }
        public string NombreCuenta { get; set; }
        public string Naturaleza { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        public int? Asiento { get; set; }
        public string Tercero { get; set; }
        public string TipoTercero { get; set; }
        public string NombreTercero { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        public decimal ImporteApunte { get; set; }
        /// <summary>Positivo, como se guarda.</summary>
        public decimal Importe { get; set; }
        /// <summary>Lo que suma (o resta, si es abono) a los ingresos o a los gastos.</summary>
        public decimal Efecto { get; set; }
        public decimal Porcentaje { get; set; }
        public string Comentario { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaImputacion { get; set; }
    }

    /// <summary>NestoAPI#901: GET api/Proyectos/{id}/CuentaExplotacion.</summary>
    public class CuentaExplotacionProyectoDTO
    {
        public ProyectoDTO Proyecto { get; set; }
        public List<LineaCuentaExplotacionDTO> Ingresos { get; set; } = new List<LineaCuentaExplotacionDTO>();
        public List<LineaCuentaExplotacionDTO> Gastos { get; set; } = new List<LineaCuentaExplotacionDTO>();
        public decimal TotalIngresos { get; set; }
        public decimal TotalGastos { get; set; }
        public decimal Resultado { get; set; }
        /// <summary>Resultado / ingresos en %; null sin ingresos.</summary>
        public decimal? Margen { get; set; }
        /// <summary>Solo si el proyecto tiene presupuesto (de ingresos o de gastos).</summary>
        public PresupuestoFrenteARealDTO Presupuesto { get; set; }
        public List<DetalleCuentaExplotacionDTO> Detalle { get; set; } = new List<DetalleCuentaExplotacionDTO>();
    }

    /// <summary>NestoAPI#901: presupuesto frente a real (informativo).</summary>
    public class PresupuestoFrenteARealDTO
    {
        public decimal? PresupuestoIngresos { get; set; }
        public decimal? PresupuestoGastos { get; set; }
        /// <summary>Con los que falten a 0.</summary>
        public decimal PresupuestoResultado { get; set; }
        /// <summary>Real − presupuesto (null si no hay ese presupuesto).</summary>
        public decimal? DesviacionIngresos { get; set; }
        public decimal? DesviacionGastos { get; set; }
        public decimal DesviacionResultado { get; set; }
    }

    /// <summary>NestoAPI#901: una cuenta en la comparativa; <see cref="Importes"/> va en el orden de <see cref="ComparativaProyectosDTO.Proyectos"/>.</summary>
    public class FilaComparativaProyectosDTO
    {
        public string Cuenta { get; set; }
        public string NombreCuenta { get; set; }
        public List<decimal> Importes { get; set; } = new List<decimal>();
    }

    /// <summary>NestoAPI#901: GET api/Proyectos/Comparativa: las cuentas de explotación lado a lado.</summary>
    public class ComparativaProyectosDTO
    {
        public List<ProyectoDTO> Proyectos { get; set; } = new List<ProyectoDTO>();
        public List<FilaComparativaProyectosDTO> Ingresos { get; set; } = new List<FilaComparativaProyectosDTO>();
        public List<FilaComparativaProyectosDTO> Gastos { get; set; } = new List<FilaComparativaProyectosDTO>();
        public List<decimal> TotalesIngresos { get; set; } = new List<decimal>();
        public List<decimal> TotalesGastos { get; set; } = new List<decimal>();
        public List<decimal> Resultados { get; set; } = new List<decimal>();
        public List<decimal?> Margenes { get; set; } = new List<decimal?>();
    }
}
