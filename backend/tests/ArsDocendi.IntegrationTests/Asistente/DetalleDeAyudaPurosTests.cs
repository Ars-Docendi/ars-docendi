using System.Security.Cryptography;
using System.Text;
using Modules.Asistente;
using Modules.Asistente.Application;
using Modules.Asistente.Infrastructure;

namespace ArsDocendi.IntegrationTests.Asistente;

/// <summary>
/// The pure guarantees behind «Más detalle» (design D9/D11): the sealed instructions do not drift, the
/// model is grounded on the whole article as text, a refusal is recognised however it is worded, and
/// no article can silently outgrow the model's context.
/// </summary>
public sealed class DetalleDeAyudaPurosTests
{
    /// <summary>
    /// SHA-256 of the spike's run-C instructions with the file's final newline trimmed, which is how
    /// the spike sent them (the untrimmed file hashes to 667e0ba3…3678). The faithfulness the spike
    /// measured, and the help axis seals, belong to exactly these bytes.
    /// </summary>
    private const string HuellaDeLasInstrucciones = "ad561b32059fa5ef0b25a06dcdd14774da2f4a903c9681a02eba77d42bfe15ec";

    // 13,312 is the smallest context the local-model doc declares a supported slot; the output
    // ceiling leaves the rest to the prompt. Two characters per token is conservative: the spike
    // measured 3.45 to 3.76 on this prompt with the dev tokenizer.
    private const int ContextoMasChicoEnTokens = 13_312;
    private const double CaracteresPorTokenConservador = 2.0;
    private const int PreguntaLargaEnCaracteres = 2_000;

    private static readonly int LimiteDeCaracteres =
        (int)((ContextoMasChicoEnTokens - new OpcionesDeAyuda().TopeDeTokensDelDetalle) * CaracteresPorTokenConservador);

    [Fact]
    public void The_embedded_instructions_are_the_spike_text_byte_for_byte()
    {
        var huella = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(InstruccionesDelDetalle.Texto)));

        Assert.Equal(HuellaDeLasInstrucciones, huella);
    }

    [Fact]
    public void Every_article_renders_whole_as_plain_text_without_raw_structures()
    {
        var snapshot = RecursosDeAyuda.LeerSnapshot();
        var modulos = snapshot.Modulos.ToDictionary(m => m.Slug);

        foreach (var articulo in snapshot.Articulos)
        {
            var texto = RenderizadorDeArticulo.Renderizar(articulo, modulos[articulo.ModuloSlug]);

            // What the model must be able to quote is all there, in order.
            Assert.Contains($"Módulo: {modulos[articulo.ModuloSlug].Titulo}", texto);
            for (var i = 0; i < articulo.Pasos.Count; i++)
            {
                Assert.Contains($"Paso {i + 1}: {articulo.Pasos[i].Titulo}\n{articulo.Pasos[i].Cuerpo}", texto);
                if (articulo.Pasos[i].Nota is { } nota)
                {
                    Assert.Contains("Nota: ", texto);
                    Assert.Contains(nota.Cuerpo, texto);
                }
            }

            foreach (var pregunta in articulo.Preguntas)
            {
                Assert.Contains($"P: {pregunta.Pregunta}\nR: {pregunta.Respuesta}", texto);
            }

            foreach (var vineta in articulo.Despues?.Vinetas ?? [])
            {
                Assert.Contains($"- {vineta.Termino}: {vineta.Descripcion}", texto);
            }

            // The first spike run rendered notes as dictionaries and one answer degraded: no record
            // or collection ever reaches the prompt.
            Assert.DoesNotContain("NotaDeAyuda", texto);
            Assert.DoesNotContain("VinetaDeAyuda", texto);
            Assert.DoesNotContain("KeyValuePair", texto);
            Assert.DoesNotContain('\r', texto);
            Assert.Equal(texto.Trim(), texto);
        }
    }

    [Theory]
    [InlineData("Este artículo no responde esa pregunta.")]
    [InlineData("«Este artículo no responde esa pregunta.»")]
    [InlineData("El artículo no responde esa pregunta.")]
    [InlineData("  ESTE ARTICULO NO RESPONDE ESA PREGUNTA  ")]
    [InlineData("Para subir el CV hay que ir a Mi portal. Este artículo no responde esa pregunta.")]
    [InlineData("Este articulo, no responde: esa pregunta!")]
    public void A_refusal_is_recognised_whatever_surrounds_or_varies_it(string salida)
    {
        Assert.True(DetectorDeAbstencionDelDetalle.EsAbstencion(salida));
    }

    [Theory]
    [InlineData("")]
    [InlineData("En el Paso 2 pulsás «Subir CV» y elegís el archivo PDF.")]
    [InlineData("El artículo explica cómo responder esa pregunta frecuente en el Paso 3.")]
    public void A_real_explanation_is_not_taken_for_a_refusal(string salida)
    {
        Assert.False(DetectorDeAbstencionDelDetalle.EsAbstencion(salida));
    }

    [Fact]
    public void No_article_with_a_long_question_can_outgrow_the_context()
    {
        var snapshot = RecursosDeAyuda.LeerSnapshot();
        var modulos = snapshot.Modulos.ToDictionary(m => m.Slug);
        var pregunta = new string('p', PreguntaLargaEnCaracteres);

        var excedidos = snapshot.Articulos
            .Select(a => (a.Referencia, Largo: InstruccionesDelDetalle.Texto.Length + CarrilDeDetalle.ArmarMensaje(
                pregunta, RenderizadorDeArticulo.Renderizar(a, modulos[a.ModuloSlug])).Length))
            .Where(x => x.Largo > LimiteDeCaracteres)
            .Select(x => $"{x.Referencia}: {x.Largo} > {LimiteDeCaracteres}")
            .ToList();

        Assert.True(
            excedidos.Count == 0,
            "Un artículo no entra en el contexto del detalle con una pregunta larga:\n" + string.Join("\n", excedidos));
    }
}
