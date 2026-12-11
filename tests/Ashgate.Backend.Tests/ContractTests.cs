namespace Ashgate.Backend.Tests;

// contract/openapi.json is the committed API contract. These tests fail when the running app's document differs from it.
public sealed class ContractTests
{
    private const string UpdateVariable = "UPDATE_CONTRACT";

    [Fact]
    public async Task Committed_contract_matches_the_generated_document()
    {
        await using var factory = new BackendFactory();
        var generated = Normalize(await factory.CreateClient().GetStringAsync("/openapi/v1.json"));
        var path = ContractPath();

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            await File.WriteAllTextAsync(path, generated);
            return;
        }

        Assert.True(File.Exists(path), $"{path} is missing. Run `{UpdateVariable}=1 dotnet test` and commit it.");
        var committed = Normalize(await File.ReadAllTextAsync(path));
        Assert.True(committed == generated,
            $"contract/openapi.json is out of date with the code. Run `{UpdateVariable}=1 dotnet test` and commit the change.");
    }

    [Fact]
    public async Task Committed_contract_lists_health()
    {
        var committed = await File.ReadAllTextAsync(ContractPath());
        Assert.Contains("\"/health\"", committed);
    }

    private static string Normalize(string json) => json.Replace("\r\n", "\n").TrimEnd() + "\n";

    private static string ContractPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Ashgate.Backend.sln")))
            {
                return Path.Combine(dir.FullName, "contract", "openapi.json");
            }
        }
        throw new InvalidOperationException("Could not find the repo root (Ashgate.Backend.sln) above the test output folder.");
    }
}
