using System.Collections.ObjectModel;
using Tapescript.Services;

namespace Tapescript.ViewModels;

public class SpeakerVM(int id, string name) : Observable
{
    public int Id { get; } = id;

    private string _name = name;
    public string Name { get => _name; set => Set(ref _name, value); }
}

public class LineVM : Observable
{
    public LineVM(TimeSpan start, TimeSpan end, string text, int speaker)
    {
        Start = start;
        End = end;
        _text = text;
        _speaker = speaker;
    }

    public TimeSpan Start { get; }
    public TimeSpan End { get; }
    public string TimeLabel => Start.TotalHours >= 1 ? Start.ToString(@"h\:mm\:ss") : Start.ToString(@"m\:ss");

    private string _text;
    public string Text { get => _text; set => Set(ref _text, value); }

    private int _speaker;
    public int Speaker { get => _speaker; set => Set(ref _speaker, value); }

    private bool _isCurrent;
    /// <summary>True while this line is playing.</summary>
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }

    private bool _isMatch;
    /// <summary>True when it matches the search box.</summary>
    public bool IsMatch { get => _isMatch; set => Set(ref _isMatch, value); }
}

/// <summary>The transcript that's open on the Transcribe page.</summary>
public class TranscriptSession : Observable
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string FileName { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public DateTime CreatedAt { get; init; } = DateTime.Now;
    public TimeSpan Duration { get; init; }
    public string Model { get; init; } = "";

    public ObservableCollection<LineVM> Lines { get; } = [];
    public ObservableCollection<SpeakerVM> Speakers { get; } = [];

    public bool HasSpeakers => Speakers.Count >= 2;

    /// <summary>Raised whenever the user changes text, a speaker or a name (for autosave).</summary>
    public event Action? Changed;

    public TranscriptSession()
    {
        Lines.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
                foreach (LineVM l in e.NewItems)
                    l.PropertyChanged += (_, p) =>
                    {
                        if (p.PropertyName is nameof(LineVM.Text) or nameof(LineVM.Speaker)) Changed?.Invoke();
                    };
        };
        Speakers.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
                foreach (SpeakerVM s in e.NewItems)
                    s.PropertyChanged += (_, _) => Changed?.Invoke();
            Raise(nameof(HasSpeakers));
        };
    }

    public string NameOf(int speaker) =>
        Speakers.FirstOrDefault(s => s.Id == speaker)?.Name ?? $"Speaker {speaker}";

    public void SetSpeakerCount(int count)
    {
        Speakers.Clear();
        for (int i = 1; i <= count; i++) Speakers.Add(new SpeakerVM(i, $"Speaker {i}"));
    }

    // ---------- Saving / loading ----------

    public TranscriptDoc ToDoc() => new()
    {
        Id = Id,
        FileName = FileName,
        SourcePath = SourcePath,
        CreatedAt = CreatedAt,
        DurationSeconds = Duration.TotalSeconds,
        Model = Model,
        Speakers = Speakers.Select(s => new DocSpeaker { Id = s.Id, Name = s.Name }).ToList(),
        Lines = Lines.Select(l => new DocLine
        {
            Start = l.Start.TotalSeconds, End = l.End.TotalSeconds, Text = l.Text, Speaker = l.Speaker
        }).ToList()
    };

    public static TranscriptSession FromDoc(TranscriptDoc d)
    {
        var s = new TranscriptSession
        {
            Id = d.Id,
            FileName = d.FileName,
            SourcePath = d.SourcePath,
            CreatedAt = d.CreatedAt,
            Duration = TimeSpan.FromSeconds(d.DurationSeconds),
            Model = d.Model
        };
        foreach (var sp in d.Speakers) s.Speakers.Add(new SpeakerVM(sp.Id, sp.Name));
        foreach (var l in d.Lines)
            s.Lines.Add(new LineVM(TimeSpan.FromSeconds(l.Start), TimeSpan.FromSeconds(l.End), l.Text, l.Speaker));
        return s;
    }
}

/// <summary>A file waiting in (or done with) the batch queue.</summary>
public class QueueItem(string path, TimeSpan length) : Observable
{
    public string Path { get; } = path;
    public string FileName { get; } = System.IO.Path.GetFileName(path);
    public TimeSpan Length { get; } = length;
    public string LengthLabel => $"{(int)Length.TotalMinutes}:{Length.Seconds:00}";

    public string? DocId { get; set; }

    private string _status = "Waiting";
    public string Status { get => _status; set => Set(ref _status, value); }

    private QueueState _state = QueueState.Waiting;
    public QueueState State
    {
        get => _state;
        set
        {
            if (!Set(ref _state, value)) return;
            Raise(nameof(CanRemove));
            Raise(nameof(IsDone));
        }
    }

    public bool CanRemove => State != QueueState.Working;
    public bool IsDone => State == QueueState.Done;
}

public enum QueueState { Waiting, Working, Done, Failed }

public class CorrectionVM : Observable
{
    private string _from = "";
    public string From { get => _from; set => Set(ref _from, value); }

    private string _to = "";
    public string To { get => _to; set => Set(ref _to, value); }
}
