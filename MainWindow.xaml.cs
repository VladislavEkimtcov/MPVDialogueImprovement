using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using MPVDialogueImprovement.Audio;
using MPVDialogueImprovement.Compat;
using MPVDialogueImprovement.Engine;
using MPVDialogueImprovement.Mkv;
using MPVDialogueImprovement.Mpv;
using MPVDialogueImprovement.Shell;

namespace MPVDialogueImprovement
{
    public partial class MainWindow : Window
    {
        private string _mpvExe;
        private string _mpvConsole;
        private MkvFileInfo _media;
        private TrackAnalysisResult _result;
        private VerificationResult _lastVerified;
        private bool _busy;
        private bool _suppressEvents;
        private List<string> _videoExtensions;
        private HashSet<string> _supportedExtensions;

        public MainWindow(string initialFile)
        {
            InitializeComponent();
            RefreshMpv();
            RefreshOpenWithIntegrationUi();
            UpdateButtons();
            if (!string.IsNullOrEmpty(initialFile))
            {
                if (File.Exists(initialFile)) LoadMedia(initialFile);
                else TxtStatusBar.Text = "File not found: " + initialFile;
            }
        }

        // ------------------------------------------------------------ mpv

        private void RefreshMpv()
        {
            _mpvExe = MpvLocator.FindMpvExecutable();
            _mpvConsole = MpvLocator.GetConsoleExecutable(_mpvExe);
            if (string.IsNullOrEmpty(_mpvExe))
            {
                TxtMpvStatus.Text = "mpv not found. Install it (e.g. winget install shinchiro.mpv) or click \"Locate mpv...\".";
                TxtMpvStatus.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
            }
            else
            {
                int ch = WindowsAudioProbe.GetDefaultOutputChannels();
                TxtMpvStatus.Text = string.Format(CultureInfo.InvariantCulture, "mpv: {0}   |   Windows output: {1} ch", _mpvExe, ch);
                TxtMpvStatus.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            }
        }

        private void BtnLocateMpv_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Filter = "mpv (mpv.exe)|mpv.exe|Executables (*.exe)|*.exe";
            dlg.Title = "Locate mpv.exe";
            if (dlg.ShowDialog(this) == true)
            {
                MpvLocator.SaveUserChoice(dlg.FileName);
                RefreshMpv();
                UpdateButtons();
            }
        }

        // ------------------------------------------------------------ Open with

