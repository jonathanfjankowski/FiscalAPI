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
    private static Total MapearTotal(EmissaoRequest req)
    {
        decimal vBc = 0, vIcms = 0, vBcSt = 0, vSt = 0, vFcp = 0, vFcpSt = 0, vFcpStRet = 0,
                vFcpUfDest = 0, vIcmsUfDest = 0, vIcmsUfRemet = 0;
        var vDesc = req.Totais.ValorDesconto ?? 0;
        var vFrete = req.Totais.ValorFrete ?? 0;
        var vSeg = req.Totais.ValorSeguro ?? 0;
        var vOutro = req.Totais.OutrasDespesas ?? 0;
        decimal vIpi = 0, vPis = 0, vCofins = 0, vIi = 0;
        decimal vBcIbsCbs = 0, vIbsUf = 0, vIbsMun = 0, vCbsTotal = 0, vIsTotal = 0;

        foreach (var item in req.Itens)
        {
            if (item.ValorDesconto is { } descontoItem)
                vDesc += descontoItem;
            if (item.Impostos?.Ipi is { } ipi)
                vIpi += ipi.Valor ?? 0;
            if (item.Impostos?.Ii is { } ii)
                vIi += ii.ValorIi ?? 0;
            if (item.Impostos?.Pis is { } pis)
                vPis += pis.Valor ?? 0;
            if (item.Impostos?.Cofins is { } cofins)
                vCofins += cofins.Valor ?? 0;
            if (item.Impostos?.IbsCbs is { } ibsCbs)
            {
                vBcIbsCbs += ibsCbs.BaseCalculo ?? 0;
                vIbsUf += ibsCbs.ValorIbsEstadual ?? 0;
                vIbsMun += ibsCbs.ValorIbsMunicipal ?? 0;
                vCbsTotal += ibsCbs.ValorCbs ?? 0;
            }
            if (item.Impostos?.Is is { } isItem)
                vIsTotal += isItem.Valor ?? 0;

            if (item.Impostos?.Icms is { } icms)
            {
                vBc += icms.BaseCalculo ?? 0;
                vIcms += icms.Valor ?? 0;
                vFcp += icms.ValorFcp ?? 0;
                if (icms.St is { } st)
                {
                    vBcSt += st.BaseCalculoSt ?? 0;
                    vSt += st.ValorSt ?? 0;
                    vFcpSt += st.ValorFcpSt ?? 0;
                    vFcpStRet += st.ValorFcpStRetido ?? 0;
                }
                if (icms.Difal is { } difal)
                {
                    vFcpUfDest += difal.ValorFcpDestino ?? 0;
                    vIcmsUfDest += difal.ValorIcmsDestino ?? 0;
                    vIcmsUfRemet += difal.ValorIcmsOrigem ?? 0;
                }
            }

        }

        var tot = new ICMSTot
        {
            VBC = (double)vBc,
            VICMS = (double)vIcms,
            VProd = (double)req.Totais.ValorProdutos,
            VNF = (double)req.Totais.ValorNota,
        };
        if (vBcSt != 0) tot.VBCST = (double)vBcSt;
        if (vSt != 0) tot.VST = (double)vSt;
        if (vFcp != 0) tot.VFCP = (double)vFcp;
        if (vFcpSt != 0) tot.VFCPST = (double)vFcpSt;
        if (vFcpStRet != 0) tot.VFCPSTRet = (double)vFcpStRet;
        if (vFcpUfDest != 0) tot.VFCPUFDest = (double)vFcpUfDest;
        if (vIcmsUfDest != 0) tot.VICMSUFDest = (double)vIcmsUfDest;
        if (vIcmsUfRemet != 0) tot.VICMSUFRemet = (double)vIcmsUfRemet;
        if (vDesc != 0) tot.VDesc = (double)vDesc;
        if (vFrete != 0) tot.VFrete = (double)vFrete;
        if (vSeg != 0) tot.VSeg = (double)vSeg;
        if (vOutro != 0) tot.VOutro = (double)vOutro;
        if (vIpi != 0) tot.VIPI = (double)vIpi;
        if (vIi != 0) tot.VII = (double)vIi;
        if (vPis != 0) tot.VPIS = (double)vPis;
        if (vCofins != 0) tot.VCOFINS = (double)vCofins;

        var total = new Total { ICMSTot = tot };
        if (vBcIbsCbs != 0 || vIbsUf + vIbsMun != 0 || vCbsTotal != 0)
        {
            total.IBSCBSTot = new IBSCBSTot
            {
                VBCIBSCBS = (double)vBcIbsCbs,
                GIBS = new GIBSTot
                {
                    GIBSUF = new GIBSUFTot { VIBSUF = (double)vIbsUf },
                    GIBSMun = new GIBSMunTot { VIBSMun = (double)vIbsMun },
                    VIBS = (double)(vIbsUf + vIbsMun),
                },
                GCBS = new GCBSTot { VCBS = (double)vCbsTotal },
            };
        }
        if (vIsTotal != 0) total.ISTot = new ISTot { VIS = (double)vIsTotal };

        return total;
    }

    /// <summary>v2 §7 — grupo transp: modalidade, transportadora, volumes/lacres.
    /// Sem transporte informado: CIF quando há frete, senão "sem ocorrência" (9).</summary>
    private static Transp MapearTransp(EmissaoRequest req)
    {
        var t = req.Transporte;
        var modalidade = t?.ModalidadeFrete is { Length: > 0 } mod
            ? int.TryParse(mod, out var m) && m is >= 0 and <= 9
                ? (ModalidadeFrete)m
                : throw new ErroNaoRecuperavelException(
                    $"transporte.modalidadeFrete '{mod}' inválido — use 0–9 (código SEFAZ).")
            : req.Totais.ValorFrete is > 0
                ? ModalidadeFrete.ContratacaoFretePorContaRemetente_CIF
                : ModalidadeFrete.SemOcorrenciaTransporte;

        var transp = new Transp { ModFrete = modalidade };

        if (t?.Transportadora is { } tra)
        {
            transp.Transporta = new Transporta
            {
                CNPJ = DocumentoFiscalHelper.Normalizar(tra.CnpjCpf) is { Length: 14 } traCnpj ? traCnpj : null,
                CPF = DocumentoFiscalHelper.ApenasDigitos(tra.CnpjCpf) is { Length: 11 } traCpf ? traCpf : null,
                XNome = tra.Nome,
                IE = tra.InscricaoEstadual,
                XEnder = tra.EnderecoLogradouro,
                XMun = tra.EnderecoMunicipio,
                UF = string.IsNullOrWhiteSpace(tra.EnderecoUf) ? null : ParseUf(tra.EnderecoUf, 0, "transporte"),
            };
        }

        if (t?.Volumes is { Count: > 0 } vols)
        {
            if (vols.Count > 100)
                throw new ErroNaoRecuperavelException("transporte.volumes aceita no máximo 100 grupos vol.");
            transp.Vol = vols.Select(v => new Vol
            {
                QVol = (double)(v.Quantidade ?? 0),
                Esp = v.Especie,
                Marca = v.Marca,
                NVol = v.Numeracao,
                PesoL = (double)(v.PesoLiquido ?? 0),
                PesoB = (double)(v.PesoBruto ?? 0),
                Lacres = (v.Lacres ?? []).Select(l => new Lacres { NLacre = l.Numero }).ToList(),
            }).ToList();
        }

        return transp;
    }

    private static Pag MapearPag(EmissaoRequest req, bool nfce)
    {
        var formas = req.Pagamento ?? [];
        if (formas.Count == 0)
        {
            if (nfce)
                throw new ErroNaoRecuperavelException("NFC-e exige ao menos uma forma de pagamento.");
            // NF-e sem pagamento financeiro: tpPag 90 ("sem pagamento").
            formas = [new PagamentoDto("90", 0)];
        }

        return new Pag
        {
            DetPag = formas.Select(p =>
            {
                if (!int.TryParse(p.Forma, out var forma))
                    throw new ErroNaoRecuperavelException($"Forma de pagamento inválida (use o código numérico da SEFAZ): '{p.Forma}'.");
                var detPag = new DetPag { TPag = (MeioPagamento)forma, VPag = (double)p.Valor };

                // v2 §7 — transação de cartão (regra SEFAZ: dados do cartão são
                // obrigatórios quando a operação é integrada à credenciadora).
                if (p.TipoIntegracao is not null || p.Bandeira is not null || p.Autorizacao is not null)
                {
                    if (string.IsNullOrWhiteSpace(p.TipoIntegracao) ||
                        string.IsNullOrWhiteSpace(p.Bandeira) ||
                        string.IsNullOrWhiteSpace(p.Autorizacao))
                        throw new ErroNaoRecuperavelException(
                            "Pagamento com cartão exige tipoIntegracao, bandeira e autorização juntos (grupo card).");
                    detPag.Card = new Card
                    {
                        TpIntegra = p.TipoIntegracao == "1"
                            ? TipoIntegracaoPagamento.PagamentoIntegrado
                            : TipoIntegracaoPagamento.PagamentoNaoIntegrado,
                        CNPJ = string.IsNullOrWhiteSpace(p.CnpjCredenciadora)
                            ? null
                            : DocumentoFiscalHelper.Normalizar(p.CnpjCredenciadora),
                        TBand = (BandeiraOperadoraCartao)int.Parse(p.Bandeira),
                        CAut = p.Autorizacao,
                    };
                }

                return detPag;
            }).ToList(),
        };
    }

}
