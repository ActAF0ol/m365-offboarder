using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using M365Offboarder.Controls;
using M365Offboarder.Core;
using M365Offboarder.Views.Steps;

namespace M365Offboarder.Views
{
    // ---------------------------------------------------------------- rules (no UI, tested on their own)

    /// The tidied value, or what is wrong and how to fix it.
    public sealed class FieldCheck
    {
        public string Value { get; private set; }
        public string Error { get; private set; }
        public string Note { get; private set; }                    // what was made of the value, when that is not plain to see
        public bool Ok { get { return Error == null; } }
        public static FieldCheck Good(string value) { return new FieldCheck { Value = value }; }
        public static FieldCheck Good(string value, string note) { return new FieldCheck { Value = value, Note = note }; }
        public static FieldCheck Bad(string value, string error) { return new FieldCheck { Value = value, Error = error }; }
    }

    public static class ClientRules
    {
        /// Ten colours that stay apart from each other and work in light and dark. No red: red means danger in this app.
        public static readonly string[][] Swatches =
        {
            new[] { "Teal", "#0F7C8A" }, new[] { "Blue", "#1F6FD0" }, new[] { "Indigo", "#4850C8" }, new[] { "Purple", "#7A4FBF" }, new[] { "Magenta", "#B0368F" },
            new[] { "Orange", "#C2571A" }, new[] { "Ochre", "#8F6A00" }, new[] { "Olive", "#5F7A1E" }, new[] { "Green", "#23804A" }, new[] { "Slate", "#566573" }
        };


        private static readonly Regex DomainShape = new Regex(@"^(?=.{4,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z](?:[a-z0-9-]{0,61}[a-z0-9])$", RegexOptions.CultureInvariant);
        private static readonly Regex MailboxShape = new Regex(@"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(?:\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*$", RegexOptions.CultureInvariant);
        private static readonly Regex SharePointHost = new Regex(@"^[a-z0-9-]+\.(?:sharepoint\.(?:com|us|cn|de)|sharepoint-mil\.us)$", RegexOptions.CultureInvariant);
        private static readonly string[] PersonalMail = { "gmail.com", "outlook.com", "hotmail.com", "live.com", "msn.com", "yahoo.com", "icloud.com" };

        // ---- profiles

        public static ClientProfile DeepCopy(ClientProfile p)
        {
            ClientProfile c = JsonUtil.Deserialize<ClientProfile>(JsonUtil.Serialize(p));
            if (c.SharePoint == null) c.SharePoint = new SharePointSettings();
            if (c.DefaultActions == null) c.DefaultActions = new List<int>();
            ReplyTemplates.Repair(c);
            return c;
        }

        /// The upload of the status report is offered only to a client that already uses it: it is on, or a site is saved from when it was. The OneDrive copy is offered to every client.
        public static bool UsesUpload(ClientProfile p) { return p.SharePoint != null && (p.SharePoint.Enabled || !string.IsNullOrWhiteSpace(p.SharePoint.SiteUrl)); }

        /// Has a SharePoint address: for the upload or for OneDrive copies.
        public static bool UsesSharePoint(ClientProfile p) { return UsesUpload(p) || p.SharePoint != null && !string.IsNullOrWhiteSpace(p.SharePoint.CopyLibraryUrl); }

        /// Needs the permission for SharePoint at sign-in. The engine asks for it by the same rule (Engine.Base.ps1).
        public static bool WritesToSharePoint(ClientProfile p) { return p.SharePoint != null && (p.SharePoint.Enabled || Copies.Has(p)); }

        public static ClientProfile Fresh(IEnumerable<ClientProfile> existing)
        {
            return new ClientProfile { Accent = UnusedAccent(existing) };
        }

        /// Copies how this client works (steps, message, details) but nothing that points at its tenant, so mail or files
        /// of the new client can never go to the old one by accident.
        public static ClientProfile Duplicate(ClientProfile p, IEnumerable<ClientProfile> existing)
        {
            ClientProfile c = DeepCopy(p);
            c.Id = Guid.NewGuid().ToString("N");
            c.Accent = UnusedAccent(existing);
            c.TenantDomain = null; c.TenantId = null; c.TenantName = null; c.LastConnectedUtc = null;
            c.AuthMode = "interactive"; c.AppClientId = null; c.CertificateThumbprint = null;
            c.ForwardTo = null;
            c.SharePoint.Enabled = false; c.SharePoint.SiteUrl = null; c.SharePoint.CopyLibraryUrl = null;
            c.DefaultActions.Remove(Copies.Step);                   // it has no archive
            c.Notes = null; c.IsDemo = false;
            ReplyTemplates.MakeOwn(c);
            string stem = Regex.Replace(p.Name ?? "", @" copy(?: \d+)?$", "");
            string name = stem + " copy";
            for (int i = 2; existing.Any(x => SameText(x.Name, name)); i++) name = stem + " copy " + i;
            c.Name = name;
            return c;
        }

        /// For a copy of p: which automatic replies still name p, its domain or its forward address. A sentence for the top of the editor, or null.
        public static string RepliesThatMention(ClientProfile p)
        {
            string[] traces = new[] { p.Name, p.TenantDomain, p.ForwardTo }.Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
            List<string> names = p.ReplyTemplates.Where(r => traces.Any(t => (r.Name + "\n" + r.Text).IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)).Select(r => "\"" + r.Name + "\"").ToList();
            if (names.Count == 0) return null;
            if (names.Count == 1) return "The automatic reply" + (p.ReplyTemplates.Count == 1 ? "" : " " + names[0]) + " still mentions " + p.Name + ", so change it before you add the client.";
            return "The automatic replies " + string.Join(", ", names.Take(names.Count - 1)) + " and " + names.Last() + " still mention " + p.Name + ", so change them before you add the client.";
        }

        public static string UnusedAccent(IEnumerable<ClientProfile> existing)
        {
            List<Color> used = existing.Select(c => ThemeManager.Parse(c.Accent)).ToList();     // as shown on screen, also when the file has no valid colour
            return Swatches.Select(s => s[1]).OrderBy(h => used.Count(u => LooksLike(u, ThemeManager.Parse(h)))).First();   // stable: first of the least used
        }

        /// Hard to tell apart on screen. Every two swatches are further from each other than this.
        public static bool LooksLike(Color a, Color b)
        {
            int r = a.R - b.R, g = a.G - b.G, l = a.B - b.B;
            return r * r + g * g + l * l < 35 * 35;
        }

        public static bool SameText(string a, string b) { return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase); }

        /// The settings that decide which tenant is signed in to. AppState keeps the people already picked while these stay the same.
        public static bool SameSignIn(ClientProfile a, ClientProfile b)
        {
            return a.TenantDomain == b.TenantDomain && a.AuthMode == b.AuthMode && a.AppClientId == b.AppClientId && a.CertificateThumbprint == b.CertificateThumbprint;
        }

        /// What happens to the results or the people on the Offboard page when it starts over, or null if there are none.
        /// New passwords that nobody copied need more than this sentence: ClientEditor.AskAboutPasswordsAsync.
        public static string DraftLoss(AppState s, bool keepsPeople)
        {
            if (s.ActiveClient == null) return null;
            if (ShowsResults(s)) return "The results on screen are cleared.";
            int people = s.Draft.Users.Count;
            if (people == 0) return null;
            if (ChecksCopy(s)) return "The check of the OneDrive copy for " + ReviewText.Join(s.Draft.Users.Select(u => string.IsNullOrEmpty(u.DisplayName) ? u.Upn : u.DisplayName).ToList()) + " is closed.";
            keepsPeople = keepsPeople && s.Draft.Step != 3;         // a run that didn't start: SaveClient clears its people
            return "You have picked " + (people == 1 ? "1 person" : people + " people") + " to offboard at " + s.ActiveClient.Name
                + (!keepsPeople ? ". That list is cleared." : people == 1 ? ", who stays selected." : ", who stay selected.");
        }

        /// Are the results of a run on the Offboard page? An interrupted run has no Draft.Result, but the page shows what is known.
        public static bool ShowsResults(AppState s)
        {
            RunSession run = RunSession.Current;
            return s.Draft.Result != null || (s.Draft.Step == 3 && run != null && (run.Stage == RunSession.Phase.Finished || run.Stage == RunSession.Phase.Interrupted));
        }

        /// Is "Check the copy and finish" on the Offboard page? Its people don't stay selected, or they would be offboarded again.
        public static bool ChecksCopy(AppState s) { return s.Draft.Copies.Values.Any(c => c != null && c.Earlier != null); }

