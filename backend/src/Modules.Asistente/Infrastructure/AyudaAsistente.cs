using ArsDocendi.Shared.Persistencia;
using Npgsql;

namespace Modules.Asistente.Infrastructure;

/// <summary>
/// Creates the Help Center index tables and widens the cause vocabulary on an already-migrated
/// base. The tables need the <c>vector</c> type, which an administrator installs: without it the
/// DDL skips them and the help lane is unavailable.
/// </summary>
public static class AyudaAsistente
{
    /// <summary>Logical resource path of the embedded DDL.</summary>
    public const string RecursoSql = "asistente/013_asistente_ayuda.sql";

    /// <summary>
    /// Applies the DDL. Converges on a base that already has it. Returns whether the help tables
    /// exist afterwards, which is what the migrator registers in its fingerprint.
    /// </summary>
    public static async Task<bool> AplicarAsync(NpgsqlConnection conexion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conexion);

        var sql = RecursosSql.Leer(typeof(AyudaAsistente).Assembly, RecursoSql);

        await using (var transaccion = await conexion.BeginTransactionAsync(ct))
        {
            await using var ddl = new NpgsqlCommand(sql, conexion, transaccion);
            await ddl.ExecuteNonQueryAsync(ct);
            await transaccion.CommitAsync(ct);
        }

        return await EsquemaPresenteAsync(conexion, ct);
    }

    /// <summary>Whether the <c>vector</c> type is installed where the help tables expect it.</summary>
    public static async Task<bool> TipoVectorInstaladoAsync(NpgsqlConnection conexion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conexion);

        await using var comando = new NpgsqlCommand("SELECT to_regtype('public.vector') IS NOT NULL", conexion);
        return await comando.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>
    /// Whether both help tables exist. When they do not, the help lane must be skipped and the rest
    /// of the assistant keeps working.
    /// </summary>
    public static async Task<bool> EsquemaPresenteAsync(NpgsqlConnection conexion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conexion);

        await using var comando = new NpgsqlCommand(
            """
            SELECT to_regclass('asistente.ayuda_indice') IS NOT NULL
               AND to_regclass('asistente.ayuda_fragmento') IS NOT NULL
            """, conexion);
        return await comando.ExecuteScalarAsync(ct) is true;
    }
}
