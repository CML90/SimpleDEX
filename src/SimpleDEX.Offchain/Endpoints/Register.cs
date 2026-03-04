using System.Text.Json.Nodes;
using Chrysalis.Cbor.Serialization;
using Chrysalis.Cbor.Types;
using Chrysalis.Cbor.Types.Cardano.Core.Certificates;
using Chrysalis.Cbor.Types.Cardano.Core.Common;
using Chrysalis.Cbor.Types.Cardano.Core.Protocol;
using Chrysalis.Cbor.Types.Cardano.Core.Transaction;
using Chrysalis.Cbor.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Utils;
using Chrysalis.Wallet.Models.Enums;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;
using CborAddress = Chrysalis.Cbor.Types.Cardano.Core.Common.Address;
using FastEndpoints;
using SimpleDEX.Data.Models.Cbor;
using SimpleDEX.Offchain.Models;
using Credential = Chrysalis.Cbor.Types.Cardano.Core.Transaction.Credential;
using Transaction = Chrysalis.Cbor.Types.Cardano.Core.Transaction.Transaction;

namespace SimpleDEX.Offchain.Endpoints;

public class Register(ICardanoDataProvider provider) : Endpoint<RegisterStakeRequest, RegisterStakeResponse>
{
    public override void Configure()
    {
        Post("/api/v1/transactions/register");
        AllowAnonymous();
    }

    public override async Task HandleAsync(RegisterStakeRequest req, CancellationToken ct)
    {
        string plutusJsonPath = Config["PlutusJsonPath"]!;
        string validatorName = Config["ValidatorName"]!;

        // Load validator from plutus.json
        string plutusJson = await File.ReadAllTextAsync(plutusJsonPath, ct);
        JsonNode root = JsonNode.Parse(plutusJson)!;
        JsonArray validators = root["validators"]!.AsArray();

        string? compiledCode = null;
        string? scriptHash = null;
        foreach (JsonNode? v in validators)
        {
            if (v!["title"]!.ToString() == validatorName)
            {
                compiledCode = v["compiledCode"]!.ToString();
                scriptHash = v["hash"]!.ToString();
                break;
            }
        }

        if (compiledCode is null || scriptHash is null)
        {
            await Send.NotFoundAsync(ct);
            return;
        }

        byte[] scriptBytes = Convert.FromHexString(compiledCode);
        byte[] scriptHashBytes = Convert.FromHexString(scriptHash);

        // Build Conway-era stake registration certificate (RegCert, tag 7)
        // The credential identifies who the reward account belongs to
        // Credential(1, hash) — 1 = script credential type -> because we know that our script is the one being registered,we set the credential type to script
        // We use 1 because we're registering a script's staking credential, not a person's wallet. The hash is our validator's script hash from plutus.json.
        // RegCert includes the 2 ADA deposit (required in Conway era)
        //  RegCert tag 7 comes from the Cardano CBOR specification (the Conway era ledger spec). 
        // Certificates are encoded as CBOR arrays where the first number identifies the type:
        Credential stakeCredential = new(1, scriptHashBytes);
        RegCert cert = new(7, stakeCredential, 2_000_000);

        // Build the script object (needed for fee calculation)
        PlutusV3Script script = new(new Chrysalis.Cbor.Types.Value3(3), scriptBytes);

        // The publish handler redeemer is void (constructor 0, no fields)
        // Serialize PlutusVoid (which uses [CborConstr(0)] → CBOR tag 121) then deserialize as PlutusData
        PlutusData voidRedeemer = CborSerializer.Deserialize<PlutusData>(CborSerializer.Serialize(new PlutusVoid()));

        // Redeemer for the certificate: tag 2 = Cert, index 0 (first certificate)
        // Using generous ExUnits since publish handler is trivial (RegisterCredential -> True)
        RedeemerKey certRedeemerKey = new(2, 0);
        RedeemerValue certRedeemerValue = new(voidRedeemer, new ExUnits(200_000, 200_000_000));
        RedeemerMap redeemers = new(new Dictionary<RedeemerKey, RedeemerValue> { { certRedeemerKey, certRedeemerValue } });

        // Get wallet UTxOs for coin selection
        List<ResolvedInput> walletUtxos = await provider.GetUtxosAsync([req.ChangeAddress]);

        // Stake registration deposit (~2 ADA) + fee buffer
        ulong stakeDeposit = 2_000_000;
        ulong feeBuffer = 5_000_000;
        List<Value> requiredAmount = [new Lovelace(stakeDeposit + feeBuffer)];

        CoinSelectionResult coinSelection = CoinSelectionUtil.LargestFirstAlgorithm(walletUtxos, requiredAmount);

        // Build transaction
        CborAddress changeAddr = new(WalletAddress.FromBech32(req.ChangeAddress).ToBytes());

        TransactionBuilder txBuilder = TransactionBuilder.Create(await provider.GetParametersAsync());

        // Add certificate and script witness
        txBuilder
            .AddCertificate(cert)
            .AddPlutusV3Script(scriptBytes)
            .SetRedeemers(redeemers);

        // Add selected inputs (sorted — Cardano requires lexicographic ordering)
        List<ResolvedInput> sortedInputs = [.. coinSelection.Inputs
            .OrderBy(i => Convert.ToHexString(i.Outref.TransactionId.ToArray()))
            .ThenBy(i => i.Outref.Index)];
        foreach (ResolvedInput input in sortedInputs)
        {
            txBuilder.AddInput(input.Outref);
        }

        // Build change output
        ulong totalChangeLovelace = coinSelection.LovelaceChange + feeBuffer;
        Value changeValue = coinSelection.AssetsChange.Count > 0
            ? new LovelaceWithMultiAsset(new Lovelace(totalChangeLovelace), new MultiAssetOutput(coinSelection.AssetsChange))
            : new Lovelace(totalChangeLovelace);

        TransactionOutput changeOutput = new AlonzoTransactionOutput(changeAddr, changeValue, null);
        txBuilder.AddOutput(changeOutput, isChange: true);

        // Calculate fee (skip Evaluate — publish handler is trivial, ExUnits are hardcoded above)
        List<ResolvedInput> allUtxos = [.. coinSelection.Inputs];
        txBuilder.CalculateFee([script], 0, 1, allUtxos);

        Transaction unsignedTx = txBuilder.Build();

        string unsignedTxCbor = Convert.ToHexString(CborSerializer.Serialize(unsignedTx)).ToLowerInvariant();

        await Send.ResponseAsync(new RegisterStakeResponse(unsignedTxCbor, scriptHash), cancellation: ct);
    }
}
