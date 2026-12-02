using ArsDocendi.Shared.Persistencia;
using Modules.Asistente.Application;
using Npgsql;
using NpgsqlTypes;

namespace Modules.Asistente.Infrastructure;

/// <summary>
/// The retrieval query of the help lane (design D4/D6). One statement over the active generation:
/// the permission predicate is part of the WHERE, so it filters BEFORE ranking and a hidden article
/// never competes for a position; then the best fragment of each article, the floor, and the top
/// few. It opens the owner connection because the <c>asistente</c> schema is denied to both
/// read-only roles.
/// </summary>
internal sealed class ConsultasDeAyuda(CadenaDuena cadena) : IConsultasDeAyuda
{
    /// <summary>Upper bound of the statement, transaction-local so no other connection inherits it.</summary>
    private const int TopeDeLaSentenciaMs = 2000;

    /// <summary>
    /// <c>DISTINCT ON</c> keeps the best fragment of each article (ties broken by fragment id so the
    /// answer is stable). Cosine similarity is <c>1 - distance</c>. The query vector is a
    /// <c>real[]</c> cast to the dimensionless <c>vector</c> column's type.
    /// </summary>
    internal static readonly string Sql =
        $"""
        SELECT modulo_slug, articulo_slug, id, tipo, puntaje
          FROM (
                SELECT DISTINCT ON (f.modulo_slug, f.articulo_slug)
                       f.modulo_slug, f.articulo_slug, f.id, f.tipo,
                       1 - (f.embedding OPERATOR(public.<=>) @consulta::real[]::public.vector) AS puntaje
                  FROM {SqlDelIndiceDeAyuda.FragmentosActivos}
                 WHERE f.modelo = @modelo
                   AND f.dimension = @dimension
                   AND {SqlDelIndiceDeAyuda.PredicadoDePermisos}
                 ORDER BY f.modulo_slug, f.articulo_slug,
                          (f.embedding OPERATOR(public.<=>) @consulta::real[]::public.vector), f.id
               ) mejor
         WHERE puntaje >= @piso
         ORDER BY puntaje DESC, modulo_slug, articulo_slug
         LIMIT @tope
        """;

    public async Task<IReadOnlyList<CandidatoDeAyuda>> BuscarAsync(BusquedaDeAyuda busqueda, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(busqueda);

        try
        {
            await using var conexion = new NpgsqlConnection(cadena.Valor);
            await conexion.OpenAsync(ct);
            await using var transaccion = await conexion.BeginTransactionAsync(ct);

            await using (var limite = new NpgsqlCommand(
                "SELECT set_config('statement_timeout', @ms, true)", conexion, transaccion))
            {
                limite.Parameters.AddWithValue("ms", TopeDeLaSentenciaMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
                await limite.ExecuteNonQueryAsync(ct);
            }

            await using var comando = new NpgsqlCommand(Sql, conexion, transaccion);
            comando.Parameters.Add(new NpgsqlParameter<float[]>("consulta", busqueda.Consulta));
            comando.Parameters.AddWithValue("modelo", busqueda.Modelo);
            comando.Parameters.AddWithValue("dimension", busqueda.Dimension);
            comando.Parameters.Add(new NpgsqlParameter("permisos", NpgsqlDbType.Array | NpgsqlDbType.Text)
            {
                Value = busqueda.Permisos.ToArray(),
            });
            comando.Parameters.AddWithValue("piso", busqueda.Piso);
            comando.Parameters.AddWithValue("tope", busqueda.Tope);

            var candidatos = new List<CandidatoDeAyuda>(busqueda.Tope);
            await using (var lector = await comando.ExecuteReaderAsync(ct))
            {
                while (await lector.ReadAsync(ct))
                {
                    candidatos.Add(new CandidatoDeAyuda(
                        lector.GetString(0),
                        lector.GetString(1),
                        lector.GetString(2),
                        TipoDeFragmentoDeBase(lector.GetString(3)),
                        lector.GetDouble(4)));
                }
            }

            await transaccion.CommitAsync(ct);
            return candidatos;
        }
        catch (Exception excepcion) when (excepcion is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            throw new FalloDeBusquedaDeAyudaException("La consulta del índice de ayuda falló.", excepcion);
        }
    }

    private static TipoDeFragmento TipoDeFragmentoDeBase(string valor) => valor switch
    {
        "articulo" => TipoDeFragmento.Articulo,
        "paso" => TipoDeFragmento.Paso,
        "pregunta" => TipoDeFragmento.Pregunta,
        "despues" => TipoDeFragmento.Despues,
        _ => throw new InvalidOperationException($"Tipo de fragmento desconocido en la base: '{valor}'."),
    };
}
