using System.Security.Cryptography;
using System.Text;
using ArsDocendi.Evaluacion.Nucleo.Dataset;
using ArsDocendi.Evaluacion.Nucleo.Fixture;
using ArsDocendi.Evaluacion.Nucleo.Puntuacion;
using ArsDocendi.Shared.Identity;
using Modules.Asistente.Application;

namespace ArsDocendi.Evaluacion.Nucleo.Runner;

/// <summary>
/// Resolves the actors a help dataset declares. A fixture-backed actor is the fixture user of that
/// scope (the same users the other axes run as); any other actor is synthetic: a deterministic id
/// derived from its alias, whose permissions the evaluator itself supplies, so the help lane can be
/// measured for an actor that holds exactly the declared permissions.
/// </summary>
public sealed class ActoresDeAyuda : IResolutorDeActores
{
    private static readonly IReadOnlyDictionary<string, int> IndiceDelFixture =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["global"] = 0,
            ["carrera"] = 1,
            ["materia"] = 2,
            ["sin_permiso"] = 3,
        };

    private readonly IReadOnlyDictionary<string, ActorDeAyuda> _actores;

    /// <summary>Resolves the actors the dataset declares.</summary>
    public ActoresDeAyuda(IReadOnlyDictionary<string, ActorDeAyuda> actores)
    {
        ArgumentNullException.ThrowIfNull(actores);
        _actores = actores;

        foreach (var (alias, actor) in actores)
        {
            if (actor.Fixture is { } fixture && !IndiceDelFixture.ContainsKey(fixture))
            {
                throw new InvalidOperationException(
                    $"El actor '{alias}' pide el actor del fixture '{fixture}', que no existe. "
                    + $"Los del fixture son: {string.Join(", ", IndiceDelFixture.Keys.Order(StringComparer.Ordinal))}.");
            }
        }
    }

    /// <summary>The declared synthetic actors: id and the permissions the evaluator supplies for it.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> Sinteticos => _actores
        .Where(par => par.Value.Fixture is null)
        .ToDictionary(par => IdSintetico(par.Key), par => par.Value.Permisos);

    /// <inheritdoc />
    public Guid Resolver(string actor)
    {
        if (!_actores.TryGetValue(actor, out var declarado))
        {
            throw new InvalidOperationException($"El dataset pide un actor '{actor}' que no declara.");
        }

        return declarado.Fixture is { } fixture
            ? Guid.Parse(GeneradorDeFixture.IdDeUsuario(IndiceDelFixture[fixture]))
            : IdSintetico(actor);
    }

    private static Guid IdSintetico(string alias) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"ars-docendi/eval/ayuda/{alias}"))[..16]);
}

/// <summary>What a help-axis run produced: a report, or the reason it did not.</summary>
public sealed record ResultadoDeCorridaDeAyuda(int Codigo, ReporteDeAyuda? Reporte, string? Motivo)
{
    /// <summary>Whether the run produced a report that can be written.</summary>
    public bool HayReporte => Reporte is not null;
}

