using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace M365Offboarder.Core
{
    /// What the text of an automatic reply turns into. Every screen uses this, and it follows the engine (ConvertTo-OffAutoReplyHtml),
    /// so that the technician reads what the senders will read.
    public static class ReplyText
    {
        public const string Name = "{Name}", Company = "{Company}", ForwardTo = "{ForwardTo}";
        private static readonly string[] All = { Name, Company, ForwardTo };
        private static readonly char[] LineEnds = { '\n', '\v', '\f', '\r', '\u0085', '\u2028', '\u2029' };
        private static readonly Regex Known = new Regex("(" + string.Join("|", All.Select(Regex.Escape)) + ")", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Braces = new Regex(@"\{[^{}\r\n]{1,30}\}", RegexOptions.CultureInvariant);

        /// The text cut at its placeholders, in any case of letters. They come out as the constants above. Line ends at the end are not sent.
        public static List<string> Pieces(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new List<string>();
            return Known.Split(text.TrimEnd(LineEnds)).Where(p => p.Length > 0).Select(p => Placeholder(p) ?? p).ToList();
        }

        /// One pass: a name or a company that contains a placeholder is not filled in again.
        public static string Fill(string text, string name, string company, string forwardTo)
        {
            return string.Concat(Pieces(text).Select(p => p == Name ? name : p == Company ? company : p == ForwardTo ? forwardTo : p));
        }

        /// Looks like a placeholder, but nothing is filled in there.
        public static List<string> Unknown(string text)
        {
            return Braces.Matches(text ?? "").Cast<Match>().Select(m => m.Value).Where(p => Placeholder(p) == null).Distinct().ToList();
        }

        /// The line under a box for the text.
        public static string Hint(string text)
        {
            List<string> odd = Unknown(text);
            return odd.Count == 0 ? "{Name}, {Company} and {ForwardTo} are filled in for each person."
                : string.Join(", ", odd) + (odd.Count == 1 ? " isn't" : " aren't") + " filled in and would be sent as written. Use {Name}, {Company} or {ForwardTo}.";
        }

        private static string Placeholder(string s) { return All.FirstOrDefault(p => string.Equals(p, s, StringComparison.OrdinalIgnoreCase)); }
    }
}
