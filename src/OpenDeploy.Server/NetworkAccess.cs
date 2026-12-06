using System.Net;
using System.Runtime.Versioning;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using OpenDeploy.Client;

namespace OpenDeploy.Server;

/// <summary>
/// Lets consoles on other computers use the server: HTTPS on a TCP port (8455 by default),
/// with Windows sign-in (Kerberos or NTLM). Only Administrators of the server's computer,
/// and the accounts and groups allowed in server.json, get in. Consoles on the same
/// computer keep using the named pipe.
/// </summary>
internal static partial class NetworkAccess
{
    public static void Listen(WebApplicationBuilder builder, int port, X509Certificate2 certificate)
    {
        builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(port, o =>
        {
            // Windows sign-in needs HTTP/1.1: it signs in a connection, not a request.
            o.Protocols = HttpProtocols.Http1;
            o.UseHttps(certificate);
        }));
        builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
    }

    /// <summary>Requests that came in over the network must be signed in, and allowed.</summary>
    public static void Protect(WebApplication app, int port, IReadOnlyList<string> allowedUsers, Func<ClaimsPrincipal, bool>? isAllowed = null)
    {
        isAllowed ??= user => IsAllowed(user, allowedUsers);
        app.UseWhen(context => context.Connection.LocalPort == port, network =>
        {
            network.UseAuthentication();
            network.Use(async (context, next) =>
            {
                if (context.User.Identity?.IsAuthenticated != true)
                {
                    await context.ChallengeAsync(NegotiateDefaults.AuthenticationScheme).ConfigureAwait(false);
                    return;
                }
                if (!isAllowed(context.User))
                {
                    var name = context.User.Identity.Name ?? "this account";
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new ErrorView(
                        $"You're signed in as {name}, who isn't allowed to use this OpenDeploy Server. " +
                        $"Use an administrator of the server, or on the server run: opendeploy-server allow \"{name}\"")).ConfigureAwait(false);
                    return;
                }
                await next(context).ConfigureAwait(false);
            });
        });
    }

    /// <summary>Administrators of this computer, the service's own account, and anyone (or any group) allowed in server.json.</summary>
    private static bool IsAllowed(ClaimsPrincipal user, IReadOnlyList<string> allowedUsers)
    {
        if (!OperatingSystem.IsWindows() || user.Identity is not WindowsIdentity identity)
        {
            return false;
        }
        var principal = new WindowsPrincipal(identity);
        if (principal.IsInRole(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)) ||
            identity.User == WindowsIdentity.GetCurrent().User)
        {
            return true;
        }
        foreach (var allowed in allowedUsers)
        {
            try
            {
                var sid = (SecurityIdentifier)new NTAccount(allowed).Translate(typeof(SecurityIdentifier));
                if (identity.User == sid || principal.IsInRole(sid))
                {
                    return true;
                }
            }
            catch (IdentityNotMappedException)
            {
                // An account that no longer exists allows no one.
            }
        }
        return false;
    }
}

/// <summary>
/// The server's HTTPS certificate: made once, kept in the computer's certificate store
/// (Local Computer > Personal), and named in server.json. Consoles are asked to trust it
/// the first time they connect, and remember it.
/// </summary>
public static class ServerCertificate
{
    /// <summary>The certificate named in the settings, or a new one (stored, and its thumbprint saved).</summary>
    [SupportedOSPlatform("windows")]
    public static (X509Certificate2 Certificate, ServerSettings Settings) LoadOrCreate(ServerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        // Reading needs no special rights (the service may not be an administrator); adding does.
        using (var existing = new X509Store(StoreName.My, StoreLocation.LocalMachine))
        {
            existing.Open(OpenFlags.ReadOnly);
            if (settings.CertificateThumbprint is { } thumbprint &&
                existing.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false) is { Count: > 0 } found &&
                found[0].HasPrivateKey && found[0].NotAfter > DateTime.Now.AddDays(30))
            {
                return (found[0], settings);
            }
        }
        var created = Create(persist: true);
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        store.Add(created);
        var updated = settings with { CertificateThumbprint = created.Thumbprint };
        updated.Save();
        return (created, updated);
    }

    /// <summary>
    /// Lets the service's account use the certificate's private key. It's made by the installer (as
    /// an administrator), and only administrators can read machine keys unless told otherwise.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void GrantKeyAccess(X509Certificate2 certificate, string account)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        using var key = certificate.GetRSAPrivateKey();
        var file = key switch
        {
            RSACng cng when cng.Key.UniqueName is { } name =>
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Crypto", "Keys", name),
            RSACryptoServiceProvider csp =>
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Crypto", "RSA", "MachineKeys", csp.CspKeyContainerInfo.UniqueKeyContainerName),
            _ => null,
        };
        if (file is null || !File.Exists(file))
        {
            return;
        }
        var info = new FileInfo(file);
        var security = info.GetAccessControl();
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new NTAccount(account), System.Security.AccessControl.FileSystemRights.Read, System.Security.AccessControl.AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    /// <summary>A self-signed certificate for this computer's names, valid for 10 years.</summary>
    public static X509Certificate2 Create(bool persist = false)
    {
        var host = Dns.GetHostName();
        var fqdn = FullName(host);
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={fqdn}, O=OpenDeploy Server", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        foreach (var name in new[] { fqdn, host, "localhost" }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            names.AddDnsName(name);
        }
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(10));
        // Re-load so the key can be used for HTTPS: Windows' TLS needs a stored key, not an ephemeral one.
        // When persisted, the key goes in the computer's key store, where the service can always find it.
        var flags = persist ? X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet : X509KeyStorageFlags.DefaultKeySet;
        var certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, flags);
        if (OperatingSystem.IsWindows())
        {
            certificate.FriendlyName = "OpenDeploy Server";
        }
        return certificate;
    }

    private static string FullName(string host)
    {
        try
        {
            return Dns.GetHostEntry(host).HostName;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return host;
        }
    }
}
