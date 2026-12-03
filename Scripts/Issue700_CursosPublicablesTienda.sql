/*
    NestoAPI#700 corte 1 (Carlos 03/12/26): lista de cursos simples que van a la tienda aunque sean productos ficticios.
    ParametrosUsuario empresa '1', usuario '(defecto)', clave 'Tienda.CursosPublicables', valor = referencias separadas por comas.

    Este script crea la fila VACÍA: vacía (o sin fila) = no pasa ningún curso, como hasta ahora. Carlos la rellenará con '90079,90080'
    cuando el módulo de la tienda esté listo (CarlosAdrianM/prestashop-nestosync#41):

        UPDATE ParametrosUsuario SET Valor = '90079,90080', Usuario2 = SUSER_SNAME(), [Fecha Modificación] = GETDATE()
        WHERE Empresa = '1' AND Usuario = '(defecto)' AND Clave = 'Tienda.CursosPublicables';

    La API la lee con caché de 5 minutos. Después de rellenarla, para que el curso viaje hay que volver a guardar su ficha de tienda en
    Nesto (o api/Productos/Publicar/90079): rellenar la lista no publica nada por sí sola.
    NO abrir a todo el grupo CUR: en la tienda hay 67 fichas 900xx que empezarían a pisarse.

    Idempotente: si la fila ya existe no la toca. Sin GRANT nuevo.
*/

SET NOCOUNT ON;

IF NOT EXISTS (SELECT 1 FROM ParametrosUsuario WHERE Empresa = '1' AND Clave = 'Tienda.CursosPublicables' AND Usuario = '(defecto)')
    INSERT INTO ParametrosUsuario (Empresa, Clave, Usuario, Valor, Usuario2, [Fecha Modificación])
    VALUES ('1', 'Tienda.CursosPublicables', '(defecto)', '', 'Issue700', GETDATE());
GO

SELECT RTRIM(Clave) AS Clave, RTRIM(Usuario) AS Usuario, RTRIM(Valor) AS Valor FROM ParametrosUsuario
WHERE Empresa = '1' AND Clave = 'Tienda.CursosPublicables';
GO
