using System.Text.RegularExpressions;

namespace Fiscal.Core.Services;

/// <summary>
/// Normalização e validação de documentos fiscais com suporte nativo ao
/// CNPJ Alfanumérico (IN RFB 2229/2024: 12 posições [0-9A-Z] + 2 DVs [0-9]).
/// </summary>
public static partial class DocumentoFiscalHelper
{
    [GeneratedRegex("[^0-9A-Za-z]")]
    private static partial Regex NaoAlfanumericoRegex();

    [GeneratedRegex("[^0-9]")]
    private static partial Regex NaoDigitoRegex();

    [GeneratedRegex(@"^[0-9A-Z]{12}\d{2}$")]
    private static partial Regex FormatoCnpjAlfanumericoRegex();

    /// <summary>Remove pontuação e espaços preservando [0-9A-Z] em maiúsculas.</summary>
    public static string Normalizar(string? valor) =>
        string.IsNullOrEmpty(valor)
            ? string.Empty
            : NaoAlfanumericoRegex().Replace(valor, string.Empty).ToUpperInvariant();

    /// <summary>Extrai apenas dígitos numéricos (uso exclusivo em CPF, CEP, IBGE, telefone, chave).</summary>
    public static string ApenasDigitos(string? valor) =>
        string.IsNullOrEmpty(valor)
            ? string.Empty
            : NaoDigitoRegex().Replace(valor, string.Empty);

    /// <summary>
    /// Valida CNPJ numérico ou alfanumérico pelo algoritmo oficial módulo 11
    /// (valor do caractere = ASCII - 48; DVs finais estritamente numéricos).
    /// </summary>
    public static bool ValidarCnpj(string? valor)
    {
        var cnpj = Normalizar(valor);
        if (cnpj.Length != 14 || !FormatoCnpjAlfanumericoRegex().IsMatch(cnpj))
            return false;

        if (cnpj.All(c => c == cnpj[0]))
            return false;

        var dv1 = CalcularDvCnpj(cnpj, 12);
        if (cnpj[12] - '0' != dv1)
            return false;

        var dv2 = CalcularDvCnpj(cnpj, 13);
        return cnpj[13] - '0' == dv2;
    }

    private static int CalcularDvCnpj(string cnpj, int tamanho)
    {
        var soma = 0;
        var peso = tamanho == 12 ? 5 : 6;
        for (var i = 0; i < tamanho; i++)
        {
            soma += (cnpj[i] - 48) * peso--;
            if (peso < 2)
                peso = 9;
        }

        var resto = soma % 11;
        return resto < 2 ? 0 : 11 - resto;
    }
}
