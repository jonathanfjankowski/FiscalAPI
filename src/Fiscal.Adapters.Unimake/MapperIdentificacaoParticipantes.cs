using Fiscal.Core.Contracts;
using Fiscal.Core.Entities;
using Fiscal.Core.Enums;
using Fiscal.Core.Exceptions;
using Fiscal.Core.Services;
using Unimake.Business.DFe.Servicos;
using Unimake.Business.DFe.Xml.NFe;

namespace Fiscal.Adapters.Unimake;

public static partial class MapperEnviNFe
{
    private static Ide MapearIde(DocumentoFiscal doc, Tenant tenant, EmissaoRequest req, Ambiente ambiente, bool nfce, UFBrasil ufEmit)
    {
        var indPres = req.IndicadorPresenca?.Trim().ToLowerInvariant() switch
        {
            "presencial" => IndicadorPresenca.OperacaoPresencial,
            "internet" => IndicadorPresenca.OperacaoInternet,
            "teleatendimento" => IndicadorPresenca.OperacaoTeleAtendimento,
            "entrega_domicilio" => IndicadorPresenca.NFCeEntregaDomicilio,
            "fora_estabelecimento" => IndicadorPresenca.PresencialForaEstabelecimento,
            "outros" => IndicadorPresenca.OperacaoOutros,
            null or "" => IndicadorPresencaPadrao(req, nfce, tenant),
            _ => throw new ErroNaoRecuperavelException(
                $"indicadorPresenca '{req.IndicadorPresenca}' inválido — use presencial, internet, teleatendimento, " +
                "entrega_domicilio, fora_estabelecimento ou outros."),
        };

        return new Ide
        {
            CUF = ufEmit,
            CNF = CNFDe(doc.Id),
            NatOp = string.IsNullOrWhiteSpace(req.NaturezaOperacao) ? "VENDA" : req.NaturezaOperacao.Trim(),
            Mod = nfce ? ModeloDFe.NFCe : ModeloDFe.NFe,
            Serie = doc.Serie!.Value,
            NNF = checked((int)doc.Numero!.Value),
            // DhEmi = aceitação da request: mantém a chave determinística entre
            // tentativas (SVC retransmite com a MESMA chave; agora no fluxo
            // normal também — a chave não muda se o job tentar de novo em outro mês).
            DhEmi = doc.CriadoEm,
            TpNF = req.TipoOperacao?.Trim().ToLowerInvariant() switch
            {
                "entrada" => TipoOperacao.Entrada,
                "saida" => TipoOperacao.Saida,
                null or "" => TipoOperacao.Saida,
                _ => throw new ErroNaoRecuperavelException(
                    $"tipoOperacao '{req.TipoOperacao}' inválido — use saida ou entrada."),
            },
            IdDest = IdDestDe(req, nfce, tenant),
            CMunFG = int.Parse(tenant.CodigoMunicipioIbge!),
            TpImp = nfce ? FormatoImpressaoDANFE.NFCe : FormatoImpressaoDANFE.NormalRetrato,
            TpEmis = doc.ModoContingencia switch
            {
                "SVCAN" => TipoEmissao.ContingenciaSVCAN,
                "SVCRS" => TipoEmissao.ContingenciaSVCRS,
                "EPEC" => TipoEmissao.ContingenciaEPEC,
                "OFFLINE" => TipoEmissao.ContingenciaOffLine,
                _ => TipoEmissao.Normal,
            },
            TpAmb = ambiente == Ambiente.Producao ? TipoAmbiente.Producao : TipoAmbiente.Homologacao,
            FinNFe = req.Finalidade?.Trim().ToLowerInvariant() switch
            {
                "normal" => FinalidadeNFe.Normal,
                "complementar" => FinalidadeNFe.Complementar,
                "ajuste" => FinalidadeNFe.Ajuste,
                "devolucao" => FinalidadeNFe.Devolucao,
                null or "" => FinalidadeNFe.Normal,
                _ => throw new ErroNaoRecuperavelException(
                    $"finalidade '{req.Finalidade}' inválida — use normal, complementar, ajuste ou devolucao."),
            },
            IndFinal = req.IndicadorConsumidorFinal?.Trim().ToLowerInvariant() switch
            {
                "nao" => SimNao.Nao,
                "sim" => SimNao.Sim,
                null or "" => SimNao.Sim,
                _ => throw new ErroNaoRecuperavelException(
                    $"indicadorConsumidorFinal '{req.IndicadorConsumidorFinal}' inválido — use sim ou nao."),
            },
            IndPres = indPres,
            // indIntermed (NT 2020.006): PR rejeita NF-e sem o campo (434).
            // Default 0 = operação sem intermediador; só existe no leiaute mod 55.
            IndIntermed = MapearIndIntermed(req, nfce),
            ProcEmi = ProcessoEmissao.AplicativoContribuinte,
            VerProc = VerProc,
            NFref = MapearNfref(req, numeroItem: 0),
        };
    }

    private static IndicadorPresenca IndicadorPresencaPadrao(EmissaoRequest req, bool nfce, Tenant tenant)
    {
        // Default histórico: presencial; internet quando a UF do destinatário difere (NF-e).
        if (!nfce && req.Destinatario?.Endereco?.Uf is { Length: 2 } ufDest
            && !string.Equals(ufDest, tenant.Uf, StringComparison.OrdinalIgnoreCase))
            return IndicadorPresenca.OperacaoInternet;
        return IndicadorPresenca.OperacaoPresencial;
    }

