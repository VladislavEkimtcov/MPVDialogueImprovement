using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using MPVDialogueImprovement.Mkv;

namespace MPVDialogueImprovement.Mpv
{
    /// <summary>Headless mpv (encode mode) decoding / rendering, track probing and playback launch.</summary>
    public static class MpvRunner
    {
        /// <summary>
        /// Decodes (and optionally processes) audio to a float WAV using mpv's encoding mode.
        /// aid is mpv's 1-based audio track id (&lt;= 0 keeps mpv's default selection).
        /// </summary>
        public static void RenderToWav(
            string mpvConsole,
            string input,
            int aid,
            string outputWav,
            string audioChannels,
            IList<string> extraOptions,
            string workingDirectory,
            int timeoutMs)
        {
            if (File.Exists(outputWav)) File.Delete(outputWav);
            List<string> args = new List<string>();
            args.Add("--no-config");
            args.Add("--msg-level=all=error");
            args.Add("--no-video");
            args.Add("--sid=no");
            args.Add("--audio-display=no");
            if (aid > 0) args.Add("--aid=" + aid.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(audioChannels)) args.Add("--audio-channels=" + audioChannels);
            if (extraOptions != null)
            {
                foreach (string o in extraOptions)
                {
                    // The playback layout option is replaced by the explicit render layout.
                    if (o.StartsWith("--audio-channels=", StringComparison.Ordinal)) continue;
                    args.Add(o);
                }
            }
            args.Add("--o=" + outputWav);
            args.Add("--of=wav");
            args.Add("--oac=pcm_f32le");
            args.Add("--");
            args.Add(input);

            string stdout, stderr;
            int code = Run(mpvConsole, args, workingDirectory, timeoutMs, out stdout, out stderr);
            if (!File.Exists(outputWav) || new FileInfo(outputWav).Length < 1024)
            {
                string msg = (stderr + "\n" + stdout).Trim();
                throw new InvalidOperationException("mpv did not produce audio (exit " + code + "): " + Truncate(msg, 800));
            }
        }

        /// <summary>Builds an mpv EDL URL that concatenates [start, start+length) windows of one file.</summary>
        public static string BuildEdl(string mediaPath, IList<double> starts, double length)
        {
            int n = Encoding.UTF8.GetByteCount(mediaPath);
            StringBuilder sb = new StringBuilder("edl://");
            for (int i = 0; i < starts.Count; i++)
            {
                if (i > 0) sb.Append(';');
                sb.AppendFormat(CultureInfo.InvariantCulture, "%{0}%{1},start={2:0.###},length={3:0.###}", n, mediaPath, starts[i], length);
            }
            return sb.ToString();
        }

        public static Process LaunchPlayback(string mpvExe, string mediaPath, int aid, IList<string> options, string workingDirectory)
        {
            List<string> args = new List<string>();
            if (aid > 0) args.Add("--aid=" + aid.ToString(CultureInfo.InvariantCulture));
            if (options != null) args.AddRange(options);
            args.Add("--");
            args.Add(mediaPath);
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = mpvExe;
            psi.Arguments = BuildWindowsCommandLine(args);
            psi.UseShellExecute = false;
            if (!string.IsNullOrEmpty(workingDirectory)) psi.WorkingDirectory = workingDirectory;
            return Process.Start(psi);
        }

        public static string BuildDisplayCommand(string mpvExe, string mediaPath, int aid, IList<string> options, string workingDirectory)
        {
            List<string> args = new List<string>();
            if (aid > 0) args.Add("--aid=" + aid.ToString(CultureInfo.InvariantCulture));
            if (options != null) args.AddRange(options);
            args.Add("--");
            args.Add(mediaPath);
            string cmd = BuildWindowsCommandLine(new string[] { mpvExe }) + " " + BuildWindowsCommandLine(args);
            if (!string.IsNullOrEmpty(workingDirectory))
            {
                cmd = "cd /d " + BuildWindowsCommandLine(new string[] { workingDirectory }) + " && " + cmd;
            }
            return cmd;
        }

        // ---------------- probing ----------------

        private const string ProbeScript =
            "local utils = require 'mp.utils'\n" +
            "local function dump()\n" +
            "  local t = { duration = mp.get_property_native('duration'), tracks = mp.get_property_native('track-list') }\n" +
            "  io.stdout:write('MPVDI_PROBE ' .. utils.format_json(t) .. '\\n')\n" +
            "  io.stdout:flush()\n" +
            "  mp.command('quit')\n" +
            "end\n" +
            "mp.register_event('file-loaded', dump)\n";