        /// What deleting this client means for its OneDrive copies that aren't checked yet, or null if there are none.
        public static string CopiesLeft(AppState s, string id)
        {
            List<string> who = s.OpenCopies.Where(c => c.Entry.ProfileId == id).Select(c => string.IsNullOrEmpty(c.User.DisplayName) ? c.User.Upn : c.User.DisplayName).Distinct().ToList();
            if (who.Count == 0) return null;
            return who.Count == 1 ? "The OneDrive copy for " + who[0] + " isn't finished yet. Without this client the app can't check it any more, so check it first. You find it in History."
                : "The OneDrive copies for " + ReviewText.Some(who, 3) + " aren't finished yet. Without this client the app can't check them any more, so check them first. You find them in History.";
        }

        // ---- fields

        public static FieldCheck ClientName(string raw, IEnumerable<ClientProfile> others)
        {
            string s = Regex.Replace(Clean(raw), @"\s+", " ");
            if (s.Length == 0) return FieldCheck.Bad(s, "Enter the client's name.");
            if (others.Any(c => SameText(c.Name, s))) return FieldCheck.Bad(s, "You already have a client called " + s + ". Use a different name so you can tell them apart.");
            return FieldCheck.Good(s);
        }

        /// Accepts contoso.com, an email address, "Name <address>" or a web address.
        public static FieldCheck Domain(string raw)
        {
            string s = Clean(raw);
            if (s.Length == 0) return FieldCheck.Bad(s, "Enter the domain from their email addresses, for example contoso.com.");
            string d = Regex.Replace(Unwrap(s), @"^[A-Za-z][A-Za-z0-9+.-]*://", "");
            d = d.Split('/', '\\', '?', '#')[0];
            d = d.Substring(d.LastIndexOf('@') + 1);
            d = AsciiHost(Regex.Replace(d, @":\d*$", ""));
            if (d.StartsWith("www.", StringComparison.Ordinal) && d.IndexOf('.', 4) > 0) d = d.Substring(4);

            if (d.EndsWith(".sharepoint.com", StringComparison.Ordinal)) return FieldCheck.Bad(s, "That is a SharePoint address. Use the domain from their email addresses, for example contoso.com.");
            if (PersonalMail.Contains(d)) return FieldCheck.Bad(s, d + " is for personal mailboxes. Use the company's own domain.");
            if (Regex.IsMatch(d, "^[a-z0-9-]+$")) return FieldCheck.Bad(s, "Add the ending, for example " + d + ".com or " + d + ".onmicrosoft.com.");
            if (!DomainShape.IsMatch(d)) return FieldCheck.Bad(s, "This isn't a domain yet. It should look like contoso.com, without spaces.");
            return FieldCheck.Good(d);
        }

        public static FieldCheck Email(string raw)
        {
            string s = Clean(raw);
            if (s.Length == 0) return FieldCheck.Good("");
            string a = Unwrap(s);
            if (a.Count(ch => ch == '@') > 1) return FieldCheck.Bad(s, "Enter one address. To reach several people, use a group or a shared mailbox.");
            int at = a.IndexOf('@');
            if (at <= 0 || at == a.Length - 1) return FieldCheck.Bad(s, "Enter the whole address, for example office@contoso.com.");
            string local = a.Substring(0, at), host = AsciiHost(a.Substring(at + 1));
            if (local.Length > 64 || !MailboxShape.IsMatch(local) || !DomainShape.IsMatch(host)) return FieldCheck.Bad(s, "Check this address for typing mistakes. It should look like office@contoso.com.");
            return FieldCheck.Good(local + "@" + host);
        }

        public static FieldCheck Hex(string raw)
        {
            string s = Clean(raw).TrimStart('#').ToUpperInvariant();
            if (Regex.IsMatch(s, "^[0-9A-F]{3}$")) s = "" + s[0] + s[0] + s[1] + s[1] + s[2] + s[2];
            if (!Regex.IsMatch(s, "^[0-9A-F]{6}$")) return FieldCheck.Bad(Clean(raw), "Pick a color above, or enter # and 6 letters or digits (0-9, A-F), for example #0F7C8A.");
            return FieldCheck.Good("#" + s);
        }

        /// Accepts anything copied from the browser on that site (a library view, a page, a sharing link) and returns the site itself.
        public static FieldCheck SharePointSite(string raw)
        {
            const string sample = "https://contoso.sharepoint.com/sites/Offboarding";
            string s = Clean(raw);
            if (s.Length == 0) return FieldCheck.Bad(s, "Paste the site's address, for example " + sample + ".");
            Uri u;
            if (!Uri.TryCreate(s.IndexOf("://", StringComparison.Ordinal) < 0 ? "https://" + s : s, UriKind.Absolute, out u) || !SharePointHost.IsMatch(u.Host.ToLowerInvariant()))
                return FieldCheck.Bad(s, "This isn't a SharePoint address. It should look like " + sample + ".");
            string host = u.Host.ToLowerInvariant(), tenant = host.Split('.')[0], root = "https://" + host;
            if (tenant.EndsWith("-admin", StringComparison.Ordinal)) return FieldCheck.Bad(s, "This is the SharePoint admin center. Open the site itself and paste that address.");
            if (tenant.EndsWith("-my", StringComparison.Ordinal)) return FieldCheck.Bad(s, "This is someone's OneDrive. Open a SharePoint site and paste that address.");

            List<string> path = u.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (path.Count > 1 && Regex.IsMatch(path[0], "^:[a-z]:$"))                    // sharing link: /:f:/s/Site/... or /:f:/r/sites/Site/...
            {
                path.RemoveAt(0);
                if (path[0] == "s") path[0] = "sites"; else if (path[0] == "t") path[0] = "teams"; else path.RemoveAt(0);
                if (path.Count > 2) path.RemoveRange(2, path.Count - 2);
            }
            if (path.Count == 0) return FieldCheck.Good(root);
            string kind = path[0].ToLowerInvariant();
            if (kind != "sites" && kind != "teams")
            {
                if (path.Any(IsPagePart)) return FieldCheck.Good(root);
                return FieldCheck.Bad(s, "The address should contain /sites/ or /teams/ and the site name, for example " + sample + ".");
            }
            if (path.Count == 1) return FieldCheck.Bad(s, "Add the site name after /" + kind + "/, for example " + sample + ".");
            if (path.Skip(2).Any(IsPagePart)) path.RemoveRange(2, path.Count - 2);
            path[0] = kind;
            return FieldCheck.Good(root + "/" + string.Join("/", path));
        }

