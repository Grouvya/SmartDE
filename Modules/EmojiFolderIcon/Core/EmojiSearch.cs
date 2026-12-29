using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace EmojiFolderIcon.Core
{
    public static class EmojiSearch
    {
        private sealed class Annotation
        {
            public string Name { get; set; } = "";
            public List<string> Terms { get; } = new();
        }

        private static readonly Lazy<Dictionary<string, Annotation>> Annotations = new(LoadAnnotations);

        public static string GetName(string emoji)
        {
            return Annotations.Value.TryGetValue(Normalize(emoji), out var annotation) &&
                   !string.IsNullOrEmpty(annotation.Name)
                ? annotation.Name
                : emoji;
        }

        public static bool Matches(string emoji, string category, string? query)
            => GetMatchScore(emoji, category, query) > 0;

        /// <summary>Returns a relevance score (0 = no match, higher = better match) for sorting search results.</summary>
        public static int GetMatchScore(string emoji, string category, string? query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return 1;

            query = query.Trim();
            string normalizedEmoji = Normalize(emoji);
            Annotations.Value.TryGetValue(normalizedEmoji, out var annotation);
            int totalScore = 0;

            foreach (string word in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                string normalizedWord = Normalize(word);
                int wordScore = 0;

                if (normalizedWord.Length > 0 && normalizedEmoji.Contains(normalizedWord, StringComparison.Ordinal))
                    wordScore = Math.Max(wordScore, 4);

                if (annotation != null)
                {
                    if (string.Equals(annotation.Name, word, StringComparison.OrdinalIgnoreCase))
                        wordScore = Math.Max(wordScore, 4);
                    else if (annotation.Name.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                        wordScore = Math.Max(wordScore, 3);
                    else if (annotation.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
                        wordScore = Math.Max(wordScore, 2);
                    else if (annotation.Terms.Exists(term => term.Contains(word, StringComparison.OrdinalIgnoreCase)))
                        wordScore = Math.Max(wordScore, 1);
                }

                if (wordScore == 0 && category.Contains(word, StringComparison.OrdinalIgnoreCase))
                    wordScore = 1;

                if (wordScore == 0 && MatchesWorkflowAlias(normalizedEmoji, word))
                    wordScore = 2;

                if (wordScore == 0)
                    return 0;

                totalScore += wordScore;
            }
            return totalScore;
        }

        private static bool MatchesWorkflowAlias(string normalizedEmoji, string word)
        {
            foreach (var (keywords, emoji) in FolderSuggestions)
            {
                if (string.Equals(Normalize(emoji), normalizedEmoji, StringComparison.Ordinal) &&
                    keywords.Any(k => k.Contains(word, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            return false;
        }

        private static readonly (string[] Keywords, string Emoji)[] FolderSuggestions =
        {
            (new[] { "music", "audio", "song", "mp3", "podcast", "sound" }, "🎵"),
            (new[] { "photo", "photos", "picture", "pictures", "image", "images", "camera", "screenshot" }, "📷"),
            (new[] { "video", "videos", "movie", "movies", "film", "cinema" }, "🎬"),
            (new[] { "doc", "docs", "document", "documents", "notes", "text", "pdf" }, "📄"),
            (new[] { "download", "downloads", "inbox" }, "📥"),
            (new[] { "game", "games", "gaming", "steam", "play" }, "🎮"),
            (new[] { "work", "office", "job", "business", "client" }, "💼"),
            (new[] { "code", "dev", "development", "src", "source", "git", "repo", "app", "software" }, "💻"),
            (new[] { "finance", "money", "tax", "taxes", "budget", "bank", "invoice" }, "💰"),
            (new[] { "book", "books", "ebook", "read", "library", "study", "school" }, "📚"),
            (new[] { "travel", "trip", "vacation", "flight", "holiday" }, "✈️"),
            (new[] { "archive", "backup", "zip", "pkg", "package", "dist" }, "📦"),
            (new[] { "art", "design", "ui", "ux", "sketch", "figma", "draw" }, "🎨"),
            (new[] { "favorite", "favorites", "star", "important", "starred" }, "⭐"),
            (new[] { "secure", "secret", "private", "key", "password", "vault" }, "🔒"),
            (new[] { "trash", "temp", "tmp", "old", "bin" }, "🗑️"),
            (new[] { "bug", "bugs", "issue", "issues", "debug", "fix" }, "🐛"),
            (new[] { "todo", "tasks", "checklist", "plan", "notes" }, "📝"),
            (new[] { "urgent", "alert", "warning", "hotfix", "critical" }, "🚨"),
            (new[] { "wip", "draft", "staging", "build", "construction" }, "🚧"),
            (new[] { "api", "plugin", "extension", "sdk", "webhook" }, "🔌"),
            (new[] { "test", "tests", "qa", "spec", "verify" }, "🧪"),
            (new[] { "deploy", "release", "launch", "ship", "prod" }, "🚀"),
            (new[] { "config", "settings", "env", "tools", "scripts" }, "⚙️")
        };

        /// <summary>Suggests a fitting emoji for a folder path based on its name, or null if no match is found.</summary>
        public static string? SuggestEmojiForFolderName(string folderPath, IEnumerable<string> availableEmojis)
            => SuggestEmojiForFolderName(folderPath, availableEmojis, null);

        /// <summary>Suggests a fitting emoji for a folder path, checking optional custom keyword rules first.</summary>
        public static string? SuggestEmojiForFolderName(
            string folderPath, IEnumerable<string> availableEmojis, IReadOnlyDictionary<string, string>? customRules)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                return null;

            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folderPath));
            if (string.IsNullOrWhiteSpace(name))
                return null;

            var tokens = System.Text.RegularExpressions.Regex
                .Replace(name, "([a-z])([A-Z])", "$1 $2")
                .Split(new[] { ' ', '_', '-', '.', '(', ')', '[', ']' }, StringSplitOptions.RemoveEmptyEntries);

            var available = availableEmojis as ICollection<string> ?? availableEmojis.ToList();
            if (customRules != null && customRules.Count > 0)
            {
                foreach (string token in tokens)
                {
                    foreach (var (key, emoji) in customRules)
                    {
                        if (string.Equals(key, token, StringComparison.OrdinalIgnoreCase) &&
                            available.Contains(emoji))
                            return emoji;
                    }
                }
            }

            foreach (string token in tokens)
            {
                foreach (var (keywords, emoji) in FolderSuggestions)
                {
                    if (keywords.Any(k => string.Equals(k, token, StringComparison.OrdinalIgnoreCase)) &&
                        available.Contains(emoji))
                        return emoji;
                }
            }

            foreach (string token in tokens)
            {
                if (token.Length < 2) continue;
                foreach (string emoji in available)
                {
                    if (Matches(emoji, "", token))
                        return emoji;
                }
            }
            return null;
        }

        private static string Normalize(string value) => value.Replace("\uFE0F", "").Replace("\uFE0E", "");

        private static Dictionary<string, Annotation> LoadAnnotations()
        {
            var result = new Dictionary<string, Annotation>(StringComparer.Ordinal);
            foreach (string resource in new[] { "EmojiFolderIcon.Annotations", "EmojiFolderIcon.DerivedAnnotations" })
            {
                using var stream = typeof(EmojiSearch).Assembly.GetManifestResourceStream(resource)
                    ?? throw new InvalidDataException($"Missing emoji annotation resource: {resource}");
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Ignore,
                    XmlResolver = null
                });
                foreach (var element in XDocument.Load(reader).Descendants("annotation"))
                {
                    string? emoji = (string?)element.Attribute("cp");
                    if (string.IsNullOrEmpty(emoji) || string.IsNullOrWhiteSpace(element.Value))
                        continue;
                    string key = Normalize(emoji);
                    if (!result.TryGetValue(key, out var annotation))
                        result.Add(key, annotation = new Annotation());
                    if ((string?)element.Attribute("type") == "tts")
                        annotation.Name = element.Value;
                    else
                        annotation.Terms.Add(element.Value);
                }
            }
            return result;
        }
    }
}