        private void RefreshOpenWithIntegrationUi()
        {
            OpenWithStatus status = OpenWithIntegration.GetStatus();
            _videoExtensions = status.TargetVideoExtensions;
            _supportedExtensions = new HashSet<string>(_videoExtensions, StringComparer.OrdinalIgnoreCase);
            _supportedExtensions.Add(".mkv");
            _supportedExtensions.Add(".mka");
            _supportedExtensions.Add(".webm");
            _suppressEvents = true;
            try
            {
                ChkOpenWithIntegration.IsChecked = status.IsIntegrated;
                if (!status.IsIntegrated)
                {
                    BtnUpdateOpenWithPath.Visibility = Visibility.Collapsed;
                    TxtOpenWithStatus.Text = string.Format(CultureInfo.InvariantCulture, "Off ({0} video formats)", status.TargetVideoExtensions.Count);
                    TxtOpenWithStatus.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                }
                else if (!status.MatchesCurrentExe)
                {
                    BtnUpdateOpenWithPath.Content = "Update Path";
                    BtnUpdateOpenWithPath.Visibility = Visibility.Visible;
                    TxtOpenWithStatus.Text = "Linked to another MPVDialogueImprovement.exe path";
                    TxtOpenWithStatus.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                }
                else if (status.RegisteredExtensionCount < status.TargetVideoExtensions.Count)
                {
                    BtnUpdateOpenWithPath.Content = "Sync Formats";
                    BtnUpdateOpenWithPath.Visibility = Visibility.Visible;
                    TxtOpenWithStatus.Text = string.Format(CultureInfo.InvariantCulture, "Enabled ({0}/{1} formats)", status.RegisteredExtensionCount, status.TargetVideoExtensions.Count);
                    TxtOpenWithStatus.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                }
                else
                {
                    BtnUpdateOpenWithPath.Visibility = Visibility.Collapsed;
                    TxtOpenWithStatus.Text = string.Format(CultureInfo.InvariantCulture, "Enabled ({0} formats)", status.TargetVideoExtensions.Count);
                    TxtOpenWithStatus.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
                }
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        private void ChkOpenWithIntegration_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized || _suppressEvents) return;
            try
            {
                if (ChkOpenWithIntegration.IsChecked == true)
                {
                    int n = OpenWithIntegration.IntegrateCurrentApp();
                    TxtStatusBar.Text = string.Format(CultureInfo.InvariantCulture, "Added MPV Dialogue Improvement to \"Open with\" for {0} video file types.", n);
                }
                else
                {
                    OpenWithIntegration.RemoveCurrentAppIntegration();
                    TxtStatusBar.Text = "Removed MPV Dialogue Improvement from \"Open with\".";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Windows Integration Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            RefreshOpenWithIntegrationUi();
        }

        private void BtnUpdateOpenWithPath_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int n = OpenWithIntegration.IntegrateCurrentApp();
                TxtStatusBar.Text = string.Format(CultureInfo.InvariantCulture, "Updated \"Open with\" registration for {0} video file types.", n);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Windows Integration Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            RefreshOpenWithIntegrationUi();
        }

        // ------------------------------------------------------------ loading media

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            string[] files = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
            if (files != null && files.Length > 0 && IsSupported(files[0]))
            {
                e.Effects = DragDropEffects.Copy;
                DropZoneBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 136, 0));
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void Window_DragLeave(object sender, DragEventArgs e)
        {
            DropZoneBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            DropZoneBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));
            if (_busy || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0 && File.Exists(files[0])) LoadMedia(files[0]);
        }

        private bool IsSupported(string path)
        {
            string ext = Path.GetExtension(path ?? string.Empty);
            if (string.IsNullOrEmpty(ext)) return false;
            if (_supportedExtensions != null && _supportedExtensions.Contains(ext)) return true;
            string[] common = { ".mkv", ".mka", ".webm", ".mp4", ".m4v", ".avi", ".mov", ".ts", ".m2ts", ".wmv" };
            return Array.IndexOf(common, ext.ToLowerInvariant()) >= 0;
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            StringBuilder pat = new StringBuilder();
            List<string> exts = _videoExtensions ?? new List<string>(new string[] { ".mkv", ".mp4", ".avi", ".mov" });
            foreach (string x in exts) { if (pat.Length > 0) pat.Append(';'); pat.Append('*').Append(x); }
            dlg.Filter = "Video files|" + pat + "|All files (*.*)|*.*";
            dlg.Title = "Select a video";
            if (dlg.ShowDialog(this) == true) LoadMedia(dlg.FileName);
        }

        private void LoadMedia(string path)
        {
            DiscardResult();
            _media = null;
            LstTracks.ItemsSource = null;
            TxtDropTitle.Text = Path.GetFileName(path);
            TxtFileDetails.Text = path;
            SetBusy(true, "Inspecting container and audio tracks...");
            string mpv = _mpvConsole;
            Task.Factory.StartNew<MkvFileInfo>(delegate { return AnalysisSession.InspectMedia(mpv, path); })
                .ContinueWith(delegate(Task<MkvFileInfo> t)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        SetBusy(false, null);
                        if (t.IsFaulted)
                        {
                            ShowError("Could not read this file", t.Exception);
                            return;
                        }
                        _media = t.Result;
                        double gb = _media.FileSizeBytes / (1024.0 * 1024.0 * 1024.0);
                        TxtFileDetails.Text = string.Format(CultureInfo.InvariantCulture, "Duration {0}  |  {1:0.00} GB  |  {2}",
                            _media.DurationSeconds > 0 ? CompatHelpers.FormatDuration(_media.DurationSeconds) : "unknown", gb,
                            _media.IsMatroska ? "Matroska (native parser)" : "read via mpv");
                        LstTracks.ItemsSource = _media.AudioTracks;
                        TxtTrackCount.Text = _media.AudioTracks.Count + " audio track(s)";
                        int def = 0;
                        for (int i = 0; i < _media.AudioTracks.Count; i++) if (_media.AudioTracks[i].IsDefault) { def = i; break; }
                        if (_media.AudioTracks.Count > 0) LstTracks.SelectedIndex = def;
                        TxtStatusBar.Text = _media.AudioTracks.Count > 0 ? "Pick the audio track, then click Analyze." : "No audio tracks found.";
                        UpdateButtons();
                    }));
                });
        }

        private void LstTracks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsInitialized) return;
            DiscardResult();
            UpdateButtons();
        }

        private void Settings_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!IsInitialized || _result == null) return;
            DiscardResult();
            TxtStatusBar.Text = "Settings changed: click Analyze again.";
            UpdateButtons();
        }

        // ------------------------------------------------------------ analysis

        private OutputLayout SelectedOutput()
        {
            ComboBoxItem it = CmbOutput.SelectedItem as ComboBoxItem;
            string tag = it != null ? it.Tag as string : "Auto";
            if (tag == "Stereo") return OutputLayout.Stereo;
            if (tag == "Surround51") return OutputLayout.Surround51;
            return WindowsAudioProbe.GetDefaultOutputChannels() >= 6 ? OutputLayout.Surround51 : OutputLayout.Stereo;
        }

        private double SelectedTarget()
        {
            ComboBoxItem it = CmbTarget.SelectedItem as ComboBoxItem;
            string tag = it != null ? it.Tag as string : "-24";
            double v;
            return double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        private void BtnAnalyze_Click(object sender, RoutedEventArgs e)
        {
            MkvAudioTrack track = LstTracks.SelectedItem as MkvAudioTrack;
            if (_media == null || track == null || _mpvConsole == null) return;
            DiscardResult();
            MkvFileInfo media = _media;
            OutputLayout output = SelectedOutput();
            double target = SelectedTarget();
            string mpv = _mpvConsole;
            SetBusy(true, "Analyzing...");
            Task.Factory.StartNew<TrackAnalysisResult>(delegate
            {
                return AnalysisSession.Analyze(mpv, media, track, output, target, Status);
            }).ContinueWith(delegate(Task<TrackAnalysisResult> t)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    SetBusy(false, null);
                    if (t.IsFaulted)
                    {
                        ShowError("Analysis failed", t.Exception);
                        return;
                    }
                    _result = t.Result;
                    _lastVerified = _result.Processed;
                    ShowOptions();
                    ShowResults();
                    if (_result.RecommendedPlan.HeavyDrcViaGainTrack && !AnalysisSession.IsGainTrackReady(_result))
                    {
                        AnalysisSession.StartGainTrackPrescan(_result);
                        StartPrescanTimer();
                    }
                    TxtStatusBar.Text = string.Format(CultureInfo.InvariantCulture,
                        "Analyzed {0:0} s of audio in {1} windows. Recommended fixes are selected; click Play in mpv.",
                        _result.SampleSeconds, _result.SampleWindows);
                }));
            });
        }

        private void ShowOptions()
        {
            _suppressEvents = true;
            try
            {
                CheckBox[] boxes = { ChkOpt1, ChkOpt2, ChkOpt3 };
                TextBlock[] titles = { TxtOpt1Title, TxtOpt2Title, TxtOpt3Title };
                TextBlock[] reasons = { TxtOpt1Reason, TxtOpt2Reason, TxtOpt3Reason };
                TextBlock[] preds = { TxtOpt1Prediction, TxtOpt2Prediction, TxtOpt3Prediction };
                for (int i = 0; i < 3; i++)
                {
                    OptionSuggestion o = _result != null && i < _result.Options.Count ? _result.Options[i] : null;
                    if (o == null)
                    {
                        boxes[i].IsChecked = false;
                        boxes[i].IsEnabled = false;
                        reasons[i].Text = i == 0 ? "Analyze a track to find out." : string.Empty;
                        preds[i].Text = string.Empty;
                        continue;
                    }
                    titles[i].Text = string.Format(CultureInfo.InvariantCulture, "#{0}  {1}{2}", o.Rank, o.Title, o.Recommended ? "   (recommended)" : (o.Available ? string.Empty : "   (not available)"));
                    titles[i].Foreground = o.Available ? new SolidColorBrush(Color.FromRgb(226, 232, 240)) : new SolidColorBrush(Color.FromRgb(100, 116, 139));
                    reasons[i].Text = o.Reason ?? string.Empty;
                    preds[i].Text = o.Prediction ?? string.Empty;
                    boxes[i].IsEnabled = o.Available;
                    boxes[i].IsChecked = o.Available && o.Recommended;
                }
                TxtOptionsNote.Text = _result == null ? string.Empty : "Output: " + (_result.Output == OutputLayout.Stereo ? "stereo" : "5.1");
            }
            finally
            {
                _suppressEvents = false;
            }
            UpdateButtons();
        }

        private ProcessingPlan PlanFromUi()
        {
            ProcessingPlan p = _result.RecommendedPlan.Clone();
            p.UseHeavyDrc = ChkOpt1.IsChecked == true && _result.Options[0].Available;
            p.UseSmartDownmix = ChkOpt2.IsChecked == true && _result.Options[1].Available;
            p.UseSmartCompression = ChkOpt3.IsChecked == true && _result.Options[2].Available;
            return p;
        }

        private static bool SameSelection(ProcessingPlan a, ProcessingPlan b)
        {
            return a != null && b != null && a.UseHeavyDrc == b.UseHeavyDrc && a.UseSmartDownmix == b.UseSmartDownmix && a.UseSmartCompression == b.UseSmartCompression;
        }

        private void Option_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized || _suppressEvents || _result == null) return;
            bool fresh = _lastVerified != null && SameSelection(_lastVerified.Plan, PlanFromUi());
            TxtAfterHeader.Text = fresh ? "AFTER (measured through mpv)" : "AFTER (selection changed: Re-measure or just Play)";
            TxtAfterHeader.Foreground = fresh ? new SolidColorBrush(Color.FromRgb(74, 222, 128)) : new SolidColorBrush(Color.FromRgb(251, 191, 36));
        }

        private void BtnReverify_Click(object sender, RoutedEventArgs e)
        {
            if (_result == null) return;
            ProcessingPlan plan = PlanFromUi();
            RunVerified(plan, null);
        }

        /// <summary>Re-measures the plan if the selection differs from the last measured one, then runs the continuation.</summary>
        private void RunVerified(ProcessingPlan plan, Action<ProcessingPlan> then)
        {
            if (_lastVerified != null && SameSelection(_lastVerified.Plan, plan))
            {
                if (then != null) then(_lastVerified.Plan);
                else ShowResults();
                return;
            }
            TrackAnalysisResult r = _result;
            string mpv = _mpvConsole;
            SetBusy(true, "Measuring the selected fixes...");
            Task.Factory.StartNew<VerificationResult>(delegate { return AnalysisSession.Verify(mpv, r, plan, Status); })
                .ContinueWith(delegate(Task<VerificationResult> t)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        SetBusy(false, null);
                        if (t.IsFaulted)
                        {
                            ShowError("Measurement failed", t.Exception);
                            return;
                        }
                        _lastVerified = t.Result;
                        ShowResults();
                        if (then != null) then(_lastVerified.Plan);
                        else TxtStatusBar.Text = "Measured: " + _lastVerified.Plan.Describe();
                    }));
                });
        }

        private void BtnPlay_Click(object sender, RoutedEventArgs e)
        {
            if (_result == null || _mpvExe == null) return;
            RunVerified(PlanFromUi(), delegate(ProcessingPlan plan) { PrepareAnd(plan, true); });
        }

        private void BtnCopyCmd_Click(object sender, RoutedEventArgs e)
        {
            if (_result == null || _mpvExe == null) return;
            RunVerified(PlanFromUi(), delegate(ProcessingPlan plan) { PrepareAnd(plan, false); });
        }

        private System.Windows.Threading.DispatcherTimer _prescanTimer;

        private void StartPrescanTimer()
        {
            if (_prescanTimer == null)
            {
                _prescanTimer = new System.Windows.Threading.DispatcherTimer();
                _prescanTimer.Interval = TimeSpan.FromSeconds(2);
                _prescanTimer.Tick += delegate
                {
                    if (_result == null) { _prescanTimer.Stop(); return; }
                    double p = AnalysisSession.GainTrackPrescanProgress(_result);
                    if (p < 0)
                    {
                        TxtOptionsNote.Text = AnalysisSession.IsGainTrackReady(_result) ? "Night-mode data ready" : string.Empty;
                        _prescanTimer.Stop();
                    }
                    else
                    {
                        TxtOptionsNote.Text = string.Format(CultureInfo.InvariantCulture, "Reading night-mode data in background: {0:0}%", p * 100);
                    }
                };
            }
            _prescanTimer.Start();
        }

        private void PrepareAnd(ProcessingPlan plan, bool launch)
        {
            if (plan.HeavyDrcViaGainTrack && !AnalysisSession.IsGainTrackReady(_result))
            {
                double p = Math.Max(0, AnalysisSession.GainTrackPrescanProgress(_result));
                MessageBoxResult ans = MessageBox.Show(this,
                    string.Format(CultureInfo.InvariantCulture,
                        "The heavy night-mode data for this file is still being read ({0:0}% done; it is cached afterwards).\n\n" +
                        "Yes: play now using the stream's standard Dolby DRC instead (the other fixes stay on).\n" +
                        "No: wait until the heavy night mode is ready.", p * 100),
                    "Night mode not ready yet", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (ans == MessageBoxResult.Cancel) return;
                if (ans == MessageBoxResult.Yes)
                {
                    plan = plan.Clone();
                    plan.DrcMode = DolbyDrcMode.Line;
                }
            }
            TrackAnalysisResult r = _result;
            string exe = _mpvExe;
            SetBusy(true, "Preparing mpv...");
            string workDir = null;
            Task.Factory.StartNew<List<string>>(delegate { return AnalysisSession.PreparePlayback(r, plan, Status, out workDir); })
                .ContinueWith(delegate(Task<List<string>> t)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        SetBusy(false, null);
                        if (t.IsFaulted)
                        {
                            ShowError("Could not prepare playback", t.Exception);
                            return;
                        }
                        int aid = r.File.IsMatroska ? r.Track.AudioIndex + 1 : (int)r.Track.TrackNumber;
                        if (launch)
                        {
                            try
                            {
                                MpvRunner.LaunchPlayback(exe, r.File.FilePath, aid, t.Result, workDir);
                                TxtStatusBar.Text = "Playing in mpv: " + plan.Describe();
                            }
                            catch (Exception ex)
                            {
                                ShowError("Could not start mpv", ex);
                            }
                        }
                        else
                        {
                            string cmd = MpvRunner.BuildDisplayCommand(exe, r.File.FilePath, aid, t.Result, workDir);
                            Clipboard.SetText(cmd);
                            TxtStatusBar.Text = "mpv command copied to the clipboard.";
                            TxtDetails.Text = cmd + "\n\n" + TxtDetails.Text;
                        }
                    }));
                });
        }

        // ------------------------------------------------------------ rendering results

        private void ShowResults()
        {
            if (_result == null) return;
            LoudnessSummary b = _result.Baseline.Loudness;
            VerificationResult v = _lastVerified ?? _result.Processed;
            LoudnessSummary a = v.Loudness;
            TxtBefore.Text = FormatStats(b, _result.Baseline.PredictedDbr);
            TxtAfter.Text = FormatStats(a, v.PredictedDbr);
            TxtAfterHeader.Text = "AFTER (measured through mpv)";
            TxtAfterHeader.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));

            DialogueAnalysis s = _result.Source;
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture, "Track: {0}\n", _result.Track.DisplayLabel);
            sb.AppendFormat(CultureInfo.InvariantCulture, "Sample: {0:0} s in {1} windows. Dialogue source: {2}, dialogue in {3:0}% of the sample. Layout check: {4}\n",
                s.AnalyzedSeconds, s.WindowCount, DescribeSource(s.Source), s.DialoguePercent, s.ChannelCheckNote);
            sb.AppendFormat(CultureInfo.InvariantCulture, "Source mix: {0:0.0} LUFS integrated, dialogue {1:0.0} LUFS, loudness range {2:0.0} LU, low-end masking p90 {3:+0.0;-0.0} dB{4}\n",
                s.Loudness.IntegratedLufs, s.Loudness.DialogueLufs, s.Loudness.LoudnessRangeLu, s.LowEndMaskingP90Db,
                s.HasCenter && s.LfeIndex >= 0 ? string.Format(CultureInfo.InvariantCulture, ", LFE {0:0.0} dB re centre", s.LfeRelativeToCenterDb) : string.Empty);
            sb.AppendFormat("Dolby metadata: {0}\n", _result.Dolby == null ? "n/a (not AC-3/E-AC-3)" : _result.Dolby.Describe());
            sb.AppendFormat("Applied: {0}\n", v.Plan.Describe());
            string graph = MpvFilterBuilder.BuildGraph(v.Plan);
            if (graph != null) sb.AppendFormat("mpv filter graph: {0}\n", graph);
            if (v.Plan.LineDrc) sb.Append("mpv decoder option: --ad-lavc-ac3drc=1\n");
            if (v.Plan.HeavyDrcViaDecoder) sb.Append("mpv decoder option: --ad-lavc-o=heavy_compr=1\n");
            TxtDetails.Text = sb.ToString();
        }

        private static string DescribeSource(DialogueSource s)
        {
            if (s == DialogueSource.CenterChannel) return "centre channel";
            if (s == DialogueSource.MidSide) return "stereo mid/side";
            return "mono";
        }

        private static string FormatStats(LoudnessSummary l, DbrStats d)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "Dialogue level:     {0,6:0.0} LUFS\n" +
                "Overall loudness:   {1,6:0.0} LUFS\n" +
                "Loudness range:     {2,6:0.0} LU\n" +
                "Loudest vs dialog:  {3,6:+0.0;-0.0} LU\n" +
                "Time >dialog+6 LU:  {4,6:0} s/hour\n" +
                "Time >dialog+10 LU: {5,6:0} s/hour\n" +
                "True peak:          {6,6:0.0} dBTP\n" +
                "Buried dialogue:    {7,6:0.0} %{8}",
                l.DialogueLufs, l.IntegratedLufs, l.LoudnessRangeLu, l.PeakOverDialogueLu,
                l.Excursion6SecPerHour, l.Excursion10SecPerHour, l.TruePeakDbtp,
                d != null ? d.BuriedPercent : double.NaN, d != null ? "  (est.)" : string.Empty);
        }

        // ------------------------------------------------------------ plumbing

        private void Status(string msg)
        {
            Dispatcher.BeginInvoke(new Action(delegate { TxtStatusBar.Text = msg; }));
        }

        private void SetBusy(bool busy, string status)
        {
            _busy = busy;
            if (!string.IsNullOrEmpty(status)) TxtStatusBar.Text = status;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            if (!IsInitialized) return;
            bool haveMpv = !string.IsNullOrEmpty(_mpvExe);
            bool haveTrack = _media != null && LstTracks.SelectedItem is MkvAudioTrack;
            BtnBrowse.IsEnabled = !_busy;
            BtnLocateMpv.IsEnabled = !_busy;
            LstTracks.IsEnabled = !_busy;
            CmbOutput.IsEnabled = !_busy;
            CmbTarget.IsEnabled = !_busy;
            ChkOpenWithIntegration.IsEnabled = !_busy;
            BtnAnalyze.IsEnabled = !_busy && haveMpv && haveTrack;
            bool haveResult = _result != null;
            BtnReverify.IsEnabled = !_busy && haveResult;
            BtnPlay.IsEnabled = !_busy && haveResult;
            BtnCopyCmd.IsEnabled = !_busy && haveResult;
            ProgressWork.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private void DiscardResult()
        {
            if (_result != null) AnalysisSession.Cleanup(_result);
            _result = null;
            _lastVerified = null;
            if (!IsInitialized) return;
            ShowOptions();
            TxtBefore.Text = "-";
            TxtAfter.Text = "-";
        }

        private void ShowError(string title, Exception ex)
        {
            Exception e = ex is AggregateException ? ((AggregateException)ex).GetBaseException() : ex;
            string msg = e != null ? e.Message : "Unknown error";
            TxtStatusBar.Text = title + ": " + msg;
            MessageBox.Show(this, msg, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            if (_result != null) AnalysisSession.Cleanup(_result);
        }
    }
}