    /// <summary>IdDest: interna quando NFC-e ou sem UF de destinatário; senão,
    /// interestadual quando a UF do destinatário difere da UF do emitente.</summary>
    private static DestinoOperacao IdDestDe(EmissaoRequest req, bool nfce, Tenant tenant)
    {
        if (nfce || req.Destinatario?.Endereco?.Uf is not { Length: 2 } ufDest)
            return DestinoOperacao.OperacaoInterna;
        return string.Equals(ufDest, tenant.Uf, StringComparison.OrdinalIgnoreCase)
            ? DestinoOperacao.OperacaoInterna
            : DestinoOperacao.OperacaoInterestadual;
    }

    private static IndicadorIntermediario? MapearIndIntermed(EmissaoRequest req, bool nfce)
    {
        if (nfce)
            return null; // grupo só existe no leiaute da NF-e (mod 55)

        var v = req.IndicadorIntermediador;
        if (v is null)
            return IndicadorIntermediario.OperacaoSemIntermediador; // default: sem intermediador
        if (v == 0)
            return IndicadorIntermediario.OperacaoSemIntermediador;
        if (v == 1)
        {
            if (string.IsNullOrWhiteSpace(req.CnpjIntermediador))
                throw new ErroNaoRecuperavelException(
                    "indicadorIntermediador=1 exige cnpjIntermediador (grupo infIntermed).");
            return IndicadorIntermediario.OperacaoSitePlataformaTerceiro;
        }
        throw new ErroNaoRecuperavelException(
            $"indicadorIntermediador {v} inválido — use 0 (sem intermediador) ou 1 (plataforma de terceiros).");
    }

    private static List<NFref> MapearNfref(EmissaoRequest req, int numeroItem)
    {
        if (req.NfesReferenciadas is not { Count: > 0 })
            return [];

        return req.NfesReferenciadas.Select(refDto =>
        {
            var chave = DocumentoFiscalHelper.ApenasDigitos(refDto.ChaveAcesso);
            if (chave.Length != 44)
                throw new ErroNaoRecuperavelException(
                    $"Chave de NF-e referenciada inválida (esperado 44 dígitos): '{refDto.ChaveAcesso}'.");
            return new NFref { RefNFe = chave };
        }).ToList();
    }

    private static Emit MapearEmit(Tenant tenant, UFBrasil ufEmit) => new()
    {
        CNPJ = tenant.Cnpj,
        XNome = tenant.RazaoSocial,
        IE = tenant.InscricaoEstadual,
        CRT = tenant.RegimeTributario switch
        {
            1 => CRT.SimplesNacional,
            2 => CRT.SimplesNacionalExcessoSublimite,
            4 => CRT.SimplesNacionalMEI,
            _ => CRT.RegimeNormal,
        },
        // NT 2026.005: regime de apuração do IBS/CBS declarado pelo emitente.
        TpRegimeIBSCBS = tenant.TipoRegimeIbsCbs is { } tp ? (TipoRegimeIBSCBS)tp : null,
        EnderEmit = new EnderEmit
        {
            XLgr = tenant.Logradouro,
            Nro = tenant.Numero,
            XCpl = tenant.Complemento,
            XBairro = tenant.Bairro,
            CMun = int.Parse(tenant.CodigoMunicipioIbge!),
            XMun = tenant.NomeMunicipio,
            UF = ufEmit,
            CEP = tenant.Cep,
        },
    };

    private static Dest MapearDest(DestinatarioDto dest, UFBrasil ufEmit)
    {
        var documento = DocumentoFiscalHelper.Normalizar(dest.CnpjCpf);
        var ie = dest.InscricaoEstadual?.Trim();

        var result = new Dest
        {
            XNome = dest.Nome,
            IndIEDest = ie is null
                ? IndicadorIEDestinatario.NaoContribuinte
                : ie.Equals("ISENTO", StringComparison.OrdinalIgnoreCase)
                    ? IndicadorIEDestinatario.ContribuinteIsento
                    : IndicadorIEDestinatario.ContribuinteICMS,
            IE = ie is null || ie.Equals("ISENTO", StringComparison.OrdinalIgnoreCase) ? null : ie,
        };

        if (documento.Length == 11) result.CPF = documento;
        else if (documento.Length == 14) result.CNPJ = documento;
        else throw new ErroNaoRecuperavelException(
            $"CnpjCpf do destinatário inválido (esperado 11 ou 14 dígitos): '{dest.CnpjCpf}'.");

        var end = dest.Endereco;
        if (end is not null)
        {
            if (string.IsNullOrWhiteSpace(end.Logradouro) || string.IsNullOrWhiteSpace(end.Numero) ||
                string.IsNullOrWhiteSpace(end.Bairro) || string.IsNullOrWhiteSpace(end.CodigoMunicipioIbge) ||
                string.IsNullOrWhiteSpace(end.NomeMunicipio) || string.IsNullOrWhiteSpace(end.Uf))
                throw new ErroNaoRecuperavelException(
                    "Endereço do destinatário incompleto: logradouro, numero, bairro, " +
                    "codigoMunicipioIbge, nomeMunicipio e uf são obrigatórios quando informado.");

            if (!Enum.TryParse<UFBrasil>(end.Uf, ignoreCase: true, out var ufDest) || ufDest == UFBrasil.NaoDefinido)
                throw new ErroNaoRecuperavelException($"UF do destinatário inválida: '{end.Uf}'.");

            result.EnderDest = new EnderDest
            {
                XLgr = end.Logradouro,
                Nro = end.Numero,
                XCpl = end.Complemento,
                XBairro = end.Bairro,
                CMun = int.Parse(end.CodigoMunicipioIbge),
                XMun = end.NomeMunicipio,
                UF = ufDest,
                CEP = end.Cep,
            };
        }
        else if (result.IndIEDest == IndicadorIEDestinatario.ContribuinteICMS)
        {
            throw new ErroNaoRecuperavelException(
                "Destinatário contribuinte de ICMS exige endereço completo no payload.");
        }

        return result;
    }

}