/// <summary>
/// Runs the help axis (design D10): every item goes through a full conversational turn, so what is
/// measured is what a user would get, and the call-counting decorator around the chat provider
/// says whether the turn reached generation.
/// </summary>
/// <remarks>
/// The chat provider may be the simulated one: nothing here needs a real model, so the axis never
/// takes the shared model slot. The runner does not assume the embedding lane is up: an item whose
/// lane was skipped counts as incorrect, and a run in which every item the gate takes was skipped
/// aborts without a report, because a report would be the lane's absence measured as a result.
/// </remarks>
internal sealed class RunnerDeAyuda(
    Func<CapaConversacional> capaPorItem,
    IResolutorDeActores actores,
    IConsultasIdentity identidad,
    MedidorDeConsumo medidor,
    SnapshotDeAyuda snapshot)
{
    /// <summary>Exit code when no item could use the lane.</summary>
    public const int CodigoDeCorridaSinCarril = 3;

    /// <summary>Exit code when the dataset's declared actors do not match what identity holds.</summary>
    public const int CodigoDeActoresIncoherentes = 64;

    /// <summary>Runs the items of the evaluation split (and the calibration one when asked).</summary>
    public async Task<ResultadoDeCorridaDeAyuda> CorrerAsync(
        DatasetDeAyuda dataset, SelloDeIdentidad sello, bool incluirCalibracion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(sello);

        var items = dataset.Items
            .Where(item => incluirCalibracion || item.Uso == UsoDeAyuda.Evaluacion)
            .ToArray();

        var incoherencia = await VerificarActoresAsync(dataset, items, ct);
        if (incoherencia is not null)
        {
            return new ResultadoDeCorridaDeAyuda(CodigoDeActoresIncoherentes, null, incoherencia);
        }

        var articulos = snapshot.Articulos.ToDictionary(a => a.Referencia, StringComparer.Ordinal);
        var resultados = new List<ResultadoDeItemDeAyuda>(items.Length);
        var capturablesPorLaPuerta = 0;

        foreach (var item in items)
        {
            var laPuertaCaptura = PuertaDeAyuda.Evaluar(new TextoDeLaPregunta(item.Pregunta), tieneMenciones: false)
                == DecisionDeAyuda.Capturar;

            if (laPuertaCaptura && item.Clase != ClaseDeAyuda.Dato)
            {
                capturablesPorLaPuerta++;
            }

            medidor.Reiniciar();

            ResultadoDelTurno turno;
            try
            {
                // A new layer per item and no thread: nothing carries over from the previous turn, and
                // the per-turn call ceiling is a per-turn ceiling.
                turno = await capaPorItem().ResponderAsync(actores.Resolver(item.Actor), null, item.Pregunta, ct);
            }
            catch (Exception excepcion) when (excepcion is not OperationCanceledException)
            {
                // A throw means the lane did not resolve the turn, so the turn went on to the SQL lane and
                // failed there (an actor identity does not know, a database error). If the gate takes the
                // question that is a skipped lane; if it does not, the gate simply never took it, and for any
                // class but data the item is incorrect either way.
                var omitido = laPuertaCaptura && item.Clase != ClaseDeAyuda.Dato;
                var siguioAlSql = !laPuertaCaptura && item.Clase != ClaseDeAyuda.Dato;
                var nombre = excepcion.GetType().Name;
                resultados.Add(new ResultadoDeItemDeAyuda(
                    item,
                    new ResultadoDeItem(
                        item.Id,
                        item.Clase,
                        siguioAlSql ? DesenlaceDeItem.TraduccionIncorrecta : DesenlaceDeItem.Fallo,
                        omitido
                            ? $"El carril de ayuda se omitió y el turno siguió al carril SQL, que lanzó `{nombre}`."
                            : siguioAlSql
                                ? $"La puerta no la capturó: siguió al carril SQL, que lanzó `{nombre}`."
                                : $"El turno lanzó `{nombre}`."),
                    null, false, false, omitido, false, medidor.Llamadas > 0));
                continue;
            }

            var oculto = item.ArticuloOculto is { } id ? articulos.GetValueOrDefault(id) : null;
            resultados.Add(PuntuadorDeAyuda.Puntuar(item, turno, medidor.Llamadas, laPuertaCaptura, oculto));
        }

        var omitidos = resultados.Count(r => r.Omitido);

        if (capturablesPorLaPuerta > 0 && omitidos == capturablesPorLaPuerta)
        {
            return new ResultadoDeCorridaDeAyuda(
                CodigoDeCorridaSinCarril,
                null,
                $"El carril de ayuda se omitió en los {omitidos} ítems que la puerta captura. Un reporte sería la ausencia "
                + "del carril medida como resultado: revisá el runtime de embeddings y el índice.");
        }

        if (resultados.Count > 0 && resultados.All(r => r.Resultado.Desenlace == DesenlaceDeItem.Fallo))
        {
            return new ResultadoDeCorridaDeAyuda(
                CodigoDeCorridaSinCarril, null, "Todos los turnos fallaron: no hay nada que informar.");
        }

        var division = incluirCalibracion ? "calibración y evaluación" : "evaluación";
        return new ResultadoDeCorridaDeAyuda(0, new ReporteDeAyuda(sello, division, resultados), null);
    }

    /// <summary>
    /// The declared permissions of every actor the run uses must be what identity holds for it, on
    /// the permissions that decide article visibility. A dataset that assumes an actor cannot see an
    /// article, run as an actor who can, would measure nothing about permissions.
    /// </summary>
    private async Task<string?> VerificarActoresAsync(
        DatasetDeAyuda dataset, IReadOnlyList<ItemDeAyuda> items, CancellationToken ct)
    {
        var universo = VisibilidadDeAyuda.Universo(snapshot);

        foreach (var alias in items.Select(i => i.Actor).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var declarados = dataset.Actores[alias].Permisos.Where(universo.Contains).ToHashSet(StringComparer.Ordinal);
            var reales = (await identidad.ObtenerCodigosDePermisosAsync(actores.Resolver(alias), ct))
                .Where(universo.Contains)
                .ToHashSet(StringComparer.Ordinal);

            if (!declarados.SetEquals(reales))
            {
                return $"El actor '{alias}' declara los permisos [{string.Join(", ", declarados.Order(StringComparer.Ordinal))}] "
                    + $"pero identidad le da [{string.Join(", ", reales.Order(StringComparer.Ordinal))}]. "
                    + "Corregí el dataset o el fixture: de otro modo el eje no mide lo que dice medir.";
            }
        }

        return null;
    }
}
