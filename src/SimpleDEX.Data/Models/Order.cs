using Argus.Sync.Data.Models;

namespace SimpleDEX.Data.Models;

public record Order
(
    string OutputReference,
    string Owner,
    string Destination,
    string OfferSubject,
    ulong AskAmount,
    string AskSubject,
    ulong Slot,
    OrderStatus Status = OrderStatus.Open,
    ulong? SpentSlot = null
): IReducerModel;