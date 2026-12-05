using System.DirectoryServices;
using System.Runtime.Versioning;
using System.Text;

namespace OpenDeploy.Engine;

/// <summary>
/// Which computers to take from Active Directory. Everything given must match;
/// with nothing given, every enabled computer in the domain.
/// </summary>
public sealed record DirectoryQuery
{
    /// <summary>An OU's distinguished name, e.g. OU=Workstations,DC=contoso,DC=com.</summary>
    public string? SearchBase { get; init; }

    /// <summary>A group name (or distinguished name); members of nested groups count.</summary>
    public string? Group { get; init; }

    /// <summary>An extra LDAP filter, e.g. (name=LAB-*) or (operatingSystem=*Windows 11*).</summary>
    public string? Filter { get; init; }

    public bool IncludeDisabled { get; init; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(SearchBase) && string.IsNullOrWhiteSpace(Group) && string.IsNullOrWhiteSpace(Filter);
}

/// <summary>Something in Active Directory that can be browsed to or added as a target.</summary>
/// <param name="Kind">One of <see cref="DirectoryKinds"/>.</param>
/// <param name="DnsName">For a computer, its DNS name (what's deployed to), if it has one.</param>
public sealed record DirectoryItem(string Name, string DistinguishedName, string Kind, string? DnsName = null, bool Disabled = false)
{
    /// <summary>Domains, OUs and containers can be opened to see what's in them.</summary>
    public bool HasChildren => Kind is DirectoryKinds.Domain or DirectoryKinds.OrganizationalUnit or DirectoryKinds.Container;
}

public static class DirectoryKinds
{
    public const string Domain = "Domain";
    public const string OrganizationalUnit = "OU";
    public const string Container = "Container";
    public const string Group = "Group";
    public const string Computer = "Computer";
}

public interface IDirectoryLookup
{
    IReadOnlyList<string> FindComputers(DirectoryQuery query);

    /// <summary>What's directly inside a domain, OU or container; with no parent, the domain itself.</summary>
    IReadOnlyList<DirectoryItem> Children(string? parentDistinguishedName);

    /// <summary>Computers, groups and OUs whose name contains the text.</summary>
    IReadOnlyList<DirectoryItem> Search(string text);

    /// <summary>
    /// The computers an item stands for: a computer itself; every computer in a domain, OU or
    /// container (and below it); every computer in a group (and its nested groups).
    /// </summary>
    IReadOnlyList<string> ComputersIn(string distinguishedName, string kind, bool includeDisabled);
}

/// <summary>Looks computers up in the domain the console or server is joined to. No RSAT needed.</summary>
public sealed class ActiveDirectoryLookup : IDirectoryLookup
{
    [SupportedOSPlatform("windows")]
    public IReadOnlyList<string> FindComputers(DirectoryQuery query)
    {
        var filter = BuildFilter(query, ResolveGroup);
        using var root = string.IsNullOrWhiteSpace(query.SearchBase) ? new DirectoryEntry() : new DirectoryEntry("LDAP://" + query.SearchBase);
        using var searcher = new DirectorySearcher(root, filter, ["dNSHostName", "name"]) { PageSize = 1000 };
        using var results = searcher.FindAll();
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SearchResult r in results)
        {
            var dns = r.Properties["dNSHostName"];
            var name = dns.Count > 0 ? dns[0] as string : r.Properties["name"][0] as string;
            if (!string.IsNullOrEmpty(name))
            {
                names.Add(name);
            }
        }
        return [.. names];
    }

    private const string Browsable = "(|(objectCategory=organizationalUnit)(objectClass=container)(objectCategory=group)(objectCategory=computer))";
    private const string NotAdvanced = "(!(showInAdvancedViewOnly=TRUE))";
    private static readonly string[] ItemProperties = ["name", "distinguishedName", "objectClass", "dNSHostName", "userAccountControl"];

    [SupportedOSPlatform("windows")]
    public IReadOnlyList<DirectoryItem> Children(string? parentDistinguishedName)
    {
        if (string.IsNullOrWhiteSpace(parentDistinguishedName))
        {
            var nc = DefaultNamingContext();
            return [new DirectoryItem(DomainName(nc), nc, DirectoryKinds.Domain)];
        }
        using var root = new DirectoryEntry("LDAP://" + parentDistinguishedName);
        using var searcher = new DirectorySearcher(root, $"(&{Browsable}{NotAdvanced})", ItemProperties, SearchScope.OneLevel) { PageSize = 1000 };
        return Sorted(searcher);
    }

    [SupportedOSPlatform("windows")]
    public IReadOnlyList<DirectoryItem> Search(string text)
    {
        var t = LdapEscape(text.Trim());
        if (t.Length == 0)
        {
            return [];
        }
        using var root = new DirectoryEntry("LDAP://" + DefaultNamingContext());
        var filter = $"(&(|(objectCategory=organizationalUnit)(objectCategory=group)(objectCategory=computer))(name=*{t}*))";
        using var searcher = new DirectorySearcher(root, filter, ItemProperties, SearchScope.Subtree) { SizeLimit = 200 };
        return Sorted(searcher);
    }

