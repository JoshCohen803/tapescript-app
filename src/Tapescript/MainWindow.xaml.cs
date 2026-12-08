using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Tapescript.Services;

namespace Tapescript;

public partial class MainWindow : Window
{
    private readonly Settings _settings = Settings.Load();
    private readonly Updater _updater = new();
    private bool _updateReady;

    // Current session
    private string? _filePath;
    private TimeSpan _clipLength;
    private readonly List<Segment> _segments = [];
    private List<SpeakerTurn> _turns = [];
    private readonly Dictionary<int, string> _names = [];
    private TranscriptFormatter? _formatter;
    private string _generated = ""; // transcript as produced, to detect user edits
    private CancellationTokenSource? _cts;

    private bool _loading = true;

    private static readonly (string Label, string Code)[] Languages =
        [("English", "en"), ("Auto-detect", "auto"), ("Spanish", "es")];

    private static readonly (string Label, int Value)[] SpeakerOptions =
        [("Off", -1), ("Detect automatically", 0), ("2 people", 2), ("3 people", 3), ("4 people", 4), ("5 people", 5)];

    public MainWindow()
    {
        InitializeComponent();

        foreach (var box in new[] { ModelBox, SetModel })
            foreach (var m in Enum.GetValues<ModelChoice>())
                box.Items.Add(new ComboBoxItem { Content = ModelManager.DisplayName(m), Tag = m });
        foreach (var box in new[] { LanguageBox, SetLanguage })
            foreach (var (label, code) in Languages)
                box.Items.Add(new ComboBoxItem { Content = label, Tag = code });
        foreach (var box in new[] { SpeakersBox, SetSpeakers })
        {
            foreach (var (label, value) in SpeakerOptions)
                box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            if (!SpeakerDetector.IsAvailable)
            {
                box.IsEnabled = false;
                box.ToolTip = "Speaker detection isn't included in this build.";
            }
        }

        ApplySessionDefaults();
        LoadSettingsPage();
        VersionText.Text = $"v{_updater.CurrentVersion}";
        if (!_updater.IsInstalled) UpdateButton.IsEnabled = false;
        _loading = false;

        Loaded += async (_, _) => await CheckForUpdatesAsync(quiet: true);
    }