        /// <summary>Lists audio tracks of any container mpv can open (used for non-Matroska files).</summary>
        public static MkvFileInfo Probe(string mpvConsole, string mediaPath, string workDir)
        {
            Directory.CreateDirectory(workDir);
            string script = Path.Combine(workDir, "mpvdi_probe.lua");
            File.WriteAllText(script, ProbeScript, new UTF8Encoding(false));
            List<string> args = new List<string>();
            args.Add("--no-config");
            args.Add("--msg-level=all=error");
            args.Add("--script=" + script);
            args.Add("--vo=null");
            args.Add("--ao=null");
            args.Add("--pause");
            args.Add("--idle=no");
            args.Add("--");
            args.Add(mediaPath);
            string stdout, stderr;
            Run(mpvConsole, args, workDir, 60000, out stdout, out stderr);

            string json = null;
            foreach (string line in stdout.Split('\n'))
            {
                int idx = line.IndexOf("MPVDI_PROBE ", StringComparison.Ordinal);
                if (idx >= 0) { json = line.Substring(idx + 14).Trim(); break; }
            }
            if (json == null) throw new InvalidOperationException("mpv could not open this file: " + Truncate(stderr.Trim(), 400));
            return ParseProbeJson(json, mediaPath);
        }

        public static MkvFileInfo ParseProbeJson(string json, string mediaPath)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 16 * 1024 * 1024;
            Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
            MkvFileInfo info = new MkvFileInfo();
            info.IsMatroska = false;
            info.FilePath = mediaPath;
            try { info.FileSizeBytes = new FileInfo(mediaPath).Length; } catch { }
            info.DurationSeconds = ToDouble(Get(root, "duration"));
            ArrayList tracks = Get(root, "tracks") as ArrayList;
            int audioIdx = 0;
            if (tracks != null)
            {
                foreach (object o in tracks)
                {
                    Dictionary<string, object> t = o as Dictionary<string, object>;
                    if (t == null || (Get(t, "type") as string) != "audio") continue;
                    MkvAudioTrack a = new MkvAudioTrack();
                    a.AudioIndex = audioIdx++;
                    a.TrackNumber = (long)ToDouble(Get(t, "id"));
                    a.CodecId = MapCodec(Get(t, "codec") as string);
                    a.Language = (Get(t, "lang") as string) ?? "und";
                    a.Name = Get(t, "title") as string;
                    a.Channels = (int)ToDouble(Get(t, "demux-channel-count"));
                    a.SampleRate = ToDouble(Get(t, "demux-samplerate"));
                    object def = Get(t, "default");
                    a.IsDefault = def is bool && (bool)def;
                    info.AudioTracks.Add(a);
                }
            }
            return info;
        }

        private static object Get(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) ? v : null;
        }

        private static double ToDouble(object o)
        {
            if (o == null) return 0.0;
            try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return 0.0; }
        }

        public static string MapCodec(string codec)
        {
            if (string.IsNullOrEmpty(codec)) return "Unknown";
            switch (codec.ToLowerInvariant())
            {
                case "eac3": return "A_EAC3";
                case "ac3": return "A_AC3";
                case "dts": return "A_DTS";
                case "aac": return "A_AAC";
                case "truehd": return "A_TRUEHD";
                case "opus": return "A_OPUS";
                case "vorbis": return "A_VORBIS";
                case "flac": return "A_FLAC";
                case "mp3": return "A_MPEG/L3";
                default:
                    return codec.StartsWith("pcm", StringComparison.OrdinalIgnoreCase) ? "A_PCM" : codec.ToUpperInvariant();
            }
        }

        // ---------------- process helpers ----------------

        public static int Run(string exe, IList<string> args, string workingDirectory, int timeoutMs, out string stdout, out string stderr)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = exe;
            psi.Arguments = BuildWindowsCommandLine(args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            if (!string.IsNullOrEmpty(workingDirectory)) psi.WorkingDirectory = workingDirectory;

            StringBuilder o = new StringBuilder(), e = new StringBuilder();
            using (Process p = Process.Start(psi))
            {
                if (p == null) throw new InvalidOperationException("Failed to start " + exe);
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs ev) { if (ev.Data != null) lock (o) { if (o.Length < 4 * 1024 * 1024) o.AppendLine(ev.Data); } };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev) { if (ev.Data != null) lock (e) { if (e.Length < 64 * 1024) e.AppendLine(ev.Data); } };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    throw new TimeoutException("mpv timed out after " + (timeoutMs / 1000) + " s.");
                }
                p.WaitForExit();
                lock (o) stdout = o.ToString();
                lock (e) stderr = e.ToString();
                return p.ExitCode;
            }
        }

        public static string BuildWindowsCommandLine(IEnumerable<string> args)
        {
            StringBuilder sb = new StringBuilder();
            bool first = true;
            foreach (string arg in args)
            {
                if (!first) sb.Append(' ');
                first = false;
                sb.Append(QuoteWindowsArg(arg));
            }
            return sb.ToString();
        }

        public static string QuoteWindowsArg(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private static string Truncate(string s, int max)
        {
            if (s == null) return string.Empty;
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }
    }
}
