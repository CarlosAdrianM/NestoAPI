/*
    NestoAPI#914, encuestas a clientes en sombra (corte E1; Carlos 27/11/26, «adelante»). Las tablas ya están
    (Issue914e_CalidadEncuestas.sql, lanzado el 27/11), pero el interruptor nace apagado y la fila no llegó a crearse: el job
    «calidad-encuestas-sombra» (todos los días a las 4:45) ha corrido el 28, 29 y 30/11 sin guardar nada.

    Crea la fila de ParametrosUsuario empresa '1', «(defecto)», clave «Calidad.EncuestasSombra» con «1» (solo «1» enciende). A partir de
    la noche siguiente el job guarda en dbo.CalidadEncuestas las encuestas que se HABRÍAN mandado por las candidatas de la víspera. No
    envía nada a nadie (ni correo, ni push, ni WhatsApp): eso es el corte E2, que no existe todavía. No es retroactivo: los días
    anteriores se ven con GET api/Calidad/Encuestas/Simulacion (fuera de horario).

    Idempotente: si la fila ya existe, no se toca. Se puede lanzar con la cuenta de siempre (no crea objetos).
    Vuelta atrás: UPDATE de Valor a '0' (o DELETE de la fila): el job vuelve a no hacer nada.
*/

SET NOCOUNT ON;
GO

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Calidad.EncuestasSombra' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Calidad.EncuestasSombra', '(defecto)', '1', 'Issue914e2', GETDATE());
GO

-- Comprobación (solo lectura)
SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(ISNULL(Valor, '')) AS Valor, [Fecha Modificación]
FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Calidad.EncuestasSombra';
GO
