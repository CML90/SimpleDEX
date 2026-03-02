namespace SimpleDEX.Offchain.Models;

public record OrderDto(
    string OutputReference,
    string OwnerAddress,
    string OfferSubject,
    string AskSubject,
    ulong Price,
    ulong Slot,
    string Status,
    ulong? SpentSlot
);
