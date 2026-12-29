using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using M365Offboarder.Core;

namespace M365Offboarder.Controls
{
    /// Connecting with every failure explained in a dialog. Any page with its own Connect button can call ConnectFlow.RunAsync().
    public static class ConnectFlow
    {
        /// Returns true when connected. Never throws.
        public static async Task<bool> RunAsync()
        {
            AppState s = AppState.Current;
            while (true)
            {
                ClientProfile client = s.ActiveClient;
                Exception error;
                try { return await s.ConnectAsync(); }
                catch (Exception ex) { error = ex; }
                bool again = await ShowErrorAsync(client, error);
                if (!again || s.ActiveClient == null || client == null || s.ActiveClient.Id != client.Id) return s.IsConnected;
            }
        }

        /// Ends the connection, also in the middle of a sign-in. Microsoft's window belongs to Windows, so it can stay behind.
        public static void Cancel()
        {
            AppState s = AppState.Current;
            bool window = s.Connection == ConnectionState.Connecting && InWindow(s.ConnectionStatus);
            s.Disconnect();
            if (window && s.Connection == ConnectionState.Disconnected) s.Toast(ToastKind.Info, "Sign-in cancelled. If a Microsoft window is still open, close it.");
        }

        /// Is a window of Microsoft open now? The engine's status says "Sign-in 1 of 2: ..." exactly then, so never with a certificate or in the demo.
        public static bool InWindow(string status) { return (status ?? "").StartsWith("Sign-in ", StringComparison.Ordinal); }

        /// What to add when the engine is gone in the middle of a sign-in. Its own messages say this themselves.
        public static string WindowLeft(ClientProfile client, Exception error)
        {
            EngineException e = error as EngineException;
            bool window = e != null && e.Code == "ENGINE_EXITED" && client != null && client.AuthMode != "certificate" && !AppState.Current.IsDemo;
            return window ? " If a Microsoft window is still open, close it." : "";
        }

        /// Returns true if the technician chose "Try again". Things they did themselves (cancel, disconnect) are not shown as errors.
        public static async Task<bool> ShowErrorAsync(ClientProfile client, Exception error)
        {
            string code = error is EngineException ? ((EngineException)error).Code : null;
            string message = string.IsNullOrWhiteSpace(error.Message) ? "No reason was given. Try again." : error.Message.Trim();
            if (code == "CANCELLED") return false;
            if (code == "SIGNIN_CANCELLED") { AppState.Current.Toast(ToastKind.Info, message); return false; }

            Dialogs dialogs = AppState.Current.Dialogs as Dialogs;
            if (dialogs == null) return false;
            DialogSpec spec = code == "WRONG_TENANT" && client != null ? WrongTenant(client, message)
                : new DialogSpec { Title = "Couldn't connect to " + (client == null ? "Microsoft 365" : client.Name), Body = message + WindowLeft(client, error) };
            spec.Problem = true;
            spec.ConfirmText = "Try again";
            spec.CancelText = "Close";
            return await dialogs.ShowAsync(spec);
        }

        // The engine's sentences (Engine.Base.ps1). If they ever change, its own message is shown instead.
        private static readonly Regex OtherTenant = new Regex(@"^You signed in to (.+?), (?:but this client is|which does not own)", RegexOptions.CultureInvariant);
        private static readonly Regex GuestAccount = new Regex(@"^(\S+) belongs to another tenant and is only a guest in ", RegexOptions.CultureInvariant);

        public static DialogSpec WrongTenant(ClientProfile client, string message)
        {
            KeyValuePair<string, string> picked = new KeyValuePair<string, string>("Client you picked", client.Name + "\n" + client.TenantDomain);
            Match other = OtherTenant.Match(message), guest = GuestAccount.Match(message);

            if (!other.Success && !guest.Success)
                return new DialogSpec
                {
                    Title = "Not connected to the right tenant",
                    Body = (message.IndexOf("nothing was changed", StringComparison.OrdinalIgnoreCase) >= 0 ? "" : "Nothing was changed. ") + message,
                    Facts = new List<KeyValuePair<string, string>> { picked }
                };

            string belongs = other.Success ? other.Groups[1].Value : HomeOf(guest.Groups[1].Value);
            return new DialogSpec
            {
                Title = "That account belongs to another tenant",
                Body = "Nothing was changed. The connection was closed because the account you signed in with isn't from the client you picked.",
                Facts = new List<KeyValuePair<string, string>> { picked, new KeyValuePair<string, string>("The account belongs to", belongs) },
                Footer = "Try again with an admin account for " + client.TenantDomain + "."
                    + (other.Success ? " If the client's domain has changed, update it under Clients first." : " A guest or partner account isn't enough: Exchange would open the wrong tenant.")
            };
        }

        /// "sam_contoso.com#EXT#@client.onmicrosoft.com" is a guest from contoso.com.
        private static string HomeOf(string account)
        {
            int ext = account.IndexOf("#EXT#", StringComparison.OrdinalIgnoreCase);
            string own = ext > 0 ? account.Substring(0, ext) : account;
            int cut = own.LastIndexOf(ext > 0 ? '_' : '@');
            if (cut <= 0 || cut == own.Length - 1) return account;
            return own.Substring(cut + 1) + "\n" + own.Substring(0, cut) + "@" + own.Substring(cut + 1);
        }
    }
}