    [SupportedOSPlatform("windows")]
    public IReadOnlyList<string> ComputersIn(string distinguishedName, string kind, bool includeDisabled)
    {
        if (kind == DirectoryKinds.Computer)
        {
            using var entry = new DirectoryEntry("LDAP://" + distinguishedName);
            var dns = entry.Properties["dNSHostName"].Value as string;
            return [string.IsNullOrEmpty(dns) ? (string)entry.Properties["name"].Value! : dns];
        }
        return FindComputers(kind == DirectoryKinds.Group
            ? new DirectoryQuery { Group = distinguishedName, IncludeDisabled = includeDisabled }
            : new DirectoryQuery { SearchBase = distinguishedName, IncludeDisabled = includeDisabled });
    }

    [SupportedOSPlatform("windows")]
    private static string DefaultNamingContext()
    {
        using var rootDse = new DirectoryEntry("LDAP://RootDSE");
        return rootDse.Properties["defaultNamingContext"].Value as string
            ?? throw new InvalidOperationException("This computer isn't joined to an Active Directory domain.");
    }

    /// <summary>OUs and containers first, then groups, then computers; each by name.</summary>
    [SupportedOSPlatform("windows")]
    private static List<DirectoryItem> Sorted(DirectorySearcher searcher)
    {
        using var results = searcher.FindAll();
        var items = new List<DirectoryItem>();
        foreach (SearchResult r in results)
        {
            var classes = r.Properties["objectClass"].Cast<object>().Select(o => o.ToString()!).ToList();
            var dns = r.Properties["dNSHostName"].Count > 0 ? r.Properties["dNSHostName"][0] as string : null;
            var uac = r.Properties["userAccountControl"].Count > 0 ? Convert.ToInt32(r.Properties["userAccountControl"][0], System.Globalization.CultureInfo.InvariantCulture) : 0;
            items.Add(new DirectoryItem(
                (string)r.Properties["name"][0],
                (string)r.Properties["distinguishedName"][0],
                KindOf(classes),
                dns,
                (uac & 2) != 0));
        }
        return [.. items.OrderBy(i => Rank(i.Kind)).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)];
    }

    internal static string KindOf(IReadOnlyCollection<string> objectClasses) =>
        objectClasses.Contains("computer", StringComparer.OrdinalIgnoreCase) ? DirectoryKinds.Computer
        : objectClasses.Contains("group", StringComparer.OrdinalIgnoreCase) ? DirectoryKinds.Group
        : objectClasses.Contains("organizationalUnit", StringComparer.OrdinalIgnoreCase) ? DirectoryKinds.OrganizationalUnit
        : objectClasses.Contains("domainDNS", StringComparer.OrdinalIgnoreCase) ? DirectoryKinds.Domain
        : DirectoryKinds.Container;

    private static int Rank(string kind) => kind switch
    {
        DirectoryKinds.Domain or DirectoryKinds.OrganizationalUnit or DirectoryKinds.Container => 0,
        DirectoryKinds.Group => 1,
        _ => 2,
    };

    /// <summary>DC=contoso,DC=com → contoso.com.</summary>
    internal static string DomainName(string distinguishedName) =>
        string.Join('.', distinguishedName.Split(',')
            .Select(p => p.Trim())
            .Where(p => p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase))
            .Select(p => p[3..]));

    [SupportedOSPlatform("windows")]
    private static string ResolveGroup(string group)
    {
        var g = LdapEscape(group);
        using var root = new DirectoryEntry();
        using var searcher = new DirectorySearcher(root, $"(&(objectCategory=group)(|(sAMAccountName={g})(cn={g})(distinguishedName={g})))", ["distinguishedName"]);
        var found = searcher.FindOne() ?? throw new InvalidOperationException($"The Active Directory group '{group}' wasn't found.");
        return (string)found.Properties["distinguishedName"][0];
    }

    /// <summary>Builds the LDAP filter. Group membership uses LDAP_MATCHING_RULE_IN_CHAIN, so nested groups count.</summary>
    internal static string BuildFilter(DirectoryQuery query, Func<string, string> resolveGroupDn)
    {
        var sb = new StringBuilder("(&(objectCategory=computer)");
        if (!query.IncludeDisabled)
        {
            sb.Append("(!(userAccountControl:1.2.840.113556.1.4.803:=2))");
        }
        if (!string.IsNullOrWhiteSpace(query.Group))
        {
            sb.Append("(memberOf:1.2.840.113556.1.4.1941:=").Append(LdapEscape(resolveGroupDn(query.Group.Trim()))).Append(')');
        }
        if (!string.IsNullOrWhiteSpace(query.Filter))
        {
            var f = query.Filter.Trim();
            sb.Append(f.StartsWith('(') ? f : "(" + f + ")");
        }
        return sb.Append(')').ToString();
    }

    internal static string LdapEscape(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            sb.Append(c switch
            {
                '\\' => @"\5c",
                '*' => @"\2a",
                '(' => @"\28",
                ')' => @"\29",
                '\0' => @"\00",
                _ => c.ToString(),
            });
        }
        return sb.ToString();
    }
}
