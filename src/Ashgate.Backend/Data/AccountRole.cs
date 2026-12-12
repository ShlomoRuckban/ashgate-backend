using System.Text.Json.Serialization;
using Ashgate.Backend.Json;

namespace Ashgate.Backend.Data;

// Stored and sent as its name, so the numbers never reach the database or the contract. JSON reads only the exact names.
[JsonConverter(typeof(ExactNameEnumConverter<AccountRole>))]
public enum AccountRole
{
    Player,
    Moderator,
    Dev,
    Admin,
}