    // =====================================================================
    // File selection
    // =====================================================================

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        e.Handled = true;
        NavigateTo("Transcribe");
        SelectFile(files[0]);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = AudioLoader.FileDialogFilter, Title = "Choose a clip" };
        if (dlg.ShowDialog(this) == true)
            SelectFile(dlg.FileName);
    }

    private void SelectFile(string path)
    {
        if (_cts is not null) return; // busy

        _filePath = null;
        TranscribeButton.IsEnabled = false;
        FileNameText.Text = Path.GetFileName(path);

        if (!AudioLoader.IsSupported(path))
        {
            FileProblem("That file type isn't supported.");
            return;
        }

        try { _clipLength = AudioLoader.GetDuration(path); }
        catch
        {
            FileProblem("Couldn't read this file. It may be damaged or use an unsupported format.");
            return;
        }

        if (_clipLength > AudioLoader.MaxLength + TimeSpan.FromSeconds(1))
        {
            FileProblem($"This clip is {Clock(_clipLength)} long. Clips must be 5 minutes or less.");
            return;
        }

        _filePath = path;
        FileInfoText.Foreground = (Brush)FindResource("TextFillColorSecondaryBrush");
        FileInfoText.Text = $"{Clock(_clipLength)} long · ready";
        TranscribeButton.IsEnabled = true;
        SetState("Ready", null, Clock(_clipLength), "Press Transcribe to start.");
    }

    private void FileProblem(string message)
    {
        FileInfoText.Text = message;
        FileInfoText.Foreground = (Brush)FindResource("LiveBrush");
        SetState("Ready", null, "—", "Open a clip up to 5 minutes long.");
    }

    // =====================================================================
    // Transcription
    // =====================================================================

    private async void Transcribe_Click(object sender, RoutedEventArgs e)
    {
        if (_filePath is null) return;
        if (UserHasEdited && !Confirm("Start over? Your edits to the current transcript will be replaced."))
            return;

        // Reset the session
        _segments.Clear();
        _turns = [];
        _names.Clear();
        _generated = "";
        TranscriptBox.Clear();
        SpeakerCard.Visibility = Visibility.Collapsed;
        SpeakerNamesPanel.Children.Clear();
        _formatter = new TranscriptFormatter(TimestampsBox.IsChecked == true, NameOf);

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true);

        var model = Selected<ModelChoice>(ModelBox, ModelChoice.Balanced);
        var language = Selected(LanguageBox, "en");
        var speakers = SpeakerDetector.IsAvailable ? Selected(SpeakersBox, -1) : -1;
        var vocab = _settings.Vocabulary;
        var file = _filePath;
        var started = DateTime.Now;

        try
        {
            // 1. Model (one-time download)
            SetState("Getting ready", Good, "…", "Loading the speech model.", indeterminate: true);
            var downloadProgress = new Progress<double>(mb =>
                SetState("Downloading model", Good, $"{mb:0} MB", "One-time download for this accuracy level.", indeterminate: true));
            var modelPath = await Task.Run(() => ModelManager.EnsureAsync(model, downloadProgress, ct), ct);

            // 2. Decode audio
            SetState("Reading audio", Good, Clock(_clipLength), "Getting the clip ready.", indeterminate: true);
            using var audio = await Task.Run(() => AudioLoader.Load(file), ct);

            // 3. Who's talking (optional)
            if (speakers >= 0)
            {
                var speakerProgress = new Progress<int>(p =>
                    SetState("Finding speakers", Good, $"{p}%", "Working out who's talking.", value: p));
                var turns = await Task.Run(() => SpeakerDetector.Run(audio.Samples, speakers, speakerProgress, ct), ct);
                int found = turns.Select(t => t.Speaker).Distinct().Count();
                if (found >= 2)
                {
                    _turns = turns;
                    BuildSpeakerNameBoxes(found);
                }
            }

            // 4. Transcribe, streaming lines into the box
            var progress = new Progress<int>(p =>
                SetState("Transcribing", Live, $"{p}%", "You can edit the text while it types.", value: p));
            var segmentSink = new Progress<Segment>(AppendSegment);
            await Task.Run(() => Transcriber.RunAsync(modelPath, audio.Wav, language, vocab, progress, segmentSink, ct), ct);

            var secs = (DateTime.Now - started).TotalSeconds;
            if (_segments.Count == 0)
                SetState("Done", Warn, "0 lines", "No speech was found in this clip.");
            else
                SetState("Done", Good, $"{secs:0} s", SpeakerSummary());
        }
        catch (OperationCanceledException)
        {
            SetState("Stopped", Warn, $"{_segments.Count} lines", "Stopped. The text so far is kept.");
        }
        catch (Exception ex)
        {
            SetState("Error", Live, "!", ex.Message, error: true);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            SaveSrtButton.IsEnabled = _segments.Count > 0;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    /// <summary>
    /// Adds a newly recognized line to the end of the box without moving the
    /// user's cursor or selection, so they can keep editing while it types.
    /// </summary>
    private void AppendSegment(Segment raw)
    {
        var seg = _turns.Count > 0 ? raw with { Speaker = SpeakerDetector.SpeakerAt(_turns, raw.Start, raw.End) } : raw;
        _segments.Add(seg);

        var piece = _formatter!.Piece(seg);
        _generated += piece;

        var box = TranscriptBox;
        bool following = box.CaretIndex >= box.Text.Length && box.SelectionLength == 0 && !box.IsKeyboardFocused;
        int selStart = box.SelectionStart, selLength = box.SelectionLength;

        box.AppendText(piece);

        if (following) box.ScrollToEnd();
        else box.Select(selStart, selLength);
    }

    private string SpeakerSummary() =>
        _turns.Count > 0
            ? $"{_turns.Select(t => t.Speaker).Distinct().Count()} speakers found. Name them above the transcript."
            : "Edit the text, then copy or save it.";

    // =====================================================================
    // Speaker names (this session only)
    // =====================================================================

    private string NameOf(int speaker) =>
        _names.TryGetValue(speaker, out var n) ? n : $"Speaker {speaker}";

    private void BuildSpeakerNameBoxes(int count)
    {
        SpeakerNamesPanel.Children.Clear();
        for (int id = 1; id <= count; id++)
        {
            var box = new TextBox { Width = 170, Text = NameOf(id), Tag = id };
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) CommitName((TextBox)s); };
            box.LostFocus += (s, _) => CommitName((TextBox)s);

            var field = new StackPanel { Margin = new Thickness(0, 0, 12, 4) };
            field.Children.Add(new TextBlock { Text = $"Speaker {id}", Style = (Style)FindResource("FieldHeader") });
            field.Children.Add(box);
            SpeakerNamesPanel.Children.Add(field);
        }
        SpeakerCard.Visibility = Visibility.Visible;
    }

    private void CommitName(TextBox box)
    {
        int id = (int)box.Tag;
        var oldName = NameOf(id);
        var newName = box.Text.Trim().TrimEnd(':');

        if (newName.Length == 0 || newName == oldName)
        {
            box.Text = oldName;
            return;
        }
        if (Enumerable.Range(1, SpeakerNamesPanel.Children.Count).Any(other => other != id && NameOf(other) == newName))
        {
            box.Text = oldName;
            SetState(StatusState.Text, null, StatusBig.Text, $"\"{newName}\" is already used by another speaker.", error: true);
            return;
        }

        _names[id] = newName;
        int caret = TranscriptBox.CaretIndex;
        TranscriptBox.Text = TranscriptFormatter.RenameSpeaker(TranscriptBox.Text, oldName, newName);
        _generated = TranscriptFormatter.RenameSpeaker(_generated, oldName, newName);
        TranscriptBox.CaretIndex = Math.Min(caret, TranscriptBox.Text.Length);
    }

    // =====================================================================
    // Output
    // =====================================================================

    private bool UserHasEdited => TranscriptBox.Text.Length > 0 && TranscriptBox.Text != _generated;

    private void TranscriptBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool has = TranscriptBox.Text.Trim().Length > 0;
        TranscriptEmpty.Visibility = TranscriptBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.IsEnabled = SaveTxtButton.IsEnabled = has;
    }

    private void Timestamps_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _segments.Count == 0) return;

        if (UserHasEdited && !Confirm("Reformatting will undo your edits to the transcript. Continue?"))
        {
            _loading = true;
            TimestampsBox.IsChecked = !TimestampsBox.IsChecked;
            _loading = false;
            return;
        }
        _generated = TranscriptFormatter.Full(_segments, TimestampsBox.IsChecked == true, NameOf);
        TranscriptBox.Text = _generated;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(TranscriptBox.Text);
        StatusHelp.Text = "Copied to the clipboard.";
    }

    private void SaveTxt_Click(object sender, RoutedEventArgs e) =>
        SaveAs("Text file|*.txt", ".txt", TranscriptBox.Text);

    private void SaveSrt_Click(object sender, RoutedEventArgs e) =>
        SaveAs("Captions (SRT)|*.srt", ".srt", TranscriptFormatter.Srt(_segments, NameOf));

    private void SaveAs(string filter, string ext, string content)
    {
        var dlg = new SaveFileDialog
        {
            Filter = filter,
            FileName = Path.GetFileNameWithoutExtension(_filePath ?? "transcript") + ext
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, content);
            StatusHelp.Text = $"Saved {Path.GetFileName(dlg.FileName)}.";
        }
        catch (Exception ex)
        {
            SetState(StatusState.Text, null, StatusBig.Text, "Couldn't save: " + ex.Message, error: true);
        }
    }

    // =====================================================================
    // Navigation
    // =====================================================================

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TranscribePage is null) return;
        var page = (NavList.SelectedItem as ListBoxItem)?.Tag as string;
        TranscribePage.Visibility = page == "Transcribe" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "Settings") ModelsInfo.Text = DescribeModels();
    }

    private void NavigateTo(string page) =>
        NavList.SelectedItem = NavList.Items.Cast<ListBoxItem>().First(i => (string)i.Tag == page);

    // =====================================================================
    // Settings page (changes apply on Save)
    // =====================================================================

    private void LoadSettingsPage()
    {
        bool was = _loading;
        _loading = true;
        SelectByTag(SetModel, _settings.Model);
        SelectByTag(SetLanguage, _settings.Language);
        SelectByTag(SetSpeakers, _settings.Speakers);
        SetVocab.Text = _settings.Vocabulary;
        SetTimestamps.IsChecked = _settings.Timestamps;
        _loading = was;
        ShowSaveBar(false);
    }

    private Settings ReadSettingsPage() => new()
    {
        Model = Selected(SetModel, ModelChoice.Balanced),
        Language = Selected(SetLanguage, "en"),
        Speakers = Selected(SetSpeakers, 0),
        Vocabulary = SetVocab.Text.Trim(),
        Timestamps = SetTimestamps.IsChecked == true
    };

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var draft = ReadSettingsPage();
        bool dirty = draft.Model != _settings.Model || draft.Language != _settings.Language ||
                     draft.Speakers != _settings.Speakers || draft.Vocabulary != _settings.Vocabulary.Trim() ||
                     draft.Timestamps != _settings.Timestamps;
        ShowSaveBar(dirty);
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        var draft = ReadSettingsPage();
        _settings.Model = draft.Model;
        _settings.Language = draft.Language;
        _settings.Speakers = draft.Speakers;
        _settings.Vocabulary = draft.Vocabulary;
        _settings.Timestamps = draft.Timestamps;
        _settings.Save();
        if (_cts is null) ApplySessionDefaults();
        ShowSaveBar(false);
    }

    private void DiscardSettings_Click(object sender, RoutedEventArgs e) => LoadSettingsPage();

    private void ShowSaveBar(bool show)
    {
        if (show == (SaveBar.Visibility == Visibility.Visible)) return;
        SaveBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
            SaveBarShift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(60, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase() });
    }

    private void ApplySessionDefaults()
    {
        bool was = _loading;
        _loading = true;
        SelectByTag(ModelBox, _settings.Model);
        SelectByTag(LanguageBox, _settings.Language);
        SelectByTag(SpeakersBox, SpeakerDetector.IsAvailable ? _settings.Speakers : -1);
        if (_segments.Count == 0) TimestampsBox.IsChecked = _settings.Timestamps;
        _loading = was;
    }

    private void OpenModels_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.Models) { UseShellExecute = true });

    private static string DescribeModels()
    {
        var files = Directory.GetFiles(AppPaths.Models, "*.bin");
        if (files.Length == 0) return "None yet. Each accuracy level downloads the first time you use it.";
        double mb = files.Sum(f => new FileInfo(f).Length) / 1024d / 1024d;
        return $"{files.Length} downloaded, using {mb:0} MB.";
    }

    // =====================================================================
    // Updates
    // =====================================================================

    private async Task CheckForUpdatesAsync(bool quiet)
    {
        try
        {
            UpdateButton.IsEnabled = false;
            var version = await _updater.CheckAsync();
            if (version is not null)
            {
                _updateReady = true;
                UpdateButton.Content = $"Update to {version}";
                UpdateButton.Style = (Style)FindResource("AccentButtonStyle");
            }
            else if (!quiet)
            {
                UpdateButton.Content = "Up to date";
            }
        }
        catch
        {
            if (!quiet) UpdateButton.Content = "Can't check now";
        }
        finally
        {
            UpdateButton.IsEnabled = _updater.IsInstalled;
        }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_updateReady)
        {
            await CheckForUpdatesAsync(quiet: false);
            return;
        }
        if (_cts is not null)
        {
            StatusHelp.Text = "Finish or stop the transcription before updating.";
            return;
        }

        UpdateButton.IsEnabled = false;
        try
        {
            await _updater.DownloadAndRestartAsync(p => Dispatcher.Invoke(() => UpdateButton.Content = $"Downloading {p}%"));
        }
        catch (Exception ex)
        {
            UpdateButton.Content = "Update failed";
            UpdateButton.IsEnabled = true;
            SetState(StatusState.Text, null, StatusBig.Text, "Update failed: " + ex.Message, error: true);
        }
    }

    // =====================================================================
    // Helpers
    // =====================================================================

    private Brush Live => (Brush)FindResource("LiveBrush");
    private Brush Good => (Brush)FindResource("GoodBrush");
    private Brush Warn => (Brush)FindResource("WarnBrush");

    /// <summary>Updates the sidebar status card. A null dot means neutral gray.</summary>
    private void SetState(string state, Brush? dot, string big, string help,
                          bool indeterminate = false, int? value = null, bool error = false)
    {
        StatusState.Text = state;
        StatusDot.Fill = dot ?? (Brush)FindResource("TextFillColorTertiaryBrush");
        StatusBig.Text = big;
        StatusHelp.Text = help;
        StatusHelp.Foreground = error ? Live : (Brush)FindResource("TextFillColorSecondaryBrush");
        Progress.IsIndeterminate = indeterminate;
        if (value is int v) Progress.Value = v;
    }

    private void SetBusy(bool busy)
    {
        TranscribeButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TranscribeButton.IsEnabled = !busy && _filePath is not null;
        ModelBox.IsEnabled = LanguageBox.IsEnabled = TimestampsBox.IsEnabled = !busy;
        SpeakersBox.IsEnabled = !busy && SpeakerDetector.IsAvailable;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
    }

    private bool Confirm(string message) =>
        MessageBox.Show(this, message, "Tapescript", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    private static T Selected<T>(ComboBox box, T fallback) =>
        box.SelectedItem is ComboBoxItem { Tag: T value } ? value : fallback;

    private static void SelectByTag<T>(ComboBox box, T value) =>
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, value)) ?? box.Items[0];

    private static string Clock(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
