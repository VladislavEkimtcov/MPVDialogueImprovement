using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MPVDialogueImprovement.Shell
{
    public sealed class OpenWithStatus
    {
        public bool IsIntegrated { get; set; }
        public bool MatchesCurrentExe { get; set; }
        public string RegisteredCommand { get; set; }
        public string RegisteredExePath { get; set; }
        public string CurrentExePath { get; set; }
        public int RegisteredExtensionCount { get; set; }
        public List<string> TargetVideoExtensions { get; set; }

        public OpenWithStatus()
        {
            TargetVideoExtensions = new List<string>();
        }
    }

    /// <summary>
    /// Manages per-user (HKCU) Windows "Open with" menu registration for video files VLC can open,
    /// without altering the user's default media player associations.
    /// </summary>
    public static class OpenWithIntegration
    {
        public const string ProgIdName = "MPVDialogueImprovement.Video";
        public const string RegisteredAppName = "MPVDialogueImprovement";
        public const string DefaultExeName = "MPVDialogueImprovement.exe";
        private const string CapabilitiesSubPath = @"MPVDialogueImprovement\Capabilities";

        private static readonly string[] KnownVlcVideoExtensions = new string[]
        {
            ".3g2", ".3gp", ".3gp2", ".3gpp", ".amv", ".asf", ".avi", ".bik", ".dav", ".divx",
            ".drc", ".dv", ".dvr-ms", ".evo", ".f4v", ".flv", ".gvi", ".gxf", ".m1v", ".m2t",
            ".m2ts", ".m2v", ".m4v", ".mkv", ".mov", ".mp2v", ".mp4", ".mp4v", ".mpa", ".mpe",
            ".mpeg", ".mpeg1", ".mpeg2", ".mpeg4", ".mpg", ".mpv2", ".mts", ".mtv", ".mxf", ".nsv",
            ".nuv", ".ogg", ".ogm", ".ogv", ".ogx", ".rec", ".rm", ".rmvb", ".rpl", ".thp",
            ".tod", ".tp", ".ts", ".tts", ".vob", ".vro", ".webm", ".wmv", ".wtv", ".xesc"
        };

        private static readonly string[] KnownVlcNonVideoExtensions = new string[]
        {
            ".3ga", ".669", ".a52", ".aac", ".ac3", ".adt", ".adts", ".aif", ".aifc", ".aiff",
            ".amr", ".aob", ".ape", ".au", ".caf", ".cda", ".dts", ".flac", ".it", ".m4a",
            ".m4p", ".mid", ".mka", ".mlp", ".mod", ".mp1", ".mp2", ".mp3", ".mpc", ".mpga",
            ".oga", ".oma", ".opus", ".qcp", ".ra", ".rmi", ".s3m", ".snd", ".spx", ".tta",
            ".voc", ".vqf", ".w64", ".wav", ".wma", ".wv", ".xa", ".xm",
            ".asx", ".b4s", ".cue", ".ifo", ".iso", ".m3u", ".m3u8", ".pls", ".ram", ".rar",
            ".sdp", ".vlc", ".vlt", ".wpl", ".wsz", ".wvx", ".xspf", ".zip", ".zpl"
        };

        [DllImport("shell32.dll", CharSet = CharSet.Auto, SetLastError = false)]
        private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        public static string GetCurrentExecutablePath()
        {
            try
            {
                using (Process proc = Process.GetCurrentProcess())
                {
                    if (proc != null && proc.MainModule != null && !string.IsNullOrEmpty(proc.MainModule.FileName))
                    {
                        return Path.GetFullPath(proc.MainModule.FileName);
                    }
                }
            }
            catch
            {
            }

            Assembly entry = Assembly.GetEntryAssembly();
            if (entry != null && !string.IsNullOrEmpty(entry.Location))
            {
                return Path.GetFullPath(entry.Location);
            }
            return string.Empty;
        }

        public static string BuildOpenCommand(string exePath)
        {
            if (string.IsNullOrEmpty(exePath))
            {
                return string.Empty;
            }
            return "\"" + exePath + "\" \"%1\"";
        }

        public static string ExtractExePathFromCommand(string command)
        {
            if (string.IsNullOrEmpty(command))
            {
                return string.Empty;
            }
            string trimmed = command.Trim();
            if (trimmed.StartsWith("\"", StringComparison.Ordinal))
            {
                int endQuote = trimmed.IndexOf('"', 1);
                if (endQuote > 1)
                {
                    return trimmed.Substring(1, endQuote - 1);
                }
            }
            int spaceIdx = trimmed.IndexOf(' ');
            return spaceIdx > 0 ? trimmed.Substring(0, spaceIdx) : trimmed;
        }

        public static List<string> DiscoverVlcVideoExtensions()
        {
            Dictionary<string, string> vlcRegistryAssocs = ReadVlcFileAssociationsFromSystemRegistry();
            return ResolveVlcVideoExtensions(vlcRegistryAssocs, ReadProgIdDescriptionFromSystemRegistry, ReadWindowsExtensionTypeFromSystemRegistry);
        }

        /// <summary>
        /// Resolves the list of video file extensions VLC can open from VLC's registered file associations,
        /// filtering out audio, playlist, archive, and skin formats, with fallback to VLC's built-in video list.
        /// </summary>
        public static List<string> ResolveVlcVideoExtensions(
            IDictionary<string, string> vlcFileAssociations,
            Func<string, string> getProgIdDescription,
            Func<string, string> getExtensionPerceivedOrContentType)
        {
            HashSet<string> knownVideo = new HashSet<string>(KnownVlcVideoExtensions, StringComparer.OrdinalIgnoreCase);
            HashSet<string> knownNonVideo = new HashSet<string>(KnownVlcNonVideoExtensions, StringComparer.OrdinalIgnoreCase);
            HashSet<string> result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (vlcFileAssociations != null && vlcFileAssociations.Count > 0)
            {
                foreach (KeyValuePair<string, string> kv in vlcFileAssociations)
                {
                    string ext = NormalizeExtension(kv.Key);
                    if (string.IsNullOrEmpty(ext))
                    {
                        continue;
                    }

                    string progId = kv.Value ?? string.Empty;
                    string progDesc = getProgIdDescription != null ? (getProgIdDescription(progId) ?? string.Empty) : string.Empty;
                    bool hasVlcVideoDesc = progDesc.IndexOf("Video File", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (knownNonVideo.Contains(ext) && !hasVlcVideoDesc)
                    {
                        continue;
                    }

                    if (knownVideo.Contains(ext) || hasVlcVideoDesc)
                    {
                        result.Add(ext);
                        continue;
                    }

                    string typeHint = getExtensionPerceivedOrContentType != null
                        ? (getExtensionPerceivedOrContentType(ext) ?? string.Empty)
                        : string.Empty;
                    if (string.Equals(typeHint, "video", StringComparison.OrdinalIgnoreCase) ||
                        typeHint.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(ext);
                    }
                }
            }

            if (result.Count == 0)
            {
                foreach (string ext in KnownVlcVideoExtensions)
                {
                    result.Add(ext);
                }
            }

            List<string> sorted = new List<string>(result);
            sorted.Sort(StringComparer.OrdinalIgnoreCase);
            return sorted;
        }

        public static OpenWithStatus GetStatus()
        {
            string exePath = GetCurrentExecutablePath();
            List<string> exts = DiscoverVlcVideoExtensions();
            using (RegistryKey softwareKey = Registry.CurrentUser.OpenSubKey("Software", false))
            {
                return GetStatus(softwareKey, exePath, exts);
            }
        }

        public static OpenWithStatus GetStatus(RegistryKey softwareRoot, string currentExePath, IList<string> targetVideoExtensions)
        {
            OpenWithStatus status = new OpenWithStatus();
            status.CurrentExePath = currentExePath ?? string.Empty;
            if (targetVideoExtensions != null)
            {
                foreach (string ext in targetVideoExtensions)
                {
                    string norm = NormalizeExtension(ext);
                    if (!string.IsNullOrEmpty(norm) && !status.TargetVideoExtensions.Contains(norm))
                    {
                        status.TargetVideoExtensions.Add(norm);
                    }
                }
            }

            if (softwareRoot == null)
            {
                return status;
            }

            using (RegistryKey classes = softwareRoot.OpenSubKey("Classes", false))
            {
                if (classes == null)
                {
                    return status;
                }

                using (RegistryKey cmdKey = classes.OpenSubKey(ProgIdName + @"\shell\open\command", false))
                {
                    if (cmdKey != null)
                    {
                        status.RegisteredCommand = cmdKey.GetValue(null) as string;
                        status.RegisteredExePath = ExtractExePathFromCommand(status.RegisteredCommand);
                    }
                }

                int count = 0;
                foreach (string ext in status.TargetVideoExtensions)
                {
                    using (RegistryKey owKey = classes.OpenSubKey(ext + @"\OpenWithProgids", false))
                    {
                        if (owKey != null && owKey.GetValue(ProgIdName) != null)
                        {
                            count++;
                        }
                    }
                }
                status.RegisteredExtensionCount = count;
            }

            status.IsIntegrated = !string.IsNullOrEmpty(status.RegisteredCommand) && status.RegisteredExtensionCount > 0;
            status.MatchesCurrentExe = status.IsIntegrated &&
                                       !string.IsNullOrEmpty(status.RegisteredExePath) &&
                                       !string.IsNullOrEmpty(status.CurrentExePath) &&
                                       PathsEqual(status.RegisteredExePath, status.CurrentExePath);
            return status;
        }

        public static int IntegrateCurrentApp()
        {
            string exePath = GetCurrentExecutablePath();
            List<string> exts = DiscoverVlcVideoExtensions();
            using (RegistryKey softwareRoot = Registry.CurrentUser.CreateSubKey("Software"))
            {
                return Integrate(softwareRoot, exePath, exts, true);
            }
        }

        public static int Integrate(RegistryKey softwareRoot, string exePath, IList<string> extensions, bool notifyShell)
        {
            if (softwareRoot == null) throw new ArgumentNullException("softwareRoot");
            if (string.IsNullOrEmpty(exePath)) throw new ArgumentException("Executable path cannot be empty.", "exePath");

            List<string> cleanExts = NormalizeExtensionList(extensions);
            if (cleanExts.Count == 0)
            {
                cleanExts.AddRange(KnownVlcVideoExtensions);
            }

            string command = BuildOpenCommand(exePath);
            string iconSpec = "\"" + exePath + "\",0";
            string exeFileName = Path.GetFileName(exePath);
            if (string.IsNullOrEmpty(exeFileName))
            {
                exeFileName = DefaultExeName;
            }

            using (RegistryKey classes = softwareRoot.CreateSubKey("Classes"))
            {
                // 1. Register ProgID (HKCU\Software\Classes\MPVDialogueImprovement.Video)
                using (RegistryKey progIdKey = classes.CreateSubKey(ProgIdName))
                {
                    progIdKey.SetValue(null, "MPV Dialogue Improvement Media File", RegistryValueKind.String);
                    progIdKey.SetValue("FriendlyTypeName", "MPV Dialogue Improvement Video", RegistryValueKind.String);
                    using (RegistryKey iconKey = progIdKey.CreateSubKey("DefaultIcon"))
                    {
                        iconKey.SetValue(null, iconSpec, RegistryValueKind.String);
                    }
                    using (RegistryKey openKey = progIdKey.CreateSubKey(@"shell\open"))
                    {
                        openKey.SetValue(null, "Open with MPV Dialogue Improvement", RegistryValueKind.String);
                        openKey.SetValue("FriendlyAppName", RegisteredAppName, RegistryValueKind.String);
                        using (RegistryKey cmdKey = openKey.CreateSubKey("command"))
                        {
                            cmdKey.SetValue(null, command, RegistryValueKind.String);
                        }
                    }
                }

                // 2. Register Applications\<exeName> + SupportedTypes
                using (RegistryKey appKey = classes.CreateSubKey(@"Applications\" + exeFileName))
                {
                    appKey.SetValue("FriendlyAppName", RegisteredAppName, RegistryValueKind.String);
                    using (RegistryKey iconKey = appKey.CreateSubKey("DefaultIcon"))
                    {
                        iconKey.SetValue(null, iconSpec, RegistryValueKind.String);
                    }
                    using (RegistryKey openKey = appKey.CreateSubKey(@"shell\open"))
                    {
                        openKey.SetValue(null, "Open with MPV Dialogue Improvement", RegistryValueKind.String);
                        openKey.SetValue("FriendlyAppName", RegisteredAppName, RegistryValueKind.String);
                        using (RegistryKey cmdKey = openKey.CreateSubKey("command"))
                        {
                            cmdKey.SetValue(null, command, RegistryValueKind.String);
                        }
                    }
                    using (RegistryKey stKey = appKey.CreateSubKey("SupportedTypes"))
                    {
                        ReplaceExtensionValues(stKey, cleanExts, string.Empty, RegistryValueKind.String);
                    }
                }

                // 3. Register per-extension OpenWithProgids (never touching UserChoice or default ProgID)
                foreach (string ext in cleanExts)
                {
                    using (RegistryKey owKey = classes.CreateSubKey(ext + @"\OpenWithProgids"))
                    {
                        owKey.SetValue(ProgIdName, new byte[0], RegistryValueKind.None);
                    }
                }
            }

            // 4. Register Capabilities & RegisteredApplications
            using (RegistryKey capKey = softwareRoot.CreateSubKey(CapabilitiesSubPath))
            {
                capKey.SetValue("ApplicationName", RegisteredAppName, RegistryValueKind.String);
                capKey.SetValue("ApplicationDescription", "Inspects video audio tracks and calibrates VLC dialogue clarity and leveling.", RegistryValueKind.String);
                using (RegistryKey faKey = capKey.CreateSubKey("FileAssociations"))
                {
                    ReplaceExtensionValues(faKey, cleanExts, ProgIdName, RegistryValueKind.String);
                }
            }

            string capRegPath = GetCapabilitiesRegistryPath(softwareRoot);
            using (RegistryKey regApps = softwareRoot.CreateSubKey("RegisteredApplications"))
            {
                regApps.SetValue(RegisteredAppName, capRegPath, RegistryValueKind.String);
            }

            if (notifyShell)
            {
                NotifyShellAssociationChanged();
            }

            return cleanExts.Count;
        }

        public static int RemoveCurrentAppIntegration()
        {
            List<string> exts = DiscoverVlcVideoExtensions();
            using (RegistryKey softwareRoot = Registry.CurrentUser.CreateSubKey("Software"))
            {
                return RemoveIntegration(softwareRoot, exts, true);
            }
        }

        public static int RemoveIntegration(RegistryKey softwareRoot, IList<string> knownExtensions, bool notifyShell)
        {
            if (softwareRoot == null)
            {
                return 0;
            }

            HashSet<string> extsToClean = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (knownExtensions != null)
            {
                foreach (string ext in knownExtensions)
                {
                    string norm = NormalizeExtension(ext);
                    if (!string.IsNullOrEmpty(norm)) extsToClean.Add(norm);
                }
            }
            foreach (string ext in KnownVlcVideoExtensions)
            {
                extsToClean.Add(ext);
            }

            string registeredExeName = DefaultExeName;
            using (RegistryKey classesRead = softwareRoot.OpenSubKey("Classes", false))
            {
                if (classesRead != null)
                {
                    using (RegistryKey cmdKey = classesRead.OpenSubKey(ProgIdName + @"\shell\open\command", false))
                    {
                        if (cmdKey != null)
                        {
                            string exe = ExtractExePathFromCommand(cmdKey.GetValue(null) as string);
                            string name = Path.GetFileName(exe);
                            if (!string.IsNullOrEmpty(name))
                            {
                                registeredExeName = name;
                            }
                        }
                    }

                    CollectValueNames(classesRead, @"Applications\" + registeredExeName + @"\SupportedTypes", extsToClean);
                    CollectValueNames(classesRead, @"Applications\" + DefaultExeName + @"\SupportedTypes", extsToClean);
                }
            }
            CollectValueNames(softwareRoot, CapabilitiesSubPath + @"\FileAssociations", extsToClean);

            int cleaned = 0;
            using (RegistryKey classes = softwareRoot.OpenSubKey("Classes", true))
            {
                if (classes != null)
                {
                    foreach (string ext in extsToClean)
                    {
                        bool removedFromExt = false;
                        using (RegistryKey extKey = classes.OpenSubKey(ext, true))
                        {
                            if (extKey != null)
                            {
                                using (RegistryKey owKey = extKey.OpenSubKey("OpenWithProgids", true))
                                {
                                    if (owKey != null && owKey.GetValue(ProgIdName) != null)
                                    {
                                        owKey.DeleteValue(ProgIdName, false);
                                        removedFromExt = true;
                                    }
                                    if (owKey != null && owKey.ValueCount == 0 && owKey.SubKeyCount == 0)
                                    {
                                        owKey.Close();
                                        extKey.DeleteSubKey("OpenWithProgids", false);
                                    }
                                }
                            }
                        }

                        // Delete extension subkey only if completely empty
                        using (RegistryKey checkExt = classes.OpenSubKey(ext, false))
                        {
                            if (checkExt != null && checkExt.ValueCount == 0 && checkExt.SubKeyCount == 0)
                            {
                                checkExt.Close();
                                classes.DeleteSubKey(ext, false);
                            }
                        }

                        if (removedFromExt)
                        {
                            cleaned++;
                        }
                    }

                    classes.DeleteSubKeyTree(ProgIdName, false);
                    classes.DeleteSubKeyTree(@"Applications\" + registeredExeName, false);
                    if (!string.Equals(registeredExeName, DefaultExeName, StringComparison.OrdinalIgnoreCase))
                    {
                        classes.DeleteSubKeyTree(@"Applications\" + DefaultExeName, false);
                    }
                }
            }

            // Clean Explorer FileExts OpenWithProgids entries if Explorer copied ProgId there (never touching UserChoice/OpenWithList)
            using (RegistryKey fileExts = softwareRoot.OpenSubKey(@"Microsoft\Windows\CurrentVersion\Explorer\FileExts", true))
            {
                if (fileExts != null)
                {
                    foreach (string ext in extsToClean)
                    {
                        using (RegistryKey owKey = fileExts.OpenSubKey(ext + @"\OpenWithProgids", true))
                        {
                            if (owKey != null && owKey.GetValue(ProgIdName) != null)
                            {
                                owKey.DeleteValue(ProgIdName, false);
                            }
                        }
                    }
                }
            }

            softwareRoot.DeleteSubKeyTree("MPVDialogueImprovement", false);

            using (RegistryKey regApps = softwareRoot.OpenSubKey("RegisteredApplications", true))
            {
                if (regApps != null)
                {
                    regApps.DeleteValue(RegisteredAppName, false);
                }
            }

            if (notifyShell)
            {
                NotifyShellAssociationChanged();
            }

            return cleaned;
        }

        private static string GetCapabilitiesRegistryPath(RegistryKey softwareRoot)
        {
            string fullName = softwareRoot.Name ?? string.Empty;
            int idx = fullName.IndexOf('\\');
            string rel = idx >= 0 ? fullName.Substring(idx + 1) : "Software";
            return rel + @"\" + CapabilitiesSubPath;
        }

        private static void ReplaceExtensionValues(
            RegistryKey key,
            IList<string> extensions,
            object value,
            RegistryValueKind kind)
        {
            HashSet<string> wanted = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
            foreach (string existing in key.GetValueNames())
            {
                if (!wanted.Contains(existing))
                {
                    key.DeleteValue(existing, false);
                }
            }
            foreach (string ext in extensions)
            {
                key.SetValue(ext, value, kind);
            }
        }

        private static void CollectValueNames(RegistryKey root, string subKeyPath, HashSet<string> target)
        {
            using (RegistryKey k = root.OpenSubKey(subKeyPath, false))
            {
                if (k == null) return;
                foreach (string name in k.GetValueNames())
                {
                    string norm = NormalizeExtension(name);
                    if (!string.IsNullOrEmpty(norm))
                    {
                        target.Add(norm);
                    }
                }
            }
        }

        private static Dictionary<string, string> ReadVlcFileAssociationsFromSystemRegistry()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            ReadVlcFileAssocsFromHive(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Clients\Media\VLC\Capabilities\FileAssociations", map);
            ReadVlcFileAssocsFromHive(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Clients\Media\VLC\Capabilities\FileAssociations", map);
            ReadVlcFileAssocsFromHive(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Clients\Media\VLC\Capabilities\FileAssociations", map);

            // Also follow RegisteredApplications["VLC"] if VLC installed under a custom Capabilities path
            ReadVlcViaRegisteredApps(RegistryHive.CurrentUser, RegistryView.Default, map);
            ReadVlcViaRegisteredApps(RegistryHive.LocalMachine, RegistryView.Registry64, map);
            ReadVlcViaRegisteredApps(RegistryHive.LocalMachine, RegistryView.Registry32, map);

            return map;
        }

        private static void ReadVlcViaRegisteredApps(RegistryHive hive, RegistryView view, Dictionary<string, string> map)
        {
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey regApps = root.OpenSubKey(@"SOFTWARE\RegisteredApplications", false))
                {
                    if (regApps == null) return;
                    string capPath = regApps.GetValue("VLC") as string;
                    if (!string.IsNullOrEmpty(capPath))
                    {
                        ReadVlcFileAssocsFromHive(hive, view, capPath.TrimEnd('\\') + @"\FileAssociations", map);
                    }
                }
            }
            catch
            {
            }
        }

        private static void ReadVlcFileAssocsFromHive(
            RegistryHive hive,
            RegistryView view,
            string subPath,
            Dictionary<string, string> map)
        {
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey fa = root.OpenSubKey(subPath, false))
                {
                    if (fa == null) return;
                    foreach (string name in fa.GetValueNames())
                    {
                        string ext = NormalizeExtension(name);
                        if (!string.IsNullOrEmpty(ext) && !map.ContainsKey(ext))
                        {
                            map[ext] = fa.GetValue(name) as string ?? string.Empty;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static string ReadProgIdDescriptionFromSystemRegistry(string progId)
        {
            if (string.IsNullOrEmpty(progId)) return null;
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(progId, false))
                {
                    if (k != null)
                    {
                        return k.GetValue(null) as string;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static string ReadWindowsExtensionTypeFromSystemRegistry(string ext)
        {
            if (string.IsNullOrEmpty(ext)) return null;
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(ext, false))
                {
                    if (k != null)
                    {
                        string pt = k.GetValue("PerceivedType") as string;
                        if (!string.IsNullOrEmpty(pt)) return pt;
                        string ct = k.GetValue("Content Type") as string;
                        if (!string.IsNullOrEmpty(ct)) return ct;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        public static string NormalizeExtension(string ext)
        {
            if (string.IsNullOrEmpty(ext)) return string.Empty;
            string s = ext.Trim().ToLowerInvariant();
            if (s.Length == 0) return string.Empty;
            if (s[0] != '.') s = "." + s;
            if (s.Length < 2) return string.Empty;
            return s;
        }

        private static List<string> NormalizeExtensionList(IList<string> extensions)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (extensions != null)
            {
                foreach (string ext in extensions)
                {
                    string norm = NormalizeExtension(ext);
                    if (!string.IsNullOrEmpty(norm))
                    {
                        set.Add(norm);
                    }
                }
            }
            List<string> list = new List<string>(set);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private static bool PathsEqual(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static void NotifyShellAssociationChanged()
        {
            try
            {
                SHChangeNotify(0x08000000U, 0x0000U, IntPtr.Zero, IntPtr.Zero);
            }
            catch
            {
            }
        }
    }
}
