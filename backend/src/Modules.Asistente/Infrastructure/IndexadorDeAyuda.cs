using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ArsDocendi.Shared.Persistencia;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Asistente.Application;
using Npgsql;

namespace Modules.Asistente.Infrastructure;

/// <summary>
/// Keeps the help index in step with the embedded article snapshot, the configured model and the
/// chunk rule (design D3). Registered unconditionally and never awaited by the host start: when
/// the runtime is down, the extension is missing or the calibration is empty, the application
/// serves every other turn and the help lane reports itself unavailable.
/// </summary>
/// <remarks>
/// Each attempt compares what is stored with what the configuration expects. A match marks the
/// index ready without a single embedding call. A mismatch embeds the whole corpus first and then
/// replaces the generation in ONE transaction (insert the new one, repoint
/// <c>ayuda_indice</c>, delete the others), so a failure at any moment leaves the previous
/// generation untouched. A session advisory lock keeps two processes from building at once; the
/// loser polls until the winner commits.
/// </remarks>
internal sealed class IndexadorDeAyuda(
    IGeneradorDeEmbeddings generador,
    IOptions<OpcionesAsistente> opciones,
    CadenaDuena cadena,
    EstadoDelIndiceDeAyuda estado,
    TimeProvider reloj,
    ILogger<IndexadorDeAyuda> log) : BackgroundService
{
    /// <summary>Waits after consecutive failed attempts; the last one repeats forever.</summary>
    internal static readonly TimeSpan[] Esperas =
    [
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60),
        TimeSpan.FromMinutes(5),
    ];

    /// <summary>How often a process that lost the build lock looks at the winner's result.</summary>
    internal static readonly TimeSpan EsperaDelPerdedor = TimeSpan.FromSeconds(5);

    private const string SqlTomarCandado = "SELECT pg_try_advisory_lock(hashtext('asistente:ayuda:indexador'))";
    private const string SqlSoltarCandado = "SELECT pg_advisory_unlock(hashtext('asistente:ayuda:indexador'))";

    private RecursosCargados? _recursos;

    /// <summary>How many attempts have started (diagnostics and tests).</summary>
    public int Intentos { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Hands control back at once: the host start never waits for the first attempt.
        await Task.Yield();

        var fallos = 0;
        while (!ct.IsCancellationRequested)
        {
            TimeSpan espera;
            FalloDelIntento? falla = null;

            try
            {
                Intentos++;
                switch (await IntentarAsync(ct))
                {
                    case ResultadoDelIntento.Terminado:
                        return;
                    default:
                        fallos = 0;
                        espera = EsperaDelPerdedor;
                        break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (FalloDelIntento f)
            {
                falla = f;
                espera = Esperas[Math.Min(fallos++, Esperas.Length - 1)];
            }
            catch (Exception excepcion)
            {
                // Nothing may escape: an unhandled exception in a BackgroundService stops the host.
                falla = new FalloDelIntento(
                    MotivoDeIndisponibilidad.Base, "inesperado", "Falló el intento de indexación.", excepcion);
                espera = Esperas[Math.Min(fallos++, Esperas.Length - 1)];
            }

            // The timer exists before the failure is published, so whoever reacts to the published
            // state can already advance a controlled clock.
            var retraso = Task.Delay(espera, reloj, ct);

            if (falla is not null)
            {
                Publicar(falla.Motivo);
                log.LogWarning(
                    falla.InnerException,
                    "Indexación del Centro de ayuda fallida ({Categoria}): {Detalle} Se reintenta en {Segundos} s.",
                    falla.Categoria,
                    falla.Message,
                    (int)espera.TotalSeconds);
            }

            try
            {
                await retraso;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task<ResultadoDelIntento> IntentarAsync(CancellationToken ct)
    {
        var valores = opciones.Value.Ayuda;

        if (string.IsNullOrWhiteSpace(valores.UrlDeEmbeddings))
        {
            Publicar(MotivoDeIndisponibilidad.SinRuntime);
            log.LogWarning(
                "Sin runtime de embeddings configurado ({Clave}): el índice del Centro de ayuda queda no disponible.",
                $"{OpcionesAsistente.Seccion}:{OpcionesDeAyuda.Seccion}:{nameof(OpcionesDeAyuda.UrlDeEmbeddings)}");
            return ResultadoDelIntento.Terminado;
        }

        RecursosCargados recursos;
        try
        {
            recursos = _recursos ??= RecursosCargados.Cargar();
        }
        catch (InvalidOperationException excepcion)
        {
            Publicar(MotivoDeIndisponibilidad.RecursoInvalido);
            log.LogError(excepcion, "Un recurso embebido del Centro de ayuda no se puede interpretar; no se indexa.");
            return ResultadoDelIntento.Terminado;
        }

        var calibracion = recursos.Calibracion.Buscar(
            valores.ModeloDeEmbeddings, valores.DimensionDeEmbeddings, ReglaDeFragmentos.Version);
        if (calibracion is not null
            && !string.Equals(calibracion.HuellaCorpus, recursos.Snapshot.Huella, StringComparison.Ordinal))
        {
            log.LogWarning(
                "La calibración del Centro de ayuda se hizo sobre otro corpus (huella {HuellaCalibrada}, actual {HuellaActual}).",
                calibracion.HuellaCorpus,
                recursos.Snapshot.Huella);
        }

        var cronometro = Stopwatch.StartNew();
        var esperada = HuellaDeEntradas(recursos.Snapshot.Huella, valores);

        // Not pooled: the build lock is a session lock and must die with this connection.
        var cadenaDedicada = new NpgsqlConnectionStringBuilder(cadena.Valor) { Pooling = false };
        await using var conexion = new NpgsqlConnection(cadenaDedicada.ConnectionString);

        try
        {
            await conexion.OpenAsync(ct);

            if (!await AyudaAsistente.EsquemaPresenteAsync(conexion, ct))
            {
                throw new FalloDelIntento(
                    MotivoDeIndisponibilidad.SinEsquema,
                    "esquema_ausente",
                    "Las tablas del índice no existen: falta la extensión vector o la migración.");
            }

            await VerificarElRuntimeAsync(valores, ct);

            var persistido = await LeerPersistidoAsync(conexion, valores, ct);
            if (Coincide(persistido, valores, esperada, recursos.Fragmentos.Count))
            {
                Publicar(persistido!, recursos, calibracion);
                log.LogInformation(
                    "Índice del Centro de ayuda al día: sin llamadas de embeddings (generación {Generacion}, {Fragmentos} fragmentos).",
                    persistido!.Generacion,
                    persistido.Fragmentos);
                return ResultadoDelIntento.Terminado;
            }

            Publicar(MotivoDeIndisponibilidad.Construyendo);

            if (!await TomarCandadoAsync(conexion, ct))
            {
                return ResultadoDelIntento.EsperandoAOtroProceso;
            }

            try
            {
                // The winner may have committed between the first read and the lock.
                persistido = await LeerPersistidoAsync(conexion, valores, ct);
                if (Coincide(persistido, valores, esperada, recursos.Fragmentos.Count))
                {
                    Publicar(persistido!, recursos, calibracion);
                    return ResultadoDelIntento.Terminado;
                }

                var generacion = await ConstruirAsync(conexion, recursos, valores, esperada, ct);
                Publicar(
                    new IndicePersistido(
                        generacion, valores.ModeloDeEmbeddings, valores.DimensionDeEmbeddings, esperada,
                        ReglaDeFragmentos.Version, recursos.Fragmentos.Count),
                    recursos,
                    calibracion);
                log.LogInformation(
                    "Índice del Centro de ayuda construido: generación {Generacion}, modelo {Modelo}, dimensión {Dimension}, {Fragmentos} fragmentos en {Milisegundos} ms.",
                    generacion,
                    valores.ModeloDeEmbeddings,
                    valores.DimensionDeEmbeddings,
                    recursos.Fragmentos.Count,
                    cronometro.ElapsedMilliseconds);
                return ResultadoDelIntento.Terminado;
            }
            finally
            {
                await SoltarCandadoAsync(conexion);
            }
        }
        catch (NpgsqlException excepcion)
        {
            throw new FalloDelIntento(
                MotivoDeIndisponibilidad.Base, "base", "La base no respondió como se esperaba.", excepcion);
        }
        catch (TimeoutException excepcion)
        {
            throw new FalloDelIntento(
                MotivoDeIndisponibilidad.Base, "base", "La base tardó demasiado en responder.", excepcion);
        }
    }

    /// <summary>The runtime must serve the configured model and, when it reports one, the pinned revision.</summary>
    private async Task VerificarElRuntimeAsync(OpcionesDeAyuda valores, CancellationToken ct)
    {
        InfoDelRuntimeDeEmbeddings info;
        try
        {
            info = await generador.ConsultarInfoAsync(ct);
        }
        catch (FalloDeEmbeddingsException falla)
        {
            throw Traducir(falla);
        }

        if (!string.Equals(info.IdDelModelo, valores.ModeloDeEmbeddings, StringComparison.Ordinal))
        {
            throw new FalloDelIntento(
                MotivoDeIndisponibilidad.ModeloDistinto,
                "modelo_distinto",
                $"El runtime sirve '{info.IdDelModelo ?? "(sin identificador)"}' y se configuró '{valores.ModeloDeEmbeddings}'.");
        }

        if (!string.IsNullOrWhiteSpace(valores.RevisionDelModelo)
            && info.RevisionDelModelo is not null
            && !string.Equals(info.RevisionDelModelo, valores.RevisionDelModelo, StringComparison.Ordinal))
        {
            throw new FalloDelIntento(
                MotivoDeIndisponibilidad.RevisionDistinta,
                "revision_distinta",
                $"El runtime reporta la revisión '{info.RevisionDelModelo}' y se fijó '{valores.RevisionDelModelo}'.");
        }
    }

    /// <summary>
    /// Embeds the whole corpus, then replaces the generation in one transaction. Nothing is written
    /// until every vector is in memory and checked.
    /// </summary>
    private async Task<Guid> ConstruirAsync(
        NpgsqlConnection conexion,
        RecursosCargados recursos,
        OpcionesDeAyuda valores,
        string huella,
        CancellationToken ct)
    {
        var vectores = new List<float[]>(recursos.Fragmentos.Count);

        foreach (var lote in recursos.Fragmentos.Chunk(Math.Max(1, valores.TamanoDeLoteDeIndexacion)))
        {
            IReadOnlyList<float[]> recibidos;
            try
            {
                recibidos = await generador.GenerarPasajesAsync([.. lote.Select(f => f.Texto)], ct);
            }
            catch (FalloDeEmbeddingsException falla)
            {
                throw Traducir(falla);
            }

            if (recibidos.Count != lote.Length
                || recibidos.Any(v => v.Length != valores.DimensionDeEmbeddings))
            {
                throw new FalloDelIntento(
                    MotivoDeIndisponibilidad.DimensionDistinta,
                    "dimension_distinta",
                    $"El generador no devolvió {lote.Length} vectores de {valores.DimensionDeEmbeddings} dimensiones.");
            }

            vectores.AddRange(recibidos);
        }

        var generacion = Guid.NewGuid();

        await using var transaccion = await conexion.BeginTransactionAsync(ct);

        await using (var insertar = new NpgsqlCommand(
            """
            INSERT INTO asistente.ayuda_fragmento
                (generacion, id, modulo_slug, articulo_slug, tipo, posicion,
                 permisos_modulo, permisos_articulo, modelo, dimension, embedding)
            VALUES
                (@generacion, @id, @modulo, @articulo, @tipo, @posicion,
                 @permisos_modulo, @permisos_articulo, @modelo, @dimension,
                 @embedding::real[]::public.vector)
            """,
            conexion,
            transaccion))
        {
            var pGeneracion = new NpgsqlParameter<Guid>("generacion", generacion);
            insertar.Parameters.Add(pGeneracion);
            var pId = new NpgsqlParameter<string>("id", string.Empty);
            insertar.Parameters.Add(pId);
            var pModulo = new NpgsqlParameter<string>("modulo", string.Empty);
            insertar.Parameters.Add(pModulo);
            var pArticulo = new NpgsqlParameter<string>("articulo", string.Empty);
            insertar.Parameters.Add(pArticulo);
            var pTipo = new NpgsqlParameter<string>("tipo", string.Empty);
            insertar.Parameters.Add(pTipo);
            var pPosicion = new NpgsqlParameter<int>("posicion", 0);
            insertar.Parameters.Add(pPosicion);
            var pPermisosModulo = new NpgsqlParameter<string[]>("permisos_modulo", []);
            insertar.Parameters.Add(pPermisosModulo);
            var pPermisosArticulo = new NpgsqlParameter<string[]>("permisos_articulo", []);
            insertar.Parameters.Add(pPermisosArticulo);
            insertar.Parameters.AddWithValue("modelo", valores.ModeloDeEmbeddings);
            insertar.Parameters.AddWithValue("dimension", valores.DimensionDeEmbeddings);
            var pEmbedding = new NpgsqlParameter<float[]>("embedding", []);
            insertar.Parameters.Add(pEmbedding);

            for (var i = 0; i < recursos.Fragmentos.Count; i++)
            {
                var fragmento = recursos.Fragmentos[i];
                pGeneracion.TypedValue = generacion;
                pId.TypedValue = fragmento.Id;
                pModulo.TypedValue = fragmento.ModuloSlug;
                pArticulo.TypedValue = fragmento.ArticuloSlug;
                pTipo.TypedValue = fragmento.TipoEnBase;
                pPosicion.TypedValue = fragmento.Posicion;
                pPermisosModulo.TypedValue = [.. fragmento.PermisosModulo];
                pPermisosArticulo.TypedValue = [.. fragmento.PermisosArticulo];
                pEmbedding.TypedValue = vectores[i];
                await insertar.ExecuteNonQueryAsync(ct);
            }
        }

        await using (var apuntar = new NpgsqlCommand(
            """
            INSERT INTO asistente.ayuda_indice
                (unica, generacion, modelo, dimension, huella_corpus, regla_de_fragmentos, construido_en)
            VALUES (true, @generacion, @modelo, @dimension, @huella, @regla, now())
            ON CONFLICT (unica) DO UPDATE SET
                generacion = EXCLUDED.generacion,
                modelo = EXCLUDED.modelo,
                dimension = EXCLUDED.dimension,
                huella_corpus = EXCLUDED.huella_corpus,
                regla_de_fragmentos = EXCLUDED.regla_de_fragmentos,
                construido_en = EXCLUDED.construido_en
            """,
            conexion,
            transaccion))
        {
            apuntar.Parameters.AddWithValue("generacion", generacion);
            apuntar.Parameters.AddWithValue("modelo", valores.ModeloDeEmbeddings);
            apuntar.Parameters.AddWithValue("dimension", valores.DimensionDeEmbeddings);
            apuntar.Parameters.AddWithValue("huella", huella);
            apuntar.Parameters.AddWithValue("regla", ReglaDeFragmentos.Version);
            await apuntar.ExecuteNonQueryAsync(ct);
        }

        await using (var limpiar = new NpgsqlCommand(
            "DELETE FROM asistente.ayuda_fragmento WHERE generacion <> @generacion", conexion, transaccion))
        {
            limpiar.Parameters.AddWithValue("generacion", generacion);
            await limpiar.ExecuteNonQueryAsync(ct);
        }

        await transaccion.CommitAsync(ct);
        return generacion;
    }

    /// <summary>
    /// What the database says the active generation is. Only fragments of the active generation,
    /// model and dimension count: leftovers of another model or dimension never make it look complete.
    /// </summary>
    private static async Task<IndicePersistido?> LeerPersistidoAsync(
        NpgsqlConnection conexion, OpcionesDeAyuda valores, CancellationToken ct)
    {
        Guid generacion;
        string modelo;
        int dimension;
        string huella;
        int regla;

        await using (var puntero = new NpgsqlCommand(
            """
            SELECT generacion, modelo, dimension, huella_corpus, regla_de_fragmentos
              FROM asistente.ayuda_indice
             WHERE unica
            """,
            conexion))
        await using (var lector = await puntero.ExecuteReaderAsync(ct))
        {
            if (!await lector.ReadAsync(ct))
            {
                return null;
            }

            generacion = lector.GetGuid(0);
            modelo = lector.GetString(1);
            dimension = lector.GetInt32(2);
            huella = lector.GetString(3);
            regla = lector.GetInt32(4);
        }

        await using var contar = new NpgsqlCommand(
            $"SELECT count(*) FROM {SqlDelIndiceDeAyuda.FragmentosActivos} "
            + "WHERE f.modelo = @modelo AND f.dimension = @dimension",
            conexion);
        contar.Parameters.AddWithValue("modelo", valores.ModeloDeEmbeddings);
        contar.Parameters.AddWithValue("dimension", valores.DimensionDeEmbeddings);
        var fragmentos = Convert.ToInt32(await contar.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);

        return new IndicePersistido(generacion, modelo, dimension, huella, regla, fragmentos);
    }

    private static bool Coincide(
        IndicePersistido? persistido, OpcionesDeAyuda valores, string huellaEsperada, int fragmentosEsperados) =>
        persistido is not null
        && string.Equals(persistido.Modelo, valores.ModeloDeEmbeddings, StringComparison.Ordinal)
        && persistido.Dimension == valores.DimensionDeEmbeddings
        && string.Equals(persistido.Huella, huellaEsperada, StringComparison.Ordinal)
        && persistido.Regla == ReglaDeFragmentos.Version
        && persistido.Fragmentos == fragmentosEsperados;

    private static async Task<bool> TomarCandadoAsync(NpgsqlConnection conexion, CancellationToken ct)
    {
        await using var comando = new NpgsqlCommand(SqlTomarCandado, conexion);
        return await comando.ExecuteScalarAsync(ct) is true;
    }

    private static async Task SoltarCandadoAsync(NpgsqlConnection conexion)
    {
        // CancellationToken.None on purpose: the lock must be released even when the host is stopping.
        if (conexion.State == System.Data.ConnectionState.Open)
        {
            await using var comando = new NpgsqlCommand(SqlSoltarCandado, conexion);
            await comando.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static FalloDelIntento Traducir(FalloDeEmbeddingsException falla) =>
        falla.Motivo == MotivoDeFalloDeEmbeddings.Dimension
            ? new FalloDelIntento(
                MotivoDeIndisponibilidad.DimensionDistinta, "dimension_distinta", falla.Message, falla)
            : new FalloDelIntento(
                MotivoDeIndisponibilidad.RuntimeInalcanzable,
                "runtime_inalcanzable",
                $"El runtime de embeddings no está disponible ({falla.Motivo}).",
                falla);

    /// <summary>
    /// The value stored in <c>ayuda_indice.huella_corpus</c>: the corpus fingerprint plus a short
    /// hash of the inputs that change what a vector means but have no column of their own (the model
    /// revision and the passage prefix), so changing either re-embeds the corpus.
    /// </summary>
    internal static string HuellaDeEntradas(string huellaDelCorpus, OpcionesDeAyuda valores)
    {
        var extra = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(valores.RevisionDelModelo + "\n" + valores.PrefijoDePasaje)));

        return $"{huellaDelCorpus}:{extra[..16]}";
    }

    private void Publicar(MotivoDeIndisponibilidad motivo) =>
        estado.Publicar(new InstantaneaDelIndiceDeAyuda(
            false, null, null, null, null, null, 0, CalibracionActual(), motivo));

    private void Publicar(IndicePersistido listo, RecursosCargados recursos, EntradaDeCalibracionDeAyuda? calibracion) =>
        estado.Publicar(new InstantaneaDelIndiceDeAyuda(
            true,
            listo.Generacion,
            listo.Modelo,
            listo.Dimension,
            recursos.Snapshot.Huella,
            listo.Regla,
            listo.Fragmentos,
            calibracion,
            MotivoDeIndisponibilidad.Ninguno));

    private EntradaDeCalibracionDeAyuda? CalibracionActual()
    {
        if (_recursos is null)
        {
            return null;
        }

        var valores = opciones.Value.Ayuda;
        return _recursos.Calibracion.Buscar(
            valores.ModeloDeEmbeddings, valores.DimensionDeEmbeddings, ReglaDeFragmentos.Version);
    }

    private enum ResultadoDelIntento
    {
        /// <summary>Ready, or nothing more can be done without a restart or a new deploy.</summary>
        Terminado,

        /// <summary>Another process holds the build lock; look again soon.</summary>
        EsperandoAOtroProceso,
    }

    private sealed record IndicePersistido(
        Guid Generacion, string Modelo, int Dimension, string Huella, int Regla, int Fragmentos);

    private sealed record RecursosCargados(
        SnapshotDeAyuda Snapshot, IReadOnlyList<FragmentoDeAyuda> Fragmentos, CalibracionDeAyuda Calibracion)
    {
        public static RecursosCargados Cargar()
        {
            var snapshot = RecursosDeAyuda.LeerSnapshot();
            return new RecursosCargados(
                snapshot, ReglaDeFragmentos.Construir(snapshot), RecursosDeAyuda.LeerCalibracion());
        }
    }

    /// <summary>A failed attempt, with the state to publish and the category to log.</summary>
    private sealed class FalloDelIntento(
        MotivoDeIndisponibilidad motivo, string categoria, string detalle, Exception? causa = null)
        : Exception(detalle, causa)
    {
        public MotivoDeIndisponibilidad Motivo { get; } = motivo;

        public string Categoria { get; } = categoria;
    }
}
