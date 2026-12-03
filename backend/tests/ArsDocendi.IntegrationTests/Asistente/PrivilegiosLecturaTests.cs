using ArsDocendi.IntegrationTests.Infraestructura;
using Npgsql;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// Comprueba los privilegios del asistente donde importa: conectado como los roles reales, contra la base real.
/// </summary>
public sealed class PrivilegiosLecturaTests(PostgresFixture postgres)
    : ClasePostgresAislada(postgres, "asistente_privilegios")
{
    /// <summary>Código SQLSTATE de <c>insufficient_privilege</c>.</summary>
    private const string PrivilegioInsuficiente = "42501";

    [Fact]
    public async Task Una_columna_personal_la_lee_solo_el_rol_con_datos_personales()
    {
        await SembrarPersonaAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(false, "SELECT documento FROM identity.personas"));
        Assert.Equal(PrivilegioInsuficiente, error.SqlState);

        var conPii = await ContarComoAsistenteAsync(true, "SELECT documento FROM identity.personas");
        Assert.Equal(1, conPii);
    }

    [Fact]
    public async Task Un_select_estrella_sobre_personas_falla_con_el_rol_basico()
    {
        await SembrarPersonaAsync();

        // La tabla tiene columnas no concedidas, así que el asterisco las alcanza.
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(false, "SELECT * FROM identity.personas"));

        Assert.Equal(PrivilegioInsuficiente, error.SqlState);
    }

    [Fact]
    public async Task Las_columnas_concedidas_se_leen_con_el_rol_basico()
    {
        await SembrarPersonaAsync();

        var filas = await ContarComoAsistenteAsync(
            false, "SELECT id, legajo, nombre, apellido FROM identity.personas");

        Assert.Equal(1, filas);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task El_schema_de_auditoria_es_inalcanzable(bool conDatosPersonales)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(conDatosPersonales, "SELECT * FROM audit.change_log"));

        Assert.Equal(PrivilegioInsuficiente, error.SqlState);
        Assert.Contains("audit", error.MessageText, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task La_cache_de_idempotencia_es_inalcanzable(bool conDatosPersonales)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(
                conDatosPersonales, "SELECT * FROM designaciones.idempotencia_comandos"));

        Assert.Equal(PrivilegioInsuficiente, error.SqlState);
    }

    // Regression guard for TD-012: the feedback table lives inside `asistente`, already denied
    // wholesale, and stays that way with no per-table GRANT of its own.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_feedback_table_is_unreachable_by_either_read_only_role(bool conDatosPersonales)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(
                conDatosPersonales, "SELECT * FROM asistente.retroalimentacion_turno"));

        Assert.Equal(PrivilegioInsuficiente, error.SqlState);
    }

    // Regression guard for asistente-historial-conversaciones: own history is actor-linked ON
    // PURPOSE (unlike registro_analitico/registro_operativo), which is exactly why it must stay out
    // of the assistant's own reach — the assistant cannot answer "what did fulano ask" through its
    // own SQL carril, the same way it cannot read the existing anonymous registers.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task El_historial_de_conversaciones_es_inalcanzable_por_ninguno_de_los_dos_roles(
        bool conDatosPersonales)
    {
        var errorHilo = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(
                conDatosPersonales, "SELECT * FROM asistente.hilo_historico"));
        Assert.Equal(PrivilegioInsuficiente, errorHilo.SqlState);

        var errorTurno = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(
                conDatosPersonales, "SELECT * FROM asistente.turno_historico"));
        Assert.Equal(PrivilegioInsuficiente, errorTurno.SqlState);
    }

    // Regression guard for asistente-acceso-de-soporte-al-historial: the audit trail of support
    // reads has to stay unreachable too, or the assistant's own SQL carril would become a second,
    // unaudited path to "who read whose history".
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task La_auditoria_de_acceso_de_soporte_es_inalcanzable_por_ninguno_de_los_dos_roles(
        bool conDatosPersonales)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(
                conDatosPersonales, "SELECT * FROM asistente.auditoria_acceso_historial"));

        Assert.Equal(PrivilegioInsuficiente, error.SqlState);
    }

    // Regression guard for asistente-administracion-de-uso (design.md D13, AGENTS.md rule 11
    // unaffected): the seven new administration-of-use tables live inside `asistente`, already
    // denied wholesale, and stay that way with no per-table GRANT — including the audit trail (task
    // 8.4), which would otherwise become a second, unaudited path to reading who edited what budget.
    [Theory]
    [InlineData(false, "presupuesto_rol")]
    [InlineData(true, "presupuesto_rol")]
    [InlineData(false, "presupuesto_usuario")]
    [InlineData(true, "presupuesto_usuario")]
    [InlineData(false, "tope_organizacional")]
    [InlineData(true, "tope_organizacional")]
    [InlineData(false, "consumo_organizacional_mensual")]
    [InlineData(true, "consumo_organizacional_mensual")]
    [InlineData(false, "tabla_de_precios")]
    [InlineData(true, "tabla_de_precios")]
    [InlineData(false, "modo_mantenimiento")]
    [InlineData(true, "modo_mantenimiento")]
    [InlineData(false, "auditoria_administracion")]
    [InlineData(true, "auditoria_administracion")]
    [InlineData(false, "credencial_de_proveedor")]
    [InlineData(true, "credencial_de_proveedor")]
    [InlineData(false, "modelo_vigente")]
    [InlineData(true, "modelo_vigente")]
    [InlineData(false, "catalogo_de_modelos")]
    [InlineData(true, "catalogo_de_modelos")]
    [InlineData(false, "auditoria_revision_de_calidad")]
    [InlineData(true, "auditoria_revision_de_calidad")]
    [InlineData(false, "ayuda_indice")]
    [InlineData(true, "ayuda_indice")]
    [InlineData(false, "ayuda_fragmento")]
    [InlineData(true, "ayuda_fragmento")]
    public async Task La_administracion_de_uso_es_inalcanzable_por_ninguno_de_los_dos_roles(
        bool conDatosPersonales, string tabla)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(conDatosPersonales, $"SELECT * FROM asistente.{tabla}"));

        Assert.Equal(PrivilegioInsuficiente, error.SqlState);
    }

    // The import log names the user who ran each import and answers no catalog question: the engine
    // must reject it for lack of privilege, not return zero rows (which RLS could also produce).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task El_registro_de_importaciones_de_comisiones_es_inalcanzable(bool conDatosPersonales)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(
                conDatosPersonales, "SELECT id FROM comisiones.sga_importaciones"));

        Assert.Equal(PrivilegioInsuficiente, error.SqlState);
    }

    [Theory]
    [InlineData(false, "importacion_id", "comisiones.sga_comisiones")]
    [InlineData(true, "importacion_id", "comisiones.sga_comisiones")]
    [InlineData(false, "asignacion_guarani_id", "comisiones.sga_comision_horarios")]
    [InlineData(true, "asignacion_guarani_id", "comisiones.sga_comision_horarios")]
    [InlineData(false, "azure_oid", "identity.users")]
    [InlineData(true, "azure_oid", "identity.users")]
    [InlineData(false, "granted_by", "identity.user_roles")]
    [InlineData(true, "granted_by", "identity.user_roles")]
    [InlineData(false, "snapshot", "designaciones.pedidos")]
    [InlineData(true, "snapshot", "designaciones.pedidos")]
    [InlineData(false, "uri", "designaciones.pedido_adjuntos")]
    [InlineData(true, "uri", "designaciones.pedido_adjuntos")]
    public async Task Una_columna_denegada_no_se_lee_con_ninguno_de_los_dos_roles(
        bool conDatosPersonales, string columna, string tabla)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(conDatosPersonales, $"SELECT {columna} FROM {tabla}"));

        Assert.Equal(PrivilegioInsuficiente, error.SqlState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ningun_rol_puede_mutar(bool conDatosPersonales)
    {
        string[] mutaciones =
        [
            "INSERT INTO designaciones.periodos (id, nombre, carga_desde, carga_hasta, impacto_desde, impacto_hasta) "
                + "VALUES (gen_random_uuid(), 'x', DATE '2026-01-01', DATE '2026-02-01', DATE '2026-03-01', DATE '2026-12-31')",
            "UPDATE designaciones.periodos SET nombre = 'x'",
            "DELETE FROM designaciones.periodos",
            "TRUNCATE designaciones.periodos",
            "UPDATE identity.personas SET nombre = 'x'",
            "DELETE FROM identity.personas",
            "UPDATE comisiones.sga_comisiones SET nombre = 'x'",
            "DELETE FROM comisiones.sga_comisiones",
            "TRUNCATE comisiones.sga_comision_docentes",
            "UPDATE aulas.solicitudes_reserva SET estado = 'aprobada'",
            "DELETE FROM aulas.solicitudes_reserva",
            "INSERT INTO aulas.solicitudes_reserva (docente_id, dia, horario_desde, horario_hasta, "
                + "cantidad_alumnos_aprox, materia_id, comision) "
                + "SELECT id, DATE '2026-03-20', '08:00', '09:00', 1, id, '01' FROM identity.personas LIMIT 1",
            "INSERT INTO comisiones.sga_comision_horarios (comision_guarani_id, asignacion_guarani_id, dia, desde, hasta) "
                + "VALUES ('C1', 'A1', 1, '08:00', '09:00')",
        ];

        foreach (var sentencia in mutaciones)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() =>
                ConsultarComoAsistenteAsync(conDatosPersonales, sentencia));

            Assert.Equal(PrivilegioInsuficiente, error.SqlState);
        }
    }

    [Fact]
    public async Task El_search_path_del_asistente_obliga_a_calificar_los_nombres()
    {
        // Contrapartida del search_path vacío: sin schema, el nombre no resuelve.
        // Sostiene que la SQL generada tenga que decir qué tabla toca.
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ConsultarComoAsistenteAsync(false, "SELECT id FROM personas"));

        Assert.Equal("42P01", error.SqlState);
    }

    // ------------------------------------------------------------------------------ apoyo

    private async Task SembrarPersonaAsync()
    {
        await using var conexion = await AbrirConexionAsync();
        await using var comando = new NpgsqlCommand(
            """
            INSERT INTO identity.personas (id, documento, nombre, apellido, legajo)
            VALUES (gen_random_uuid(), @documento, 'Barbara', 'Liskov', @legajo)
            """, conexion);
        comando.Parameters.AddWithValue("documento", $"D-{Guid.NewGuid():N}");
        comando.Parameters.AddWithValue("legajo", $"L-{Guid.NewGuid():N}"[..12]);

        await comando.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<int> ContarComoAsistenteAsync(bool conDatosPersonales, string sql)
    {
        await using var conexion = await AbrirConexionComoAsistenteAsync(conDatosPersonales);
        await using var comando = new NpgsqlCommand(sql, conexion);
        await using var lector = await comando.ExecuteReaderAsync(TestContext.Current.CancellationToken);

        var filas = 0;
        while (await lector.ReadAsync(TestContext.Current.CancellationToken))
        {
            filas++;
        }

        return filas;
    }

    private async Task ConsultarComoAsistenteAsync(bool conDatosPersonales, string sql)
    {
        await using var conexion = await AbrirConexionComoAsistenteAsync(conDatosPersonales);
        await using var comando = new NpgsqlCommand(sql, conexion);
        await comando.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
