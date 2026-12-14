using System;
using System.Text.Json.Serialization;

namespace WnacgMangaApp.Models;

public sealed class DownloadLocationPreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Directory { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public string DisplayLabel => Name;

    public override string ToString() => Name;

    public DownloadLocationPreset Clone() => new()
    {
        Id = Id,
        Name = Name,
        Directory = Directory,
        CreatedAtUtc = CreatedAtUtc
    };
}
