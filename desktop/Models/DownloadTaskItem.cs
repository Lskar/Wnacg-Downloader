using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WnacgMangaApp.Models;

public sealed class DownloadTaskItem : INotifyPropertyChanged
{
    private bool _isChecked = true;
    private string _status = "待下载";
    private string _statusDetail = "";
    private double _progress;
    private long _bytesReceived;
    private long _totalBytes;
    private string _sizeDisplay = "";
    private bool _isActive;
    private string _localSavedPath = "";
    private string _targetDirectory = "";
    private string _presetName = "";

    public string Id { get; set; } = "";
    public string Aid { get; set; } = "";
    public string ParentAid { get; set; } = "";
    public string MangaTitle { get; set; } = "";
    public string Title { get; set; } = "";
    public string ItemType { get; set; } = "单话";
    public string DownloadPageUrl { get; set; } = "";

    public string TargetDirectory
    {
        get => _targetDirectory;
        set
        {
            if (!string.Equals(_targetDirectory, value, System.StringComparison.Ordinal))
            {
                _targetDirectory = value;
                OnPropertyChanged();
            }
        }
    }

    public string PresetName
    {
        get => _presetName;
        set
        {
            if (!string.Equals(_presetName, value, System.StringComparison.Ordinal))
            {
                _presetName = value;
                OnPropertyChanged();
            }
        }
    }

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

    public string Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();
            }
        }
    }

    public string StatusDetail
    {
        get => _statusDetail;
        set
        {
            if (_statusDetail != value)
            {
                _statusDetail = value;
                OnPropertyChanged();
            }
        }
    }

    public double Progress
    {
        get => _progress;
        set
        {
            if (System.Math.Abs(_progress - value) > 0.01)
            {
                _progress = value;
                OnPropertyChanged();
            }
        }
    }

    public long BytesReceived
    {
        get => _bytesReceived;
        set
        {
            if (_bytesReceived != value)
            {
                _bytesReceived = value;
                OnPropertyChanged();
            }
        }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (_totalBytes != value)
            {
                _totalBytes = value;
                OnPropertyChanged();
            }
        }
    }

    public string SizeDisplay
    {
        get => _sizeDisplay;
        set
        {
            if (_sizeDisplay != value)
            {
                _sizeDisplay = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive != value)
            {
                _isActive = value;
                OnPropertyChanged();
            }
        }
    }

    public string LocalSavedPath
    {
        get => _localSavedPath;
        set
        {
            if (_localSavedPath != value)
            {
                _localSavedPath = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
