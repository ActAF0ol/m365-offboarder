using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace M365Offboarder.Core
{
    /// Finds sign-in addresses in pasted text and files. The result decides who gets offboarded, so two rules apply:
    /// an odd address is kept whole (it is then reported as not found) and never shortened into somebody else's address,
    /// and in a table only the column with the people is used, not their managers. If two columns could be the right one, it asks instead of guessing.
    /// In a pasted email the sender and the receivers are left out, and the caller gets their addresses to show them.
    /// Somebody who is only mentioned in a sentence ("send her mail to Helen") is a question too, see Mentions.
    public static class UpnList
    {
        // Everything that isn't a separator counts as part of the address.
        private const string Sep = @"\s,;:<>()\[\]|""\u201C\u201D\u201E\u00AB\u00BB";
        private static readonly Regex Address = new Regex(
            @"(?:\G|(?<![^" + Sep + @"]))(?<local>[^@" + Sep + @"]+)@(?<domain>[\p{L}\p{N}-]+(?:\.[\p{L}\p{N}-]+)+)", RegexOptions.CultureInvariant);
        private static readonly char[] LeadingMarks = "'./\\=&*-+?`~\u2022\u00B7\u25AA\u25CF\u25E6\u2013\u2014".ToCharArray();

        // Column titles that hold the sign-in address, best first (compared without spaces and punctuation).
        private static readonly string[] Titles =
        {
            "userprincipalname", "upn", "signinname", "usersigninname", "signin", "loginname", "login", "username",
            "primarysmtpaddress", "primaryemail", "primaryemailaddress", "emailaddress", "email", "useremail", "useremailaddress", "workemail", "mail", "user", "users"
        };
        // The first ones say it is the sign-in address. The others can also be the address of whoever filled in a form.
        private const int SureTitles = 4;
        // Column titles that hold somebody else's address, or another address of the same person.
        private static readonly string[] OtherPeople =
        {
            "manager", "supervisor", "reportsto", "reportedby", "submitted", "submitter", "requestor", "backup", "replacement", "handover", "coverage", "forward", "delegate", "approver", "requester", "requestedby", "createdby", "owner", "admin",
            "alternate", "alias", "proxy", "recovery", "secondary", "personal", "private", "external"
        };

        // The lines above an email, also quoted ("> From:") or bold ("*Cc:*"), and the line above a quoted reply ("Dana <d@x.com> wrote:").
        private static readonly Regex MailHead = new Regex(@"^[\s>*|_]*(?:from|sender|sent by|reply-to|to|cc|bcc)[ \t*_]*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MailQuote = new Regex(@"\bwrote[ \t]*:[\s*_]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// The text without the lines that say who sent an email and who got it. The addresses in those lines go to people.
        private static string WithoutMailHead(string text, List<string> people)
        {
            List<string> rest = new List<string>();
            string head = null;                                                              // the line before, when it was such a line
            foreach (string raw in text.Split('\n'))
            {
                string line = Regex.Replace(raw, @"\p{Cf}", "").TrimEnd();
                // A long list of receivers goes on in the next line, and some programs put the names below the word.
                bool more = head != null && line.Length > 0 && (char.IsWhiteSpace(line[0]) || head.EndsWith(";", StringComparison.Ordinal) || head.EndsWith(",", StringComparison.Ordinal) || head.EndsWith(":", StringComparison.Ordinal));
                bool isHead = more || MailHead.IsMatch(line);
                head = isHead ? line : null;
                if (isHead || MailQuote.IsMatch(line)) people.AddRange(Parse(line)); else rest.Add(raw);
            }
            return string.Join("\n", rest);
        }

        /// Distinct sign-in addresses found in pasted text (commas, semicolons, spaces, new lines, "Name <a@b.c>").
        public static List<string> Parse(string text) { return Distinct(Find(Normal(text)).Select(h => h.Address)); }

        internal static string Normal(string text)
        {
            text = Regex.Replace(text ?? "", @"\p{Cf}", "");                                 // invisible characters that come along with copied text
            return Regex.Replace(text, @"[\u2018\u2019\u00B4\u2032\u02BC\uFF07]", "'");      // typographic apostrophes
        }

        /// One address and where it is in the text.
        internal struct Hit { public int Start, End; public string Local, Address; }

        internal static List<Hit> Find(string text)
        {
            List<Hit> found = new List<Hit>();
            foreach (Match m in Address.Matches(text))
            {
                string local = m.Groups["local"].Value.TrimStart(LeadingMarks);
                if (local.Length > 0) found.Add(new Hit { Start = m.Groups["domain"].Index - 1 - local.Length, End = m.Index + m.Length, Local = local, Address = local + "@" + m.Groups["domain"].Value.TrimEnd('-') });
            }
            return found;
        }

        /// Pasted text: a plain list, or cells copied from a spreadsheet. In a table only the column with the people counts, not their managers.
        /// Throws InvalidDataException if more than one column could hold the people who are leaving.
        public static List<string> FromText(string text) { return FromText(text, null); }

        /// The same. leftOut gets the addresses from the From, To and Cc lines of a pasted email. They don't count anywhere else in the text either:
        /// the sender's address is often in the signature too. unsure gets the ones that are only mentioned in a sentence. They are never in the result.
        public static List<string> FromText(string text, List<string> leftOut, List<Mention> unsure = null)
        {
            List<string> people = new List<string>();
            List<Mention> asks = new List<Mention>();
            text = WithoutMailHead(text ?? "", people);
            if (leftOut != null) leftOut.AddRange(Distinct(people));
            List<string> sure = Distinct(FromTable(text, false, asks) ?? Mentions.Sort(text, asks)).Where(a => !people.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
            HashSet<string> known = new HashSet<string>(sure.Concat(people), StringComparer.OrdinalIgnoreCase);
            if (unsure != null) unsure.AddRange(asks.Where(m => !known.Contains(m.Address)).GroupBy(m => m.Address, StringComparer.OrdinalIgnoreCase).Select(g => g.First()));
            return sure;
        }

        /// Reads a .csv or .txt file: a plain list, or a table with or without a header row. Throws like FromText.
        public static List<string> FromFile(string path) { return FromFile(path, null); }

        /// leftOut and unsure: see FromText. Only a .txt file can be an email.
        public static List<string> FromFile(string path, List<string> leftOut, List<Mention> unsure = null)
        {
            string text = TextFile.Read(path);
            if (text.StartsWith("PK\u0003\u0004", StringComparison.Ordinal))
                throw new InvalidDataException("This is an Excel workbook. Save it as CSV in Excel, then choose the CSV file.");
            bool isCsv = !string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase);
            return isCsv ? FromTable(text, true, null) ?? Parse(text) : FromText(text, leftOut, unsure);
        }

        private static List<string> Distinct(IEnumerable<string> items) { return items.Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }

        /// The addresses in the column that holds the people, or null if the text is a plain list.
        /// In pasted text a "cell" can also be a sentence above or below the table. unsure gets the addresses in those.
        private static List<string> FromTable(string text, bool isCsv, List<Mention> unsure)
        {
            Func<string, List<string>> read = cell => isCsv ? Parse(cell) : Mentions.Sort(cell, unsure);
            char delimiter;
            List<List<string>> rows = Rows(text, out delimiter);
            int first = rows.FindIndex(r => r.Any(HasAddress));
            if (first < 0) return null;

            // The header is the last row above the data with a known title, or else the last one with several cells.
            int header = rows.FindLastIndex(first, first + 1, r => r != rows[first] && r.Count > 1 && r.Any(c => Titles.Contains(Key(c))));
            bool known = header >= 0;
            if (!known) header = rows.FindLastIndex(first, first + 1, r => r != rows[first] && r.Count(c => c.Length > 0) > 1);
            if (!isCsv && !known && delimiter != '\t') return null;                          // ordinary text that happens to contain commas

            List<List<string>> data = rows.Skip(first).ToList();
            int width = data.Max(r => r.Count);
            if (header < 0)
            {
                bool sameWidth = data.All(r => r.Count == width);
                if (width == 1) return null;
                if (data.Any(r => r.Count(HasAddress) > 1)) throw Unclear(new List<string>());        // also a single row, or a row where the manager is missing
                if (!sameWidth) return Distinct(data.SelectMany(r => read(r.FirstOrDefault(HasAddress))));
            }

            List<string> titles = header < 0 ? new List<string>() : rows[header].Select(Key).ToList();
            Func<int, int> count = delegate(int c) { return data.Count(r => c < r.Count && HasAddress(r[c])); };
            List<int> possible = Enumerable.Range(0, width).Where(c => count(c) > 0 && !(c < titles.Count && OtherPeople.Any(o => titles[c].Contains(o)))).ToList();
            int column = Titles.Select(t => titles.IndexOf(t)).Where(c => c >= 0 && count(c) > 0).DefaultIfEmpty(-1).First();
            bool plain = !isCsv && delimiter != '\t';                                        // typed text: a title there may just be the start of a sentence
            // A form's "Email" can be whoever filled it in, so another column with other addresses is a question, unless the title says it is the sign-in address.
            bool sure = column >= 0 && Array.IndexOf(Titles, titles[column]) < SureTitles;
            if (column >= 0 && !sure) possible = possible.Where(c => c == column || data.Any(r => !SameAddress(r, c, column))).ToList();
            if (possible.Count > 1 && (!sure || plain))
            {
                List<string> names = header < 0 ? new List<string>() : possible.Where(c => c < rows[header].Count && rows[header][c].Length > 0).Select(c => "\u201C" + rows[header][c] + "\u201D").ToList();
                throw Unclear(names);
            }
            if (column < 0) column = possible.DefaultIfEmpty(-1).First();
            if (column < 0) return new List<string>();
            return Distinct(data.Where(r => column < r.Count).SelectMany(r => read(r[column])));
        }

        private static InvalidDataException Unclear(List<string> names)
        {
            return new InvalidDataException("There are addresses in more than one column" + (names.Count > 1 ? " (" + string.Join(", ", names) + ")" : "") + ". Keep only the people who are leaving, one per line.");
        }

        /// Does column c of this row hold nothing that isn't also in the other column?
        private static bool SameAddress(List<string> row, int c, int other)
        {
            List<string> there = other < row.Count ? Parse(row[other]) : new List<string>();
            return c >= row.Count || Parse(row[c]).All(a => there.Contains(a, StringComparer.OrdinalIgnoreCase));
        }

        private static bool HasAddress(string cell) { return cell.IndexOf('@') >= 0 && Parse(cell).Count > 0; }
        private static string Key(string title) { return Regex.Replace(title, @"[^\p{L}\p{N}]", "").ToLowerInvariant(); }

        /// Rows that have content, cells trimmed, empty cells at the end removed.
        private static List<List<string>> Rows(string text, out char delimiter)
        {
            Match sep = Regex.Match(text, @"\A\s*sep=(.)[ \t]*\r?\n", RegexOptions.IgnoreCase);     // Excel's own hint line
            if (sep.Success) { delimiter = sep.Groups[1].Value[0]; text = text.Substring(sep.Length); }
            else
            {
                string outside = Regex.Replace(text, "\"[^\"]*\"", "");
                delimiter = new[] { '\t', ';', ',' }.OrderByDescending(d => outside.Split('\n').Count(l => l.IndexOf(d) >= 0)).First();
            }
            List<List<string>> rows = Split(text, delimiter, true) ?? Split(text, delimiter, false);
            foreach (List<string> r in rows)
            {
                for (int i = 0; i < r.Count; i++) r[i] = r[i].Trim();
                while (r.Count > 0 && r[r.Count - 1].Length == 0) r.RemoveAt(r.Count - 1);
            }
            rows.RemoveAll(r => r.Count == 0);
            return rows;
        }

        /// CSV rules: a cell that starts with a quote may contain the delimiter, line breaks and doubled quotes. Null if a quote is never closed.
        private static List<List<string>> Split(string text, char delimiter, bool quotes)
        {
            List<List<string>> rows = new List<List<string>>();
            List<string> row = new List<string>();
            StringBuilder cell = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c != '"') cell.Append(c);
                    else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else inQuotes = false;
                }
                else if (c == '"' && quotes && string.IsNullOrWhiteSpace(cell.ToString())) { inQuotes = true; cell.Clear(); }
                else if (c == delimiter) { row.Add(cell.ToString()); cell.Clear(); }
                else if (c == '\r' || c == '\n') { row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = new List<string>(); }
                else cell.Append(c);
            }
            if (inQuotes) return null;
            row.Add(cell.ToString());
            rows.Add(row);
            return rows;
        }
    }

    /// An address the app can't place, and the sentence it is in.
    public sealed class Mention
    {
        public string Address { get; private set; }
        public string Text { get; private set; }
        public Mention(string address, string text) { Address = address; Text = text; }
    }

    /// Tells a list of people from sentences that mention somebody: "Please send her mail to Helen (helen@x.com)."
    /// An address counts as somebody who leaves if it stands alone or with a name, or right behind a word like "offboard". Everything else is a question.
    /// The words below only help to ask less. A lower-case word that isn't here leads to a question, never to a selected person.
    internal static class Mentions
    {
        private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex Leave = new Regex(@"\b(?:off-?board\w*|terminat(?:e|ing|ions?)|deactivate|disable|decommission|leavers?)\b", Opt);
        // Right after the address: "(a@x.com) is leaving on Friday", "a@x.com should be offboarded"
        private static readonly Regex Leaves = new Regex(@"^\W*(?:who\s+)?(?:(?:(?:is|are|will be)\s+)?(?:leaving|leaves|resigned)|(?:will|should|must|needs? to|has to|have to|is to|are to)\s+(?:be\s+)?(?:leave|off-?boarded|disabled|terminated|deactivated))\b", Opt);
        // Right after the address: the next thing to do, "and forward her mail to ..."
        private static readonly Regex NextTask = new Regex(@"^\W*(?:(?:and|then|please)\s+)*(?:forward|redirect|send|convert|remove|block|set|give|wipe|keep|disable|delete|transfer|reset)\b", Opt);
        private static readonly Regex Not = new Regex(@"\b(?:not|never|without|before|after|until|unless|except|cannot|instead|\w+n't)\b", Opt);
        // Words that can start with a capital and say that this is somebody else, or another address of the same person.
        private static readonly Regex Other = new Regex(@"\b(?:manag|supervis|boss\b|lead\b|forward|redirect|send|sent\b|give|cc\b|bcc\b|copy|contact|ask\b|call\b|question|access|deleg|backup|cover|replac|hand ?over|successor|owner|approv|request|submit|report|instead|except|exclud|not\b|never\b|\w+n't\b|keep|stay|remain|new\b|hire|onboard|notify|inform|tell|personal|private|alternate|alias|external|help ?desk|support)|[-=]>|[\u2192\u21D2\u27A1\uF0E0]", Opt);
        // The word right before an address in a form or a signature
        private static readonly Regex Label = new Regex(@"(?:^|[\s,;|(<])(?:work )?(?:e-?mails?(?: address(?:es)?)?|address(?:es)?|upns?|users?(?: ?names?| principal names?)?|sign-?in(?: names?| address(?:es)?)?|log-?in(?: names?)?|accounts?|employees?|people|names?|mailto)\s*[:=]\s*$", Opt);
        private static readonly Regex Greeting = new Regex(@"^\W*(?:hi|hello|hey|dear|good (?:morning|afternoon|evening))\b[^.:]{0,30}$", Opt);
        private static readonly Regex SignOff = new Regex(@"^\W*(?:(?:many|kind|best|warm|warmest|with) )*(?:thanks|thank you|thx|regards|best|cheers|sincerely|br|rgds)\b[^:@]{0,30}$", Opt);
        // Lines of an email that say nothing about the people: "On Mon, Dec 21, 2026 at 9:12 AM Dana Smith", "Sent: ..."
        private static readonly Regex Skip = new Regex(@"^\W*(?:on\b.*\b20\d\d\b.*\d:\d\d|(?:sent|date|importance|attachments?)\s*:)", Opt);
        private static readonly Regex Date = new Regex(@"\b\d{1,4}[./-]\d{1,2}[./-]\d{1,4}\b", Opt);
        private static readonly Regex Word = new Regex(@"[\p{L}\p{N}][\p{L}\p{M}\p{N}'.\-]*", RegexOptions.CultureInvariant);
        private static readonly Regex SentenceEnd = new Regex(@"(?<!\b(?:\p{L}|dr|mr|mrs|ms|st|jr|sr|prof))[.!?](?=\s|$)", Opt);

        // Between "offboard" and the address, or behind the address
        private static readonly HashSet<string> Small = Set("and also plus the following this these those user users account accounts employee employees colleague colleagues people person persons member members staff "
            + "all our below listed list one two three four five six seven eight nine ten their her his last day days is are today tonight tomorrow now immediately effective asap please as soon possible of on by at end eod close business "
            + "week month next start starting noon midnight morning afternoon evening am pm st nd rd th thanks thank you");
        // In lower case inside a name, or between two names
        private static readonly HashSet<string> InNames = Set("and und et y also plus van von vom de der den del della di da do dos das du la le el al bin bint ibn ter ten zu zum");
        // With a capital, but only at the start of a sentence
        private static readonly HashSet<string> NoName = Set("to for from with thanks thank regards please the this that these those we he she they it you your her his their our my i if when once until who is are will has have get gets let as at on in by but or "
            + "add assign route move transfer share use include see check email mail mails write loop put make allow enable create change update point direct escalate invite ping reach speak talk follow assist help work meet join "
            + "maybe only however then meanwhile later mailbox calls files here there no yes ok okay fyi attn re fw fwd via per");

        private static HashSet<string> Set(string words) { return new HashSet<string>(words.Split(' '), StringComparer.Ordinal); }

        /// The people who leave. unsure (can be null) gets the addresses that are only mentioned.
        public static List<string> Sort(string text, List<Mention> unsure)
        {
            List<string> sure = new List<string>();
            List<string> above = new List<string>();                                         // the lines without an address since the last one with an address
            Dictionary<string, HashSet<string>> beside = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);     // who shares a line with whom
            string intro = "";
            bool ok = true, signed = false;                                                  // is this a list of leavers? below "Thanks, Ben" it is a signature
            foreach (string line in Lines(text))
            {
                List<UpnList.Hit> hits = UpnList.Find(line);
                if (hits.Count == 0)
                {
                    if (Skip.IsMatch(line)) continue;
                    above.Add(line);
                    signed |= SignOff.IsMatch(line);
                    continue;
                }
                if (above.Any(l => l.Length > 0))
                {
                    intro = LastParagraph(above);
                    ok = (Greeting.IsMatch(intro) || HeadOk(intro, "")) && (!signed || Leave.IsMatch(intro));
                    if (ok) signed = false;
                }
                above.Clear();
                bool was = ok;
                ok = ReadLine(line, hits, ok, intro, sure, unsure);
                if (was && !ok) intro = line;                                                // the reason for a question about the next lines
                List<string> all = hits.Select(h => h.Address.ToLowerInvariant()).Distinct().ToList();
                string together = string.Join(" ", all);
                foreach (string a in all.Where(x => all.Count > 1))
                {
                    if (!beside.ContainsKey(a)) beside[a] = new HashSet<string>(StringComparer.Ordinal);
                    if (!beside[a].Add(together) || beside[a].Count != 2 || unsure == null) continue;
                    UpnList.Hit hit = hits.First(h => h.Address.Equals(a, StringComparison.OrdinalIgnoreCase));
                    unsure.Add(new Mention(hit.Address, Around(line, hit, "")));
                }
            }
            // "ann@x.com, boss@x.com" and "bob@x.com, boss@x.com": whoever is next to different people is more likely their manager.
            sure.RemoveAll(a => beside.ContainsKey(a) && beside[a].Count > 1);
            return sure;
        }

        /// Sorts the addresses of one line. The result says whether a list may go on in the next line.
        private static bool ReadLine(string line, List<UpnList.Hit> hits, bool ok, string intro, List<string> sure, List<Mention> unsure)
        {
            bool all = true;
            int from = 0;
            for (int i = 0; i < hits.Count; )
            {
                int last = i;                                                                // names in a row belong together: "Ann (a@x.com), Bob (b@x.com) and c@x.com"
                while (last + 1 < hits.Count && InARow(line.Substring(hits[last].End, hits[last + 1].Start - hits[last].End), hits[last + 1].Local)) last++;
                string head = line.Substring(from, hits[i].Start - from);
                string tail = line.Substring(hits[last].End, (last + 1 < hits.Count ? hits[last + 1].Start : line.Length) - hits[last].End);
                bool asked = Leave.IsMatch(head);
                bool plain = HeadOk(head, hits[i].Local) && TailOk(tail);
                ok = (ok || asked) && plain;
                for (; i <= last; i++)
                {
                    if (ok) sure.Add(hits[i].Address);
                    else if (unsure != null) unsure.Add(new Mention(hits[i].Address, Around(line, hits[i], plain && from == 0 ? intro : "")));
                }
                all &= ok;
                from = hits[last].End;
            }
            return all;
        }

        private static bool InARow(string between, string local) { return !SentenceEnd.IsMatch(between) && !Leave.IsMatch(between) && HeadOk(between, local); }

        /// Can the words before an address, or above a list, introduce somebody who leaves?
        private static bool HeadOk(string head, string local)
        {
            Match leave = Leave.Matches(head).Cast<Match>().LastOrDefault();
            if (leave != null)
            {
                string before = head.Substring(0, leave.Index), after = head.Substring(leave.Index + leave.Length);
                before = before.Substring(before.LastIndexOfAny(",;:.!?".ToCharArray()) + 1);
                return !Not.IsMatch(before) && !Other.IsMatch(before) && !Other.IsMatch(after) && !SentenceEnd.IsMatch(after.TrimEnd('.', '!', '?', ' ', '\t')) && Words(after).All(w => Small.Contains(w.ToLowerInvariant()) || IsName(w, local));
            }
            if (Other.IsMatch(head) || HasPhone(head)) return false;
            head = Label.Replace(head, "").TrimEnd();
            // "Luis Ortega: luis.ortega@x.com" is a name. "Escalation: helen@x.com" could be anything.
            if (head.EndsWith(":", StringComparison.Ordinal) && !Words(head).Any(w => InAddress(w, local))) return false;
            return Words(head).All(w => IsName(w, local));
        }

        private static bool TailOk(string tail)
        {
            Match end = SentenceEnd.Match(tail);
            if (end.Success) tail = tail.Substring(0, end.Index);
            if (Leaves.IsMatch(tail) || NextTask.IsMatch(tail)) return true;
            if (Other.IsMatch(tail) || HasPhone(tail)) return false;
            return Words(tail).All(w => Small.Contains(w.ToLowerInvariant()) || IsName(w, ""));
        }

        /// A phone number next to an address: a signature.
        private static bool HasPhone(string text) { return Date.Replace(text, "").Count(char.IsDigit) > 6; }

        private static IEnumerable<string> Words(string text) { return Word.Matches(text).Cast<Match>().Select(m => m.Value.TrimEnd('.', '-', '\'')); }
        private static bool InAddress(string word, string local) { return word.Length > 2 && local.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0; }

        /// Could this word be part of a name, a department or a number?
        private static bool IsName(string word, string local)
        {
            string lower = word.ToLowerInvariant();
            if (NoName.Contains(lower)) return false;
            if (word.Length == 1 || InNames.Contains(lower) || InAddress(word, local)) return true;
            char first = word[0];
            if (word.Count(char.IsLetter) > 2 && word.Any(char.IsUpper) && !word.Any(char.IsLower)) return false;     // all capitals: says nothing about a name
            return char.IsDigit(first) || char.IsUpper(first) || (!char.IsLower(first) && word.Length < 7);     // some scripts have no capitals, and no spaces between words
        }

        /// The lines of the text, without quote marks. A sentence that goes on in the next line is one line again.
        private static List<string> Lines(string text)
        {
            List<string> lines = new List<string>();
            foreach (string raw in UpnList.Normal(text).Split('\n'))
            {
                string line = raw.TrimStart(' ', '\t', '\u00A0', '>').TrimEnd(), before = lines.LastOrDefault() ?? "";
                bool goesOn = line.Length > 0 && before.Length > 0 && before.Length < 400 && ".!?:;".IndexOf(before[before.Length - 1]) < 0
                    && (line[0] == '(' || line[0] == '<' || (char.IsLower(line[0]) && !UpnList.Find(line).Any(h => h.Start == 0)));
                if (goesOn) lines[lines.Count - 1] = before + " " + line; else lines.Add(line);
            }
            return lines;
        }

        private static string LastParagraph(List<string> lines)
        {
            return string.Join(" ", lines.AsEnumerable().Reverse().SkipWhile(l => l.Length == 0).TakeWhile(l => l.Length > 0).Reverse());
        }

        /// The words around an address, for the question.
        private static string Around(string line, UpnList.Hit hit, string intro)
        {
            const int Before = 80, After = 40;
            int start = hit.Start, end = hit.End;
            if (intro.Length > 0) { line = intro + " " + line; start += intro.Length + 1; end += intro.Length + 1; }
            int from = 0, to = line.Length;
            if (start > Before) { from = line.IndexOf(' ', start - Before) + 1; if (from == 0 || from > start) from = start; }
            if (to - end > After) { to = line.LastIndexOf(' ', end + After); if (to < end) to = end; }
            return (from > 0 ? "\u2026" : "") + Regex.Replace(line.Substring(from, to - from).Trim(), @"\s+", " ") + (to < line.Length ? "\u2026" : "");
        }
    }

    internal static class TextFile
    {
        /// Reads UTF-8, UTF-16 or ANSI text, also while Excel has the file open.
        public static string Read(string path)
        {
            byte[] b;
            using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (MemoryStream m = new MemoryStream()) { f.CopyTo(m); b = m.ToArray(); }

            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
            // UTF-16 without a byte order mark: every other byte of ordinary text is zero.
            int n = Math.Min(b.Length, 400) / 2, even = 0, odd = 0;
            for (int i = 0; i < n; i++) { if (b[2 * i] == 0) even++; if (b[2 * i + 1] == 0) odd++; }
            if (n > 1 && odd > n * 0.7 && even < n * 0.1) return Encoding.Unicode.GetString(b);
            if (n > 1 && even > n * 0.7 && odd < n * 0.1) return Encoding.BigEndianUnicode.GetString(b);
            try { return new UTF8Encoding(false, true).GetString(b); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(Encoding.Default.CodePage == 65001 ? 1252 : Encoding.Default.CodePage).GetString(b); }
        }
    }
}
