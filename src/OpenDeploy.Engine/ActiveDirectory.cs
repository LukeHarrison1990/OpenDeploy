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

public interface IDirectoryLookup
{
    IReadOnlyList<string> FindComputers(DirectoryQuery query);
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
