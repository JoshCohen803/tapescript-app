using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Tapescript.Services;
using Tapescript.ViewModels;

namespace Tapescript;

public partial class MainWindow : Window
{
    private readonly Settings _settings = Settings.Load();
    private readonly Updater _updater = new();
    private bool _updateReady;

    // Open transcript + the one being transcribed (same while busy)
    private TranscriptSession? _session;
    private TranscriptSession? _active;
    private List<SpeakerTurn> _turns = [];

    // Batch queue
    private readonly ObservableCollection<QueueItem> _queue = [];
    private CancellationTokenSource? _cts;
    private bool Busy => _cts is not null;

    // Playback
    private readonly AudioPlayer _player = new();
    private readonly DispatcherTimer _playTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private LineVM? _currentLine;

    // Autosave
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };

    // Settings page drafts
    private ObservableCollection<CorrectionVM> _draftCorrections = [];
    private ObservableCollection<string> _draftRegulars = [];
    private List<TranscriptDoc> _allHistory = [];

    // Tray + mini
    private readonly TrayIcon _tray;
    private MiniWindow? _mini;
    private bool _quitting;
    private bool _toldAboutTray;

    private bool _loading = true;

    /// <summary>Names offered in the speaker boxes.</summary>
    public ObservableCollection<string> RegularNames { get; } = [];

    private static readonly (string Label, string Code)[] Languages =
        [("English", "en"), ("Auto-detect", "auto"), ("Spanish", "es")];

    private static readonly (string Label, int Value)[] SpeakerOptions =
        [("Off", -1), ("Detect automatically", 0), ("2 people", 2), ("3 people", 3), ("4 people", 4), ("5 people", 5)];

    public MainWindow()
    {
        InitializeComponent();
        Application.Current.ShutdownMode = ShutdownMode.OnMainWindowClose;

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

        foreach (var n in _settings.RegularNames) RegularNames.Add(n);
        QueueList.ItemsSource = _queue;
        _queue.CollectionChanged += (_, _) => UpdateQueueUI();

        ApplySessionDefaults();
        TimestampsBox.IsChecked = _settings.Timestamps;
        LoadSettingsPage();
        ShowSession(null);
        UpdateQueueUI();

        VersionText.Text = $"v{_updater.CurrentVersion}";
        if (!_updater.IsInstalled) UpdateButton.IsEnabled = false;

        _playTimer.Tick += (_, _) => PlayerTick();
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveSessionNow(); };

        _tray = new TrayIcon(ShowMain, ShowMini, Quit);
        _loading = false;

        Loaded += async (_, _) => await CheckForUpdatesAsync(quiet: true);
    }

    // =====================================================================
    // Adding clips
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
        AddFiles(files, autoStart: false);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = AudioLoader.FileDialogFilter, Title = "Choose clips", Multiselect = true };
        if (dlg.ShowDialog(this) == true)
            AddFiles(dlg.FileNames, autoStart: false);
    }

    /// <summary>Adds files to the queue. From the mini window they start right away.</summary>
    public void AddFiles(IEnumerable<string> paths, bool autoStart)
    {
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) continue;
            if (_queue.Any(q => q.Path == path && q.State == QueueState.Waiting)) continue;

            if (!AudioLoader.IsSupported(path))
            {
                _queue.Add(new QueueItem(path, TimeSpan.Zero) { State = QueueState.Failed, Status = "File type not supported" });
                continue;
            }

            TimeSpan length;
            try { length = AudioLoader.GetDuration(path); }
            catch
            {
                _queue.Add(new QueueItem(path, TimeSpan.Zero) { State = QueueState.Failed, Status = "Can't read this file" });
                continue;
            }

            if (length > AudioLoader.MaxLength + TimeSpan.FromSeconds(1))
                _queue.Add(new QueueItem(path, length) { State = QueueState.Failed, Status = "Over 30 minutes" });
            else
                _queue.Add(new QueueItem(path, length));
        }

        int waiting = _queue.Count(q => q.State == QueueState.Waiting);
        if (autoStart && !Busy && waiting > 0) StartQueue();
        else if (!Busy && waiting > 0)
            SetState("Ready", null, waiting == 1 ? Clock(_queue.First(q => q.State == QueueState.Waiting).Length) : $"{waiting}",
                     waiting == 1 ? "Press Transcribe to start." : $"{waiting} clips ready. Press Transcribe to start.");
    }

    private void UpdateQueueUI()
    {
        int waiting = _queue.Count(q => q.State == QueueState.Waiting);
        QueueCard.Visibility = _queue.Count >= 2 || _queue.Any(q => q.State == QueueState.Failed)
            ? Visibility.Visible : Visibility.Collapsed;
        ClearQueueButton.Visibility = _queue.Any(q => q.State is QueueState.Done or QueueState.Failed)
            ? Visibility.Visible : Visibility.Collapsed;
        TranscribeButton.IsEnabled = !Busy && waiting > 0;
        TranscribeLabel.Text = waiting > 1 ? $"Transcribe {waiting} clips" : "Transcribe";
        if (_session is null || _session.Lines.Count == 0) UpdateOutputButtons();
    }

    private void RemoveQueueItem_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is QueueItem item && item.CanRemove) _queue.Remove(item);
    }

    private void ClearQueue_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _queue.Where(q => q.State is QueueState.Done or QueueState.Failed).ToList())
            _queue.Remove(item);
    }

    private void OpenQueueItem_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not QueueItem { DocId: { } id }) return;
        OpenFromHistory(id);
    }

    // =====================================================================
    // Transcribing (queue)
    // =====================================================================

    private void Transcribe_Click(object sender, RoutedEventArgs e) => StartQueue();

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private async void StartQueue()
    {
        if (Busy) return;
        _cts = new CancellationTokenSource();
        SetBusy(true);

        int total = _queue.Count(q => q.State == QueueState.Waiting);
        int n = 0, done = 0;
        try
        {
            while (!_cts.IsCancellationRequested && _queue.FirstOrDefault(q => q.State == QueueState.Waiting) is { } item)
            {
                n++;
                if (await ProcessAsync(item, n, Math.Max(total, n), _cts.Token)) done++;
            }
        }
        finally
        {
            bool stopped = _cts.IsCancellationRequested;
            _cts.Dispose();
            _cts = null;
            _active = null;
            SetBusy(false);
            UpdateQueueUI();

            if (n > 1 && !stopped)
                SetState("Done", Good, $"{done}/{n}", $"Finished {done} of {n} clips. Open any of them from the list or History.");
            if (!IsVisible || WindowState == WindowState.Minimized)
                _tray.Notify("Tapescript", stopped ? "Transcription stopped." : $"Finished {done} clip{(done == 1 ? "" : "s")}.");
        }
    }

    /// <returns>True when the clip finished.</returns>
    private async Task<bool> ProcessAsync(QueueItem item, int n, int total, CancellationToken ct)
    {
        var model = Selected(ModelBox, ModelChoice.Balanced);
        var language = Selected(LanguageBox, "en");
        var speakers = SpeakerDetector.IsAvailable ? Selected(SpeakersBox, -1) : -1;
        var vocab = _settings.Vocabulary;
        string of = total > 1 ? $"Clip {n} of {total}. " : "";

        var session = new TranscriptSession
        {
            FileName = item.FileName,
            SourcePath = item.Path,
            Duration = item.Length,
            Model = ModelManager.DisplayName(model)
        };
        _active = session;
        _turns = [];
        ShowSession(session);

        item.State = QueueState.Working;
        item.DocId = session.Id;
        item.Status = "Starting…";
        var started = DateTime.Now;

        try
        {
            SetState("Getting ready", Good, "…", of + "Loading the speech model.", indeterminate: true);
            var downloadProgress = new Progress<double>(mb =>
                SetState("Downloading model", Good, $"{mb:0} MB", of + "One-time download for this accuracy level.", indeterminate: true));
            var modelPath = await Task.Run(() => ModelManager.EnsureAsync(model, downloadProgress, ct), ct);

            SetState("Reading audio", Good, Clock(item.Length), of + "Getting the clip ready.", indeterminate: true);
            item.Status = "Reading audio";
            using var audio = await Task.Run(() => AudioLoader.Load(item.Path), ct);

            if (speakers >= 0)
            {
                item.Status = "Finding speakers";
                var speakerProgress = new Progress<int>(p =>
                    SetState("Finding speakers", Good, $"{p}%", of + "Working out who's talking.", value: p));
                var turns = await Task.Run(() => SpeakerDetector.Run(audio.Samples, speakers, speakerProgress, ct), ct);
                int found = turns.Select(t => t.Speaker).Distinct().Count();
                if (found >= 2)
                {
                    _turns = turns;
                    session.SetSpeakerCount(found);
                }
            }

            var progress = new Progress<int>(p =>
            {
                SetState("Transcribing", Live, $"{p}%", of + "You can edit lines while it types.", value: p);
                item.Status = $"Transcribing {p}%";
            });
            var sink = new Progress<Segment>(AppendSegment);
            await Task.Run(() => Transcriber.RunAsync(modelPath, audio.Wav, language, vocab, progress, sink, ct), ct);

            var secs = (DateTime.Now - started).TotalSeconds;
            SaveSessionNow(session);
            item.State = QueueState.Done;
            item.Status = session.Lines.Count == 0 ? "No speech found" : $"Done in {secs:0} s";
            if (session.Lines.Count == 0)
                SetState("Done", Warn, "0 lines", of + "No speech was found in this clip.");
            else
                SetState("Done", Good, $"{secs:0} s", of + (session.HasSpeakers
                    ? $"{session.Speakers.Count} speakers found. Name them above the transcript."
                    : "Saved to History. Edit, copy or export it."));
            return true;
        }
        catch (OperationCanceledException)
        {
            if (session.Lines.Count > 0)
            {
                SaveSessionNow(session);
                item.State = QueueState.Done;
                item.Status = "Stopped early";
            }
            else
            {
                item.State = QueueState.Waiting;
                item.Status = "Waiting";
            }
            SetState("Stopped", Warn, $"{session.Lines.Count} lines", "Stopped. The text so far is kept.");
            return false;
        }
        catch (Exception ex)
        {
            item.State = QueueState.Failed;
            item.Status = "Failed";
            SetState("Error", Live, "!", $"{item.FileName}: {ex.Message}", error: true);
            return false;
        }
    }

    /// <summary>Adds a newly recognized line to the end of the box. The cursor is never moved.</summary>
    private void AppendSegment(Segment raw)
    {
        var s = _active;
        if (s is null) return;

        var text = TextCleanup.Apply(raw.Text, CurrentCorrections, _settings.RemoveFillers);
        if (text.Length == 0) return;

        int speaker = _turns.Count > 0 ? SpeakerDetector.SpeakerAt(_turns, raw.Start, raw.End) : 0;
        var line = new LineVM(raw.Start, raw.End, text, speaker);
        s.Lines.Add(line);

        if (!ReferenceEquals(s, _session)) return;
        AppendToDocument(line);
        bool following = !Transcript.IsKeyboardFocusWithin && !_player.IsPlaying;
        if (following) Transcript.ScrollToEnd();
    }

    private IEnumerable<Correction> CurrentCorrections => _settings.Corrections;

    // =====================================================================
    // The open transcript (one editable box)
    // =====================================================================

    /// <summary>Remembers which speaker a paragraph belongs to.</summary>
    private sealed class ParaInfo
    {
        public int Speaker;
    }

    private int _building; // >0 while the app (not the user) changes the box
    private LineVM? _lastAppended;

    private bool ShowTimes => TimestampsBox.IsChecked == true;

    private void ShowSession(TranscriptSession? s)
    {
        StopPlayback();
        _player.Close();

        if (_session is not null)
        {
            SaveSessionNow();
            _session.Changed -= ScheduleSave;
            _session.PropertyChanged -= Session_PropertyChanged;
            _session.Speakers.CollectionChanged -= Speakers_CollectionChanged;
            foreach (var sp in _session.Speakers) sp.PropertyChanged -= Speaker_PropertyChanged;
        }

        _session = s;
        SpeakerNames.ItemsSource = s?.Speakers;
        _searchFrom = null;
        SearchBox.Text = "";

        if (s is not null)
        {
            s.Changed += ScheduleSave;
            s.PropertyChanged += Session_PropertyChanged;
            s.Speakers.CollectionChanged += Speakers_CollectionChanged;
            foreach (var sp in s.Speakers) sp.PropertyChanged += Speaker_PropertyChanged;
            TranscriptTitle.Text = s.FileName;
            TranscriptDetails.Text = $"{Clock(s.Duration)} long · {s.Model} · {s.CreatedAt:MMM d, h:mm tt}";
        }
        else
        {
            TranscriptTitle.Text = "Transcript";
            TranscriptDetails.Text = "";
        }
        RebuildDocument();
        UpdateSpeakersButton();
        UpdateOutputButtons();
        PlayerTime.Text = "0:00";
    }

    private void RebuildDocument()
    {
        _building++;
        try
        {
            Transcript.Document.Blocks.Clear();
            _lastAppended = null;
            if (_session is not null)
                foreach (var line in _session.Lines.Where(l => l.Text.Trim().Length > 0))
                    AppendToDocument(line);
        }
        finally { _building--; }
        UpdateOutputButtons();
    }

    /// <summary>
    /// Adds a line as a Run tagged with its LineVM. A new paragraph starts when the
    /// speaker changes, or (without speakers) after a pause or every few lines.
    /// </summary>
    private void AppendToDocument(LineVM line)
    {
        if (_session is null) return;
        _building++;
        try
        {
            var doc = Transcript.Document;
            var last = doc.Blocks.LastBlock as Paragraph;
            bool speakers = _session.HasSpeakers;
            int linesInLast = last?.Inlines.OfType<Run>().Count(r => r.Tag is LineVM) ?? 0;

            bool newPara = last is null || _lastAppended is null || last.Tag is not ParaInfo info
                || (speakers ? line.Speaker != info.Speaker
                             : (line.Start - _lastAppended.End).TotalSeconds > 2.5 || linesInLast >= 8);

            var para = last!;
            if (newPara)
            {
                para = new Paragraph { Margin = new Thickness(0, 0, 0, 14), Tag = new ParaInfo { Speaker = line.Speaker } };
                if (ShowTimes) para.Inlines.Add(TimeLabel(line));
                if (speakers && line.Speaker > 0) para.Inlines.Add(SpeakerLabel(line.Speaker));
                doc.Blocks.Add(para);
            }
            para.Inlines.Add(new Run((newPara ? "" : " ") + line.Text) { Tag = line });
            _lastAppended = line;
        }
        finally { _building--; }
        UpdateOutputButtons();
    }

    private InlineUIContainer TimeLabel(LineVM line)
    {
        var tb = new TextBlock
        {
            Text = line.TimeLabel,
            FontSize = 12,
            Margin = new Thickness(0, 0, 10, 0),
            Cursor = Cursors.Hand,
            ToolTip = "Play from here",
            Foreground = (Brush)FindResource("AccentTextFillColorPrimaryBrush")
        };
        tb.MouseLeftButtonUp += (_, e) => { PlayLine(line); e.Handled = true; };
        return new InlineUIContainer(tb) { BaselineAlignment = BaselineAlignment.Center };
    }

    private InlineUIContainer SpeakerLabel(int speaker)
    {
        var tb = new TextBlock
        {
            Text = _session!.NameOf(speaker) + ":",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            ToolTip = "Click to change who's talking",
            Tag = speaker
        };
        tb.MouseLeftButtonUp += SpeakerLabel_Click;
        return new InlineUIContainer(tb) { BaselineAlignment = BaselineAlignment.Baseline };
    }

    /// <summary>Click a name in the text to reassign that paragraph to another speaker.</summary>
    private void SpeakerLabel_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_session is null || sender is not TextBlock tb || tb.Parent is not InlineUIContainer box
            || box.Parent is not Paragraph para) return;

        var menu = new ContextMenu { PlacementTarget = tb };
        foreach (var sp in _session.Speakers)
        {
            var item = new MenuItem { Header = sp.Name, IsChecked = (int)tb.Tag == sp.Id };
            int id = sp.Id;
            item.Click += (_, _) =>
            {
                tb.Tag = id;
                tb.Text = _session.NameOf(id) + ":";
                if (para.Tag is ParaInfo info) info.Speaker = id;
                foreach (var run in para.Inlines.OfType<Run>())
                    if (run.Tag is LineVM l) l.Speaker = id;
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void Speaker_PropertyChanged(object? sender, PropertyChangedEventArgs e) => RefreshSpeakerLabels();

    private void Speakers_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (SpeakerVM sp in e.NewItems) sp.PropertyChanged += Speaker_PropertyChanged;
        UpdateSpeakersButton();
    }

    private void RefreshSpeakerLabels()
    {
        if (_session is null) return;
        foreach (var para in Transcript.Document.Blocks.OfType<Paragraph>())
            foreach (var box in para.Inlines.OfType<InlineUIContainer>())
                if (box.Child is TextBlock { Tag: int id } tb)
                    tb.Text = _session.NameOf(id) + ":";
    }

    private void Session_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TranscriptSession.HasSpeakers)) UpdateSpeakersButton();
    }

    private void UpdateSpeakersButton()
    {
        bool has = _session?.HasSpeakers == true;
        SpeakersButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        SpeakersButtonText.Text = has ? $"Speakers ({_session!.Speakers.Count})" : "Speakers";
        RemoveLabelsItem.IsEnabled = has && !(Busy && ReferenceEquals(_session, _active));
    }

    private void SpeakersButton_Click(object sender, RoutedEventArgs e) => SpeakersPopup.IsOpen = true;

    private void More_Click(object sender, RoutedEventArgs e)
    {
        var menu = MoreButton.ContextMenu!;
        ApplyCorrectionsItem.IsEnabled = _session?.Lines.Count > 0 && !Busy;
        RemoveLabelsItem.IsEnabled = _session?.HasSpeakers == true && !Busy;
        menu.PlacementTarget = MoreButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>The user typed in the box: copy the text back onto the lines it came from.</summary>
    private void Transcript_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_building > 0 || _session is null) return;

        var texts = new Dictionary<LineVM, System.Text.StringBuilder>();
        foreach (var para in Transcript.Document.Blocks.OfType<Paragraph>())
        {
            // Text typed before the first line in a paragraph belongs to that first line.
            LineVM? owner = para.Inlines.OfType<Run>().Select(r => r.Tag as LineVM).FirstOrDefault(l => l is not null);
            foreach (var run in para.Inlines.OfType<Run>())
            {
                if (run.Tag is LineVM l) owner = l;
                if (owner is null) continue;
                if (!texts.TryGetValue(owner, out var sb)) texts[owner] = sb = new System.Text.StringBuilder();
                sb.Append(run.Text);
            }
        }
        foreach (var line in _session.Lines)
        {
            var t = texts.TryGetValue(line, out var sb) ? Collapse(sb.ToString()) : "";
            if (line.Text != t) line.Text = t;
        }
        UpdateOutputButtons();
    }

    private static string Collapse(string s) =>
        System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();

    private void ShowTimes_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        RebuildDocument();
    }

    /// <summary>Paragraphs exactly as they look in the box, for copy and text exports.</summary>
    private List<Para> BoxParagraphs()
    {
        var list = new List<Para>();
        if (_session is null) return list;
        foreach (var para in Transcript.Document.Blocks.OfType<Paragraph>())
        {
            var text = Collapse(string.Concat(para.Inlines.OfType<Run>().Select(r => r.Text)));
            if (text.Length == 0) continue;
            var first = para.Inlines.OfType<Run>().Select(r => r.Tag as LineVM).FirstOrDefault(l => l is not null);
            string? speaker = _session.HasSpeakers && para.Tag is ParaInfo { Speaker: > 0 } info ? _session.NameOf(info.Speaker) : null;
            list.Add(new Para(ShowTimes ? first?.TimeLabel : null, speaker, text));
        }
        return list;
    }

    private void UpdateOutputButtons()
    {
        bool has = _session?.Lines.Any(l => l.Text.Length > 0) == true;
        CopyButton.IsEnabled = ExportButton.IsEnabled = has;

        bool empty = Transcript.Document.Blocks.Count == 0;
        TranscriptEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            var waiting = _queue.Where(q => q.State == QueueState.Waiting).ToList();
            EmptyTitle.Text = Busy ? "Getting ready…"
                : waiting.Count == 1 ? $"{waiting[0].FileName} is ready"
                : waiting.Count > 1 ? $"{waiting.Count} clips are ready"
                : "Drop clips anywhere on this window";
            EmptyHint.Text = Busy ? "The text will type out here."
                : waiting.Count > 0 ? "Press Transcribe in the sidebar to start."
                : "MP3, M4A, MP4, WAV, WMA, AAC, FLAC or MOV, up to 30 minutes each. The text will type out here.";
        }

        bool canPlay = has && AudioPlayer.CanPlay(_session?.SourcePath);
        PlayerBar.IsEnabled = canPlay;
        PlayerHint.Text = has && !canPlay
            ? "The original audio file has moved, so playback and soundbites aren't available."
            : "Ctrl+click any words to hear them. Select text to save it as a soundbite.";
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveSessionNow() => SaveSessionNow(_session);

    private static void SaveSessionNow(TranscriptSession? s)
    {
        if (s is null || s.Lines.Count == 0) return;
        HistoryStore.Save(s.ToDoc());
    }

    private void SpeakerName_LostFocus(object sender, RoutedEventArgs e)
    {
        var name = ((ComboBox)sender).Text.Trim();
        if (name.Length == 0 || name.StartsWith("Speaker ", StringComparison.OrdinalIgnoreCase)) return;
        if (RegularNames.Contains(name, StringComparer.OrdinalIgnoreCase)) return;

        // Remembered right away (not part of the Settings save bar).
        RegularNames.Add(name);
        _settings.RegularNames.Add(name);
        _settings.Save();
        if (SaveBar.Visibility != Visibility.Visible) LoadSettingsPage();
    }

    private void RemoveSpeakerLabels_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || Busy && ReferenceEquals(_session, _active)) return;
        foreach (var line in _session.Lines) line.Speaker = 0;
        _session.Speakers.Clear();
        RebuildDocument();
        StatusHelp.Text = "Speaker labels removed.";
    }

    private void ApplyCorrections_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        int changed = 0;
        foreach (var line in _session.Lines)
        {
            var fixedText = TextCleanup.Apply(line.Text, CurrentCorrections, _settings.RemoveFillers);
            if (fixedText != line.Text) { line.Text = fixedText; changed++; }
        }
        if (changed > 0) RebuildDocument();
        StatusHelp.Text = changed == 0 ? "Nothing to correct." : $"Corrected {changed} line{(changed == 1 ? "" : "s")}.";
    }

    // =====================================================================
    // Finding lines in the box
    // =====================================================================

    /// <summary>The line at a spot in the box (or the nearest one in that paragraph).</summary>
    private static LineVM? LineAt(TextPointer? p)
    {
        if (p is null) return null;
        if (p.Parent is Run { Tag: LineVM l }) return l;
        if (p.GetAdjacentElement(LogicalDirection.Forward) is Run { Tag: LineVM f }) return f;
        if (p.GetAdjacentElement(LogicalDirection.Backward) is Run { Tag: LineVM b }) return b;

        var para = p.Paragraph;
        return para?.Inlines.OfType<Run>().Select(r => r.Tag as LineVM).FirstOrDefault(x => x is not null);
    }

    /// <summary>Lines whose text overlaps the current selection.</summary>
    private List<LineVM> SelectedLines()
    {
        var sel = Transcript.Selection;
        var result = new List<LineVM>();
        if (sel.IsEmpty) return result;
        foreach (var para in Transcript.Document.Blocks.OfType<Paragraph>())
            foreach (var run in para.Inlines.OfType<Run>())
                if (run.Tag is LineVM l && run.ContentStart.CompareTo(sel.End) < 0 && run.ContentEnd.CompareTo(sel.Start) > 0
                    && !result.Contains(l))
                    result.Add(l);
        return result.OrderBy(l => l.Start).ToList();
    }

    private Run? RunFor(LineVM line) =>
        Transcript.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<Run>())
            .FirstOrDefault(r => ReferenceEquals(r.Tag, line));

    private void Transcript_SelectionChanged(object sender, RoutedEventArgs e) =>
        ClipButton.IsEnabled = !Transcript.Selection.IsEmpty && AudioPlayer.CanPlay(_session?.SourcePath);

    private void Transcript_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        var line = LineAt(Transcript.GetPositionFromPoint(e.GetPosition(Transcript), true));
        if (line is null) return;
        PlayLine(line);
        e.Handled = true;
    }

    // =====================================================================
    // Playback
    // =====================================================================

    private void PlayLine(LineVM line)
    {
        if (_session is null) return;
        if (!AudioPlayer.CanPlay(_session.SourcePath))
        {
            StatusHelp.Text = "The original audio file has moved, so it can't be played.";
            return;
        }
        try
        {
            _player.PlayFrom(_session.SourcePath, line.Start - TimeSpan.FromMilliseconds(150));
            _playTimer.Start();
            PlayerTick();
        }
        catch (Exception ex) { StatusHelp.Text = "Can't play this file: " + ex.Message; }
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        try
        {
            if (_player.Length == TimeSpan.Zero)
            {
                var from = LineAt(Transcript.CaretPosition)?.Start ?? TimeSpan.Zero;
                _player.PlayFrom(_session.SourcePath, from);
            }
            else _player.TogglePause();
            _playTimer.Start();
            PlayerTick();
        }
        catch (Exception ex) { StatusHelp.Text = "Can't play this file: " + ex.Message; }
    }

    private void StopPlayback_Click(object sender, RoutedEventArgs e) => StopPlayback();

    private void StopPlayback()
    {
        _player.Stop();
        _playTimer.Stop();
        _currentLine = null;
        PlayPauseIcon.Text = "";
    }

    private void PlayerTick()
    {
        var pos = _player.Position;
        if (_player.StopAt is { } stop && pos >= stop) _player.Pause();

        PlayerTime.Text = $"{Clock(pos)} / {Clock(_player.Length)}";
        PlayPauseIcon.Text = _player.IsPlaying ? "" : "";

        if (_session is null || !_player.IsPlaying) return;
        LineVM? now = null;
        foreach (var l in _session.Lines)
        {
            if (l.Start > pos) break;
            now = l;
        }
        if (now is null || now == _currentLine) return;
        _currentLine = now;
        if (!Transcript.IsKeyboardFocusWithin) RunFor(now)?.BringIntoView();
    }

    private async void ExportClip_Click(object sender, RoutedEventArgs e)
    {
        var lines = SelectedLines();
        if (_session is null || lines.Count == 0) return;

        var start = lines[0].Start - TimeSpan.FromMilliseconds(250);
        var end = lines[^1].End + TimeSpan.FromMilliseconds(350);
        var dlg = new SaveFileDialog
        {
            Filter = "MP3 audio|*.mp3|WAV audio|*.wav",
            FileName = $"{Path.GetFileNameWithoutExtension(_session.FileName)} {Clock(lines[0].Start).Replace(':', '-')}.mp3"
        };
        if (dlg.ShowDialog(this) != true) return;

        var source = _session.SourcePath;
        ClipButton.IsEnabled = false;
        try
        {
            await Task.Run(() => Exporter.AudioClip(source, start, end, dlg.FileName));
            StatusHelp.Text = $"Saved {Path.GetFileName(dlg.FileName)} ({Clock(end - start)}).";
        }
        catch (Exception ex)
        {
            SetState(StatusState.Text, null, StatusBig.Text,
                "Couldn't save the clip: " + ex.Message + (dlg.FileName.EndsWith(".mp3") ? " Try WAV instead." : ""), error: true);
        }
        finally { ClipButton.IsEnabled = !Transcript.Selection.IsEmpty; }
    }

    // =====================================================================
    // Search
    // =====================================================================

    private TextPointer? _searchFrom;

    private IEnumerable<Run> AllRuns() =>
        Transcript.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<Run>());

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        _searchFrom = null;
        if (q.Length < 2) { SearchCount.Text = ""; return; }

        int count = 0;
        foreach (var run in AllRuns())
        {
            int i = 0;
            while ((i = run.Text.IndexOf(q, i, StringComparison.OrdinalIgnoreCase)) >= 0) { count++; i += q.Length; }
        }
        SearchCount.Text = count == 0 ? "No matches" : $"{count} found";
    }

    /// <summary>Enter: select the next match after the last one (wraps around).</summary>
    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var q = SearchBox.Text.Trim();
        if (q.Length < 2) return;

        var runs = AllRuns().ToList();
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var run in runs)
            {
                int start = 0;
                if (_searchFrom is not null && pass == 0)
                {
                    if (run.ContentEnd.CompareTo(_searchFrom) <= 0) continue;
                    if (run.ContentStart.CompareTo(_searchFrom) < 0)
                        start = run.ContentStart.GetOffsetToPosition(_searchFrom);
                }
                int i = run.Text.IndexOf(q, Math.Min(start, run.Text.Length), StringComparison.OrdinalIgnoreCase);
                if (i < 0) continue;

                var from = run.ContentStart.GetPositionAtOffset(i);
                var to = from?.GetPositionAtOffset(q.Length);
                if (from is null || to is null) continue;
                Transcript.Selection.Select(from, to);
                _searchFrom = to;
                from.Paragraph?.BringIntoView();
                Transcript.Focus();
                SearchBox.Focus();
                return;
            }
            _searchFrom = null; // wrap around
        }
    }

    // =====================================================================
    // Copy & export
    // =====================================================================

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        Clipboard.SetText(Exporter.PlainText(BoxParagraphs()));
        StatusHelp.Text = "Copied to the clipboard.";
    }

    private void CopyForWeb()
    {
        var paras = BoxParagraphs();
        var data = new DataObject();
        data.SetData(DataFormats.Html, Exporter.ClipboardHtml(Exporter.Html(paras)));
        data.SetData(DataFormats.UnicodeText, Exporter.PlainText(paras));
        Clipboard.SetDataObject(data, true);
        StatusHelp.Text = "Copied with formatting. Paste it into WordPress, email or Docs.";
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var menu = ExportButton.ContextMenu!;
        menu.PlacementTarget = ExportButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ExportItem_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || ((MenuItem)sender).Tag is not string kind) return;
        if (kind == "web") { CopyForWeb(); return; }

        var (filter, ext, suffix) = kind switch
        {
            "txt" => ("Text file|*.txt", ".txt", ""),
            "docx" => ("Word document|*.docx", ".docx", ""),
            "pdf" => ("PDF|*.pdf", ".pdf", ""),
            "srt" => ("Captions (SRT)|*.srt", ".srt", ""),
            "vtt" => ("Web captions (VTT)|*.vtt", ".vtt", ""),
            _ => ("Captions (SRT)|*.srt", ".srt", " social")
        };
        var dlg = new SaveFileDialog
        {
            Filter = filter,
            FileName = Path.GetFileNameWithoutExtension(_session.FileName) + suffix + ext
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            switch (kind)
            {
                case "txt": File.WriteAllText(dlg.FileName, Exporter.PlainText(BoxParagraphs())); break;
                case "docx": Exporter.Word(_session, BoxParagraphs(), dlg.FileName); break;
                case "pdf": Exporter.Pdf(_session, BoxParagraphs(), dlg.FileName); break;
                case "srt": File.WriteAllText(dlg.FileName, Exporter.Srt(_session)); break;
                case "vtt": File.WriteAllText(dlg.FileName, Exporter.Vtt(_session)); break;
                default: File.WriteAllText(dlg.FileName, Exporter.SocialSrt(_session)); break;
            }
            StatusHelp.Text = $"Saved {Path.GetFileName(dlg.FileName)}.";
        }
        catch (Exception ex)
        {
            SetState(StatusState.Text, null, StatusBig.Text, "Couldn't save: " + ex.Message, error: true);
        }
    }

    // =====================================================================
    // History
    // =====================================================================

    private void RefreshHistory()
    {
        _allHistory = HistoryStore.LoadAll();
        FilterHistory();
    }

    private void FilterHistory()
    {
        var q = HistorySearch.Text.Trim();
        var list = q.Length == 0
            ? _allHistory
            : _allHistory.Where(d =>
                d.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                d.Speakers.Any(s => s.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                d.Lines.Any(l => l.Text.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();

        HistoryList.ItemsSource = list;
        HistoryEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryEmpty.Text = _allHistory.Count == 0
            ? "Nothing here yet. Finished transcripts will show up in this list."
            : "No transcripts match that search.";
        HistoryCount.Text = _allHistory.Count == 0 ? "" : $"{list.Count} of {_allHistory.Count}";
    }

    private void HistorySearch_TextChanged(object sender, TextChangedEventArgs e) => FilterHistory();

    private void HistoryOpen_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is TranscriptDoc d) OpenFromHistory(d.Id);
    }

    private void OpenFromHistory(string id)
    {
        if (_session?.Id == id) { NavigateTo("Transcribe"); return; }
        if (Busy)
        {
            SetState(StatusState.Text, Live, StatusBig.Text, "Wait for the current clip to finish, or stop it, before opening another.", error: true);
            return;
        }
        var doc = HistoryStore.Load(id);
        if (doc is null)
        {
            StatusHelp.Text = "That transcript couldn't be found.";
            return;
        }
        ShowSession(TranscriptSession.FromDoc(doc));
        NavigateTo("Transcribe");
    }

    private void HistoryDelete_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not TranscriptDoc d) return;
        if (_active?.Id == d.Id) return;
        if (!Confirm($"Delete the transcript of \"{d.FileName}\"? This can't be undone.")) return;

        if (_session?.Id == d.Id)
        {
            _session.Changed -= ScheduleSave;
            _session.Lines.Clear();
            ShowSession(null);
        }
        HistoryStore.Delete(d.Id);
        RefreshHistory();
    }

    // =====================================================================
    // Navigation
    // =====================================================================

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TranscribePage is null) return;
        var page = (NavList.SelectedItem as ListBoxItem)?.Tag as string;
        TranscribePage.Visibility = page == "Transcribe" ? Visibility.Visible : Visibility.Collapsed;
        HistoryPage.Visibility = page == "History" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        if (page == "History")
        {
            SaveSessionNow();
            RefreshHistory();
        }
        if (page == "Settings")
        {
            ModelsInfo.Text = DescribeModels();
            int count = Directory.GetFiles(AppPaths.History, "*.json").Length;
            HistoryInfo.Text = count == 0 ? "None yet." : $"{count} transcript{(count == 1 ? "" : "s")}.";
        }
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
        SetFillers.IsChecked = _settings.RemoveFillers;
        SetCloseToTray.IsChecked = _settings.CloseToTray;

        _draftCorrections = new(_settings.Corrections.Select(c => new CorrectionVM { From = c.From, To = c.To }));
        CorrectionsList.ItemsSource = _draftCorrections;
        _draftRegulars = new(_settings.RegularNames);
        RegularsList.ItemsSource = _draftRegulars;

        _loading = was;
        ShowSaveBar(false);
    }

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loading) ShowSaveBar(true);
    }

    private void AddCorrection_Click(object sender, RoutedEventArgs e)
    {
        _draftCorrections.Add(new CorrectionVM());
        ShowSaveBar(true);
    }

    private void RemoveCorrection_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is CorrectionVM c) _draftCorrections.Remove(c);
        ShowSaveBar(true);
    }

    private void AddRegular_Click(object sender, RoutedEventArgs e) => AddRegular();

    private void NewRegular_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddRegular();
    }

    private void AddRegular()
    {
        var name = NewRegularBox.Text.Trim();
        NewRegularBox.Clear();
        if (name.Length == 0 || _draftRegulars.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        _draftRegulars.Add(name);
        ShowSaveBar(true);
    }

    private void RemoveRegular_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is string name) _draftRegulars.Remove(name);
        ShowSaveBar(true);
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        _settings.Model = Selected(SetModel, ModelChoice.Balanced);
        _settings.Language = Selected(SetLanguage, "en");
        _settings.Speakers = Selected(SetSpeakers, 0);
        _settings.Vocabulary = SetVocab.Text.Trim();
        _settings.Timestamps = SetTimestamps.IsChecked == true;
        _settings.RemoveFillers = SetFillers.IsChecked == true;
        _settings.CloseToTray = SetCloseToTray.IsChecked == true;
        _settings.Corrections = _draftCorrections
            .Where(c => c.From.Trim().Length > 0)
            .Select(c => new Correction(c.From.Trim(), c.To.Trim())).ToList();
        _settings.RegularNames = _draftRegulars.ToList();
        _settings.Save();

        RegularNames.Clear();
        foreach (var n in _settings.RegularNames) RegularNames.Add(n);
        if (!Busy) ApplySessionDefaults();
        TimestampsBox.IsChecked = _settings.Timestamps;
        LoadSettingsPage();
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
        _loading = was;
    }

    private void OpenModels_Click(object sender, RoutedEventArgs e) => OpenFolder(AppPaths.Models);
    private void OpenHistoryFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(AppPaths.History);

    private static void OpenFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });

    private static string DescribeModels()
    {
        var files = Directory.GetFiles(AppPaths.Models, "*.bin");
        if (files.Length == 0) return "None yet. Each accuracy level downloads the first time you use it.";
        double mb = files.Sum(f => new FileInfo(f).Length) / 1024d / 1024d;
        return $"{files.Length} downloaded, using {mb:0} MB.";
    }

    // =====================================================================
    // Window, tray and mini window
    // =====================================================================

    private void Mini_Click(object sender, RoutedEventArgs e)
    {
        ShowMini();
        Hide();
    }

    private void ShowMini()
    {
        _mini ??= new MiniWindow(files => AddFiles(files, autoStart: true), () =>
        {
            ShowMain();
            _mini?.Hide();
        });
        _mini.Show();
        _mini.Activate();
    }

    private void ShowMain()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void Quit()
    {
        _quitting = true;
        Close();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_quitting && _settings.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            if (!_toldAboutTray)
            {
                _tray.Notify("Tapescript is still running", "Find it in the tray. Right-click the icon to quit.");
                _toldAboutTray = true;
            }
            return;
        }

        if (Busy && !Confirm("A transcription is still running. Quit anyway? The text so far is saved."))
        {
            e.Cancel = true;
            _quitting = false;
            return;
        }

        _cts?.Cancel();
        SaveSessionNow();
        _player.Dispose();
        _tray.Dispose();
        _mini?.Close();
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
        if (Busy)
        {
            StatusHelp.Text = "Finish or stop the transcription before updating.";
            return;
        }

        SaveSessionNow();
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

    /// <summary>Updates the sidebar status card, the mini window and the tray tooltip.</summary>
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

        _mini?.Update(state, dot, big, help, Busy, indeterminate, Progress.Value);
        _tray?.SetTooltip(Busy ? $"Tapescript: {state} {big}" : "Tapescript");
    }

    private void SetBusy(bool busy)
    {
        TranscribeButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ModelBox.IsEnabled = LanguageBox.IsEnabled = !busy;
        SpeakersBox.IsEnabled = !busy && SpeakerDetector.IsAvailable;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        UpdateQueueUI();
        UpdateOutputButtons();
        _mini?.Update(StatusState.Text, StatusDot.Fill, StatusBig.Text, StatusHelp.Text, busy, Progress.IsIndeterminate, Progress.Value);
    }

    private bool Confirm(string message) =>
        MessageBox.Show(this, message, "Tapescript", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    private static T Selected<T>(ComboBox box, T fallback) =>
        box.SelectedItem is ComboBoxItem { Tag: T value } ? value : fallback;

    private static void SelectByTag<T>(ComboBox box, T value) =>
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, value)) ?? box.Items[0];

    private static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
