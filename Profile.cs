using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal static partial class WindowShot
{
    sealed class Profile
    {
        public readonly string ProcessName, Title, Executable;
        public readonly bool Relative;
        public readonly int Delay;
        readonly string config, routes, captures;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static string Root => Child(AppDomain.CurrentDomain.BaseDirectory, "Profiles");

        // Reject Windows path aliases and links, including links used as checkpoint files.
        internal static void CheckLink(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("プロファイル内でリンクは使用できません。 " + path);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        static string Child(string parent, string part)
        {
            if (string.IsNullOrWhiteSpace(part) || part != part.Trim() || part.EndsWith(".") ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new ArgumentException("プロファイル名または相対パスが不正です。 " + part);
            string path = Path.Combine(parent, part);
            CheckLink(path);
            return path;
        }

        static string Resolve(string root, string relative)
        {
            foreach (string part in relative.Split('\\','/')) root = Child(root, part);
            return root;
        }

        public string RoutePath(string file) => Resolve(routes, file);
        public string CapturePath(string folder) => folder == null ? captures : Resolve(captures, folder);

        internal static bool IsExecutablePath(string path) =>
            Regex.IsMatch(path, @"^(?:[a-zA-Z]:[\\/]|\\\\[^\\/]+\\[^\\/]+\\)") &&
            path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

        Profile(string name, string process, string title, string exe, bool relative, int delay)
        {
            string dir = Child(Root, name);
            config = Child(dir, "profile.ini");
            routes = Child(dir, "Routes");
            captures = Child(dir, "Captures");
            if (!string.IsNullOrEmpty(exe))
            {
                if (!IsExecutablePath(exe.Replace('/','\\')))
                    throw new ArgumentException("実行ファイルはフルパスで指定してください。");
                Executable = exe.Replace('/','\\');
                if (string.IsNullOrEmpty(process)) process = Path.GetFileNameWithoutExtension(Executable);
            }
            ProcessName = string.IsNullOrEmpty(process) ? null : process;
            Title = string.IsNullOrEmpty(title) ? null : title;
            if (string.IsNullOrWhiteSpace(ProcessName) && string.IsNullOrWhiteSpace(Title))
                throw new ArgumentException("対象を --process、--exe または --title で指定してください。");
            Relative = relative;
            Delay = delay;
        }

        public static void Create(string name, string process, string title, string exe, bool relative, int delay)
        {
            var profile = new Profile(name, process, title, exe, relative, delay);
            string dir = Path.GetDirectoryName(profile.config);
            if (Directory.Exists(dir) || File.Exists(dir)) throw new IOException("プロファイル名は使用済みです。");
            foreach (string value in new[]{process, title, exe})
                if (value != null && value.IndexOfAny(new[]{'\r','\n'}) >= 0)
                    throw new ArgumentException("プロファイルの値に改行は使用できません。");
            Directory.CreateDirectory(profile.routes);
            Directory.CreateDirectory(profile.captures);
            using (var writer = new StreamWriter(new FileStream(profile.config, FileMode.CreateNew, FileAccess.Write), Utf8))
            {
                writer.WriteLine("Name=" + name);
                writer.WriteLine("Process=" + profile.ProcessName);
                writer.WriteLine("Title=" + profile.Title);
                writer.WriteLine("Executable=" + profile.Executable);
                writer.WriteLine("Mode=" + (relative ? "relative" : "pointer"));
                writer.WriteLine("DelayMs=" + delay);
            }
            Console.WriteLine(profile.config);
        }

        public static Profile Load(string name)
        {
            string config = Child(Child(Root, name), "profile.ini");
            if (!File.Exists(config)) throw new FileNotFoundException("プロファイルが見つかりません。 " + name);
            var values = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadAllLines(config, Utf8))
            {
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("#")) continue;
                int pos = line.IndexOf('=');
                if (pos <= 0 || values.ContainsKey(line.Substring(0,pos)))
                    throw new InvalidDataException("profile.ini の項目が不正または重複しています。");
                values.Add(line.Substring(0,pos), line.Substring(pos+1));
            }
            if (values.Count != 6 || !values.TryGetValue("Name", out string stored) ||
                !string.Equals(name, stored, StringComparison.OrdinalIgnoreCase) ||
                !values.TryGetValue("Process", out string process) || !values.TryGetValue("Title", out string title) ||
                !values.TryGetValue("Executable", out string exe) || !values.TryGetValue("DelayMs", out string delay) ||
                !values.TryGetValue("Mode", out string mode) || (mode != "relative" && mode != "pointer"))
                throw new InvalidDataException("profile.ini の案件名、設定項目、操作モードを確認してください。");
            return new Profile(name, process, title, exe, mode == "relative", Number(delay, 0, 120000));
        }

        // A session-local handle reserves the physical mouse until the route exits.
        public static Mutex ReserveMouse()
        {
            var mutex = new Mutex(false, @"Local\WindowShot.Profile.Mouse", out bool created);
            if (created) return mutex;
            mutex.Dispose();
            throw new InvalidOperationException("別のプロファイル操作が実行中です。終了後に再試行してください。");
        }

        public static void ListProfiles()
        {
            string root = Root;
            if (!Directory.Exists(root)) return;
            foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
                if ((dir.Attributes & FileAttributes.ReparsePoint) == 0 && File.Exists(Path.Combine(dir.FullName,"profile.ini")))
                    Console.WriteLine(dir.Name);
        }
    }
}
