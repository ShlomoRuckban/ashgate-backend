using System.Text.Json.Serialization;

namespace Ashgate.Backend.Data;

// Stored and sent as its name, so the numbers never reach the database or the contract.
[JsonConverter(typeof(AccountRoleJsonConverter))]
public enum AccountRole
{
    Player,
    Moderator,
    Dev,
    Admin,
}

// Refuses numbers. It still reads names ignoring case, so PUT /accounts/{id}/role checks the exact name itself.
public sealed class AccountRoleJsonConverter() : JsonStringEnumConverter<AccountRole>(namingPolicy: null, allowIntegerValues: false);
