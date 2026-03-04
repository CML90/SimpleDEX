using Argus.Sync.Reducers;
using Chrysalis.Cbor.Extensions.Cardano.Core;
using Chrysalis.Cbor.Extensions.Cardano.Core.Header;
using Chrysalis.Cbor.Extensions.Cardano.Core.Transaction;
using Chrysalis.Cbor.Serialization;
using Chrysalis.Cbor.Types;
using Chrysalis.Cbor.Types.Cardano.Core;
using Chrysalis.Cbor.Types.Cardano.Core.Transaction;
using Chrysalis.Cbor.Types.Plutus.Address;
using Chrysalis.Wallet.Models.Enums;
using Chrysalis.Wallet.Utils;
using Microsoft.EntityFrameworkCore;
using SimpleDEX.Data;
using SimpleDEX.Data.Extensions;
using SimpleDEX.Data.Models;
using SimpleDEX.Data.Models.Cbor;
using Address = Chrysalis.Wallet.Models.Addresses.Address;
using PlutusAddress = Chrysalis.Cbor.Types.Plutus.Address.Address;
using Credential = Chrysalis.Cbor.Types.Plutus.Address.Credential;
using Chrysalis.Cbor.Types.Cardano.Core.TransactionWitness;
using System.Reflection.Metadata.Ecma335;

namespace SimpleDEX.Sync.Reducers;

