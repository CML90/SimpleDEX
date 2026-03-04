using Chrysalis.Cbor.Types.Cardano.Core.Common;
using Chrysalis.Cbor.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models;
using SimpleDEX.Data.Models.Cbor;
using SimpleDEX.Offchain.Models;

namespace SimpleDEX.Offchain.Templates;

public static class DoubleBuyTemplate
{
    public static TransactionTemplate<DoubleBuyRequest> Create(
        DoubleBuyRequest request,
        ICardanoDataProvider provider,
        string scriptAddress,
        string sellerAddress,
        TransactionInput orderUtxoRefA,
        TransactionInput orderUtxoRefB,
        TransactionInput scriptRefUtxo,
        Value paymentValue)
    {
        return TransactionTemplateBuilder<DoubleBuyRequest>
            .Create(provider)
            .AddStaticParty("change", request.BuyerAddress, isChange: true)
            .AddStaticParty("contract", scriptAddress)
            .AddStaticParty("seller", sellerAddress)
            .AddReferenceInput((options, _) =>
            {
                options.From = "contract";
                options.UtxoRef = scriptRefUtxo;
            })
            // First order input
            .AddInput((options, _) =>
            {
                options.From = "contract";
                options.UtxoRef = orderUtxoRefA;
                options.Id = "orderA";
                options.SetRedeemerBuilder((mapping, parameters, txBuilder) => new Buy(0));
            })
            // Second order input — same redeemer
            .AddInput((options, _) =>
            {
                options.From = "contract";
                options.UtxoRef = orderUtxoRefB;
                options.Id = "orderB";
                options.SetRedeemerBuilder((mapping, parameters, txBuilder) => new Buy(0));
            })
            // Single payment output — satisfies both validators
            .AddOutput((options, _, _) =>
            {
                options.To = "seller";
                options.Amount = paymentValue;
            })
            .Build(false);
    }
}
