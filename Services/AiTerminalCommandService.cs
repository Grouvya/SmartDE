using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace GrouvyaDesktop.Services;

/// <summary>Turns a plain language task into a draft command using a local Ollama model.</summary>
public static class AiTerminalCommandService
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(120) };
    private static readonly Uri GenerateUri = new("http://127.0.0.1:11434/api/generate");
    private const int MaximumResponseBytes = 1024 * 1024;

    public static async Task<string> DraftCommandAsync(string request, string shell, string model, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request)) throw new ArgumentException("Describe what you want the command to do.", nameof(request));
        if (request.Length > 4000) throw new ArgumentException("Keep the description under 4,000 characters.", nameof(request));
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("Enter an Ollama model name.", nameof(model));

        string shellName = shell switch
        {
            "CMD" => "Windows Command Prompt (cmd.exe)",
            "WSL" => "Linux shell running in WSL",
            _ => "Windows PowerShell 5.1"
        };
        string prompt = $"""
            You write shell commands. The target shell is {shellName}.
            Translate the user's task into a complete, ready-to-review command or short script.
            Return only the command text, with no markdown fences or explanation.
            Never claim the command was run. Do not add destructive actions, privilege elevation,
            downloads, or changes beyond what the user explicitly requested. If a needed detail is
            unknown, use a clearly marked placeholder like <PATH> instead of guessing.

            User task: {request.Trim()}
            """;

        using var response = await Client.PostAsync(GenerateUri,
            new StringContent(JsonSerializer.Serialize(new { model = model.Trim(), prompt, stream = false, options = new { temperature = 0.2 } }), Encoding.UTF8, "application/json"),
            cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            string detail = await ReadBoundedResponseAsync(response.Content, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode == 404)
                throw new InvalidOperationException($"Ollama could not find model '{model.Trim()}'. Install it with: ollama pull {model.Trim()}");
            throw new InvalidOperationException($"Ollama returned {(int)response.StatusCode}: {detail}");
        }

        string responseJson = await ReadBoundedResponseAsync(response.Content, cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(responseJson);
        string draft = json.RootElement.TryGetProperty("response", out var value) ? value.GetString()?.Trim() ?? "" : "";
        if (draft.StartsWith("```", StringComparison.Ordinal))
        {
            int firstLine = draft.IndexOf('\n');
            if (firstLine >= 0) draft = draft[(firstLine + 1)..];
            int fence = draft.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) draft = draft[..fence];
            draft = draft.Trim();
        }
        if (string.IsNullOrWhiteSpace(draft)) throw new InvalidOperationException("The model returned an empty command. Try describing the task with more detail.");
        return draft;
    }

    private static async Task<string> ReadBoundedResponseAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long length && length > MaximumResponseBytes)
            throw new InvalidDataException("Ollama's response exceeded the 1 MiB limit.");

        await using var input = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream(Math.Min(MaximumResponseBytes, 64 * 1024));
        byte[] buffer = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > MaximumResponseBytes)
                throw new InvalidDataException("Ollama's response exceeded the 1 MiB limit.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }
}
