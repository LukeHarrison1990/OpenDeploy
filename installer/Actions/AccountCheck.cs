using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using WixToolset.Dtf.WindowsInstaller;

namespace OpenDeploy.Setup.Actions
{
    /// <summary>
    /// Run when Next is pressed on the service account page: finds the account and checks its
    /// password, so a typo is caught before anything is installed. Sets SERVICEACCOUNT_FULL
    /// (DOMAIN\name, or LocalSystem) and ACCOUNTERROR (empty if all is well).
    /// </summary>
    public static class AccountCheck
    {
        [CustomAction]
        public static ActionResult CheckServiceAccount(Session session)
        {
            var account = (session["SERVICEACCOUNT"] ?? string.Empty).Trim();
            var password = session["SERVICEPASSWORD"] ?? string.Empty;
            session["ACCOUNTERROR"] = string.Empty;

            if (account.Length == 0 || account.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase))
            {
                session["SERVICEACCOUNT_FULL"] = "LocalSystem";
                return ActionResult.Success;
            }

            string full;
            try
            {
                var name = account.StartsWith(@".\", StringComparison.Ordinal) ? Environment.MachineName + account.Substring(1) : account;
                var sid = (SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier));
                full = ((NTAccount)sid.Translate(typeof(NTAccount))).Value;
            }
            catch (IdentityNotMappedException)
            {
                session["ACCOUNTERROR"] = $"Couldn't find the account '{account}'. Check the spelling, and use DOMAIN\\name (as 'whoami' shows it) or name@domain.";
                return ActionResult.Success;
            }
            catch (SystemException ex)
            {
                session["ACCOUNTERROR"] = $"Couldn't look up '{account}': {ex.Message} Can this computer reach a domain controller?";
                return ActionResult.Success;
            }

            var slash = full.IndexOf('\\');
            var domain = slash > 0 ? full.Substring(0, slash) : ".";
            var user = slash > 0 ? full.Substring(slash + 1) : full;
            if (!LogonUserW(user, domain, password, LogonNetwork, LogonProviderDefault, out var token))
            {
                var code = Marshal.GetLastWin32Error();
                session["ACCOUNTERROR"] = code switch
                {
                    1326 => $"Wrong password for {full}.",
                    1327 => $"{full} isn't allowed to sign in right now (account restrictions).",
                    1328 => $"{full} isn't allowed to sign in at this time of day.",
                    1330 => $"The password for {full} has expired.",
                    1331 => $"{full} is disabled.",
                    1909 => $"{full} is locked out.",
                    1385 => null, // Signed in fine, just not allowed this kind of logon: the password is right.
                    _ => $"Couldn't sign in as {full}: {new Win32Exception(code).Message}",
                } ?? string.Empty;
                if (code != 1385)
                {
                    return ActionResult.Success;
                }
            }
            else
            {
                CloseHandle(token);
            }
            session["SERVICEACCOUNT_FULL"] = full;
            return ActionResult.Success;
        }

        private const int LogonNetwork = 3;
        private const int LogonProviderDefault = 0;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LogonUserW(string user, string domain, string password, int logonType, int provider, out IntPtr token);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
