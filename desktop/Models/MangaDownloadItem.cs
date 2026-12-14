using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WnacgMangaApp.Models;

public sealed class MangaDownloadItem : INotifyPropertyChanged
{
    private bool _isChecked;
    private bool _isDownloaded;

    public string Aid { get; set; } = "";
    public string ParentAid { get; set; } = "";
    public string MangaTitle { get; set; } = "";
    public string Title { get; set; } = "";
    public string ItemType { get; set; } = "单话"; // "合集" | "单话"
    public double? ChapterNumber { get; set; }
    public string UploadDate { get; set; } = "";
    public string PageCountText { get; set; } = "";
    public string DownloadPageUrl { get; set; } = "";
    public string DetailPageUrl { get; set; } = "";
    public int OriginalOrder { get; set; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked != value)
            {
                _isChecked = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsDownloaded
    {
        get => _isDownloaded;
        set
        {
            if (_isDownloaded != value)
            {
                _isDownloaded = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsCollection => string.Equals(ItemType, "合集", System.StringComparison.Ordinal);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
