using System.Security.Cryptography;
using Fiscal.Core.Contracts;
using Fiscal.Core.Entities;
using Fiscal.Core.Enums;
using Fiscal.Core.Exceptions;
using Fiscal.Core.Services;
using Unimake.Business.DFe.Servicos;
using Unimake.Business.DFe.Xml.NFe;

namespace Fiscal.Adapters.Unimake;

/// <summary>
/// Monta o EnviNFe (layout 4.00, modelo 55/65) a partir do DocumentoFiscal +
/// do EmissaoRequest serializado em doc.PayloadEntrada + do perfil fiscal do
/// tenant (emitente). A chave de acesso de 44 dígitos, o cDV e o QR code da
/// NFC-e são calculados pela própria Unimake (a partir do Ide e do CSC da
/// Configuracao, respectivamente) — não montamos chave aqui.
///
/// Defaults adotados (payload da API não os tem; documentados no README):
/// natOp = req.NaturezaOperacao ?? "VENDA", tpNF = saída, finNFe = normal,
/// indFinal = consumidor final, indPres = presencial, modBC = 3 (valor da
/// operação), unidade = "UN", transp sem ocorrência de transporte.
/// ICMS: lista plana legada ('impostos', CST 00/40/41/50) ou grupo tipado v2
/// ('impostosV2' — CST 00–90, CSOSN 101–900, ST, FCP e DIFAL; ver
/// docs/plano-evolucao-contrato-v2.md). Item rico (GTIN/CEST/unidade/
/// desconto), frete/seguro/outras e IPI/PIS/COFINS desde a F2/F3; Ide
/// configurável (finalidade, tipoOperacao, indPres, indFinal) e NF-ref
/// (devolução) desde a F4.
/// </summary>
public static partial class MapperEnviNFe
{
    // verAplic no XML — da versão do assembly (VersionPrefix no Directory.Build.props),
    // não hardcoded: campos "verAplic > 20 chars" rejeitam na SEFAZ.
    internal static readonly string VerProc =
        "FiscalAPI " + (typeof(MapperEnviNFe).Assembly.GetName().Version?.ToString(3) ?? "1.12.2");

    /// <summary>
    /// Dados do responsável técnico (grupo infRespTec — obrigatório em algumas
    /// SEFAZ, ex.: PR rejeita com 972 quando ausente). Vem da configuração
    /// (Fiscal:RespTec:*); quando ausente o grupo não é emitido.
    /// </summary>
    public sealed record RespTecDados(string Cnpj, string Contato, string Email, string Fone);

    public static EnviNFe Criar(DocumentoFiscal doc, Tenant tenant, EmissaoRequest req, Ambiente ambiente, RespTecDados? respTec = null)
    {
        var nfce = doc.Tipo == TipoDocumento.NFCE;
        if (doc.Serie is null || doc.Numero is null)
            throw new ErroNaoRecuperavelException("Documento sem série/número reservados.");

        if (!Enum.TryParse<UFBrasil>(tenant.Uf, ignoreCase: true, out var ufEmit) || ufEmit == UFBrasil.NaoDefinido)
            throw new ErroNaoRecuperavelException($"UF do tenant inválida para emissão: '{tenant.Uf}'.");

        if (string.IsNullOrWhiteSpace(tenant.Cnpj) || tenant.Cnpj.Length != 14)
            throw new ErroNaoRecuperavelException("CNPJ do tenant ausente ou inválido (esperado: 14 dígitos).");
        if (string.IsNullOrWhiteSpace(tenant.CodigoMunicipioIbge) || tenant.CodigoMunicipioIbge.Length != 7)
            throw new ErroNaoRecuperavelException("codigo_municipio_ibge do tenant ausente ou inválido (esperado: 7 dígitos).");
        if (string.IsNullOrWhiteSpace(tenant.InscricaoEstadual) ||
            string.IsNullOrWhiteSpace(tenant.Logradouro) ||
            string.IsNullOrWhiteSpace(tenant.Numero) ||
            string.IsNullOrWhiteSpace(tenant.Bairro) ||
            string.IsNullOrWhiteSpace(tenant.NomeMunicipio) ||
            string.IsNullOrWhiteSpace(tenant.Cep))
            throw new ErroNaoRecuperavelException(
                "Perfil fiscal do emitente incompleto (inscrição estadual e endereço são obrigatórios " +
                "para emissão real). Configure via PUT /v1/tenants/perfil.");

        if (!nfce && req.Destinatario is null)
            throw new ErroNaoRecuperavelException(
                "Emissão de NF-e (modelo 55) exige 'destinatario' no payload. " +
                "NFC-e permite consumidor não identificado.");

        var nfe = new NFe
        {
            InfNFeField = new InfNFe
            {
                Versao = "4.00",
                Ide = MapearIde(doc, tenant, req, ambiente, nfce, ufEmit),
                Emit = MapearEmit(tenant, ufEmit),
                Det = MapearDets(req, nfce),
                Total = MapearTotal(req),
                Transp = MapearTransp(req),
                Pag = MapearPag(req, nfce),
            }
        };
        if (req.Destinatario is not null)
            nfe.InfNFeField.Dest = MapearDest(req.Destinatario, ufEmit);

        // infCpl — informações complementares de interesse do fisco/contribuinte
        if (!string.IsNullOrWhiteSpace(req.InformacoesComplementares))
            nfe.InfNFeField.InfAdic = new InfAdic { InfCpl = req.InformacoesComplementares };

        if (respTec is not null)
            nfe.InfNFeField.InfRespTec = new InfRespTec
            {
                CNPJ = respTec.Cnpj,
                XContato = respTec.Contato,
                Email = respTec.Email,
                Fone = respTec.Fone,
            };

        if (!nfce && req.CnpjIntermediador is { } cnpjInt && !string.IsNullOrWhiteSpace(cnpjInt))
            nfe.InfNFeField.InfIntermed = new InfIntermed
            {
                CNPJ = DocumentoFiscalHelper.Normalizar(cnpjInt),
            };

        return new EnviNFe
        {
            Versao = "4.00",
            IdLote = LoteDe(doc.Id),
            // Lote sempre tem exatamente 1 NF-e → processamento síncrono é
            // obrigatório (SEFAZ-PR rejeita com 452 lote unitário assíncrono;
            // demais UFs aceitam sincronizado). EmissorNFe interpreta o
            // protNFe vindo na própria resposta; o caminho assíncrono (103 +
            // recibo) permanece como fallback.
            IndSinc = SimNao.Sim,
            NFe = new List<NFe> { nfe },
        };
    }


    /// <summary>cNF (8 dígitos) determinístico a partir do id do documento — a
    /// unicidade real da chave vem de série+número, que são únicos por tenant.</summary>
    private static string CNFDe(Guid id)
    {
        var bytes = id.ToByteArray();
        var valor = BitConverter.ToUInt64(bytes, 0) % 99_999_999u + 1;
        return valor.ToString("D8");
    }

    private static string LoteDe(Guid id) => (id.GetHashCode() & 0x7fffffff).ToString();
}
