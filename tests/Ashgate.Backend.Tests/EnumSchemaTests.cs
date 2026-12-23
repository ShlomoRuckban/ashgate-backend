using System.Text.Json.Serialization;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Ashgate.Backend.Json;

namespace Ashgate.Backend.Tests;

public sealed class EnumSchemaTests
{
    [Fact]
    public void Only_enums_read_with_ExactNameEnumConverter_get_the_name_list_schema()
    {
        Assert.True(EnumSchemas.UsesExactNames(typeof(CharacterClass)));
        Assert.True(EnumSchemas.UsesExactNames(typeof(AccountRole)));
        Assert.True(EnumSchemas.UsesExactNames(typeof(AdvancedBranch)));
        Assert.True(EnumSchemas.UsesExactNames(typeof(Rarity)));
        Assert.False(EnumSchemas.UsesExactNames(typeof(PlainEnum)));
        Assert.False(EnumSchemas.UsesExactNames(typeof(StringEnum)));
        Assert.False(EnumSchemas.UsesExactNames(typeof(string)));
    }

    private enum PlainEnum { A }

    [JsonConverter(typeof(JsonStringEnumConverter<StringEnum>))]
    private enum StringEnum { A }
}
