using System.Globalization;
using System.Text;

namespace Modules.Asistente.Application;

/// <summary>
/// Recognises the model's refusal to detail an article that does not answer the question (design
/// D9). The instructions ask for one fixed sentence, but the measured model also writes «El artículo
/// no responde esa pregunta.» and sometimes puts a sentence before it, so exact matching is not an
/// option: the output is normalised and searched for the refusal phrase.
/// </summary>
internal static class DetectorDeAbstencionDelDetalle
{
    /// <summary>The refusal phrase after <see cref="Normalizar"/>.</summary>
    private const string FraseNormalizada = "articulo no responde esa pregunta";

    /// <summary>True when the output contains the refusal, whatever surrounds or varies it.</summary>
    public static bool EsAbstencion(string? salida) =>
        !string.IsNullOrWhiteSpace(salida) && Normalizar(salida).Contains(FraseNormalizada, StringComparison.Ordinal);

    /// <summary>
    /// Lower case, no diacritics, letters and digits only, one space between words. Quotes and
    /// punctuation vanish, so «…pregunta.» and «"Este artículo no responde esa pregunta"» compare equal.
    /// </summary>
    internal static string Normalizar(string texto)
    {
        var descompuesto = texto.Normalize(NormalizationForm.FormD);
        var resultado = new StringBuilder(descompuesto.Length);
        var espacioPendiente = false;

        foreach (var caracter in descompuesto)
        {
            var categoria = char.GetUnicodeCategory(caracter);
            if (categoria == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(caracter))
            {
                if (espacioPendiente && resultado.Length > 0)
                {
                    resultado.Append(' ');
                }

                espacioPendiente = false;
                resultado.Append(char.ToLowerInvariant(caracter));
            }
            else if (char.IsWhiteSpace(caracter))
            {
                espacioPendiente = true;
            }

            // Anything else (quotes, guillemets, punctuation) is dropped without splitting the word.
        }

        return resultado.ToString();
    }
}
