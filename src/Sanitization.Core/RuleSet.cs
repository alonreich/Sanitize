using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace Sanitization.Core;

public sealed class MachineIdentity
{
    public string UserName { get; init; } = "";
    public string MachineName { get; init; } = "";
    public string DnsDomain { get; init; } = "";
    public string Fqdn { get; init; } = "";
    public string Sid { get; init; } = "";
    public string GlobalGitEmail { get; init; } = "";
    public List<string> LanIps { get; init; } = [];
    public List<string> MacAddresses { get; init; } = [];
    public string MachineGuid { get; init; } = "";
    /// <summary>Real full names of the owner (git user.name, Windows / Office registered owner).</summary>
    public List<string> FullNames { get; init; } = [];
    /// <summary>Single-word user names / handles (GitHub owner, noreply handle, one-word git user.name).</summary>
    public List<string> Handles { get; init; } = [];
    /// <summary>More of the owner's own e-mail addresses (OneDrive accounts, local git configs).</summary>
    public List<string> ExtraEmails { get; init; } = [];
    /// <summary>Employer / organisation names (Windows registered organisation, Office company, OneDrive for Business folder).</summary>
    public List<string> Organisations { get; init; } = [];
    /// <summary>The folder that holds the scanned project on this PC (e.g. C:\Work); empty when unknown or not worth reporting.</summary>
    public string ProjectParent { get; init; } = "";