        /// The library that OneDrives are copied to, from whatever the browser shows there: https://contoso.sharepoint.com/sites/Archive/Shared%20Documents.
        /// A folder or file in it gives the library too. A site, its home page or its contents page gives the site's Documents library. A library that SharePoint
        /// or OneDrive shows inside another page gives that library. Note says what was made of it. Whether it exists is found out by the engine.
        public static FieldCheck CopyLibrary(string raw)
        {
            const string sample = "https://contoso.sharepoint.com/sites/Archive/Shared%20Documents", open = " Open the library in a browser and paste its address.";
            string s = Clean(raw).Trim('<', '>', '"', '\'', ' ');
            if (s.Length == 0) return FieldCheck.Bad(s, "Paste the address of the SharePoint site or library, for example https://contoso.sharepoint.com/sites/UserArchive.");
            if (Regex.IsMatch(s.Split('?')[0], @"^(?:https?://)?[^/]*\s|/\s|\s/|\shttps?:", RegexOptions.IgnoreCase))
                return FieldCheck.Bad(s, "There is a space in this address that doesn't belong there. Copy the address from the browser again and paste only that.");
            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return FieldCheck.Bad(s, "This address starts with http://. SharePoint addresses start with https://, so change that.");
            Uri u;
            if (!Uri.TryCreate(Regex.IsMatch(s, "^[a-z][a-z0-9+.-]*://", RegexOptions.IgnoreCase) ? s : "https://" + s, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps || !SharePointHost.IsMatch(u.Host.ToLowerInvariant()))
                return FieldCheck.Bad(s, "This isn't a SharePoint address. It should look like " + sample + ".");
            string host = u.Host.ToLowerInvariant(), tenant = host.Split('.')[0];
            if (tenant.EndsWith("-admin", StringComparison.Ordinal)) return FieldCheck.Bad(s, "This is the SharePoint admin center." + open);
            if (tenant.EndsWith("-my", StringComparison.Ordinal))
            {
                // OneDrive in the browser can show a library of a site. Then the library's address is in there.
                string list = Regex.Match(u.Query, "[?&]listurl=([^&]+)", RegexOptions.IgnoreCase).Groups[1].Value, id = Regex.Match(u.Query, "[?&]id=([^&]+)", RegexOptions.IgnoreCase).Groups[1].Value;
                list = Uri.UnescapeDataString(list).Split('?')[0];
                if (Regex.IsMatch(list, @"^https://[a-z0-9-]+(?<!-my)\.sharepoint\.", RegexOptions.IgnoreCase))
                {
                    FieldCheck shared = CopyLibrary(list + (id.Length == 0 ? "" : "?id=" + id));
                    if (shared.Ok) return shared;
                }
                return FieldCheck.Bad(s, "This is a OneDrive address. The copies go to a library in SharePoint." + open);
            }

            List<string> path = u.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (path.Count > 0 && Regex.IsMatch(Uri.UnescapeDataString(path[0]), "^:[a-z]:$", RegexOptions.IgnoreCase))       // sharing link: only /:f:/r/sites/Site/Library/... says where it leads
            {
                if (path.Count < 2 || !SameText(path[1], "r")) return FieldCheck.Bad(s, "This is a sharing link, and it doesn't say which library it leads to. Open it in a browser and paste the address you see then.");
                path.RemoveRange(0, 2);
            }
            List<string> names = path.Select(x => Uri.UnescapeDataString(x)).ToList();
            int at = LibraryAt(names);
            if (at == 2 && path.Count == 1) return FieldCheck.Bad(s, "The name of the site is missing after /" + path[0] + "/. Open the site in a browser and paste its address.");
            // A page of the site itself: its home page, its contents, a file that is open in the browser
            bool page = path.Count == at || SameText(names[at], "SitePages") || SameText(names[at], "_layouts") || path.Count == at + 1 && names[at].EndsWith(".aspx", StringComparison.OrdinalIgnoreCase);
            if (!page)
            {
                if (!SameText(names[at], "Shared Documents") && IsPagePart(names[at])) return FieldCheck.Bad(s, "This is a page or a list, not a library with files." + open);
                if (InSubsite(names, at)) return FieldCheck.Bad(s, "This library is in a subsite, and the app can't copy to one. Use a library in the site itself.");
            }

            // What is on screen. SharePoint can keep the library that was opened first in front of it.
            List<string> shown = null;
            foreach (Match m in Regex.Matches(u.Query, "[?&](?:id|rootfolder|newtargetlisturl)=((?:/|%2f)[^&]+)", RegexOptions.IgnoreCase))
            {
                List<string> there = Uri.UnescapeDataString(m.Groups[1].Value.Replace('+', ' ')).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                int its = LibraryAt(there);
                if (there.Count <= its) continue;
                if (!SameText(there[its], "Shared Documents") && IsPagePart(there[its])) return FieldCheck.Bad(s, "This is a page or a list, not a library with files." + open);
                if (InSubsite(there, its)) return FieldCheck.Bad(s, "This library is in a subsite, and the app can't copy to one. Use a library in the site itself.");
                if (shown != null && !SameLibrary(shown, there)) return FieldCheck.Bad(s, "This address names two libraries, " + shown[LibraryAt(shown)] + " and " + there[its] + ". Open the one you want again and paste its address.");
                if (shown == null || there.Count > shown.Count) shown = there;
            }

            string note = null;
            bool inside = !page && path.Count > at + 1 && !SameText(names[at + 1], "forms");
            if (shown != null)
            {
                bool other = !page && !SameLibrary(shown, names);
                inside = shown.Count > LibraryAt(shown) + 1 || inside && !other;
                if (page || other) { names = shown; at = LibraryAt(shown); path = shown.Select(x => Uri.EscapeDataString(x)).ToList(); }
                if (other) note = "This page shows the library " + names[at] + ". The copies go directly into it: ";
            }
            else if (page)
            {
                if (at == 0) return FieldCheck.Bad(s, "This is the company's main SharePoint site, which usually everybody can open. Open the site for the copies and paste its address.");
                path = path.Take(2).Concat(new[] { "Shared%20Documents" }).ToList();
                note = "You entered a site. The copies go into its Documents library: ";
            }
            if (at > 0) path[0] = path[0].ToLowerInvariant();
            string library = "https://" + host + "/" + string.Join("/", path.Take(at + 1)), place = Uri.UnescapeDataString(library.Substring(8)) + ".";
            if (!Copies.IsLibrary(library)) return FieldCheck.Bad(s, "This isn't the address of a library. It should look like " + sample + ".");
            if (note != null) return FieldCheck.Good(library, note + place + (page ? " For another library, open that one and paste its address." : ""));
            return FieldCheck.Good(library, !inside ? null : "You entered a folder or file in a library. The library itself is saved: " + place + " The copies go directly into it.");
        }

        /// Where the library is in the path of an address. Without /sites/ or /teams/ it is in the tenant's main site.
        private static int LibraryAt(List<string> path) { return path.Count > 0 && (SameText(path[0], "sites") || SameText(path[0], "teams")) ? 2 : 0; }
        private static bool SameLibrary(List<string> a, List<string> b) { return SameText(string.Join("/", a.Take(LibraryAt(a) + 1)), string.Join("/", b.Take(LibraryAt(b) + 1))); }
        private static bool InSubsite(List<string> names, int at)
        {
            return names.FindIndex(at + 1, x => SameText(x, "Shared Documents")) > 0 || Enumerable.Range(at + 2, Math.Max(0, names.Count - at - 3)).Any(i => SameText(names[i], "forms") && names[i + 1].EndsWith(".aspx", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsPagePart(string p)
        {
            string x = Uri.UnescapeDataString(p).ToLowerInvariant();
            return x == "forms" || x == "sitepages" || x == "shared documents" || x == "lists" || x == "_layouts" || x.EndsWith(".aspx", StringComparison.Ordinal);
        }

        public static FieldCheck AppId(string raw)
        {
            string s = Clean(raw);
            Guid g;
            if (s.Length == 0) return FieldCheck.Bad(s, "Paste the app's Application (client) ID.");
            if (!Guid.TryParse(s, out g) || g == Guid.Empty) return FieldCheck.Bad(s, "An app ID looks like 1b2c3d4e-5f60-7182-93a4-b5c6d7e8f901. Copy it from the app's page in Entra.");
            return FieldCheck.Good(g.ToString("D"));
        }

        public static FieldCheck Thumbprint(string raw)
        {
            string s = Regex.Replace(Clean(raw), @"[\s:\-]", "").ToUpperInvariant();
            if (s.Length == 0) return FieldCheck.Bad(s, "Paste the certificate's thumbprint.");
            if (!Regex.IsMatch(s, "^[0-9A-F]*$")) return FieldCheck.Bad(Clean(raw), "A thumbprint has only the digits 0-9 and the letters A-F. Copy it from the certificate's details.");
            if (s.Length != 40) return FieldCheck.Bad(Clean(raw), "A thumbprint has 40 characters and this has " + s.Length + ". Copy it from the certificate's details.");
            return FieldCheck.Good(s);
        }

        public static List<string> UnknownPlaceholders(string message) { return ReplyText.Unknown(message); }

        /// Trims, and drops the invisible characters that come along when copying from web pages and the certificate window.
        private static string Clean(string raw)
        {
            StringBuilder b = new StringBuilder();
            foreach (char ch in raw ?? "")
            {
                if (ch == '\u00A0') b.Append(' ');
                else if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.Format) b.Append(ch);
            }
            return b.ToString().Trim();
        }

        private static string Unwrap(string s)
        {
            Match m = Regex.Match(s, "<([^<>]+)>");
            string a = (m.Success ? m.Groups[1].Value : s).Trim();
            return a.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? a.Substring(7).Split('?')[0] : a;
        }

        private static string AsciiHost(string host)
        {
            string h = host.Trim().TrimEnd('.').ToLowerInvariant();
            if (h.All(ch => ch < 128)) return h;
            try { return new IdnMapping().GetAscii(h); } catch (ArgumentException) { return h; }
        }
    }

    // ---------------------------------------------------------------- small controls

    /// Label + input + one line underneath: help, or an error saying how to fix it, or a gentle note.
    public class FieldBox : ContentControl
    {
        public static readonly DependencyProperty LabelProperty = Reg("Label");
        public static readonly DependencyProperty HintProperty = Reg("Hint");
        public static readonly DependencyProperty HelpProperty = Reg("Help");
        public static readonly DependencyProperty ErrorProperty = Reg("Error");
        public static readonly DependencyProperty NoteProperty = Reg("Note");
        public static readonly DependencyProperty ShownHelpProperty = Reg("ShownHelp");
        public static readonly DependencyProperty ShownNoteProperty = Reg("ShownNote");
        public string Label { get { return (string)GetValue(LabelProperty); } set { SetValue(LabelProperty, value); } }
        public string Hint { get { return (string)GetValue(HintProperty); } set { SetValue(HintProperty, value); } }
        public string Help { get { return (string)GetValue(HelpProperty); } set { SetValue(HelpProperty, value); } }
        public string Error { get { return (string)GetValue(ErrorProperty); } set { SetValue(ErrorProperty, value); } }
        public string Note { get { return (string)GetValue(NoteProperty); } set { SetValue(NoteProperty, value); } }
        public string ShownHelp { get { return (string)GetValue(ShownHelpProperty); } }
        public string ShownNote { get { return (string)GetValue(ShownNoteProperty); } }

        private TextBox _box;
        public TextBox Box { get { if (_box == null) _box = Find(Content as DependencyObject); return _box; } }
        public bool Touched { get; set; }

        private static DependencyProperty Reg(string name)
        {
            return DependencyProperty.Register(name, typeof(string), typeof(FieldBox), new PropertyMetadata(null, delegate(DependencyObject d, DependencyPropertyChangedEventArgs e)
            {
                if (e.Property != ShownHelpProperty && e.Property != ShownNoteProperty) ((FieldBox)d).Sync();
            }));
        }

        protected override void OnContentChanged(object oldContent, object newContent) { base.OnContentChanged(oldContent, newContent); _box = null; }
        protected override void OnInitialized(EventArgs e) { base.OnInitialized(e); Sync(); }

        private void Sync()
        {
            SetValue(ShownHelpProperty, Error == null && Note == null ? Help : null);
            SetValue(ShownNoteProperty, Error == null ? Note : null);
            if (Box == null) return;
            AutomationProperties.SetName(Box, Label ?? "");
            AutomationProperties.SetHelpText(Box, Error ?? Note ?? Help ?? "");
            if (Error != null) Box.SetResourceReference(Control.BorderBrushProperty, "Danger"); else Box.ClearValue(Control.BorderBrushProperty);
        }

        private static TextBox Find(DependencyObject o)
        {
            if (o == null || o is TextBox) return o as TextBox;
            return LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().Select(Find).FirstOrDefault(t => t != null);
        }
    }

    /// Soft coloured box with an icon and a sentence. Hidden while it has no text. Kind: info | warning | danger
    public class Callout : Border
    {
        private readonly TextBlock _icon = new TextBlock { FontSize = 15, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 10, 0) };
        private readonly TextBlock _text = new TextBlock { FontSize = 13 };
        private string _kind = "info";

        public Callout()
        {
            DockPanel p = new DockPanel();
            _icon.SetResourceReference(StyleProperty, "T.Icon");
            _text.SetResourceReference(StyleProperty, "T.Body");
            p.Children.Add(_icon);
            p.Children.Add(_text);
            Child = p;
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(14, 10, 14, 11);
            Visibility = Visibility.Collapsed;
            Kind = "info";
        }

        public string Kind
        {
            get { return _kind; }
            set
            {
                _kind = value;
                string ink = value == "danger" ? "Danger" : value == "warning" ? "Warning" : "AccentText";
                SetResourceReference(BackgroundProperty, value == "danger" ? "DangerSoft" : value == "warning" ? "WarningSoft" : "AccentSoft");
                _icon.SetResourceReference(TextBlock.ForegroundProperty, ink);
                _icon.Text = value == "info" ? "\uE946" : "\uE7BA";
            }
        }

        public string Text
        {
            get { return _text.Text; }
            set { _text.Text = value ?? ""; Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible; }
        }

        /// Shows or hides it without touching the text.
        public void Show(bool on)
        {
            bool was = Visibility == Visibility.Visible;
            Visibility = on && Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!was && Visibility == Visibility.Visible) Motion.Enter(this, 0, -6, 180);
        }
    }

