using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace GuideMaker.Models;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>What an item in the guide is.</summary>
public enum StepKind
{
    /// <summary>A numbered step, usually with a screenshot.</summary>
    Step,
    /// <summary>A section heading. Step numbers start again at 1 after it.</summary>
    Heading,
    /// <summary>Unnumbered text, such as extra instructions or a tip.</summary>
    Note
}

/// <summary>Where a screenshot goes, next to its text.</summary>
public enum ImageSide
{
    /// <summary>Not chosen: under the text, except that a PDF handbook puts small screenshots beside it.</summary>
    Auto,
    /// <summary>Under the text, everywhere.</summary>
    Below,
    /// <summary>On the left, with the text beside it.</summary>
    Left,
    /// <summary>On the right, with the text beside it.</summary>
    Right
}

/// <summary>A rectangle in image pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

public sealed class Step : Observable
{
    private int _number;
    private string _description = "";
    private string? _imagePath;
    private BitmapSource? _image;
    private bool _isPending;
    private string? _originalImagePath;
    private PixelRect? _cropRect;
    private StepKind _kind;
    private string? _richText;
    private int _level = 1;
    private bool _isTip;
    private ImageSide _side;

    /// <summary>Step number within its section; 0 for headings and notes.</summary>
    public int Number { get => _number; set => Set(ref _number, value); }

    public StepKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsStep)); OnPropertyChanged(nameof(IsHeading)); OnPropertyChanged(nameof(IsNote));
            OnPropertyChanged(nameof(IsSubsection)); OnPropertyChanged(nameof(IsTipNote));
        }
    }

    public bool IsStep => _kind == StepKind.Step;
    public bool IsHeading => _kind == StepKind.Heading;
    public bool IsNote => _kind == StepKind.Note;

    /// <summary>The text as plain text. For formatted text this is what <see cref="Models.RichText.Plain"/> gives.</summary>
    public string Description { get => _description; set => Set(ref _description, value); }

    /// <summary>
    /// The text with its formatting (see <see cref="Models.RichText"/>), or null when it has none. It only counts
    /// while it still says the same as <see cref="Description"/>.
    /// </summary>
    public string? RichText { get => _richText; set => Set(ref _richText, value); }

    /// <summary>For headings: 1 for a section, 2 for a sub-section (smaller, and indented in a PDF's contents).</summary>
    public int Level
    {
        get => _level;
        set { if (Set(ref _level, Math.Clamp(value, 1, 2))) OnPropertyChanged(nameof(IsSubsection)); }
    }

    public bool IsSubsection => _kind == StepKind.Heading && _level == 2;

    /// <summary>For text: shown as a tip, in a shaded box with a lightbulb.</summary>
    public bool IsTip
    {
        get => _isTip;
        set { if (Set(ref _isTip, value)) OnPropertyChanged(nameof(IsTipNote)); }
    }

    public bool IsTipNote => _kind == StepKind.Note && _isTip;

    /// <summary>The formatted text to show and export.</summary>
    public List<Block> Blocks() => Models.RichText.Of(_description, _richText);

    /// <summary>Annotated screenshot (PNG) on disk. Null for text-only steps.</summary>
    public string? ImagePath
    {
        get => _imagePath;
        set { if (Set(ref _imagePath, value)) Image = LoadImage(value); }
    }

    public BitmapSource? Image { get => _image; private set => Set(ref _image, value); }

    /// <summary>Where the screenshot goes: under the text, or beside it on the left or right.</summary>
    public ImageSide Side { get => _side; set => Set(ref _side, value); }

    /// <summary>The uncropped screenshot, when the user has cropped this step (null otherwise).</summary>
    public string? OriginalImagePath
    {
        get => _originalImagePath;
        set { if (Set(ref _originalImagePath, value)) OnPropertyChanged(nameof(IsCropped)); }
    }

    /// <summary>The area of the original screenshot that is shown, when cropped.</summary>
    public PixelRect? CropRect { get => _cropRect; set => Set(ref _cropRect, value); }

    public bool IsCropped => _originalImagePath is not null;

    /// <summary>Where the click highlight is, in the original screenshot's pixels (for "Focus on click").</summary>
    public PixelRect? HighlightRect { get; set; }

    /// <summary>True while the description is still being worked out in the background.</summary>
    public bool IsPending { get => _isPending; set => Set(ref _isPending, value); }

    /// <summary>Name of the application that was clicked (used to say "in Excel" when the app changes).</summary>
    public string? AppName { get; set; }

    private static BitmapSource? LoadImage(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad; // don't lock the file
        bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bmp.UriSource = new Uri(path);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}

public sealed class Guide : Observable, IDisposable
{
    private string _title = "Untitled guide";
    private bool _isDirty;
    private FileStream? _inUse;

    public Guide()
    {
        WorkFolder = Path.Combine(WorkFolders.Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(WorkFolder);
        _inUse = WorkFolders.Claim(WorkFolder);
        Steps.CollectionChanged += (_, _) => { Renumber(); IsDirty = true; };
    }

    /// <summary>
    /// Call when the guide is closed or replaced. Lets go of its folder: an empty one is deleted, one with
    /// screenshots is left for <see cref="WorkFolders.CleanUp"/> (a copied guide may still be pasted from it).
    /// </summary>
    public void Dispose()
    {
        if (_inUse is null) return;
        _inUse.Dispose();
        _inUse = null;
        WorkFolders.Release(WorkFolder);
    }

    public string Title { get => _title; set { if (Set(ref _title, value)) IsDirty = true; } }

    public ObservableCollection<Step> Steps { get; } = new();

    /// <summary>Folder holding this guide's screenshots while it is open.</summary>
    public string WorkFolder { get; }

    /// <summary>Where the guide was last saved/opened (.guide file), if anywhere.</summary>
    public string? FilePath { get; set; }

    public bool IsDirty { get => _isDirty; set => Set(ref _isDirty, value); }

    public string NewImagePath() => Path.Combine(WorkFolder, $"step-{Guid.NewGuid():N}.png");

    /// <summary>Numbers the steps 1, 2, 3... starting again after each section heading.</summary>
    public void Renumber()
    {
        int n = 0;
        foreach (var s in Steps)
        {
            if (s.Kind == StepKind.Heading) n = 0;
            s.Number = s.Kind == StepKind.Step ? ++n : 0;
        }
    }

    /// <summary>Number of real (numbered) steps, not counting headings and notes.</summary>
    public int StepCount => Steps.Count(s => s.Kind == StepKind.Step);
}