    private static readonly HashSet<string> SystemRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "Documents and Settings", "Temp", "tmp",
    };

    /// <summary>Parent folder of <paramref name="projectPath"/> when it says something about this PC's layout: not a drive root, not a
    /// profile path (the user-name rule covers those), not a Windows system folder.</summary>
    public static string ParentWorthReporting(string? projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath)) return "";
        string parent;
        try { parent = Path.GetDirectoryName(Path.GetFullPath(projectPath).TrimEnd('\\', '/')) ?? ""; }
        catch { return ""; }
        var root = Path.GetPathRoot(parent) ?? "";
        if (parent.Length <= root.Length || !System.Text.RegularExpressions.Regex.IsMatch(root, @"^[A-Za-z]:\\$")) return "";
        var segments = parent[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || SystemRoots.Contains(segments[0])) return "";
        var temp = Path.GetTempPath().TrimEnd('\\');
        if (parent.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) return "";
        return parent.TrimEnd('\\');
    }

    /// <summary>Same identity plus what one repo reveals: its local git name / e-mail and its GitHub owner.</summary>
    public MachineIdentity WithProject(string? gitName, string? gitEmail, string? gitHubOwner, string? projectPath = null)
    {
        var names = new List<string>(FullNames);
        var handles = new List<string>(Handles);
        var emails = new List<string>(ExtraEmails);
        IdentityText.AddName(gitName, names, handles);
        IdentityText.AddEmail(gitEmail, emails, handles);
        IdentityText.AddHandle(gitHubOwner, handles);
        return new MachineIdentity
        {
            UserName = UserName, MachineName = MachineName, DnsDomain = DnsDomain, Fqdn = Fqdn, Sid = Sid, GlobalGitEmail = GlobalGitEmail,
            LanIps = LanIps, MacAddresses = MacAddresses, MachineGuid = MachineGuid, Organisations = Organisations,
            ProjectParent = ProjectParent.Length > 0 || projectPath is null ? ProjectParent : ParentWorthReporting(projectPath),
            FullNames = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Handles = handles.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            ExtraEmails = emails.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    public static async Task<MachineIdentity> DetectAsync(CancellationToken ct = default)
    {
        var machine = Environment.MachineName;
        string fqdn = "";
        try
        {
            var host = (await Dns.GetHostEntryAsync("", ct)).HostName;
            if (!string.Equals(host, machine, StringComparison.OrdinalIgnoreCase)) fqdn = host;
        }
        catch { }
        string sid = "";
        try { sid = WindowsIdentity.GetCurrent().User?.Value ?? ""; } catch { }
        var ips = new List<string>();
        var macs = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                var mac = ni.GetPhysicalAddress().GetAddressBytes();
                if (mac.Length == 6 && mac.Any(b => b != 0)) macs.Add(string.Join(":", mac.Select(b => b.ToString("X2"))));
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (!ip.StartsWith("127.") && !ip.StartsWith("169.254.") && !ip.EndsWith(".1") && !ip.EndsWith(".0") && !ip.EndsWith(".255")) ips.Add(ip);
                }
            }
        }
        catch { }
        var email = (await Git.TryOutAsync(Environment.CurrentDirectory, ct, "config", "--global", "user.email")).Trim();
        string guid = "";
        try
        {
            using var key = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            guid = key?.GetValue("MachineGuid") as string ?? "";
        }
        catch { }
        var names = new List<string>();
        var handles = new List<string>();
        var emails = new List<string>();
        var orgs = new List<string>();
        IdentityText.AddName((await Git.TryOutAsync(Environment.CurrentDirectory, ct, "config", "--global", "user.name")).Trim(), names, handles);
        IdentityText.AddEmail(email, emails, handles);
        IdentityText.AddName(Reg(Microsoft.Win32.RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "RegisteredOwner"), names, handles);
        IdentityText.AddOrg(Reg(Microsoft.Win32.RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "RegisteredOrganization"), orgs);
        IdentityText.AddName(Reg(Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Microsoft\Office\Common\UserInfo", "UserName"), names, handles);
        IdentityText.AddOrg(Reg(Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Microsoft\Office\Common\UserInfo", "Company"), orgs);
        foreach (var account in new[] { "Personal", "Business1", "Business2", "Business3" })
        {
            IdentityText.AddEmail(Reg(Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Microsoft\OneDrive\Accounts\" + account, "UserEmail"), emails, handles);
            var folder = Reg(Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Microsoft\OneDrive\Accounts\" + account, "UserFolder");
            IdentityText.AddOrg(IdentityText.OrgFromOneDriveFolder(folder), orgs);
        }
        IdentityText.AddOrg(IdentityText.OrgFromOneDriveFolder(Environment.GetEnvironmentVariable("OneDriveCommercial")), orgs);
        return new MachineIdentity
        {
            FullNames = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Handles = handles.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            ExtraEmails = emails.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Organisations = orgs.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            UserName = Environment.UserName,
            MachineName = machine,
            DnsDomain = Environment.GetEnvironmentVariable("USERDNSDOMAIN") ?? "",
            Fqdn = fqdn,
            Sid = sid,
            GlobalGitEmail = email,
            LanIps = ips.Distinct().ToList(),
            MacAddresses = macs.Distinct().ToList(),
            MachineGuid = guid,
        };
    }

    private static string Reg(Microsoft.Win32.RegistryHive hive, string key, string value)
    {
        try
        {
            using var k = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, Microsoft.Win32.RegistryView.Registry64).OpenSubKey(key);
            return (k?.GetValue(value) as string ?? "").Trim();
        }
        catch { return ""; }
    }
}

/// <summary>Turns raw identity strings (git names, e-mails, registry values) into clean name / handle / org lists.</summary>
public static partial class IdentityText
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:\d+\+)?([A-Za-z0-9](?:[A-Za-z0-9-]{0,38}[A-Za-z0-9])?)@users\.noreply\.github\.com$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    internal static partial System.Text.RegularExpressions.Regex GitHubNoreply();

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{2,38}$")]
    private static partial System.Text.RegularExpressions.Regex HandleShape();

    private static readonly HashSet<string> NotIdentity = new(StringComparer.OrdinalIgnoreCase)
    {
        "dev user", "dev-user", "devuser", "user", "users", "windows user", "microsoft", "microsoft corporation", "administrator", "admin", "owner",
        "home", "tester", "test user", "github", "github actions", "builder", "build", "jane doe", "john doe", "unknown", "personal", "default",
    };

    private static readonly HashSet<string> OrgNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "ltd", "inc", "llc", "gmbh", "corp", "corporation", "company", "co", "group", "the", "and", "data", "communications", "communication",
        "technologies", "technology", "solutions", "systems", "services", "international", "global", "limited", "holdings", "software",
    };

    public static bool IsPlaceholder(string v) =>
        v.Length < 3 || NotIdentity.Contains(v) || v.Contains("example", StringComparison.OrdinalIgnoreCase) || v.StartsWith("user", StringComparison.OrdinalIgnoreCase) && v.Skip(4).All(char.IsAsciiDigit);

    public static void AddName(string? raw, List<string> names, List<string> handles)
    {
        var v = (raw ?? "").Trim().Trim('"');
        if (IsPlaceholder(v)) return;
        if (v.Contains(' ')) { if (v.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => w.Any(char.IsLetter))) names.Add(v); }
        else AddHandle(v, handles);
    }

    public static void AddHandle(string? raw, List<string> handles)
    {
        var v = (raw ?? "").Trim();
        if (v.Length >= 4 && HandleShape().IsMatch(v) && !IsPlaceholder(v) && !Heuristics.GenericUserNames.Contains(v)) handles.Add(v);
    }

    public static void AddEmail(string? raw, List<string> emails, List<string> handles)
    {
        var v = (raw ?? "").Trim();
        if (!v.Contains('@') || Heuristics.IsSafeEmail(v)) return;
        var m = GitHubNoreply().Match(v);
        if (m.Success) AddHandle(m.Groups[1].Value, handles);
        emails.Add(v);
    }

    public static void AddOrg(string? raw, List<string> orgs)
    {
        var v = (raw ?? "").Trim();
        if (IsPlaceholder(v)) return;
        orgs.Add(v);
        var word = v.Split([' ', ',', '.', '-', '(', ')'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => w.Length >= 4 && !OrgNoise.Contains(w));
        if (word is not null && !word.Equals(v, StringComparison.OrdinalIgnoreCase)) orgs.Add(word);
    }

    /// <summary>"C:\Users\me\OneDrive - Contoso Ltd" -> "Contoso Ltd".</summary>
    public static string OrgFromOneDriveFolder(string? folder)
    {
        var leaf = Path.GetFileName((folder ?? "").TrimEnd('\\', '/'));
        var i = leaf.IndexOf(" - ", StringComparison.Ordinal);
        return leaf.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) && i > 0 ? leaf[(i + 3)..].Trim() : "";
    }

    /// <summary>Ways a full name shows up inside handles / e-mail local parts: "jane.doe", "jane_doe", "janedoe", "jdoe".</summary>
    public static IEnumerable<string> NameVariants(string fullName)
    {
        var w = fullName.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 2) yield break;
        foreach (var sep in new[] { ".", "_", "-", "" }) yield return string.Join(sep, w);
        if (w[^1].Length >= 3) yield return w[0][0] + w[^1];
    }
}

