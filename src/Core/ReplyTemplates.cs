using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace M365Offboarder.Core
{
    /// The rules for the automatic replies of one client: at least one, exactly one default, no name twice. They work on any profile, also on a
    /// copy that isn't saved yet. A refusal is an InvalidOperationException with a sentence for the screen, and then nothing has changed.
    /// Adding and deleting puts a new list in the profile instead of changing the old one, which may be on screen.
    public static class ReplyTemplates
    {
        /// For new ones and for imported files. A client that already has more, from a file that was put in the data folder, keeps them all.
        public const int MaxCount = 200;

        /// id null = a new template, otherwise that one gets this name and text. Returns the template in the profile's list.
        public static ReplyTemplate Save(ClientProfile p, string id, string name, string text)
        {
            string clean = CleanName(name);
            if (clean.Length == 0) throw new InvalidOperationException("Enter a name for the template.");
            if (clean.Length > ReplyTemplate.MaxName) throw new InvalidOperationException("This name is too long. Use " + ReplyTemplate.MaxName + " characters or fewer.");
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("Write the text of the automatic reply.");
            Repair(p);
            ReplyTemplate t = string.IsNullOrEmpty(id) ? null : p.FindReply(id);
            if (t == null && !string.IsNullOrEmpty(id)) throw new InvalidOperationException("This template no longer exists. Save it as a new one.");
            if (p.ReplyTemplates.Any(x => x != t && string.Equals(x.Name, clean, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("There is already a template called \"" + clean + "\". Choose another name.");
            if (t == null && p.ReplyTemplates.Count >= MaxCount) throw new InvalidOperationException("A client can have up to " + MaxCount + " templates. Delete some you no longer need, then add this one.");
            if (t == null) { t = new ReplyTemplate(); p.ReplyTemplates = p.ReplyTemplates.Concat(new[] { t }).ToList(); }
            t.Name = clean;
            t.Text = text.Replace("\r\n", "\n");
            return t;
        }

        /// Deleting the default makes the first one that is left the default.
        public static void Delete(ClientProfile p, string id)
        {
            Repair(p);
            ReplyTemplate t = Existing(p, id);
            if (p.ReplyTemplates.Count == 1) throw new InvalidOperationException("A client needs at least one automatic reply, so this one can't be deleted.");
            p.ReplyTemplates = p.ReplyTemplates.Where(x => x != t).ToList();
            if (p.FindReply(p.DefaultReplyId) == null) p.DefaultReplyId = p.ReplyTemplates[0].Id;
        }

        public static void SetDefault(ClientProfile p, string id)
        {
            Repair(p);
            p.DefaultReplyId = Existing(p, id).Id;
        }

        private static ReplyTemplate Existing(ClientProfile p, string id)
        {
            ReplyTemplate t = p.FindReply(id);
            if (t == null) throw new InvalidOperationException("This template no longer exists.");
            return t;
        }

        public static string CleanName(string name) { return Regex.Replace(name ?? "", @"\s+", " ").Trim(); }

        /// Makes the rules true for a profile that came from a file or from other code. Every text stays. Does nothing when all is well.
        public static void Repair(ClientProfile p) { Repair(p, null); }

        /// chosen: the default, for a list whose ids aren't settled yet. null = the one DefaultReplyId names.
        internal static void Repair(ClientProfile p, ReplyTemplate chosen)
        {
            List<ReplyTemplate> had = p.ReplyTemplates ?? new List<ReplyTemplate>();
            List<ReplyTemplate> list = had.Where(t => t != null && !(string.IsNullOrWhiteSpace(t.Name) && string.IsNullOrWhiteSpace(t.Text))).Distinct().ToList();
            if (list.Count == 0) list.Add(new ReplyTemplate { Id = null, Name = ReplyTemplate.DefaultName, Text = new ClientProfile().AutoReplyMessage });
            if (p.ReplyTemplates == null || !list.SequenceEqual(had)) p.ReplyTemplates = list;

            HashSet<string> used = new HashSet<string>(list.Select(t => t.Id ?? ""), StringComparer.OrdinalIgnoreCase), ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int number = 0;
            foreach (ReplyTemplate t in list)
            {
                if (string.IsNullOrWhiteSpace(t.Id) || !ids.Add(t.Id)) t.Id = SettledId(p.Id, used, ref number);
                if (t.Text == null) t.Text = "";                    // cleared on purpose in the editor: stays empty
            }
            if (chosen == null || !list.Contains(chosen)) chosen = p.FindReply(p.DefaultReplyId) ?? list[0];
            p.DefaultReplyId = chosen.Id;

            HashSet<string> taken = new HashSet<string>(list.Select(t => Shortened(CleanName(t.Name), ReplyTemplate.MaxName)), StringComparer.OrdinalIgnoreCase);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (ReplyTemplate t in list)
            {
                string name = Shortened(CleanName(t.Name), ReplyTemplate.MaxName);
                if (name.Length == 0) name = Free(t == chosen ? ReplyTemplate.DefaultName : "Auto Reply", taken, numbers);
                else if (!seen.Add(name)) name = Free(name, taken, numbers);
                t.Name = name;
            }
        }

        /// Not random: a file without ids, such as one from the version before the templates, has to give the same ids each time it is read.
        /// number: the last one that was tried for this list, 0 at first.
        private static string SettledId(string clientId, HashSet<string> used, ref int number)
        {
            using (SHA256 sha = SHA256.Create())
                while (true)
                {
                    number++;
                    string id = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(clientId + "/reply " + number)), 0, 16).Replace("-", "").ToLowerInvariant();
                    if (used.Add(id)) return id;
                }
        }

        /// The name itself, or with the first number that makes it a new one. numbers: the last number each name got.
        private static string Free(string name, HashSet<string> taken, Dictionary<string, int> numbers)
        {
            if (taken.Add(name)) return name;
            int i;
            if (!numbers.TryGetValue(name, out i)) i = 1;
            while (true)
            {
                i++;
                string numbered = Shortened(name, ReplyTemplate.MaxName - 1 - i.ToString().Length) + " " + i;
                if (taken.Add(numbered)) { numbers[name] = i; return numbered; }
            }
        }

        private static string Shortened(string s, int length)
        {
            if (s.Length <= length) return s;
            return s.Substring(0, char.IsHighSurrogate(s[length - 1]) ? length - 1 : length).TrimEnd();
        }

        /// For a client that was made from another one: its own templates with their own ids, so the two have nothing in common any more.
        public static void MakeOwn(ClientProfile p)
        {
            Repair(p);
            List<ReplyTemplate> own = new List<ReplyTemplate>();
            foreach (ReplyTemplate t in p.ReplyTemplates)
            {
                ReplyTemplate copy = new ReplyTemplate { Name = t.Name, Text = t.Text };
                if (t.Id == p.DefaultReplyId) p.DefaultReplyId = copy.Id;
                own.Add(copy);
            }
            p.ReplyTemplates = own;
        }

        /// p is an edited copy of "opened", and "live" is what has been saved since. Puts both changes into p, so that saving an editor that was open
        /// for a while doesn't undo the templates saved from the steps screen. Where both changed the same thing, the editor counts.
        public static void Merge(ClientProfile p, ClientProfile opened, ClientProfile live)
        {
            Repair(p); Repair(opened); Repair(live);
            List<ReplyTemplate> merged = new List<ReplyTemplate>();
            foreach (ReplyTemplate now in live.ReplyTemplates)
            {
                ReplyTemplate was = opened.FindReply(now.Id), mine = p.FindReply(now.Id);
                if (mine == null && was != null && Same(was, now)) continue;                // deleted in the editor
                merged.Add(new ReplyTemplate
                {
                    Id = now.Id,
                    Name = mine == null || (was != null && mine.Name == was.Name) ? now.Name : mine.Name,
                    Text = mine == null || (was != null && mine.Text == was.Text) ? now.Text : mine.Text
                });
            }
            foreach (ReplyTemplate mine in p.ReplyTemplates.Where(t => live.FindReply(t.Id) == null))
            {
                ReplyTemplate was = opened.FindReply(mine.Id);
                if (was == null || !Same(was, mine)) merged.Add(mine);                      // new, or changed here while it was deleted there
            }
            if (p.DefaultReplyId == opened.DefaultReplyId) p.DefaultReplyId = live.DefaultReplyId;
            p.ReplyTemplates = merged;
            Repair(p);
        }

        private static bool Same(ReplyTemplate a, ReplyTemplate b) { return a.Name == b.Name && a.Text == b.Text; }
    }
}
