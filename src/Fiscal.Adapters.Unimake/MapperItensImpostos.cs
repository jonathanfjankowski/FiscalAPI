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
    private static List<Det> MapearDets(EmissaoRequest req, bool nfce)
    {
        var dets = new List<Det>(req.Itens.Count);
        for (var i = 0; i < req.Itens.Count; i++)
        {
            var item = req.Itens[i];
            var imp = item.Impostos;
            if (imp?.Icms is null)
                throw new ErroNaoRecuperavelException(
                    $"Item {i + 1} ('{item.Codigo}') sem grupo impostos.icms.");

            var icms = MapearIcms(imp.Icms, i + 1, item.Codigo, out var icmsUfDest);

            var imposto = new Imposto { ICMS = icms };
            if (icmsUfDest is not null)
                imposto.ICMSUFDest = icmsUfDest;

            // Grupos federais (v2 F3) — só NF-e; NFC-e não os admite.
            // Grupos federais e reforma
            if (nfce && (imp.Ipi is not null || imp.Pis is not null || imp.Cofins is not null))
                throw new ErroNaoRecuperavelException(
                    $"Item {i + 1} ('{item.Codigo}'): NFC-e não admite os grupos IPI/PIS/COFINS.");
            if (imp.Ipi is not null) imposto.IPI = MapearIpi(imp.Ipi, i + 1, item.Codigo);
            if (imp.Pis is not null) imposto.PIS = MapearPis(imp.Pis, i + 1, item.Codigo);
            if (imp.Cofins is not null) imposto.COFINS = MapearCofins(imp.Cofins, i + 1, item.Codigo);
            if (imp.IbsCbs is not null) imposto.IBSCBS = MapearIbsCbs(imp.IbsCbs, i + 1, item.Codigo);
            if (imp.Is is not null) imposto.IS = MapearIs(imp.Is, i + 1, item.Codigo);
            if (imp.Ii is not null) imposto.II = MapearIi(imp.Ii, i + 1, item.Codigo);

            var unidade = string.IsNullOrWhiteSpace(item.Unidade) ? "UN" : item.Unidade;

            dets.Add(new Det
            {
                NItem = i + 1,
                Prod = new Prod
                {
                    CProd = item.Codigo,
                    CEAN = string.IsNullOrWhiteSpace(item.Gtin) ? "SEM GTIN" : item.Gtin,
                    CEANTrib = string.IsNullOrWhiteSpace(item.Gtin) ? "SEM GTIN" : item.Gtin,
                    CEST = string.IsNullOrWhiteSpace(item.Cest) ? null : item.Cest,
                    XProd = item.Descricao,
                    NCM = string.IsNullOrWhiteSpace(item.Ncm)
                        ? throw new ErroNaoRecuperavelException($"Item {i + 1} ('{item.Codigo}') sem NCM — obrigatório na NF-e.")
                        : item.Ncm,
                    CFOP = string.IsNullOrWhiteSpace(item.Cfop)
                        ? throw new ErroNaoRecuperavelException($"Item {i + 1} ('{item.Codigo}') sem CFOP — obrigatório na NF-e.")
                        : item.Cfop,
                    UCom = unidade,
                    QCom = item.Quantidade,
                    VUnCom = item.ValorUnitario,
                    VProd = (double)item.ValorTotal,
                    UTrib = unidade,
                    QTrib = item.Quantidade,
                    VUnTrib = item.ValorUnitario,
                    IndTot = SimNao.Sim,
                },
                Imposto = imposto,
            });
            if (item.ValorDesconto is { } desconto)
                dets[^1].Prod.VDesc = (double)desconto;
            if (item.Dis is { Count: > 0 })
                dets[^1].Prod.DI = MapearDis(item.Dis, i + 1, item.Codigo);
        }
        return dets;
    }

    /// <summary>v2 §7 — grupo DI (Declaração de Importação) por item.</summary>
    private static List<DI> MapearDis(List<DiDto> dis, int numeroItem, string codigoItem)
    {
        return dis.Select(diDto =>
        {
            if (diDto.ViaTransporte is < 1 or > 12)
                throw new ErroNaoRecuperavelException(
                    $"Item {numeroItem} ('{codigoItem}'): DI viaTransporte {diDto.ViaTransporte} inválida — use 1 a 12 (tabela SEFAZ).");
            if (diDto.FormaIntermediacao is < 1 or > 3)
                throw new ErroNaoRecuperavelException(
                    $"Item {numeroItem} ('{codigoItem}'): DI formaIntermediacao {diDto.FormaIntermediacao} inválida — use 1 (conta própria), 2 (conta e ordem) ou 3 (encomenda).");

            return new DI
            {
                NDI = diDto.NumeroDi,
                DDI = diDto.DataRegistro.DateTime,
                XLocDesemb = diDto.LocalDesembaraco,
                UFDesemb = ParseUf(diDto.UfDesembaraco, numeroItem, codigoItem),
                DDesemb = diDto.DataDesembaraco.DateTime,
                TpViaTransp = (ViaTransporteInternacional)diDto.ViaTransporte,
                VAFRMM = (double)(diDto.ValorAfrmm ?? 0),
                TpIntermedio = (FormaImportacaoIntermediacao)diDto.FormaIntermediacao,
                CNPJ = string.IsNullOrWhiteSpace(diDto.CnpjAdquirente)
                    ? null
                    : DocumentoFiscalHelper.Normalizar(diDto.CnpjAdquirente),
                CExportador = diDto.CodigoExportador,
                Adi = (diDto.Adicoes ?? []).Select(a => new Adi
                {
                    NAdicao = a.NumeroAdicao,
                    NSeqAdic = a.Sequencial,
                    CFabricante = a.CodigoFabricante,
                    VDescDI = (double)(a.ValorDescontoDi ?? 0),
                    NDraw = a.NumeroDrawback,
                }).ToList(),
            };
        }).ToList();
    }

    private static UFBrasil ParseUf(string uf, int numeroItem, string codigoItem)
    {
        if (!Enum.TryParse<UFBrasil>(uf, ignoreCase: true, out var parsed) || parsed == UFBrasil.NaoDefinido)
            throw new ErroNaoRecuperavelException(
                $"Item {numeroItem} ('{codigoItem}'): UF inválida no grupo DI: '{uf}'.");
        return parsed;
    }

    /// <summary>v2 §7 — grupo II (Imposto de Importação). Valores prontos do ERP.</summary>
    private static II MapearIi(IiDto ii, int numeroItem, string codigoItem)
    {
        if (ii.ValorIi is null)
            throw new ErroNaoRecuperavelException(
                $"Item {numeroItem} ('{codigoItem}'): grupo II exige valorIi (vII).");
        return new II
        {
            VBC = (double)(ii.BaseCalculo ?? 0),
            VDespAdu = (double)(ii.ValorDespesasAduaneiras ?? 0),
            VII = (double)ii.ValorIi.Value,
            VIOF = (double)(ii.ValorIof ?? 0),
        };
    }

    private static IPI MapearIpi(IpiDto ipi, int numeroItem, string codigoItem)
    {
        var cst = ipi.Cst.Trim();
        var grupo = new IPI
        {
            CEnq = string.IsNullOrWhiteSpace(ipi.CEnq) ? "999" : ipi.CEnq,
        };

        if (cst is "00" or "49" or "50" or "99")
        {
            if (ipi.BaseCalculo is null || ipi.Aliquota is null || ipi.Valor is null)
                throw new ErroNaoRecuperavelException(
                    $"Item {numeroItem} ('{codigoItem}'): IPI CST {cst} exige baseCalculo, aliquota e valor.");
            grupo.IPITrib = new IPITrib
            {
                CST = cst,
                VBC = (double)ipi.BaseCalculo.Value,
                PIPI = (double)ipi.Aliquota.Value,
                VIPI = (double)ipi.Valor.Value,
            };
            return grupo;
        }

        if (cst is "01" or "02" or "03" or "04" or "05" or "51")
        {
            if (ipi.Valor is > 0)
                throw new ErroNaoRecuperavelException(
                    $"Item {numeroItem} ('{codigoItem}'): IPI CST {cst} não tributado — valor não é permitido.");
            grupo.IPINT = new IPINT { CST = cst };
            return grupo;
        }

        throw new ErroNaoRecuperavelException(
            $"Item {numeroItem} ('{codigoItem}'): IPI CST '{cst}' fora do contrato (00, 01–05, 49, 50, 51, 99).");
    }

    private static PIS MapearPis(PisDto pis, int numeroItem, string codigoItem)
    {
        var cst = pis.Cst.Trim();

        if (cst is "01" or "02")
        {
            if (pis.BaseCalculo is null || pis.Aliquota is null || pis.Valor is null)
                throw new ErroNaoRecuperavelException(
                    $"Item {numeroItem} ('{codigoItem}'): PIS CST {cst} exige baseCalculo, aliquota e valor.");
            return new PIS
            {
                PISAliq = new PISAliq
                {
                    CST = cst,
                    VBC = (double)pis.BaseCalculo.Value,
                    PPIS = (double)pis.Aliquota.Value,
                    VPIS = (double)pis.Valor.Value,
                },
            };
        }

        if (cst is "03")
            throw new ErroNaoRecuperavelException(
                $"Item {numeroItem} ('{codigoItem}'): PIS CST 03 (por quantidade) não suportado no contrato atual.");

        if (cst is "04" or "05" or "06" or "07" or "08" or "09")
        {
            if (pis.Valor is > 0)
                throw new ErroNaoRecuperavelException(
                    $"Item {numeroItem} ('{codigoItem}'): PIS CST {cst} isento — valor não é permitido.");
            return new PIS { PISNT = new PISNT { CST = cst } };
        }

        if (cst is "99")
        {
            var outr = new PISOutr { CST = cst };
            if (pis.BaseCalculo is { } bc) outr.VBC = (double)bc;
            if (pis.Aliquota is { } p) outr.PPIS = (double)p;
            if (pis.Valor is { } v) outr.VPIS = (double)v;
            return new PIS { PISOutr = outr };
        }

        throw new ErroNaoRecuperavelException(
            $"Item {numeroItem} ('{codigoItem}'): PIS CST '{cst}' fora do contrato (01, 02, 04–09, 99).");
    }

    private static COFINS MapearCofins(CofinsDto cofins, int numeroItem, string codigoItem)
    {
        var cst = cofins.Cst.Trim();

        if (cst is "01" or "02")
        {
            if (cofins.BaseCalculo is null || cofins.Aliquota is null || cofins.Valor is null)
                throw new ErroNaoRecuperavelException(
                    $"Item {numeroItem} ('{codigoItem}'): COFINS CST {cst} exige baseCalculo, aliquota e valor.");
            return new COFINS
            {
                COFINSAliq = new COFINSAliq
                {
                    CST = cst,
                    VBC = (double)cofins.BaseCalculo.Value,
                    PCOFINS = (double)cofins.Aliquota.Value,
                    VCOFINS = (double)cofins.Valor.Value,
                },
            };
        }

        if (cst is "03")
            throw new ErroNaoRecuperavelException(
                $"Item {numeroItem} ('{codigoItem}'): COFINS CST 03 (por quantidade) não suportado no contrato atual.");

        if (cst is "04" or "05" or "06" or "07" or "08" or "09")
        {
            if (cofins.Valor is > 0)
                throw new ErroNaoRecuperavelException(
                    $"Item {numeroItem} ('{codigoItem}'): COFINS CST {cst} isento — valor não é permitido.");
            return new COFINS { COFINSNT = new COFINSNT { CST = cst } };
        }

        if (cst is "99")
        {
            var outr = new COFINSOutr { CST = cst };
            if (cofins.BaseCalculo is { } bc) outr.VBC = (double)bc;
            if (cofins.Aliquota is { } p) outr.PCOFINS = (double)p;
            if (cofins.Valor is { } v) outr.VCOFINS = (double)v;
            return new COFINS { COFINSOutr = outr };
        }

        throw new ErroNaoRecuperavelException(
            $"Item {numeroItem} ('{codigoItem}'): COFINS CST '{cst}' fora do contrato (01, 02, 04–09, 99).");
    }

    private static IBSCBS MapearIbsCbs(IbsCbsDto dto, int numeroItem, string codigoItem)
    {
        Exigir(!string.IsNullOrWhiteSpace(dto.CClassTrib),
            "IBS/CBS exige cClassTrib (6 dígitos, tabela SEPEC).", numeroItem, codigoItem);

        var ibsUf = new GIBSUF();
        if (dto.AliquotaIbsEstadual is { } pUf) ibsUf.PIBSUF = (double)pUf;
        if (dto.ValorIbsEstadual is { } vUf) ibsUf.VIBSUF = (double)vUf;

        var ibsMun = new GIBSMun();
        if (dto.AliquotaIbsMunicipal is { } pMun) ibsMun.PIBSMun = (double)pMun;
        if (dto.ValorIbsMunicipal is { } vMun) ibsMun.VIBSMun = (double)vMun;

        var gcbs = new GCBS();
        if (dto.AliquotaCbs is { } pCbs) gcbs.PCBS = (double)pCbs;
        if (dto.ValorCbs is { } vCbs) gcbs.VCBS = (double)vCbs;

        var grupo = new GIBSCBS
        {
            GIBSUF = ibsUf,
            GIBSMun = ibsMun,
            GCBS = gcbs,
            // vIBS do item = vIBSUF + vIBSMun (SEFAZ valida: rejeição 1150).
            VIBS = (double)(dto.ValorIbsEstadual ?? 0m) + (double)(dto.ValorIbsMunicipal ?? 0m),
        };
        if (dto.BaseCalculo is { } bc) grupo.VBC = (double)bc;

        if (dto.GTribRegular is { } reg)
        {
            grupo.GTribRegular = new GTribRegular
            {
                CSTReg = reg.CstReg,
                CClassTribReg = reg.CClassTribReg,
                PAliqEfetRegIBSUF = (double)(reg.PAliqEfetRegIBSUF ?? 0),
                VTribRegIBSUF = (double)(reg.VTribRegIBSUF ?? 0),
                PAliqEfetRegIBSMun = (double)(reg.PAliqEfetRegIBSMun ?? 0),
                VTribRegIBSMun = (double)(reg.VTribRegIBSMun ?? 0),
                PAliqEfetRegCBS = (double)(reg.PAliqEfetRegCBS ?? 0),
                VTribRegCBS = (double)(reg.VTribRegCBS ?? 0),
            };
        }

        return new IBSCBS
        {
            CST = dto.CstIbsCbs,
            CClassTrib = dto.CClassTrib,
            GIBSCBS = grupo,
        };
    }

    private static IS MapearIs(IsDto dto, int numeroItem, string codigoItem)
    {
        Exigir(!string.IsNullOrWhiteSpace(dto.CClassTribIs),
            "IS exige cClassTribIs (6 dígitos, tabela SEPEC).", numeroItem, codigoItem);

        var is_ = new IS
        {
            CSTIS = dto.CstIs,
            CClassTribIS = dto.CClassTribIs,
        };
        if (dto.BaseCalculo is { } bc)
        {
            is_.VBCIS = (double)bc;
            is_.UTrib = dto.UnidadeTributavel ?? "UN";
            is_.QTrib = dto.QuantidadeTributavel is { } q ? (double)q : 1;
        }
        if (dto.Aliquota is { } p) is_.PIS = (double)p;
        if (dto.Valor is { } v) is_.VIS = (double)v;
        return is_;
    }


    private static ICMS MapearIcms(IcmsDto icms, int numeroItem, string codigoItem, out ICMSUFDest? icmsUfDest)
    {
        icmsUfDest = MapearDifal(icms.Difal, numeroItem, codigoItem);
        var origem = MapearOrigem(icms.Origem);
        var st = icms.St;

        if (icms.Cst is { } cst)
        {
            switch (cst)
            {
                case "00":
                    Exigir(icms.BaseCalculo is not null && icms.Aliquota is not null && icms.Valor is not null,
                        $"CST 00 exige baseCalculo, aliquota e valor.", numeroItem, codigoItem);
                    var icms00 = new ICMS00
                    {
                        Orig = origem,
                        CST = "00",
                        ModBC = MapearModBc(icms.ModBc, numeroItem, codigoItem),
                        VBC = (double)icms.BaseCalculo!.Value,
                        PICMS = (double)icms.Aliquota!.Value,
                        VICMS = (double)icms.Valor!.Value,
                    };
                    PreencherFcp(icms00, icms);
                    return new ICMS { ICMS00 = icms00 };

                case "10" when icms.PercentualBcOperacao is not null || icms.UfSt is not null:
                    // v2 §7 — ICMSPart: partilha do ICMS na operação interestadual
                    // (mesma tag ICMS10; distingue-se por pBCOp/UFST informados).
                    Exigir(icms.BaseCalculo is not null && icms.Aliquota is not null && icms.Valor is not null,
                        "CST 10 (partilha) exige baseCalculo, aliquota e valor.", numeroItem, codigoItem);
                    var icmsPart = new ICMSPart
                    {
                        Orig = origem,
                        CST = "10",
                        ModBC = MapearModBc(icms.ModBc, numeroItem, codigoItem),
                        VBC = (double)icms.BaseCalculo!.Value,
                        PICMS = (double)icms.Aliquota!.Value,
                        VICMS = (double)icms.Valor!.Value,
                        PBCOp = (double)(icms.PercentualBcOperacao ?? 0),
                    };
                    if (icms.UfSt is not null) icmsPart.UFST = ParseUf(icms.UfSt, numeroItem, codigoItem);
                    return new ICMS { ICMSPart = icmsPart };

                case "10":
                    var st10 = ExigirSt(st, numeroItem, codigoItem, "10");
                    var icms10 = new ICMS10
                    {
                        Orig = origem,
                        CST = "10",
                        ModBC = MapearModBc(icms.ModBc, numeroItem, codigoItem),
                        VBC = (double)icms.BaseCalculo!.Value,
                        PICMS = (double)icms.Aliquota!.Value,
                        VICMS = (double)icms.Valor!.Value,
                    };
                    PreencherFcp(icms10, icms);
                    PreencherSt(icms10, st10);
                    return new ICMS { ICMS10 = icms10 };

                case "20":
                    Exigir(icms.PercentualReducaoBc is not null, "CST 20 exige percentualReducaoBc.", numeroItem, codigoItem);
                    var icms20 = new ICMS20
                    {
                        Orig = origem,
                        CST = "20",
                        ModBC = MapearModBc(icms.ModBc, numeroItem, codigoItem),
                        PRedBC = (double)icms.PercentualReducaoBc!.Value,
                        VBC = (double)icms.BaseCalculo!.Value,
                        PICMS = (double)icms.Aliquota!.Value,
                        VICMS = (double)icms.Valor!.Value,
                    };
                    PreencherFcp(icms20, icms);
                    return new ICMS { ICMS20 = icms20 };

                case "40" or "41" or "50":
                    return new ICMS { ICMS40 = new ICMS40 { Orig = origem, CST = cst } };

                case "51":
                    Exigir(icms.ValorIcmsOperacao is not null, "CST 51 exige valorIcmsOperacao (vICMSOp).", numeroItem, codigoItem);
                    var icms51 = new ICMS51
                    {
                        Orig = origem,
                        CST = "51",
                        VICMSOp = (double)icms.ValorIcmsOperacao!.Value,
                    };
                    if (icms.ModBc is not null) icms51.ModBC = MapearModBc(icms.ModBc, numeroItem, codigoItem);
                    if (icms.PercentualReducaoBc is not null) icms51.PRedBC = (double)icms.PercentualReducaoBc.Value;
                    if (icms.BaseCalculo is not null) icms51.VBC = (double)icms.BaseCalculo.Value;
                    if (icms.Aliquota is not null) icms51.PICMS = (double)icms.Aliquota.Value;
                    if (icms.PercentualDiferimento is not null) icms51.PDif = (double)icms.PercentualDiferimento.Value;
                    if (icms.ValorIcmsDiferido is not null) icms51.VICMSDif = (double)icms.ValorIcmsDiferido.Value;
                    if (icms.Valor is not null) icms51.VICMS = (double)icms.Valor.Value;
                    PreencherFcp(icms51, icms);
                    return new ICMS { ICMS51 = icms51 };

                case "60":
                    var icms60 = new ICMS60 { Orig = origem, CST = "60" };
                    if (st is not null) PreencherStRetido(icms60, st);
                    return new ICMS { ICMS60 = icms60 };

                case "70":
                    var st70 = ExigirSt(st, numeroItem, codigoItem, "70");
                    Exigir(icms.PercentualReducaoBc is not null, "CST 70 exige percentualReducaoBc.", numeroItem, codigoItem);
                    var icms70 = new ICMS70
                    {
                        Orig = origem,
                        CST = "70",
                        ModBC = MapearModBc(icms.ModBc, numeroItem, codigoItem),
                        PRedBC = (double)icms.PercentualReducaoBc!.Value,
                        VBC = (double)icms.BaseCalculo!.Value,
                        PICMS = (double)icms.Aliquota!.Value,
                        VICMS = (double)icms.Valor!.Value,
                    };
                    PreencherFcp(icms70, icms);
                    PreencherSt(icms70, st70);
                    return new ICMS { ICMS70 = icms70 };

                case "90":
                    var icms90 = new ICMS90 { Orig = origem, CST = "90" };
                    if (icms.BaseCalculo is not null)
                    {
                        icms90.VBC = (double)icms.BaseCalculo.Value;
                        icms90.ModBC = MapearModBc(icms.ModBc, numeroItem, codigoItem);
                    }
                    if (icms.PercentualReducaoBc is not null) icms90.PRedBC = (double)icms.PercentualReducaoBc.Value;
                    if (icms.Aliquota is not null) icms90.PICMS = (double)icms.Aliquota.Value;
                    if (icms.Valor is not null) icms90.VICMS = (double)icms.Valor.Value;
                    PreencherFcp(icms90, icms);
                    if (st is not null) PreencherSt(icms90, st);
                    return new ICMS { ICMS90 = icms90 };

                default:
                    throw new ErroNaoRecuperavelException(
                        $"Item {numeroItem} ('{codigoItem}'): CST '{cst}' fora do contrato v2 atual.");
            }
        }

        if (icms.Csosn is { } csosn)
        {
            switch (csosn)
            {
                case "101":
                    var sn101 = new ICMSSN101 { Orig = origem, CSOSN = csosn };
                    if (icms.PercentualCreditoSimples is not null)
                        sn101.PCredSN = (double)icms.PercentualCreditoSimples.Value;
                    if (icms.ValorCreditoSimples is not null)
                        sn101.VCredICMSSN = (double)icms.ValorCreditoSimples.Value;
                    return new ICMS { ICMSSN101 = sn101 };

                case "102" or "103" or "300" or "400":
                    return new ICMS { ICMSSN102 = new ICMSSN102 { Orig = origem, CSOSN = csosn } };

                case "201":
                    var st201 = ExigirSt(st, numeroItem, codigoItem, "CSOSN 201");
                    var sn201 = new ICMSSN201
                    {
                        Orig = origem,
                        CSOSN = csosn,
                        PCredSN = (double?)icms.PercentualCreditoSimples,
                        VCredICMSSN = (double?)icms.ValorCreditoSimples,
                    };
                    PreencherSt(sn201, st201);
                    return new ICMS { ICMSSN201 = sn201 };

                case "202" or "203":
                    var st202 = ExigirSt(st, numeroItem, codigoItem, $"CSOSN {csosn}");
                    var sn202 = new ICMSSN202 { Orig = origem, CSOSN = csosn };
                    PreencherSt(sn202, st202);
                    return new ICMS { ICMSSN202 = sn202 };

                case "500":
                    var sn500 = new ICMSSN500 { Orig = origem, CSOSN = csosn };
                    if (st is not null) PreencherStRetido(sn500, st);
                    return new ICMS { ICMSSN500 = sn500 };

                case "900":
                    var sn900 = new ICMSSN900 { Orig = origem, CSOSN = csosn };
                    if (icms.BaseCalculo is not null)
                    {
                        sn900.VBC = (double)icms.BaseCalculo.Value;
                        sn900.ModBC = MapearModBc(icms.ModBc, numeroItem, codigoItem);
                    }
                    if (icms.PercentualReducaoBc is not null) sn900.PRedBC = (double)icms.PercentualReducaoBc.Value;
                    if (icms.Aliquota is not null) sn900.PICMS = (double)icms.Aliquota.Value;
                    if (icms.Valor is not null) sn900.VICMS = (double)icms.Valor.Value;
                    if (icms.PercentualCreditoSimples is not null) sn900.PCredSN = (double)icms.PercentualCreditoSimples.Value;
                    if (icms.ValorCreditoSimples is not null) sn900.VCredICMSSN = (double)icms.ValorCreditoSimples.Value;
                    if (st is not null) PreencherSt(sn900, st);
                    return new ICMS { ICMSSN900 = sn900 };

                default:
                    throw new ErroNaoRecuperavelException(
                        $"Item {numeroItem} ('{codigoItem}'): CSOSN '{csosn}' fora do contrato v2 atual.");
            }
        }

        throw new ErroNaoRecuperavelException(
            $"Item {numeroItem} ('{codigoItem}'): impostosV2.icms sem 'cst' nem 'csosn'.");
    }

    private static OrigemMercadoria MapearOrigem(int? origem)
    {
        var valor = origem ?? 0;
        if (valor is < 0 or > 8)
            throw new ErroNaoRecuperavelException($"Origem {valor} inválida — use 0 a 8 (tabela A do layout 4.00).");
        return (OrigemMercadoria)valor;
    }

    private static ModalidadeBaseCalculoICMS MapearModBc(string? modBc, int numeroItem, string codigoItem)
    {
        if (string.IsNullOrWhiteSpace(modBc))
            return ModalidadeBaseCalculoICMS.ValorOperacao; // default 3
        return modBc.Trim() switch
        {
            "0" => ModalidadeBaseCalculoICMS.MargemValorAgregado,
            "1" => ModalidadeBaseCalculoICMS.Pauta,
            "2" => ModalidadeBaseCalculoICMS.PrecoTabeladoMaximo,
            "3" => ModalidadeBaseCalculoICMS.ValorOperacao,
            _ => throw new ErroNaoRecuperavelException(
                $"Item {numeroItem} ('{codigoItem}'): modBc '{modBc}' inválido — use 0 a 3."),
        };
    }

    private static void Exigir(bool condicao, string mensagem, int numeroItem, string codigoItem)
    {
        if (!condicao)
            throw new ErroNaoRecuperavelException($"Item {numeroItem} ('{codigoItem}'): {mensagem}");
    }

    private static IcmsStDto ExigirSt(IcmsStDto? st, int numeroItem, string codigoItem, string codigo) =>
        st is not null && st.ModBcSt is not null && st.BaseCalculoSt is not null &&
        st.AliquotaSt is not null && st.ValorSt is not null
            ? st
            : throw new ErroNaoRecuperavelException(
                $"Item {numeroItem} ('{codigoItem}'): {codigo} exige grupo 'st' com modBcSt, baseCalculoSt, aliquotaSt e valorSt.");

    private static void PreencherSt(ICMS10 grupo, IcmsStDto st) =>
        PreencherStComum(v => grupo.VBCST = v, p => grupo.PICMSST = p, v => grupo.VICMSST = v, st,
            mbc => grupo.ModBCST = mbc,
            mva => grupo.PMVAST = mva, red => grupo.PRedBCST = red,
            (pFcp, vBcFcp, vFcp) => { grupo.PFCPST = pFcp; grupo.VBCFCPST = vBcFcp; grupo.VFCPST = vFcp; });

    private static void PreencherSt(ICMS70 grupo, IcmsStDto st) =>
        PreencherStComum(v => grupo.VBCST = v, p => grupo.PICMSST = p, v => grupo.VICMSST = v, st,
            mbc => grupo.ModBCST = mbc,
            mva => grupo.PMVAST = mva, red => grupo.PRedBCST = red,
            (pFcp, vBcFcp, vFcp) => { grupo.PFCPST = pFcp; grupo.VBCFCPST = vBcFcp; grupo.VFCPST = vFcp; });

    private static void PreencherSt(ICMS90 grupo, IcmsStDto st)
    {
        if (st.ModBcSt is null && st.BaseCalculoSt is null && st.AliquotaSt is null && st.ValorSt is null)
            return; // CST 90 só declara ST quando fizer sentido — sem ST própria não há o que mapear.
        PreencherStComum(v => grupo.VBCST = v, p => grupo.PICMSST = p, v => grupo.VICMSST = v, st,
            mbc => grupo.ModBCST = mbc,
            mva => grupo.PMVAST = mva, red => grupo.PRedBCST = red,
            (pFcp, vBcFcp, vFcp) => { grupo.PFCPST = pFcp; grupo.VBCFCPST = vBcFcp; grupo.VFCPST = vFcp; });
    }

    private static void PreencherSt(ICMSSN201 grupo, IcmsStDto st) =>
        PreencherStComum(v => grupo.VBCST = v, p => grupo.PICMSST = p, v => grupo.VICMSST = v, st,
            mbc => grupo.ModBCST = mbc,
            mva => grupo.PMVAST = mva, red => grupo.PRedBCST = red,
            (pFcp, vBcFcp, vFcp) => { grupo.PFCPST = pFcp; grupo.VBCFCPST = vBcFcp; grupo.VFCPST = vFcp; });

    private static void PreencherSt(ICMSSN202 grupo, IcmsStDto st) =>
        PreencherStComum(v => grupo.VBCST = v, p => grupo.PICMSST = p, v => grupo.VICMSST = v, st,
            mbc => grupo.ModBCST = mbc,
            mva => grupo.PMVAST = mva, red => grupo.PRedBCST = red,
            (pFcp, vBcFcp, vFcp) => { grupo.PFCPST = pFcp; grupo.VBCFCPST = vBcFcp; grupo.VFCPST = vFcp; });

    private static void PreencherSt(ICMSSN900 grupo, IcmsStDto st)
    {
        if (st.ModBcSt is null && st.BaseCalculoSt is null && st.AliquotaSt is null && st.ValorSt is null)
            return; // CSOSN 900: ST é opcional — sem ST própria não há o que mapear.
        PreencherStComum(v => grupo.VBCST = v, p => grupo.PICMSST = p, v => grupo.VICMSST = v, st,
            mbc => grupo.ModBCST = mbc,
            mva => grupo.PMVAST = mva, red => grupo.PRedBCST = red,
            (pFcp, vBcFcp, vFcp) => { grupo.PFCPST = pFcp; grupo.VBCFCPST = vBcFcp; grupo.VFCPST = vFcp; });
    }

    private static void PreencherStComum(
        Action<double> setVbcSt, Action<double> setPicmsSt, Action<double> setVicmsSt,
        IcmsStDto st,
        Action<ModalidadeBaseCalculoICMSST> setModBcSt,
        Action<double?> setPmvaSt, Action<double?> setPRedBcSt,
        Action<double, double, double> setFcpSt)
    {
        setModBcSt(MapearModBcSt(st.ModBcSt));
        if (st.PercentualMva is not null) setPmvaSt((double)st.PercentualMva.Value);
        if (st.PercentualReducaoBcSt is not null) setPRedBcSt((double)st.PercentualReducaoBcSt.Value);
        setVbcSt((double)st.BaseCalculoSt!.Value);
        setPicmsSt((double)st.AliquotaSt!.Value);
        setVicmsSt((double)st.ValorSt!.Value);
        if (st.FcpPercentualSt is not null)
            setFcpSt((double)st.FcpPercentualSt.Value, (double)st.BaseCalculoSt.Value,
                (double)(st.ValorFcpSt ?? 0));
    }

    private static ModalidadeBaseCalculoICMSST MapearModBcSt(string? modBcSt)
    {
        if (string.IsNullOrWhiteSpace(modBcSt) || !int.TryParse(modBcSt.Trim(), out var valor) || valor is < 0 or > 6)
            throw new ErroNaoRecuperavelException(
                $"modBcSt '{modBcSt}' inválido — use 0 a 6 (modalidade da base de cálculo da ST).");
        return (ModalidadeBaseCalculoICMSST)valor;
    }

    private static void PreencherStRetido(ICMS60 grupo, IcmsStDto st)
    {
        if (st.BaseCalculoStRetido is not null) grupo.VBCSTRet = (double)st.BaseCalculoStRetido.Value;
        if (st.AliquotaStRetida is not null) grupo.PST = (double)st.AliquotaStRetida.Value;
        if (st.ValorIcmsSubstituto is not null) grupo.VICMSSubstituto = (double)st.ValorIcmsSubstituto.Value;
        if (st.ValorStRetido is not null) grupo.VICMSSTRet = (double)st.ValorStRetido.Value;
        if (st.FcpPercentualStRetido is not null)
        {
            grupo.PFCPSTRet = (double)st.FcpPercentualStRetido.Value;
            grupo.VBCFCPSTRet = (double)(st.BaseCalculoStRetido ?? 0);
        }
        if (st.ValorFcpStRetido is not null) grupo.VFCPSTRet = (double)st.ValorFcpStRetido.Value;
    }

    private static void PreencherStRetido(ICMSSN500 grupo, IcmsStDto st)
    {
        if (st.BaseCalculoStRetido is not null) grupo.VBCSTRet = (double)st.BaseCalculoStRetido.Value;
        if (st.AliquotaStRetida is not null) grupo.PST = (double)st.AliquotaStRetida.Value;
        if (st.ValorIcmsSubstituto is not null) grupo.VICMSSubstituto = (double)st.ValorIcmsSubstituto.Value;
        if (st.ValorStRetido is not null) grupo.VICMSSTRet = (double)st.ValorStRetido.Value;
        if (st.FcpPercentualStRetido is not null)
        {
            grupo.PFCPSTRet = (double)st.FcpPercentualStRetido.Value;
            grupo.VBCFCPSTRet = (double)(st.BaseCalculoStRetido ?? 0);
        }
        if (st.ValorFcpStRetido is not null) grupo.VFCPSTRet = (double)st.ValorFcpStRetido.Value;
    }

    private static void PreencherFcp(ICMS00 grupo, IcmsDto icms)
    {
        // ICMS00 na Unimake não expõe vBCFCP — só pFCP/vFCP.
        if (icms.FcpPercentual is not null) grupo.PFCP = (double)icms.FcpPercentual.Value;
        if (icms.ValorFcp is not null) grupo.VFCP = (double)icms.ValorFcp.Value;
    }

    private static void PreencherFcp(ICMS10 grupo, IcmsDto icms)
    {
        if (icms.FcpPercentual is not null)
        {
            grupo.PFCP = (double)icms.FcpPercentual.Value;
            grupo.VBCFCP = (double)(icms.BaseCalculo ?? 0);
        }
        if (icms.ValorFcp is not null) grupo.VFCP = (double)icms.ValorFcp.Value;
    }

    private static void PreencherFcp(ICMS20 grupo, IcmsDto icms)
    {
        if (icms.FcpPercentual is not null)
        {
            grupo.PFCP = (double)icms.FcpPercentual.Value;
            grupo.VBCFCP = (double)(icms.BaseCalculo ?? 0);
        }
        if (icms.ValorFcp is not null) grupo.VFCP = (double)icms.ValorFcp.Value;
    }

    private static void PreencherFcp(ICMS51 grupo, IcmsDto icms)
    {
        if (icms.FcpPercentual is not null)
        {
            grupo.PFCP = (double)icms.FcpPercentual.Value;
            grupo.VBCFCP = (double)(icms.BaseCalculo ?? 0);
        }
        if (icms.ValorFcp is not null) grupo.VFCP = (double)icms.ValorFcp.Value;
    }

    private static void PreencherFcp(ICMS70 grupo, IcmsDto icms)
    {
        if (icms.FcpPercentual is not null)
        {
            grupo.PFCP = (double)icms.FcpPercentual.Value;
            grupo.VBCFCP = (double)(icms.BaseCalculo ?? 0);
        }
        if (icms.ValorFcp is not null) grupo.VFCP = (double)icms.ValorFcp.Value;
    }

    private static void PreencherFcp(ICMS90 grupo, IcmsDto icms)
    {
        if (icms.FcpPercentual is not null)
        {
            grupo.PFCP = (double)icms.FcpPercentual.Value;
            grupo.VBCFCP = (double)(icms.BaseCalculo ?? 0);
        }
        if (icms.ValorFcp is not null) grupo.VFCP = (double)icms.ValorFcp.Value;
    }

    private static ICMSUFDest? MapearDifal(DifalDto? difal, int numeroItem, string codigoItem)
    {
        if (difal is null)
            return null;

        if (difal.AliquotaInterestadual is not (4 or 7 or 12))
            throw new ErroNaoRecuperavelException(
                $"Item {numeroItem} ('{codigoItem}'): DIFAL exige aliquotaInterestadual = 4, 7 ou 12 (pICMSInter).");
        Exigir(difal.BaseDestino is not null && difal.ValorIcmsDestino is not null && difal.ValorIcmsOrigem is not null,
            "DIFAL exige baseDestino, valorIcmsDestino e valorIcmsOrigem.", numeroItem, codigoItem);

        var destino = new ICMSUFDest
        {
            VBCUFDest = (double)difal.BaseDestino!.Value,
            PICMSInter = (double)difal.AliquotaInterestadual!.Value,
            PICMSInterPart = 100.00, // partilha 100% destino — Convênio 190/2017 (DT ICMS 88/2017 revogada)
            VICMSUFDest = (double)difal.ValorIcmsDestino!.Value,
            VICMSUFRemet = (double)difal.ValorIcmsOrigem!.Value,
        };
        if (difal.AliquotaDestino is not null) destino.PICMSUFDest = (double)difal.AliquotaDestino.Value;
        if (difal.FcpPercentualDestino is not null)
        {
            destino.PFCPUFDest = (double)difal.FcpPercentualDestino.Value;
            destino.VBCFCPUFDest = (double)difal.BaseDestino.Value;
        }
        if (difal.ValorFcpDestino is not null) destino.VFCPUFDest = (double)difal.ValorFcpDestino.Value;
        return destino;
    }

}
