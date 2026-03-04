namespace SimpleDEX.Offchain.Models;

public record RegisterStakeRequest(
    string ChangeAddress
);

public record RegisterStakeResponse(
    string UnsignedTxCborHex,
    string ScriptHash
);
