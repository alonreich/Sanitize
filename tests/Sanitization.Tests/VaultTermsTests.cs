using Sanitization.Core;
using Xunit;

namespace Sanitization.Tests;

public class VaultTermsTests
{
    [Fact]
    public void Private_values_come_from_the_vault_files_and_the_places_they_name()
    {
        var root = Path.Combine(Path.GetTempPath(), "vault-terms", Guid.NewGuid().ToString("N"));
        var vault = Path.Combine(root, "vault");
        var app = Path.Combine(root, "appdata");
        Directory.CreateDirectory(vault);
        Directory.CreateDirectory(Path.Combine(app, "profiles", "a"));
        Directory.CreateDirectory(Path.Combine(app, "cloud", "0123456789abcdef0123456789abcdef"));
        Directory.CreateDirectory(Path.Combine(app, "cloud", "Shared"));
        var name = "Zq" + Guid.NewGuid().ToString("N")[..6];
        File.WriteAllText(Path.Combine(app, "profiles", "a", "accounts.json"), $$"""[ { "Name": "{{name}}", "Email": "{{name}}@example.org", "Password": "never-read", "Id": "acct-{{name}}" } ]""");
        File.WriteAllText(Path.Combine(vault, VaultTerms.TermsFile), "# comment\nMyTeamName\nab\n");
        File.WriteAllText(Path.Combine(vault, VaultTerms.SourcesFile), $"json {Path.Combine(app, "profiles")} accounts.json Name,Email,Id\nfolders {Path.Combine(app, "cloud")} ^[0-9a-f]{{32}}$\n");
        try
        {
            var values = VaultTerms.Load(vault).Select(t => t.Value).Order().ToList();
            Assert.Equal(new[] { "0123456789abcdef0123456789abcdef", "acct-" + name, name, name + "@example.org", "MyTeamName" }.Order(), values);
            Assert.DoesNotContain("never-read", values);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void No_vault_means_no_extra_values() => Assert.Empty(VaultTerms.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
}