    /// Two equal columns. Each row is only as tall as its own two items.
    public class PairPanel : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            double w = double.IsInfinity(available.Width) ? 600 : available.Width, y = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                InternalChildren[i].Measure(new Size(w / 2, double.PositiveInfinity));
                if (i % 2 == 1 || i == InternalChildren.Count - 1) y += RowHeight(i - i % 2);
            }
            return new Size(w, y);
        }

        protected override Size ArrangeOverride(Size final)
        {
            double y = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                double h = RowHeight(i - i % 2);
                InternalChildren[i].Arrange(new Rect(i % 2 * final.Width / 2, y, final.Width / 2, h));
                if (i % 2 == 1) y += h;
            }
            return final;
        }

        private double RowHeight(int first)
        {
            return Math.Max(InternalChildren[first].DesiredSize.Height, first + 1 < InternalChildren.Count ? InternalChildren[first + 1].DesiredSize.Height : 0);
        }
    }

    public class NavEntry : ObservableObject
    {
        private bool _current, _error;
        public string Title { get; set; }
        public FrameworkElement Target { get; set; }
        public bool IsCurrent { get { return _current; } set { Set(ref _current, value); } }
        public bool HasError { get { return _error; } set { Set(ref _error, value); } }
    }

    public class StepItem : ObservableObject
    {
        private bool _on;
        public int Id { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public bool Destructive { get; set; }
        public Action Changed { get; set; }
        public bool IsOn { get { return _on; } set { if (Set(ref _on, value) && Changed != null) Changed(); } }
    }

    public class StepGroup : ObservableObject
    {
        public string Title { get; set; }
        public bool IsFirst { get; set; }
        public List<StepItem> All { get; set; }
        public List<StepItem> Items { get; private set; }           // the ones this client has
        public int OnCount { get { return Items.Count(i => i.IsOn); } }
        public bool? AllOn { get { int n = OnCount; return n == Items.Count ? true : n == 0 ? (bool?)false : null; } }
        public string CountText { get { return OnCount + " of " + Items.Count; } }
        public string AutomationName { get { return "All " + Title.ToLowerInvariant() + " steps, " + CountText + " on"; } }
        public void Refresh() { Raise("AllOn"); Raise("CountText"); Raise("AutomationName"); }

        /// Shows the steps with these ids. One that goes keeps its tick for when it comes back, but it doesn't count. True when something changed.
        public bool Offer(ICollection<int> ids)
        {
            List<StepItem> now = All.Where(i => ids.Contains(i.Id)).ToList();
            if (Items != null && now.SequenceEqual(Items)) return false;
            Items = now;
            Raise("Items");
            Refresh();
            return true;
        }
    }

    // ---------------------------------------------------------------- the editor

    /// Edits a deep copy of one client. Nothing reaches AppState until Save succeeds.
    public partial class ClientEditor : UserControl
    {
        private static readonly DependencyProperty ScrollPosProperty = DependencyProperty.Register("ScrollPos", typeof(double), typeof(ClientEditor),
            new PropertyMetadata(0.0, delegate(DependencyObject d, DependencyPropertyChangedEventArgs e) { ((ClientEditor)d).Scroll.ScrollToVerticalOffset((double)e.NewValue); }));

        private readonly ClientProfile _source;
        private readonly ClientProfile _replies;                    // the automatic replies being edited. Only its templates and its default count.
        private readonly bool _isNew;
        private readonly bool _sharePoint;                          // the upload and the OneDrive copy are on screen. They stay there until the editor closes, also when they are switched off.
        private readonly string _baseline;
        private readonly FieldBox[] _fields;
        private readonly List<StepGroup> _groups = new List<StepGroup>();
        private readonly List<NavEntry> _nav = new List<NavEntry>();
        private bool _loading = true, _saved, _busy, _saveTried;
        private string _accent, _tinted;
        private FieldCheck _shortened;                              // the library address that was made from the address of something in the library
        private NavEntry _pinned;                                   // the section last clicked, until the technician scrolls away
        private double _pinnedAt;
        private bool _gliding;

        public event Action<ClientProfile> Saved;
        public event Action Closed;

        public bool IsNew { get { return _isNew; } }
        public bool IsAsking { get { return _busy; } }              // a save or discard question is on screen
        public bool IsDirty { get { return !_saved && JsonUtil.Fingerprint(Collect()) != _baseline; } }
        public string DisplayName { get { string n = NameField.Box.Text.Trim(); return n.Length > 0 ? n : _isNew ? "the new client" : _source.Name; } }

        public ClientEditor() : this(ClientRules.Fresh(AppState.Current.Clients), true, null) { }

        /// origin: a sentence shown at the top saying where the values came from (duplicate, import), or null.
        public ClientEditor(ClientProfile source, bool isNew, string origin)
        {
            _source = ClientRules.DeepCopy(source);
            _replies = ClientRules.DeepCopy(source);
            _isNew = isNew;
            _sharePoint = ClientRules.UsesUpload(_source);
            InitializeComponent();
            _fields = new[] { NameField, DomainField, HexField, ForwardField, CopyField, OfficeField, SiteField, LibraryField, AppIdField, ThumbField };
            OriginCallout.Text = origin;
            BuildSwatches();
            BuildSteps();
            BuildNav();
            Fill();
            _loading = false;
            _baseline = JsonUtil.Fingerprint(Collect());
            CopyField.Error = Check(CopyField).Error;               // a wrong address in the file takes the step away without a word
            Refresh();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        // ---- state in and out

        private void Fill()
        {
            NameField.Box.Text = _source.Name ?? "";
            DomainField.Box.Text = _source.TenantDomain ?? "";
            HexField.Box.Text = string.IsNullOrEmpty(_source.Accent) ? ClientRules.Swatches[0][1] : _source.Accent;
            ForwardField.Box.Text = _source.ForwardTo ?? "";
            KeepCopy.IsChecked = _source.KeepCopyWhenForwarding;
            Replies.ChosenId = _replies.DefaultReplyId;
            Replies.Client = _replies;
            OfficeField.Box.Text = _source.OfficeValue ?? "";
            WipeFull.IsChecked = _source.MobileWipeMode == "full";
            WipeCompany.IsChecked = WipeFull.IsChecked != true;
            PasswordFile.IsChecked = _source.SavePasswordFile;
            SharePointPart.Visibility = _sharePoint ? Visibility.Visible : Visibility.Collapsed;
            if (_sharePoint) FilesText.Text = "Every run saves a status report on this computer. These two are extra.";
            SharePointOn.IsChecked = _source.SharePoint.Enabled;
            SiteField.Box.Text = _source.SharePoint.SiteUrl ?? "";
            LibraryField.Box.Text = _source.SharePoint.Library ?? "";
            CopyOn.IsChecked = !string.IsNullOrWhiteSpace(_source.SharePoint.CopyLibraryUrl);
            CopyField.Box.Text = _source.SharePoint.CopyLibraryUrl ?? "";
            AuthCertificate.IsChecked = _source.AuthMode == "certificate";
            AuthInteractive.IsChecked = AuthCertificate.IsChecked != true;
            AppIdField.Box.Text = _source.AppClientId ?? "";
            ThumbField.Box.Text = _source.CertificateThumbprint ?? "";
            AdvancedBody.Visibility = AuthCertificate.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            OfferSteps();
        }

        private ClientProfile Collect()
        {
            ClientProfile p = ClientRules.DeepCopy(_source);
            p.Name = Keep(_source.Name, Value(NameField), false);
            p.TenantDomain = Keep(_source.TenantDomain, Value(DomainField), true);
            p.Accent = Keep(_source.Accent, Value(HexField), true);
            p.ForwardTo = Keep(_source.ForwardTo, Value(ForwardField), false);
            p.KeepCopyWhenForwarding = KeepCopy.IsChecked == true;
            p.ReplyTemplates = _replies.ReplyTemplates.Select(t => new ReplyTemplate { Id = t.Id, Name = t.Name, Text = t.Text }).ToList();
            p.DefaultReplyId = _replies.DefaultReplyId;
            p.OfficeValue = Keep(_source.OfficeValue, Value(OfficeField), false);
            p.MobileWipeMode = WipeFull.IsChecked == true ? "full" : "accountOnly";
            p.DefaultActions = ActionCatalog.ExecutionOrder.Where(IsStepOn).ToList();
            p.SavePasswordFile = PasswordFile.IsChecked == true;
            if (_sharePoint)                                        // otherwise it stays exactly as it was
            {
                p.SharePoint.Enabled = SharePointOn.IsChecked == true;
                string site = Value(SiteField);
                if (site.Length > 0 || p.SharePoint.Enabled) p.SharePoint.SiteUrl = Keep(_source.SharePoint.SiteUrl, site, false);      // emptied and then switched off: the saved site stays, or the switch would be gone next time
                p.SharePoint.Library = Keep(_source.SharePoint.Library, Value(LibraryField), false);
            }
            p.SharePoint.CopyLibraryUrl = Keep(_source.SharePoint.CopyLibraryUrl, CopyOn.IsChecked == true ? Value(CopyField) : null, false);     // off means no address: other screens ask only for that
            p.AuthMode = Keep(_source.AuthMode, AuthCertificate.IsChecked == true ? "certificate" : string.IsNullOrEmpty(_source.AuthMode) ? "" : "interactive", false);
            p.AppClientId = Keep(_source.AppClientId, Value(AppIdField), true);
            p.CertificateThumbprint = Keep(_source.CertificateThumbprint, Value(ThumbField), true);
            return p;
        }

        /// Keeps the stored spelling when nothing really changed (null or "", upper or lower case), so the tenant is not unpinned for no reason.
        private static string Keep(string stored, string now, bool ignoreCase)
        {
            if (string.IsNullOrEmpty(now)) return string.IsNullOrEmpty(stored) ? stored : null;
            return ignoreCase && string.Equals(stored, now, StringComparison.OrdinalIgnoreCase) ? stored : now;
        }

        private string Value(FieldBox f) { return Check(f).Value; }

        /// Fields behind a switch that is off keep what was typed but are never an error.
        private FieldCheck Check(FieldBox f)
        {
            string t = f.Box.Text;
            if (f == NameField) return ClientRules.ClientName(t, Others());
            if (f == DomainField) return ClientRules.Domain(t);
            if (f == HexField) return ClientRules.Hex(t);
            if (f == ForwardField) return ClientRules.Email(t);
            if (f == OfficeField)
                return t.Trim().Length == 0 && IsStepOn(3) ? FieldCheck.Bad("", "Enter a text such as Former employee, or turn off the step \"" + ActionCatalog.Get(3).Title + "\".") : FieldCheck.Good(t.Trim());
            if (f == LibraryField) return FieldCheck.Good(t.Trim().Length == 0 && SharePointOn.IsChecked == true ? "Documents" : t.Trim());
            if (f == CopyField) return CopyOn.IsChecked == true ? ClientRules.CopyLibrary(t) : FieldCheck.Good(t.Trim());
            FieldCheck c = f == SiteField ? ClientRules.SharePointSite(t) : f == AppIdField ? ClientRules.AppId(t) : ClientRules.Thumbprint(t);
            bool used = f == SiteField ? SharePointOn.IsChecked == true : AuthCertificate.IsChecked == true;
            return c.Ok || used ? c : FieldCheck.Good(t.Trim());
        }

        private IEnumerable<ClientProfile> Others() { return AppState.Current.Clients.Where(c => c.Id != _source.Id); }
        private bool IsStepOn(int id) { return _groups.Any(g => g.Items.Any(i => i.Id == id && i.IsOn)); }
        private bool IsActive { get { ClientProfile a = AppState.Current.ActiveClient; return !_isNew && a != null && a.Id == _source.Id; } }
        private bool IsLocked { get { return AppState.Current.IsRunning && IsActive; } }
        private bool IsConnecting { get { return AppState.Current.Connection == ConnectionState.Connecting && IsActive; } }    // the sign-in saves the client itself when it finishes

        /// The saved version. It can be newer than _source: connecting pins the tenant while this editor is open.
        private ClientProfile Live { get { return AppState.Current.Clients.FirstOrDefault(c => c.Id == _source.Id) ?? _source; } }

        // ---- building blocks

        private void BuildSwatches()
        {
            foreach (string[] s in ClientRules.Swatches)
            {
                RadioButton b = new RadioButton { GroupName = "ClientSwatch", Tag = s[1], ToolTip = s[0], Background = ThemeManager.BrushFor(s[1]), Foreground = ThemeManager.InkFor(s[1]) };
                b.SetResourceReference(StyleProperty, "Swatch");
                AutomationProperties.SetName(b, s[0]);
                b.Checked += delegate(object o, RoutedEventArgs e)
                {
                    string hex = (string)((RadioButton)o).Tag;
                    if (ClientRules.Hex(HexField.Box.Text).Value != hex) HexField.Box.Text = hex;
                };
                Swatches.Children.Add(b);
            }
        }

        private void BuildSteps()
        {
            HashSet<int> has = new HashSet<int>(Copies.Steps(_source).Select(a => a.Id));
            foreach (string name in ActionCatalog.Groups)
            {
                StepGroup g = new StepGroup { Title = name, IsFirst = _groups.Count == 0 };
                g.All = ActionCatalog.All.Where(a => a.Group == name).Select(a => new StepItem
                {
                    Id = a.Id, Title = a.Title, Description = a.Description, Destructive = a.Destructive,
                    IsOn = _source.DefaultActions.Contains(a.Id) && has.Contains(a.Id), Changed = delegate { g.Refresh(); Edited(); }
                }).ToList();
                _groups.Add(g);
            }
            Groups.ItemsSource = _groups;
        }

        /// The OneDrive copy is one of the steps only while there is a library for it.
        private void OfferSteps()
        {
            string library = CopyOn.IsChecked == true && Check(CopyField).Ok ? Value(CopyField) : null;
            HashSet<int> ids = new HashSet<int>(Copies.Steps(new ClientProfile { SharePoint = new SharePointSettings { CopyLibraryUrl = library } }).Select(a => a.Id));
            double was = Body.IsLoaded ? Top(SecCopy) : 0;
            if (_groups.Count(g => g.Offer(ids)) == 0 || !Body.IsLoaded) return;
            Scroll.UpdateLayout();                                  // the steps are above the address: it stays where it is on screen while somebody types in it
            Scroll.ScrollToVerticalOffset(Scroll.VerticalOffset + Top(SecCopy) - was);
        }

        private void BuildNav()
        {
            _nav.Add(new NavEntry { Title = "Client", Target = SecClient, IsCurrent = true });
            _nav.Add(new NavEntry { Title = "Default steps", Target = SecSteps });
            _nav.Add(new NavEntry { Title = "Email handover", Target = SecEmail });
            _nav.Add(new NavEntry { Title = "OneDrive copy", Target = SecCopy });
            _nav.Add(new NavEntry { Title = "Details", Target = SecDetails });
            _nav.Add(new NavEntry { Title = "Files", Target = SecFiles });
            _nav.Add(new NavEntry { Title = "Sign-in", Target = SecSignIn });
            Nav.ItemsSource = _nav;
        }

        // ---- everything that follows from the current values

        private void Edited()
        {
            if (_loading) return;
            foreach (FieldBox f in _fields) if (f.Error != null) f.Error = Check(f).Error;     // an error goes away as soon as it is fixed
            Refresh();
        }

        private void Refresh()
        {
            AppState s = AppState.Current;
            string name = NameField.Box.Text.Trim();
            FieldCheck domain = Check(DomainField), hex = Check(HexField), forward = Check(ForwardField);
            if (hex.Ok || _accent == null) _accent = hex.Ok ? hex.Value : ClientRules.Swatches[0][1];

            // Header and colour
            HeadTitle.Text = _isNew ? (name.Length == 0 ? "Add a client" : "Add " + name) : "Edit " + (name.Length == 0 ? _source.Name : name);
            HeadDomain.Text = domain.Ok ? domain.Value : _isNew ? "Name and domain, and you are ready to go" : (_source.TenantDomain ?? "");
            string initials = new ClientProfile { Name = name }.Initials;
            HeadAvatar.Initials = ColourAvatar.Initials = initials;
            HeadAvatar.Accent = ColourAvatar.Accent = _accent;
            ColourPill.Text = name.Length == 0 ? "Client name" : name;
            foreach (RadioButton b in Swatches.Children) b.IsChecked = (string)b.Tag == _accent;
            Tint();
            ClientProfile twin = Others().FirstOrDefault(c => ClientRules.SameText(c.Accent, _accent));
            HexField.Note = twin == null ? null : twin.Name + " uses this color too. Different colors make it easier to see which client you are in.";
            ClientText.Text = _isNew ? "Only these two are required. Everything below already has a sensible default." : "Name, tenant and color.";

            // Domain
            ClientProfile live = Live;
            bool moved = !_isNew && !string.IsNullOrEmpty(live.TenantId) && !ClientRules.SameText(domain.Value, live.TenantDomain);
            ClientProfile sameDomain = domain.Ok ? Others().FirstOrDefault(c => ClientRules.SameText(c.TenantDomain, domain.Value)) : null;
            string pinned = string.IsNullOrEmpty(live.TenantName) ? "a verified tenant" : "the tenant " + live.TenantName;
            DomainField.Note = moved ? "This client is linked to " + pinned + ". After this change, the next sign-in verifies the tenant again."
                                       + (IsActive && s.IsConnected ? " Saving signs you out." : "")
                : sameDomain != null ? sameDomain.Name + " uses this domain too, so both would work in the same tenant." : null;

            // Steps
            OfferSteps();
            int on = _groups.Sum(g => g.OnCount), all = _groups.Sum(g => g.Items.Count);
            StepsText.Text = (on == all ? "All " + all + " steps are" : on == 0 ? "No steps are" : on + " of " + all + " steps are")
                + " selected when you start an offboarding. You can still change them for each run.";

            // Email
            string to = forward.Ok ? forward.Value : "";
            bool forwards = IsStepOn(15), replies = IsStepOn(16);
            ForwardField.Note = to.Length == 0
                ? (forwards ? "\"" + ActionCatalog.Get(15).Title + "\" is a default step, so you will be asked for an address on each run." : null)
                : domain.Ok && !to.EndsWith("@" + domain.Value, StringComparison.OrdinalIgnoreCase)
                    ? "This address is outside " + domain.Value + ". That can be right, but Microsoft 365 blocks forwarding to other organizations unless the tenant allows it." : null;
            string message = _replies.AutoReplyMessage;
            List<string> unknown = ReplyText.Unknown(message);
            MessageField.Note = string.IsNullOrWhiteSpace(message) ? (replies ? "\"" + ActionCatalog.Get(16).Title + "\" is a default step, but this template has no text. Write one under Edit templates, or on each run." : null)
                : unknown.Count > 0 ? "Senders will see " + string.Join(" and ", unknown) + " exactly as typed. Only {Name}, {Company} and {ForwardTo} are filled in."
                : !replies ? "\"" + ActionCatalog.Get(16).Title + "\" isn't a default step, so this is only sent when you turn it on for a run." : null;
            RenderPreview(message, name, to);

            // Switches
            WipeCallout.Show(WipeFull.IsChecked == true);
            PasswordCallout.Show(PasswordFile.IsChecked == true);
            SharePointFields.Visibility = SharePointOn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            CopyFields.Visibility = CopyOn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            FieldCheck copy = Check(CopyField);
            bool chosen = CopyOn.IsChecked == true && copy.Ok;
            CopyPlace.Text = Uri.UnescapeDataString((chosen ? copy.Value : "https://contoso.sharepoint.com/sites/UserArchive/Shared%20Documents").Substring(8));
            CopyDefault.Text = !chosen ? "" : IsStepOn(Copies.Step) ? "Every new offboarding starts with this step ticked." : "You choose this step for each offboarding. To have it ticked from the start, tick it under Default steps.";
            CopyDefault.Visibility = chosen ? Visibility.Visible : Visibility.Collapsed;
            if (copy.Note != null || CopyField.Box.Text != copy.Value) _shortened = copy.Note != null ? copy : null;      // the tidied address doesn't say any more what it was made from
            CopyField.Note = _shortened != null && _shortened.Value == copy.Value ? _shortened.Note : null;
            bool cert = AuthCertificate.IsChecked == true;
            CertificateFields.Visibility = cert ? Visibility.Visible : Visibility.Collapsed;
            SignInText.Text = cert ? "The app signs in with a certificate." : "You sign in with your admin account for this tenant. Most clients need nothing else.";
            Chevron.Text = AdvancedBody.Visibility == Visibility.Visible ? "\uE70E" : "\uE70D";
            FieldCheck thumb = Check(ThumbField);
            ThumbField.Note = cert && thumb.Ok && !CertificateInstalled(thumb.Value) ? "This certificate isn't installed on this computer yet. Install it before you connect." : null;
            bool authMoved = !_isNew && !string.IsNullOrEmpty(live.TenantId) && ((live.AuthMode == "certificate") != cert
                || !ClientRules.SameText(live.AppClientId, Value(AppIdField)) || !ClientRules.SameText(live.CertificateThumbprint, thumb.Value));
            AuthCallout.Text = authMoved ? "The next sign-in verifies the tenant again, because you changed how the app signs in." : null;

            foreach (NavEntry n in _nav) n.HasError = _fields.Any(f => f.Error != null && n.Target.IsAncestorOf(f));
            RefreshFooter();
        }

        private void RefreshFooter()
        {
            bool locked = IsLocked;
            string who = AppState.Current.ActiveClient == null ? "" : AppState.Current.ActiveClient.Name;
            LockedCallout.Text = locked ? "An offboarding is running for " + who + ". Its settings can't change until that finishes. What you have typed here is kept." : null;
            Form.IsEnabled = !locked;
            SaveButton.IsEnabled = !locked && !IsConnecting;
            SaveButton.Content = _isNew ? "Add client" : "Save changes";
            int errors = _fields.Count(f => f.Error != null);
            bool dirty = IsDirty;
            FootText.Text = locked ? "Waiting for the run to finish" : IsConnecting ? "Signing in to " + who + ". You can save when that is done." : errors > 0 ? (errors == 1 ? "1 field needs attention" : errors + " fields need attention") : dirty ? "Unsaved changes" : _isNew ? "" : "No changes yet";
            FootIcon.Text = locked || IsConnecting ? "\uE823" : errors > 0 ? "\uE783" : dirty ? "\uE70F" : "";
            FootIcon.Visibility = FootIcon.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            FootText.SetResourceReference(TextBlock.ForegroundProperty, errors > 0 && !locked && !IsConnecting ? "Danger" : "Ink2");
            FootIcon.SetResourceReference(TextBlock.ForegroundProperty, errors > 0 && !locked && !IsConnecting ? "Danger" : "Ink2");
        }

        private void RenderPreview(string message, string name, string forwardTo)
        {
            Preview.Inlines.Clear();
            List<string> parts = ReplyText.Pieces(message);
            if (parts.Count == 0) Preview.Inlines.Add(Soft("No message yet"));
            foreach (string part in parts)
            {
                if (part == ReplyText.Name) Preview.Inlines.Add(new Run("Alex Morgan"));
                else if (part == ReplyText.Company) Preview.Inlines.Add(name.Length > 0 ? new Run(name) : Soft("client name"));
                else if (part == ReplyText.ForwardTo)
                {
                    if (forwardTo.Length == 0) { Preview.Inlines.Add(Soft("forward address")); continue; }
                    Run link = new Run(forwardTo) { TextDecorations = TextDecorations.Underline };
                    link.SetResourceReference(TextElement.ForegroundProperty, "AccentText");
                    Preview.Inlines.Add(link);
                }
                else Preview.Inlines.Add(new Run(part));
            }
        }

        private static Run Soft(string text)
        {
            Run r = new Run(text) { FontStyle = FontStyles.Italic };
            r.SetResourceReference(TextElement.ForegroundProperty, "Ink3");
            return r;
        }

        private static string _lastThumb;
        private static bool _lastInstalled;
        private static bool CertificateInstalled(string thumbprint)
        {
            if (thumbprint == _lastThumb) return _lastInstalled;
            bool found = false;
            foreach (StoreLocation where in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            {
                X509Store store = new X509Store(StoreName.My, where);
                try { store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly); found |= store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false).Count > 0; }
                catch (Exception) { }
                finally { store.Close(); }
            }
            _lastThumb = thumbprint; _lastInstalled = found;
            return found;
        }

        // ---- colour: the editor wears the edited client's colour, which can differ from the active client's

        private void Tint()
        {
            string key = _accent + ThemeManager.IsDark;
            if (key == _tinted) return;
            _tinted = key;
            ThemeManager.SetAccent(Resources, ThemeManager.Parse(_accent));
        }

        // ---- events

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AppState.Current.PropertyChanged -= OnAppState; AppState.Current.PropertyChanged += OnAppState;
            ThemeManager.Changed -= OnTheme; ThemeManager.Changed += OnTheme;
            Refresh();
            NameField.Box.Focus();
            NameField.Box.CaretIndex = NameField.Box.Text.Length;
            if (_isNew && !NameField.Touched) NameField.Box.SelectAll();       // a duplicate starts as "... copy": typing replaces it
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            AppState.Current.PropertyChanged -= OnAppState;
            ThemeManager.Changed -= OnTheme;
        }

        private void OnAppState(object sender, PropertyChangedEventArgs e)
        {
            if (!_busy && (e.PropertyName == "IsRunning" || e.PropertyName == "ActiveClient" || e.PropertyName == "Connection")) Refresh();
        }

        private void OnTheme() { Tint(); }
        private void OnToggle(object sender, RoutedEventArgs e) { Edited(); }

        private void OnText(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            FieldBox f = _fields.FirstOrDefault(x => x.Box == sender);
            if (f != null) f.Touched = true;
            Edited();
        }

        private void OnBlur(object sender, RoutedEventArgs e)
        {
            FieldBox f = _fields == null ? null : _fields.FirstOrDefault(x => x.Box == sender);
            if (f == null || _loading || (!f.Touched && !_saveTried)) return;                 // walking through empty fields is not a mistake
            string had = f.Error;
            Settle(f);
            Refresh();
            if (f.Error != null && f.Error != had) Steps.ReviewText.Announce(Announcer, f.Label + ": " + f.Error);
        }

        /// Shows the error, or the tidied value.
        private bool Settle(FieldBox f)
        {
            FieldCheck c = Check(f);
            f.Error = c.Error;
            if (c.Ok && f.Box.Text != c.Value) f.Box.Text = c.Value;
            return c.Ok;
        }

        private void OnGroupClick(object sender, RoutedEventArgs e)
        {
            StepGroup g = (StepGroup)((FrameworkElement)sender).DataContext;
            bool on = g.OnCount < g.Items.Count;
            _loading = true;                                        // one refresh for the whole group
            foreach (StepItem i in g.Items) i.IsOn = on;
            _loading = false;
            g.Refresh();
            Edited();
        }

        // ---- the automatic replies: the choice here is the client's default, and the window edits _replies, so Cancel drops all of it

        private void OnReplyChosen(object sender, EventArgs e)
        {
            ReplyTemplates.SetDefault(_replies, Replies.ChosenId);
            Edited();
            Dispatcher.BeginInvoke(new Action(Replies.Refresh));    // moves the word Default, once the drop-down is done with this choice
        }

        private void OnEditReplies(object sender, EventArgs e) { ReplyWindow.Open(new EditorReplies(this), this, _replies.DefaultReplyId, null); }

        private void RepliesChanged()
        {
            Replies.ChosenId = _replies.DefaultReplyId;
            Replies.Refresh();
            Edited();
        }

        private class EditorReplies : IReplySource
        {
            private readonly ClientEditor _e;
            public EditorReplies(ClientEditor e) { _e = e; }
            public ClientProfile Client { get { return _e._replies; } }
            public string ClientName { get { return _e.DisplayName; } }
            public string Accent { get { return _e._accent; } }
            public string About { get { return "Only this client uses them. They are saved together with the client."; } }
            public string SavedText { get { return _e._isNew ? "Saved when you add the client" : "Added to your changes"; } }
            public string Locked { get { return _e.IsLocked ? "An offboarding is running for " + _e._source.Name + ". You can save again when it has finished. What you typed here stays." : null; } }

            public ReplyTemplate Save(string id, string name, string text) { ReplyTemplate t = ReplyTemplates.Save(_e._replies, id, name, text); _e.RepliesChanged(); return t; }
            public void Delete(string id) { ReplyTemplates.Delete(_e._replies, id); _e.RepliesChanged(); }
            public void SetDefault(string id) { ReplyTemplates.SetDefault(_e._replies, id); _e.RepliesChanged(); }
        }

        private void OnAdvanced(object sender, RoutedEventArgs e) { ShowAdvanced(AdvancedBody.Visibility != Visibility.Visible); }

        public void ShowAdvanced(bool open)
        {
            AdvancedBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Chevron.Text = open ? "\uE70E" : "\uE70D";
            if (open) Motion.Enter(AdvancedBody, 0, -6, 180);
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            TextBox box = e.OriginalSource as TextBox;
            if ((e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) || (e.Key == Key.Enter && box != null && !box.AcceptsReturn)) { e.Handled = true; SaveAsync(); }
            else if (e.Key == Key.Escape) { e.Handled = true; CancelAsync(); }
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e) { Nav.Visibility = ActualWidth >= 880 ? Visibility.Visible : Visibility.Collapsed; }

        // ---- scrolling

        private double Top(FrameworkElement el) { return el.TransformToAncestor(Body).Transform(new Point()).Y; }

        private void OnScroll(object sender, ScrollChangedEventArgs e)
        {
            if (_nav.Count == 0 || !Body.IsLoaded) return;
            if (_pinned != null && !_gliding && Math.Abs(Scroll.VerticalOffset - _pinnedAt) > 2) _pinned = null;
            NavEntry current = _pinned != null ? _pinned : Scroll.ScrollableHeight > 0 && Scroll.VerticalOffset >= Scroll.ScrollableHeight - 2 ? _nav.Last()
                : _nav.LastOrDefault(n => Top(n.Target) <= Scroll.VerticalOffset + 90) ?? _nav[0];
            foreach (NavEntry n in _nav) n.IsCurrent = n == current;
        }

        private void OnNav(object sender, RoutedEventArgs e) { ScrollTo(((NavEntry)((FrameworkElement)sender).DataContext).Target); }

        public void ScrollTo(FrameworkElement el) { ScrollTo(el, null); }

        /// To the top of a section, or further down when this field in it would be below the window.
        private void ScrollTo(FrameworkElement el, FrameworkElement field)
        {
            Scroll.UpdateLayout();
            double top = field == null ? Top(el) : Math.Max(Top(el), Top(field) + field.ActualHeight + 48 - Scroll.ViewportHeight), to = Math.Max(0, Math.Min(Scroll.ScrollableHeight, top));
            _pinned = _nav.FirstOrDefault(n => n.Target == el);
            _pinnedAt = to;
            foreach (NavEntry n in _nav) n.IsCurrent = n == _pinned;
            BeginAnimation(ScrollPosProperty, null);
            SetValue(ScrollPosProperty, Scroll.VerticalOffset);
            if (!Motion.Enabled) { SetValue(ScrollPosProperty, to); return; }
            DoubleAnimation a = new DoubleAnimation(Scroll.VerticalOffset, to, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
            _gliding = true;
            a.Completed += delegate { _gliding = false; SetValue(ScrollPosProperty, to); };
            BeginAnimation(ScrollPosProperty, a);
        }

        // ---- save and leave

        private void OnSave(object sender, RoutedEventArgs e) { SaveAsync(); }
        private void OnCancel(object sender, RoutedEventArgs e) { CancelAsync(); }

        /// Marks every problem. Returns the first field that has one, or null.
        public FieldBox ValidateAll()
        {
            _saveTried = true;
            FieldBox first = null;
            foreach (FieldBox f in _fields) if (!Settle(f) && first == null) first = f;
            Refresh();
            return first;
        }

        private async void SaveAsync()
        {
            if (_busy || IsLocked || IsConnecting) return;
            FieldBox bad = ValidateAll();
            if (bad != null)
            {
                if (_nav.Last().HasError && AdvancedBody.Visibility != Visibility.Visible) ShowAdvanced(true);
                ScrollTo(_nav.First(n => n.Target.IsAncestorOf(bad)).Target, bad);
                bad.Box.Focus();
                Steps.ReviewText.Announce(Announcer, "Not saved. " + bad.Label + ": " + bad.Error);     // the focus can have been there already
                return;
            }
            _busy = true;
            string problem = null;
            ClientProfile p = null;
            try
            {
                AppState s = AppState.Current;
                List<RunPerson> known;
                do                                                  // a run can have started, or even finished, while the question was open
                {
                    known = Uncopied();
                    if (IsActive && !await AskToStartOverAsync()) return;
                    if (IsLocked || IsConnecting) return;
                }
                while (IsActive && Uncopied().Except(known).Any());

                p = Collect();
                ClientProfile live = Live;
                bool sameTenant = ClientRules.SameText(live.TenantDomain, p.TenantDomain);
                p.TenantId = sameTenant ? live.TenantId : null;     // never carry a pin over to another domain
                p.TenantName = sameTenant ? live.TenantName : null;
                if (!_isNew) ReplyTemplates.Merge(p, JsonUtil.Deserialize<ClientProfile>(_baseline), live);     // the steps screen can have saved templates while this was open
                bool askAgain = IsActive && s.IsConnected && ClientRules.WritesToSharePoint(p) && !ClientRules.WritesToSharePoint(live);
                s.SaveClient(p);
                if (askAgain && s.IsConnected)                      // the open session was signed in without permission to write to SharePoint
                {
                    s.Disconnect();
                    s.Toast(ToastKind.Info, "You are signed out of " + p.Name + ". Connecting again also asks for permission to " + (p.SharePoint.Enabled ? "upload" : "copy files") + " to SharePoint.");
                }
                _saved = true;
            }
            catch (Exception ex) { problem = ex.Message; }
            finally { Idle(false); }

            if (problem != null)
            {
                if (AppState.Current.Dialogs != null) await AppState.Current.Dialogs.AlertAsync("Couldn't save " + DisplayName, problem + "\n\nWhat you entered is still here, so you can try again.");
                return;
            }
            Action<ClientProfile> h = Saved; if (h != null) h(p);
        }

        /// Saving the active client starts its offboarding over. True when nothing is lost by that or the technician agreed.
        private async Task<bool> AskToStartOverAsync()
        {
            AppState s = AppState.Current;
            if (RunStep.UncopiedPasswords > 0) return await AskAboutPasswordsAsync("Save changes to " + _source.Name + "?", "Saving", "The run stays in History, without passwords.", "Save anyway");
            string loss = ClientRules.DraftLoss(s, ClientRules.SameSignIn(Collect(), Live));
            if (loss == null) return true;
            return ClientRules.ShowsResults(s)
                ? await Ask("Save and clear the results?", "The Offboard page starts over with the new settings. " + loss + " The run stays in History.", "Save changes", false)
                : ClientRules.ChecksCopy(s) ? await Ask("Save and close the check of the copy?", "The Offboard page starts over with the new settings. " + loss + " The copy isn't finished, and you find it in History.", "Save changes", false)
                : await Ask("Save and start this offboarding over?", "The offboarding you are preparing starts over with the new settings. " + loss, "Save changes", false);
        }

        private async void CancelAsync()
        {
            if (_busy) return;
            _busy = true;
            bool leave;
            try { leave = await ConfirmDiscardAsync(); }
            finally { Idle(false); }
            Action h = Closed; if (leave && h != null) h();
        }

        /// True when there is nothing to lose or the technician agreed to lose it.
        public async Task<bool> ConfirmDiscardAsync()
        {
            if (!IsDirty) return true;
            bool was = _busy;
            _busy = true;
            try { return await AskDiscard(); }
            finally { Idle(was); }
        }

        /// After a question. A run or a sign-in that started or ended while it was open hasn't been shown yet.
        private void Idle(bool busy)
        {
            _busy = busy;
            if (!busy && !_saved) Refresh();
        }

        private Task<bool> AskDiscard()
        {
            return Ask(_isNew ? "Discard this new client?" : "Discard your changes?", _isNew ? DisplayName + " hasn't been added yet. What you entered is lost." : "Your changes to " + _source.Name + " haven't been saved.", "Discard", true);
        }

        /// Without a dialog service the answer is no, so nothing is ever lost or changed by default.
        internal static async Task<bool> Ask(string title, string body, string confirm, bool danger)
        {
            return AppState.Current.Dialogs != null && await AppState.Current.Dialogs.ConfirmAsync(title, body, confirm, danger);
        }

        private static List<RunPerson> Uncopied() { return RunSession.Current == null ? new List<RunPerson>() : RunSession.Current.Uncopied; }

        /// For whatever clears the results while RunStep.UncopiedPasswords > 0; doing is "Saving" or "Deleting this client". The same question
        /// as MainWindow.LeavePasswordsAsync: going back is the default and opens the results. Returns true to go on without the passwords.
        internal static async Task<bool> AskAboutPasswordsAsync(string title, string doing, string more, string leaveText)
        {
            List<string> who = Uncopied().Select(p => p.Name).ToList();
            bool one = who.Count == 1;
            string body = "You haven't copied the new " + (one ? "password for " : "passwords for ") + ReviewText.Join(who) + " yet. " + doing + " clears the results. After that the app can't show "
                + (one ? "it" : "them") + " again and you would have to reset " + (one ? "it" : "them") + " once more.\n\n" + more;
            M365Offboarder.Controls.Dialogs layer = AppState.Current.Dialogs as M365Offboarder.Controls.Dialogs;
            bool leave = layer == null ? await Ask(title, body, leaveText, true)
                : await layer.ShowAsync(new DialogSpec { Title = title, Body = body, ConfirmText = leaveText, CancelText = "Go back and copy", Danger = true });
            if (!leave) AppState.Current.Navigate("offboard");
            return leave;
        }
    }
}
