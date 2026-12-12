using System.Text.Json.Serialization;

namespace Ashgate.Backend.Data;

// Stored and sent as its name, so the numbers never reach the database or the contract.
[JsonConverter(typeof(JsonStringEnumConverter<AccountRole>))]
public enum AccountRole
{
    Player,
    Moderator,
    Dev,
    Admin,
}
