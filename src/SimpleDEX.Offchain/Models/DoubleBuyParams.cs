namespace SimpleDEX.Offchain.Models;

public record DoubleBuyRequest(
    string BuyerAddress,
    string OrderOutRefA,
    string OrderOutRefB,
    string AskSubject,
    ulong AskPrice);

public record DoubleBuyResponse(
    string UnsignedTxCborHex);
