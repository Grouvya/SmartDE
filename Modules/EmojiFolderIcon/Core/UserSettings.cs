using System.Text.Json;
using System.Text.Json.Serialization;

namespace EmojiFolderIcon.Core;

/// <summary>Preferences stored by <see cref="SettingsService"/>.</summary>
public sealed class UserSettings
{
    public const int CurrentVersion = 1;
    public const int MaxRecentEmojis = 30;
    public const int MaxRecentFolders = 15;

    public int Version { get; set; } = CurrentVersion;
    public List<string> Favorites { get; set; } = new();
    public List<string> RecentEmojis { get; set; } = new();
    public List<string> RecentFolders { get; set; } = new();
    public List<string> CustomizedFolders { get; set; } = new();
    public string Theme { get; set; } = "Light";
    public string? SelectedEmoji { get; set; }
    public bool PortableMode { get; set; }
    public string BackgroundPreview { get; set; } = "Keep";
    public bool FolderBadgeEnabled { get; set; }
    public string FolderBadgeColor { get; set; } = "#F5C242";
    public int SkinTone { get; set; }
    public Dictionary<string, string> CustomFolderRules { get; set; } = new();
    public List<IconPreset> Presets { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; set; }

    /// <summary>Adds an emoji to the front of the recent list, removing duplicates and older entries.</summary>
    public void AddRecentEmoji(string emoji)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(emoji);
        RecentEmojis ??= new();
        RecentEmojis.RemoveAll(item => string.Equals(item, emoji, StringComparison.Ordinal));
        RecentEmojis.Insert(0, emoji);
        if (RecentEmojis.Count > MaxRecentEmojis)
            RecentEmojis.RemoveRange(MaxRecentEmojis, RecentEmojis.Count - MaxRecentEmojis);
    }

    public sealed class IconPreset
    {
        public string Name { get; set; } = "";
        public string? Emoji { get; set; }
        public byte[]? Image { get; set; }
        public int Background { get; set; }
        public int Crop { get; set; }
        public double Zoom { get; set; } = 1;
        public double CropX { get; set; } = 0.5;
        public double CropY { get; set; } = 0.5;
        public int Tolerance { get; set; } = 16;
        public int Rotation { get; set; }
        public bool FlipHorizontal { get; set; }
        public int Padding { get; set; }
        public int Mask { get; set; }
        public bool FolderBadgeEnabled { get; set; }
        public string FolderBadgeColor { get; set; } = "#F5C242";
        public string? MonogramText { get; set; }
        public string? MonogramBg { get; set; }
        public string? MonogramFg { get; set; }
        public string? MonogramFont { get; set; }
    }

    /// <summary>Adds a favorite once, retaining its original position if already present.</summary>
    public void AddFavorite(string emoji)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(emoji);
        Favorites ??= new();
        if (!Favorites.Contains(emoji, StringComparer.Ordinal))
            Favorites.Add(emoji);
    }

    public bool RemoveFavorite(string emoji)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(emoji);
        return Favorites?.RemoveAll(item => string.Equals(item, emoji, StringComparison.Ordinal)) > 0;
    }

    /// <summary>Adds a folder path to the front of RecentFolders, deduplicating case-insensitively.</summary>
    public void AddRecentFolder(string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        RecentFolders ??= new();
        RecentFolders.RemoveAll(item => string.Equals(item, folderPath, StringComparison.OrdinalIgnoreCase));
        RecentFolders.Insert(0, folderPath);
        if (RecentFolders.Count > MaxRecentFolders)
            RecentFolders.RemoveRange(MaxRecentFolders, RecentFolders.Count - MaxRecentFolders);
    }

    public void AddCustomizedFolder(string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        CustomizedFolders ??= new();
        if (!CustomizedFolders.Contains(folderPath, StringComparer.OrdinalIgnoreCase))
            CustomizedFolders.Add(folderPath);
    }

    public bool RemoveCustomizedFolder(string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        return CustomizedFolders?.RemoveAll(item => string.Equals(item, folderPath, StringComparison.OrdinalIgnoreCase)) > 0;
    }
}
