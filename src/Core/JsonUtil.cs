using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace M365Offboarder.Core
{
    public static class JsonUtil
    {
        private static JavaScriptSerializer S() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 }; }
        public static string Serialize(object value) { return S().Serialize(value); }                 // one line, no newlines
        public static T Deserialize<T>(string json) { return S().Deserialize<T>(json); }
        public static object Parse(string json) { return S().DeserializeObject(json); }              // Dictionary<string,object> / object[] / primitives
        public static T Convert<T>(object parsed) { return S().ConvertToType<T>(parsed); }

        /// To compare two objects by their values. Never compare what Serialize returns: .NET doesn't promise the order of a type's properties, and it can
        /// change while the app runs.
        public static string Fingerprint(object value) { return Sorted(Parse(Serialize(value))); }

        private static string Sorted(object v)
        {
            Dictionary<string, object> o = v as Dictionary<string, object>;
            object[] list = v as object[];
            if (o != null) return "{" + string.Join(",", o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => Serialize(p.Key) + ":" + Sorted(p.Value))) + "}";
            return list != null ? "[" + string.Join(",", list.Select(Sorted)) + "]" : Serialize(v);
        }

        /// Writes through a temp file so a crash cannot leave a half-written store. It is on the disk before it replaces the old one: a power cut leaves one of them.
        public static void WriteFile(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            bool had = File.Exists(path) || File.Exists(tmp);
            try
            {
                byte[] text = new UTF8Encoding(false).GetBytes(Serialize(value));
                using (FileStream f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) { f.Write(text, 0, text.Length); f.Flush(true); }
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            catch (Exception)
            {
                // Nothing stays behind, except when Replace has already removed the old file: then the temp file is all there is.
                try { if (!had || File.Exists(path)) File.Delete(tmp); } catch (Exception) { }
                throw;
            }
        }
    }
}