public enum Verdict { Drop, Keep, Low }

public sealed class Rule
{
    public required string Category { get; init; }
    public required Regex Regex { get; init; }
    public required Severity Severity { get; init; }
    public required string Why { get; init; }
    public Func<Match, string>? Replace { get; init; }
    public Func<Match, string, string, Verdict>? Validate { get; init; }
    public bool Binary { get; init; }
    public bool Generic { get; init; }
    public int ValueGroup { get; init; }
    public string? PlaceholderKind { get; init; }
}

public sealed record Hit(Rule Rule, string Value, string? Replacement, int Index, Severity Severity);

public sealed class RuleSet
{
    public const string WhySecret = "Anyone who sees this can use the account or service it belongs to.";
    public const string LocalFolderCategory = "A folder path from this PC";

    private static readonly HashSet<string> CodeRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "browser", "window", "this", "self", "process", "os", "storage", "settings", "config", "app", "document", "navigator",
        "context", "ctx", "options", "env", "data", "state", "props", "req", "res", "scope", "system", "global", "globalthis", "module",
        "exports", "localstorage", "sessionstorage", "vm", "model", "host", "server", "my", "your", "foo", "bar",
    };
    private readonly List<Rule> _rules = [];
    private readonly HashSet<string> _ignored;
    public IReadOnlyList<Rule> Rules => _rules;
    public IReadOnlyList<Rule> BinaryRules { get; }
    public MachineIdentity Identity { get; }

    public RuleSet(MachineIdentity id, IEnumerable<PrivateTerm> privateTerms, IEnumerable<string> extraGitEmails, IEnumerable<string>? ignoredValues = null,
        IEnumerable<(string Label, string Domain)>? orgs = null)
    {
        Identity = id;
        _ignored = new HashSet<string>(ignoredValues ?? [], StringComparer.OrdinalIgnoreCase);
        const RegexOptions ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        foreach (var t in privateTerms.Where(t => t.Value.Trim().Length >= 3))
        {
            var repl = string.IsNullOrWhiteSpace(t.Replacement) ? "REDACTED" : t.Replacement;
            _rules.Add(new Rule { Category = "Your private info", Regex = new Regex(Heuristics.Bounded(t.Value.Trim()), ci), Severity = Severity.High,
                Why = "You listed this in \"My private info\".", Replace = _ => repl, Binary = true });
        }
        if (id.UserName.Length >= 3 && !Heuristics.GenericUserNames.Contains(id.UserName))
        {
            _rules.Add(new Rule { Category = "Your Windows user name (in a path)", Severity = Severity.High,
                Regex = new Regex(@"((?<![A-Za-z0-9])(?:Users|home|Documents and Settings)[\\/]+)(" + Regex.Escape(id.UserName) + ")(?![A-Za-z0-9])", ci),
                Why = "Reveals the user name you log in to Windows with.", Replace = m => m.Groups[1].Value + "user", Binary = true });
            if (id.MachineName.Length >= 3)
                _rules.Add(new Rule { Category = "Your PC and user name", Severity = Severity.High,
                    Regex = new Regex(Heuristics.Bounded(id.MachineName) + @"(\\+)" + Regex.Escape(id.UserName) + "(?![A-Za-z0-9])", ci),
                    Why = "Reveals your computer name and Windows user name.", Replace = m => "MY-PC" + m.Groups[1].Value + "user", Binary = true });
        }
        if (id.MachineName.Length >= 3)
            _rules.Add(new Rule { Category = "Your computer name", Severity = Severity.High, Regex = new Regex(Heuristics.Bounded(id.MachineName), ci),
                Why = "Identifies your PC on networks and in logs.", Replace = _ => "MY-PC", Binary = true });
        if (id.Fqdn.Length >= 3)
            _rules.Add(new Rule { Category = "Your computer's full network name", Severity = Severity.High, Regex = new Regex(Heuristics.Bounded(id.Fqdn), ci),
                Why = "Identifies your PC and network.", Replace = _ => "my-pc.example.com", Binary = true });
        if (id.DnsDomain.Length >= 3)
            _rules.Add(new Rule { Category = "Your network domain", Severity = Severity.High, Regex = new Regex(Heuristics.Bounded(id.DnsDomain), ci),
                Why = "Identifies your organisation's network.", Replace = _ => "corp.example.com", Binary = true });
        if (id.Sid.Length > 0)
            _rules.Add(new Rule { Category = "Your Windows account ID (SID)", Severity = Severity.High, Regex = new Regex(Heuristics.Bounded(id.Sid)),
                Why = "Uniquely identifies your Windows account.", Replace = _ => "S-1-5-21-1000000000-2000000000-3000000000-1001", Binary = true });
        foreach (var e in extraGitEmails.Append(id.GlobalGitEmail).Concat(id.ExtraEmails)
                     .Where(e => e.Contains('@') && !Heuristics.IsSafeEmail(e)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var github = IdentityText.GitHubNoreply().IsMatch(e);
            if (e.Contains("noreply", StringComparison.OrdinalIgnoreCase) && !github) continue;
            _rules.Add(new Rule { Category = github ? "Your GitHub e-mail (shows your user name)" : "Your e-mail", Severity = Severity.High,
                Regex = new Regex(Heuristics.Bounded(e), ci), Binary = true, Replace = _ => "dev@example.com",
                Why = github ? "GitHub's private address still contains your GitHub user name." : "Your own e-mail address (from git or this PC's accounts)." });
        }
        foreach (var name in id.FullNames.Where(n => n.Length >= 5).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _rules.Add(new Rule { Category = "Your name", Severity = Severity.High, Regex = new Regex(Heuristics.Bounded(name).Replace(@"\ ", @"[\s._-]+"), ci),
                Why = "Your real name (from git or Windows).", Replace = _ => "Dev User", Binary = true });
            var variants = IdentityText.NameVariants(name).Where(v => v.Length >= 5).Select(Regex.Escape).ToList();
            if (variants.Count > 0)
            {
                _rules.Add(new Rule { Category = "Your personal e-mail", Severity = Severity.High,
                    Regex = new Regex(@"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]*(?:" + string.Join("|", variants) + @")[A-Za-z0-9._%+-]*@(?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,}(?![A-Za-z0-9])", ci),
                    Why = "An e-mail address built from your name.", Replace = _ => "dev@example.com", Binary = true,
                    Validate = (m, _, _) => Heuristics.IsSafeEmail(m.Value) ? Verdict.Drop : Verdict.Keep });
                _rules.Add(new Rule { Category = "Your name (as a user name)", Severity = Severity.High,
                    Regex = new Regex(@"(?<![A-Za-z0-9])(?:" + string.Join("|", variants) + @")(?![A-Za-z0-9])", ci),
                    Why = "Your name written as a user name, handle or e-mail.", Replace = _ => "dev-user", Binary = true });
            }
            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3).Select(Regex.Escape).ToList();
            if (parts.Count > 0)
                _rules.Add(new Rule { Category = "Your name (author / company field)", Severity = Severity.High,
                    Regex = new Regex(@"(?<=\b(?:company|copyright|authors?|publisher|maintainers?|owner|created by|signed by|legalcopyright)\b[^\r\n<]{0,60}?)(?<![A-Za-z0-9])(?:"
                        + string.Join("|", parts) + @")(?![A-Za-z0-9])", ci),
                    Why = "Your first or last name as the author, owner or company of this code.", Replace = _ => "Dev User", Binary = true });
        }
        foreach (var h in id.Handles.Where(h => h.Length >= 4).Distinct(StringComparer.OrdinalIgnoreCase))
            _rules.Add(new Rule { Category = "Your GitHub / git user name", Severity = Severity.High, Regex = new Regex(Heuristics.Bounded(h), ci), Binary = true,
                Why = "Your user name ties this code to you. In links and update URLs, replacing it changes where they point (auto-update may stop).",
                Replace = _ => "dev-user" });
        foreach (var org in id.Organisations.Where(o => o.Length >= 4).Distinct(StringComparer.OrdinalIgnoreCase))
            _rules.Add(new Rule { Category = "Your organisation's name", Severity = Severity.Medium, Regex = new Regex(Heuristics.Bounded(org), ci), Binary = true,
                Why = "Your employer / organisation, as set on this PC (Windows, Office or OneDrive for Business).",
                Replace = m => m.Value.All(c => !char.IsLetter(c) || char.IsUpper(c)) ? "CONTOSO" : char.IsUpper(m.Value[0]) ? "Contoso" : "contoso" });

        AddSecret("AWS access key", Patterns.AwsKey());
        AddSecret("GitHub token", Patterns.GitHubToken());
        AddSecret("Slack token", Patterns.SlackToken());
        AddSecret("Google API key", Patterns.GoogleKey());
        AddSecret("OpenAI / Anthropic API key", Patterns.OpenAiKey());
        AddSecret("Stripe live key", Patterns.StripeKey());
        AddSecret("Telegram bot token", Patterns.TelegramToken());
        AddSecret("Webhook URL with secret", Patterns.WebhookUrl());
        AddSecret("Azure storage key", Patterns.AzureStorageKey());
        AddSecret("npm token", Patterns.NpmToken());
        AddSecret("Hugging Face token", Patterns.HuggingFaceToken());
        _rules.Add(new Rule { Category = "Login token (JWT)", Regex = Patterns.Jwt(), Severity = Severity.Critical, Why = WhySecret,
            Replace = _ => "REDACTED_SECRET", Validate = ValidateJwt });
        _rules.Add(new Rule { Category = "Private key", Regex = Patterns.PrivateKeyBlock(), Severity = Severity.Critical,
            Why = "Lets others sign, decrypt or log in as you.", Replace = _ => "-----BEGIN PRIVATE KEY-----\nREDACTED\n-----END PRIVATE KEY-----",
            Validate = (m, _, _) => m.Groups[3].Value.Trim().Length < 64 || Patterns.KeyBodyPlaceholder().IsMatch(m.Groups[3].Value) ? Verdict.Drop : Verdict.Keep });
        _rules.Add(new Rule { Category = "Password inside a URL", Regex = Patterns.UrlCredentials(), Severity = Severity.Critical, Why = WhySecret,
            Replace = m => m.Groups[1].Value + "USER:PASSWORD@", Validate = ValidateUrlCredentials });
        _rules.Add(new Rule { Category = "Password / secret in code", Regex = Patterns.PasswordAssignment(), Severity = Severity.Critical, Why = WhySecret,
            ValueGroup = 2, Replace = _ => "REDACTED_SECRET", Validate = ValidateAssignment, Generic = true });

        _rules.Add(new Rule { Category = "Someone's user name (in a path)", Regex = Patterns.OtherProfilePath(), Severity = Severity.Medium, Generic = true,
            Why = "A path that contains a person's user name.", Replace = m => m.Value[..(m.Groups[1].Index - m.Index)] + "user", PlaceholderKind = "user",
            Validate = (m, _, _) => Heuristics.IsGenericUserName(m.Groups[1].Value.Trim()) || m.Groups[1].Value.Contains('%') ? Verdict.Drop : Verdict.Keep });
        _rules.Add(new Rule { Category = "E-mail address", Regex = Patterns.Email(), Severity = Severity.Medium, Generic = true,
            Why = "Someone's e-mail address. Check whether it is real.", Replace = _ => "user@example.com", Validate = ValidateEmail, PlaceholderKind = "email" });
        _rules.Add(new Rule { Category = "Public IP address", Regex = Patterns.IPv4(), Severity = Severity.Medium, Generic = true, ValueGroup = 1,
            Why = "A real internet address. It can point to you or to a private server.", Replace = _ => "203.0.113.10", Validate = ValidateIp, PlaceholderKind = "ipv4" });
        foreach (var ip in id.LanIps)
            _rules.Add(new Rule { Category = "Your PC's local IP address", Regex = new Regex(Heuristics.Bounded(ip)), Severity = Severity.Medium,
                Why = "The address of this PC on your home / office network.", Replace = _ => "192.0.2.10", PlaceholderKind = "lan-ip" });
        _rules.Add(new Rule { Category = "Company cloud tenant", Regex = Patterns.SaasTenant(), Severity = Severity.Medium, Generic = true,
            Why = "Names your organisation's own account on a cloud service.", Replace = m => "contoso." + m.Groups[2].Value, PlaceholderKind = "tenant",
            Validate = (m, _, _) => Heuristics.GenericSubdomains.Contains(m.Groups[1].Value) || Heuristics.LooksPlaceholder(m.Groups[1].Value)
                || Patterns.SampleCompany().IsMatch(m.Groups[1].Value)
                || Patterns.PlaceholderSubdomain().IsMatch(m.Groups[1].Value)
                || m.Groups[1].Value.StartsWith("dev-", StringComparison.OrdinalIgnoreCase) && m.Groups[1].Value.Skip(4).All(char.IsAsciiDigit) ? Verdict.Drop : Verdict.Keep });
        _rules.Add(new Rule { Category = "Cloud tenant / customer ID", Regex = Patterns.TenantId(), Severity = Severity.Medium, Generic = true, ValueGroup = 1,
            Why = "Identifies your organisation's account on a cloud service.", Replace = _ => "REDACTED_ID", PlaceholderKind = "id",
            Validate = (m, _, _) => m.Groups[1].Value.Any(char.IsAsciiDigit) && !Heuristics.LooksPlaceholder(m.Groups[1].Value) && m.Groups[1].Value.Trim('0', '-').Length > 0 ? Verdict.Keep : Verdict.Drop });
        _rules.Add(new Rule { Category = "Record ID in a company URL", Regex = Patterns.RecordId(), Severity = Severity.Medium, Generic = true, ValueGroup = 1,
            Why = "Internal record / group / domain IDs from your organisation's system (e.g. ServiceNow).", Replace = _ => new string('0', 32), PlaceholderKind = "hex32",
            Validate = (m, _, _) => Heuristics.LooksPlaceholder(m.Groups[1].Value) ? Verdict.Drop : Verdict.Keep });
        foreach (var (label, domain) in orgs ?? []) _rules.Add(OrgTerms.BuildRule(label, domain));
        _rules.Add(new Rule { Category = "Internal host name", Regex = Patterns.InternalHost(), Severity = Severity.Low, Generic = true, ValueGroup = 1,
            Why = "Names a machine on a private network.", Replace = _ => "host.example.internal",
            Validate = (m, text, path) => CodeRoots.Contains(m.Groups[1].Value.Split('.')[0]) || m.Groups[1].Value.StartsWith("example.", StringComparison.Ordinal)
                || Heuristics.IsSafeHost(m.Groups[1].Value)
                || Heuristics.IsCodeFile(path) && !Heuristics.InsideStringLiteral(text, m.Groups[1].Index) ? Verdict.Drop : Verdict.Keep });

        foreach (var mac in id.MacAddresses)
        {
            var hex = mac.Replace(":", "");
            var rx = string.Join(@"[:.-]?", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
            _rules.Add(new Rule { Category = "Your network card's MAC address", Regex = new Regex(@"(?<![0-9A-Fa-f])" + rx + @"(?![0-9A-Fa-f])", RegexOptions.IgnoreCase),
                Severity = Severity.High, Why = "Uniquely identifies this PC's network card (and can locate you via Wi-Fi databases).",
                Replace = PersonalData.ReplaceMac, Binary = true, PlaceholderKind = "mac" });
        }
        if (id.ProjectParent.Length >= 4)
        {
            var segs = id.ProjectParent.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            var rx = @"(?<![A-Za-z0-9_])" + Regex.Escape(segs[0]) + @"[\\/]+" + string.Join(@"[\\/]+", segs.Skip(1).Select(Regex.Escape)) + @"(?![A-Za-z0-9_-])";
            _rules.Add(new Rule { Category = LocalFolderCategory, Regex = new Regex(rx, ci), Severity = Severity.Medium, Binary = true,
                Why = "A fixed folder path from your PC: it shows how your disk is laid out and breaks on every other PC. Use a path relative to the project (..\\ is the folder that holds it).",
                Replace = _ => ".." });
        }
        if (id.MachineGuid.Length >= 32)
            _rules.Add(new Rule { Category = "Your Windows machine ID", Regex = new Regex(Heuristics.Bounded(id.MachineGuid), RegexOptions.IgnoreCase),
                Severity = Severity.High, Why = "Uniquely identifies this Windows installation.", Replace = _ => "00000000-0000-0000-0000-000000000000", Binary = true });
        PersonalData.AddRules(_rules);

        BinaryRules = _rules.Where(r => r.Binary).ToList();
    }

    private void AddSecret(string category, Regex rx) => _rules.Add(new Rule
    {
        Category = category, Regex = rx, Severity = Severity.Critical, Why = WhySecret, Replace = _ => "REDACTED_SECRET",
        Validate = (m, _, _) => Heuristics.LooksPlaceholder(m.Value) ? Verdict.Drop : Heuristics.HighEntropy(m.Value) ? Verdict.Keep : Verdict.Low,
    });

    private static Verdict ValidateJwt(Match m, string text, string path)
    {
        var payload = "";
        try
        {
            var seg = m.Value.Split('.')[1].Replace('-', '+').Replace('_', '/');
            seg = seg.PadRight(seg.Length + (4 - seg.Length % 4) % 4, '=');
            payload = Encoding.UTF8.GetString(Convert.FromBase64String(seg));
        }
        catch { }
        if (Heuristics.LooksPlaceholder(payload) || Patterns.JwtSamplePayload().IsMatch(payload)) return Verdict.Drop;
        return Heuristics.LooksPlaceholder(m.Value) ? Verdict.Drop : Heuristics.HighEntropy(m.Value) ? Verdict.Keep : Verdict.Low;
    }

    private static Verdict ValidateUrlCredentials(Match m, string text, string path)
    {
        var pw = m.Groups[3].Value;
        if ("$%{<[(".Contains(pw[0]) || Heuristics.LooksPlaceholder(pw) && pw.Length < 12) return Verdict.Drop;
        return Heuristics.HighEntropy(pw) || pw.Length >= 8 ? Verdict.Keep : Verdict.Low;
    }

    private static Verdict ValidateAssignment(Match m, string text, string path)
    {
        var v = m.Groups[2].Value;
        if (Heuristics.LooksPlaceholder(v) || Patterns.LettersOnly().IsMatch(v) || Patterns.CallExpression().IsMatch(v)) return Verdict.Drop;
        return Heuristics.HighEntropy(v) && v.Length >= 10 ? Verdict.Keep : Verdict.Low;
    }

    private static Verdict ValidateEmail(Match m, string text, string path)
    {
        var v = m.Value;
        var tld = v[(v.LastIndexOf('.') + 1)..];
        return Patterns.HarmlessEmail().IsMatch(v) || Heuristics.IsSafeEmail(v) || Heuristics.FileExtensionTlds.Contains(tld) ? Verdict.Drop : Verdict.Keep;
    }

    private static Verdict ValidateIp(Match m, string text, string path)
    {
        var ip = m.Groups[1].Value;
        if (Heuristics.WellKnownPublicIps.Contains(ip) || (path.Length > 0 && Patterns.IpNoisePath().IsMatch(path))) return Verdict.Drop;
        if (ip.Split('.').All(o => int.Parse(o) < 32)) return Verdict.Drop;
        var start = Math.Max(0, m.Index - 25);
        if (Patterns.VersionPrefix().IsMatch(text.AsSpan(start, m.Index - start).ToString())) return Verdict.Drop;
        var wide = Math.Max(0, m.Index - 80);
        if (Patterns.PackageIdBefore().IsMatch(text.AsSpan(wide, m.Index - wide).ToString())) return Verdict.Drop;
        return Heuristics.IsPublicIp(ip) ? Verdict.Keep : Verdict.Drop;
    }

    public bool IsIgnored(string value) => _ignored.Contains(value);

    public List<Hit> ScanText(string text, string path)
    {
        var lowContext = path.Length > 0 && (Patterns.TestPath().IsMatch(path) || Patterns.VendorPath().IsMatch(path));
        var candidates = new List<(int Start, int End, Hit Hit)>();
        var idSpans = Patterns.IdLike().Matches(text).Select(x => (S: x.Index, E: x.Index + x.Length)).ToList();
        foreach (var rule in _rules)
        {
            foreach (Match m in rule.Regex.Matches(text))
            {
                Group group = rule.ValueGroup > 0 ? m.Groups[rule.ValueGroup] : m;
                var value = group.Value;
                if (value.Length == 0 || IsIgnored(value)) continue;
                var verdict = rule.Validate?.Invoke(m, text, path) ?? Verdict.Keep;
                if (verdict == Verdict.Drop) continue;
                if (rule.Generic && rule.PlaceholderKind is not ("hex32" or "guid" or "id") && InsideId(idSpans, group.Index, group.Index + value.Length)) continue;
                var sev = verdict == Verdict.Low || (rule.Generic && lowContext) ? Severity.Low : rule.Severity;
                candidates.Add((group.Index, group.Index + value.Length, new Hit(rule, value, rule.Replace?.Invoke(m), group.Index, sev)));
            }
        }
        candidates.Sort((a, b) =>
        {
            var c = a.Hit.Severity.CompareTo(b.Hit.Severity);
            if (c != 0) return c;
            c = (b.End - b.Start).CompareTo(a.End - a.Start);
            return c != 0 ? c : a.Start.CompareTo(b.Start);
        });
        var taken = new List<(int S, int E)>();
        var hits = new List<Hit>();
        foreach (var (s, e, h) in candidates)
        {
            var overlap = false;
            foreach (var (ts, te) in taken)
                if (s < te && ts < e) { overlap = true; break; }
            if (overlap) continue;
            taken.Add((s, e));
            hits.Add(h);
        }
        return hits;
    }

    private static bool InsideId(List<(int S, int E)> spans, int s, int e)
    {
        foreach (var (ss, se) in spans)
            if (s >= ss && e <= se && e - s < se - ss) return true;
        return false;
    }

    public List<Rule> ScanBinary(byte[] data)
    {
        var found = new List<Rule>();
        if (BinaryRules.Count == 0) return found;
        string[] views = [Encoding.Latin1.GetString(data), Encoding.Unicode.GetString(data), data.Length > 1 ? Encoding.Unicode.GetString(data, 1, data.Length - 1) : ""];
        foreach (var r in BinaryRules)
            foreach (var v in views)
            {
                var m = r.Regex.Match(v);
                if (m.Success && !IsIgnored(m.Value)) { found.Add(r); break; }
            }
        return found;
    }
}
