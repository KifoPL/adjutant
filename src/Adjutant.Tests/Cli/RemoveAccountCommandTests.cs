using System.Text.Json.Nodes;
using Adjutant.Cli.Commands;

namespace Adjutant.Tests.Cli;

[TestClass]
public class RemoveAccountCommandTests
{
    [TestMethod]
    public async Task RemoveAccountFromConfig_RemovesOnlyThatAccount()
    {
        var path = Path.Combine(Path.GetTempPath(), $"adjutant-remove-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                {
                  "Adjutant": {
                    "Accounts": [{ "id": "old" }, { "Id": "added-meanwhile", "Priority": 3 }],
                    "Providers": [{ "Id": "record" }]
                  },
                  "AdminAuth": { "AllowedEmails": ["someone@example.com"] }
                }
                """);

            await RemoveAccountCommand.RemoveAccountFromConfigAsync(path, "old");

            var expected = JsonNode.Parse("""
                {
                  "Adjutant": {
                    "Accounts": [{ "Id": "added-meanwhile", "Priority": 3 }],
                    "Providers": [{ "Id": "record" }]
                  },
                  "AdminAuth": { "AllowedEmails": ["someone@example.com"] }
                }
                """);
            Assert.IsTrue(JsonNode.DeepEquals(expected, JsonNode.Parse(await File.ReadAllTextAsync(path))));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
