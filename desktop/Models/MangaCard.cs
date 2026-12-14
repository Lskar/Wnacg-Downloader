using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace WnacgMangaApp.Models;

public sealed class MangaCard : INotifyPropertyChanged
{
    private BitmapImage? _coverImage;
    private bool _isCoverLoading = true;
    private bool _isFavorite;
    private string _readStatus = "reading";
    private bool _isCollection;
    private int _mergedCount = 1;

    public string Aid { get; set; } = "";
    public string Title { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string PageUrl { get; set; } = "";
    public string InfoText { get; set; } = "";
    public string CategoryName { get; set; } = "韩漫";
    public string Author { get; set; } = "";
    public bool IsKoreanManga { get; set; }
    public string SeriesKey { get; set; } = "";
    public string RawTitle { get; set; } = "";
    public List<MangaCard> MergedSiblings { get; set; } = new();
    public List<SavedChapterEntry> SavedChapters { get; set; } = new();

    public bool ShowTypeBadge => IsKoreanManga;

    public bool IsCollection
    {
        get => _isCollection;
        set
        {
            if (_isCollection != value)
            {
                _isCollection = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CardTypeBadge));
            }
        }
    }

    public int MergedCount
    {
        get => _mergedCount;
        set
        {
            if (_mergedCount != value)
            {
                _mergedCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CardTypeBadge));
            }
        }
    }

    public string CardTypeBadge => _isCollection
        ? "合集"
        : (_mergedCount > 1 ? $"单集 · {_mergedCount}" : "单集");

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                OnPropertyChanged();
            }
        }
    }

    public string ReadStatus
    {
        get => _readStatus;
        set
        {
            var normalized = NormalizeReadStatus(value);
            if (!string.Equals(_readStatus, normalized, StringComparison.Ordinal))
            {
                _readStatus = normalized;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ReadStatusLabel));
            }
        }
    }

    public string ReadStatusLabel => _readStatus switch
    {
        "wish" => "想看",
        "read" => "看过",
        "onhold" => "搁置",
        "dropped" => "抛弃",
        _ => "在看"
    };

    public static string NormalizeReadStatus(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "wish" => "wish",
        "read" or "watched" => "read",
        "onhold" => "onhold",
        "dropped" => "dropped",
        _ => "reading"
    };

    public BitmapImage? CoverImage
    {
        get => _coverImage;
        set
        {
            if (!Equals(_coverImage, value))
            {
                _coverImage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasCoverImage));
            }
        }
    }

    public bool IsCoverLoading
    {
        get => _isCoverLoading;
        set
        {
            if (_isCoverLoading != value)
            {
                _isCoverLoading = value;
                OnPropertyChanged();
            }
        }
    }

    public bool HasCoverImage => _coverImage != null;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
