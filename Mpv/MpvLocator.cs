using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace MPVDialogueImprovement.Mpv
{
    /// <summary>Finds mpv.exe (GUI player) and its console twin mpv.com (headless decode/probe).</summary>
    public static class MpvLocator
    {
        public static string SettingsDirectory
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MPVDialogueImprovement");
            }
        }

        private static string SettingsFile
        {
            get { return Path.Combine(SettingsDirectory, "mpv-path.txt"); }
        }

        public static string FindMpvExecutable()
        {
            foreach (string c in Candidates())
            {
                try
                {
                    if (!string.IsNullOrEmpty(c) && File.Exists(c)) return Path.GetFullPath(c);
                }
                catch
                {
                }
            }
            return null;
        }

        /// <summary>mpv.com sits next to mpv.exe in Windows builds; it attaches to the console so stdout is capturable.</summary>
        public static string GetConsoleExecutable(string mpvExe)
        {
            if (string.IsNullOrEmpty(mpvExe)) return null;
            string com = Path.Combine(Path.GetDirectoryName(mpvExe) ?? string.Empty, "mpv.com");
            return File.Exists(com) ? com : mpvExe;
        }

        public static void SaveUserChoice(string mpvExe)
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(SettingsFile, mpvExe ?? string.Empty);
        }

        private static IEnumerable<string> Candidates()
        {
            string saved = null;
            try
            {
                if (File.Exists(SettingsFile)) saved = File.ReadAllText(SettingsFile).Trim();
            }
            catch
            {
            }
            if (!string.IsNullOrEmpty(saved)) yield return saved;

            string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (string dir in path.Split(';'))
            {
                string d = dir.Trim().Trim('"');
                if (d.Length == 0) continue;
                yield return Path.Combine(d, "mpv.exe");
            }

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string choco = Environment.GetEnvironmentVariable("ChocolateyInstall");

            yield return Path.Combine(local, @"Programs\mpv\mpv.exe");
            yield return Path.Combine(local, @"Microsoft\WinGet\Links\mpv.exe");
            yield return Path.Combine(pf, @"MPV Player\mpv.exe");
            yield return Path.Combine(pf, @"mpv\mpv.exe");
            yield return Path.Combine(pf86, @"mpv\mpv.exe");
            yield return Path.Combine(user, @"scoop\apps\mpv\current\mpv.exe");
            yield return Path.Combine(user, @"scoop\shims\mpv.exe");
            if (!string.IsNullOrEmpty(choco))
            {
                yield return Path.Combine(choco, @"bin\mpv.exe");
            }
            yield return @"C:\ProgramData\chocolatey\bin\mpv.exe";

            foreach (string hive in new string[] { "HKCU", "HKLM" })
            {
                string appPath = null;
                try
                {
                    RegistryKey root = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                    using (RegistryKey k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\mpv.exe"))
                    {
                        if (k != null) appPath = k.GetValue(null) as string;
                    }
                }
                catch
                {
                }
                if (!string.IsNullOrEmpty(appPath)) yield return appPath.Trim('"');
            }
        }
    }
}
