using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Tapescript.Services;

namespace Tapescript;

public partial class MainWindow : Window
{
    private readonly Settings _settings = Settings.Load();
    private readonly Updater _updater = new();
    private string? _filePath;
    private List<Segment> _segments = [];
    private CancellationTokenSource? _cts;
    private bool _loading = true;

    public MainWindow()
    {
        InitializeComponent();

        foreach (ModelChoice m in Enum.GetValues<ModelChoice>())
            ModelBox.Items.Add(new ComboBoxItem { Content = ModelManager.DisplayName(m), Tag = m });

        ModelBox.SelectedIndex = (int)_settings.Model;
        LanguageBox.SelectedItem = LanguageBox.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == _settings.Language) ?? LanguageBox.Items[0];
        VocabBox.Text = _settings.Vocabulary;
        TimestampsBox.IsChecked = _settings.Timestamps;
        VersionText.Text = $"v{_updater.CurrentVersion}";
        _loading = false;

        Loaded += async (_, _) => await CheckForUpdatesAsync();
    }

    // ---------- File selection ----------

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            SelectFile(files[0]);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = AudioLoader.FileDialogFilter, Title = "Choose an audio file" };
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
            FileInfoText.Text = "That file type isn't supported.";
            return;
        }

        TimeSpan length;
        try { length = AudioLoader.GetDuration(path); }
        catch
        {
            FileInfoText.Text = "Couldn't read this file. It may be damaged or use an unsupported codec.";
            return;
        }

        if (length > AudioLoader.MaxLength + TimeSpan.FromSeconds(1))
        {
            FileInfoText.Text = $"{Format(length)} long — clips must be 5 minutes or less.";
            return;
        }

        _filePath = path;
        FileInfoText.Text = $"{Format(length)} · ready to transcribe";
        TranscribeButton.IsEnabled = true;
    }

    // ---------- Transcription ----------

    private async void Transcribe_Click(object sender, RoutedEventArgs e)
    {
        if (_filePath is null) return;
        SaveSettings();

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true);
        var model = SelectedModel;
        var language = SelectedLanguage;
        var vocab = VocabBox.Text;
        var file = _filePath;

        try
        {
            Status("Preparing model…", indeterminate: true);
            // Progress<T> must be created on the UI thread so updates land there.
            var downloadProgress = new Progress<double>(mb => Status($"Downloading model (one-time)… {mb:0} MB", indeterminate: true));
            var modelPath = await Task.Run(() => ModelManager.EnsureAsync(model, downloadProgress, ct), ct);

            Status("Reading audio…", indeterminate: true);
            using var wav = await Task.Run(() => AudioLoader.LoadForWhisper(file), ct);

            Status("Transcribing… 0%", value: 0);
            var progress = new Progress<int>(p => Status($"Transcribing… {p}%", value: p));
            var started = DateTime.Now;
            _segments = await Task.Run(() => Transcriber.RunAsync(modelPath, wav, language, vocab, progress, ct), ct);

            Status($"Done in {(DateTime.Now - started).TotalSeconds:0} s");
            ShowTranscript();
        }
        catch (OperationCanceledException)
        {
            Status("Cancelled.");
        }
        catch (Exception ex)
        {
            Status("Something went wrong.");
            MessageBox.Show(this, ex.Message, "Tapescript", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void ShowTranscript()
    {
        TranscriptBox.Text = TranscriptFormatter.PlainText(_segments, TimestampsBox.IsChecked == true);
        var has = _segments.Count > 0;
        CopyButton.IsEnabled = SaveTxtButton.IsEnabled = SaveSrtButton.IsEnabled = has;
        if (!has) Status("No speech found in this clip.");
    }

    // ---------- Output ----------

    private void Timestamps_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SaveSettings();
        if (_segments.Count > 0) ShowTranscript();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(TranscriptBox.Text);
        Status("Copied to clipboard.");
    }

    private void SaveTxt_Click(object sender, RoutedEventArgs e) =>
        SaveAs("Text file|*.txt", ".txt", TranscriptBox.Text);

    private void SaveSrt_Click(object sender, RoutedEventArgs e) =>
        SaveAs("Subtitles (SRT)|*.srt", ".srt", TranscriptFormatter.Srt(_segments));

    private void SaveAs(string filter, string ext, string content)
    {
        var dlg = new SaveFileDialog
        {
            Filter = filter,
            FileName = Path.GetFileNameWithoutExtension(_filePath ?? "transcript") + ext
        };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, content);
        Status($"Saved {Path.GetFileName(dlg.FileName)}");
    }

    // ---------- Updates ----------

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var version = await _updater.CheckAsync();
            if (version is null) return;
            UpdateText.Text = $"Tapescript {version} is available.";
            UpdateBanner.Visibility = Visibility.Visible;
        }
        catch { /* offline or GitHub unreachable — ignore */ }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try
        {
            await _updater.DownloadAndRestartAsync(p => Dispatcher.Invoke(() => UpdateText.Text = $"Downloading update… {p}%"));
        }
        catch (Exception ex)
        {
            UpdateText.Text = "Update failed: " + ex.Message;
            UpdateButton.IsEnabled = true;
        }
    }

    // ---------- Helpers ----------

    private ModelChoice SelectedModel =>
        ModelBox.SelectedItem is ComboBoxItem { Tag: ModelChoice m } ? m : ModelChoice.Balanced;

    private string SelectedLanguage =>
        LanguageBox.SelectedItem is ComboBoxItem { Tag: string l } ? l : "en";

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loading) SaveSettings();
    }

    private void SaveSettings()
    {
        _settings.Model = SelectedModel;
        _settings.Language = SelectedLanguage;
        _settings.Vocabulary = VocabBox.Text;
        _settings.Timestamps = TimestampsBox.IsChecked == true;
        _settings.Save();
    }

    private void SetBusy(bool busy)
    {
        TranscribeButton.IsEnabled = !busy && _filePath is not null;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ModelBox.IsEnabled = LanguageBox.IsEnabled = VocabBox.IsEnabled = !busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
    }

    private void Status(string text, bool indeterminate = false, int? value = null)
    {
        StatusText.Text = text;
        Progress.IsIndeterminate = indeterminate;
        if (value is int v) Progress.Value = v;
    }

    private static string Format(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