public class OrderReducer(
    IDbContextFactory<SimpleDEXDbContext> dbContextFactory,
    IConfiguration configuration
) : IReducer<Order>
{
    private readonly string _scriptHash = configuration["ScriptHash"]
        ?? throw new InvalidOperationException("ScriptHash not configured");

    public async Task RollForwardAsync(Block block)
    {
        //get block slot
        ulong slot = block.Header().HeaderBody().Slot();

        //go through the block's transaction outputs
        List<Order> orders = block.TransactionBodies()
            .SelectMany(txBody =>
            {
                string txHash = txBody.Hash();
                return txBody.Outputs()
                    .Select((output, index) => (TxHash: txHash, Index: index, Output: output));
            })
            //if an output contains a script credential
            //if that script credential matches our script
            //if theres datum and is valid datum (orderdatum)
            .Where(x => IsScriptOutput(x.Output))
            .Select(x => TryParseOrder(x.TxHash, x.Index, x.Output, slot))
            .OfType<Order>()
            .ToList();


        //go through transaction inputs and them collect all
        Dictionary<string, TransactionInput> inputsByOutRef = block.TransactionBodies()
            .SelectMany(txBody => txBody.Inputs())
            .ToDictionary(
                input => $"{Convert.ToHexStringLower(input.TransactionId())}#{input.Index()}",
                input => input
            );

        if (orders.Count == 0 && inputsByOutRef.Count == 0) return;

        //query DB once — find all Open orders matching any of those outrefs
        await using SimpleDEXDbContext dbContext = await dbContextFactory.CreateDbContextAsync();
        List<Order> matchedDbOrders = await dbContext.OrderBook
            .Where(o => inputsByOutRef.Keys.Contains(o.OutputReference)
                && o.Status == OrderStatus.Open)
            .ToListAsync();


        //If there is a match, check the redeemer
        //if Buy → set Filled + SpentSlot
        //if Cancel → set Cancelled + SpentSlot//if match, note index or something and orderstatus, spendslot
        foreach (Order order in matchedDbOrders)
        {
            TransactionInput input = inputsByOutRef[order.OutputReference];
            RedeemerEntry? redeemer = input.Redeemer(block);

            if (redeemer is null) continue;

            OrderStatus? status = CborSerializer.Deserialize<OrderRedeemer>(redeemer.Data.Raw!.Value) switch
            {
                Buy => OrderStatus.Filled,
                Cancel => OrderStatus.Cancelled,
                _ => null
            };

            if (status.HasValue)
                dbContext.Entry(order).CurrentValues
                    .SetValues(order with { Status = status.Value, SpentSlot = slot });
        }

        //if input matches an outref in order list
        //check redeemer and same flow
        for (int i = 0; i < orders.Count; i++)
        {
            Order order = orders[i];
            if (!inputsByOutRef.ContainsKey(order.OutputReference)) continue;

            TransactionInput input = inputsByOutRef[order.OutputReference];
            RedeemerEntry? redeemer = input.Redeemer(block);

            if (redeemer is null) continue;

            OrderStatus? status = CborSerializer.Deserialize<OrderRedeemer>(redeemer.Data.Raw!.Value) switch
            {
                Buy => OrderStatus.Filled,
                Cancel => OrderStatus.Cancelled,
                _ => null
            };

            if (status.HasValue)
            {
                // Update the order in-place in the list before inserting
                orders[i] = order with { Status = status.Value, SpentSlot = slot };
            }
        }


        //one big access to db, updating and inserting
        dbContext.OrderBook.AddRange(orders);
        await dbContext.SaveChangesAsync();
    }

    private bool IsScriptOutput(TransactionOutput output)
    {
        try
        {
            // 1. Wrap raw address bytes into an Address object
            Address address = new(output.Address());

            // 2. Get the payment credential (key hash) from the address
            byte[]? pkh = address.GetPaymentKeyHash();

            // 3. If null, it's not a valid address we care about
            if (pkh is null) return false;

            // 4. Compare hex of payment key hash to our script hash,
            //    AND check that the output has a datum attached
            return Convert.ToHexStringLower(pkh) == _scriptHash
                && output.Datum() is not null;
        }
        catch
        {
            // Skip outputs with unrecognized address formats (e.g. Byron-era)
            return false;
        }
    }

    private Order? TryParseOrder(string txHash, int index, TransactionOutput output, ulong slot)
    {
        try
        {
            //TODO: add check that offer matches token being sent
            OrderDatum datum = CborSerializer.Deserialize<OrderDatum>(output.Datum());

            return new Order(
                OutputReference: $"{txHash}#{index}",
                Owner: Convert.ToHexStringLower(datum.Owner),
                Destination: PlutusAddressToBech32(datum.Destination),
                OfferSubject: Convert.ToHexStringLower(datum.Offer.PolicyId) + Convert.ToHexStringLower(datum.Offer.AssetName),
                AskAmount: datum.Price,
                AskSubject: Convert.ToHexStringLower(datum.Ask.PolicyId) + Convert.ToHexStringLower(datum.Ask.AssetName),
                Slot: slot
            );
        }
        catch { return null; }
    }

    private static string PlutusAddressToBech32(PlutusAddress plutusAddr)
    {
        // 1. Extract payment credential hash
        VerificationKey vk = (VerificationKey)plutusAddr.PaymentCredential;
        byte[] paymentHash = vk.VerificationKeyHash;

        // 2. Extract stake credential hash (if present)
        byte[]? stakeHash = plutusAddr.StakeCredential switch
        {
            Some<Inline<Credential>> some => ((VerificationKey)some.Value.Value).VerificationKeyHash,
            _ => null
        };

        // 3. Base address (has stake key) vs Enterprise (no stake key)
        AddressType addrType = stakeHash is not null
            ? AddressType.Base
            : AddressType.EnterprisePayment;

        // 4. Preview/Preprod are testnet variants
        return new Address(NetworkType.Testnet, addrType, paymentHash, stakeHash).ToBech32();
    }


    public async Task RollBackwardAsync(ulong slot)
    {
        await using SimpleDEXDbContext dbContext = await dbContextFactory.CreateDbContextAsync();

        // Revert spent orders back to Open
        await dbContext.OrderBook
            .Where(o => o.SpentSlot >= slot)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, OrderStatus.Open)
                .SetProperty(o => o.SpentSlot, (ulong?)null));

        // Delete orders that were created at or after the rollback slot
        await dbContext.OrderBook
            .Where(o => o.Slot >= slot)
            .ExecuteDeleteAsync();
    }
}
