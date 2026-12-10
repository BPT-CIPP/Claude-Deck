using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeDeck;

/// <summary>Something the person can act on: the message is shown to them as it is.</summary>
public sealed class UserError(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>JSON files: tolerant reads, atomic writes.</summary>
public static class JsonFiles
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // Claude Code writes some numbers as text (procStart, in sessions/<pid>.json).
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static string ReadText(string file)
    {
        var text = File.ReadAllText(file, Encoding.UTF8);
        return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
    }

    /// <summary>The file as JSON, or null when it is missing or unreadable.</summary>
    public static JsonNode? ReadNode(string file)
    {
        try { return JsonNode.Parse(ReadText(file)); } catch { return null; }
    }

    public static JsonNode? Parse(string text)
    {
        try { return JsonNode.Parse(text, documentOptions: Lenient); } catch { return null; }
    }

    public static T? Read<T>(string file) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(ReadText(file), Options); } catch { return null; }
    }

    /// <summary>
    /// Writes to a temp file, then renames over the target so readers never see a half-written
    /// file. The rename is retried because Windows briefly locks files another process has open. A
    /// symbolic link is written through, so the link itself stays a link.
    /// </summary>
    public static void WriteTextAtomic(string target, string text)
    {
        var file = target;
        try
        {
            if (new FileInfo(target).ResolveLinkTarget(returnFinalTarget: true) is { } real) file = real.FullName;
        }
        catch { /* doesn't exist yet */ }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = $"{file}.{Environment.ProcessId}.{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tmp, file, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 8 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(40 * (attempt + 1));
            }
            catch
            {
                try { File.Delete(tmp); } catch { /* already gone */ }
                throw;
            }
        }
    }

    public static void WriteAtomic<T>(string file, T value) => WriteTextAtomic(file, JsonSerializer.Serialize(value, Options));
}

public static class Clock
{
    /// <summary>Milliseconds since 1970, as the data files have always stored times.</summary>
    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public static class Args
{
    /// <summary>
    /// Splits a command-line fragment into arguments. Double quotes group words; \" is a literal quote.
    /// </summary>
    public static List<string> Parse(string? input)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        var s = input ?? "";
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (ch == '\\' && i + 1 < s.Length && s[i + 1] == '"')
            {
                current.Append('"');
                hasToken = true;
                i++;
            }
            else if (ch == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (!inQuotes && char.IsWhiteSpace(ch))
            {
                if (hasToken) args.Add(current.ToString());
                current.Clear();
                hasToken = false;
            }
            else
            {
                current.Append(ch);
                hasToken = true;
            }
        }
        if (inQuotes) throw new UserError("Extra arguments have an unclosed double quote.");
        if (hasToken) args.Add(current.ToString());
        return args;
    }

    /// <summary>
    /// An argument as CreateProcess's rules read it back (what claude.exe's own parser expects):
    /// quoted when it has spaces or quotes, backslashes doubled only before a quote, quotes as \".
    /// </summary>
    public static string Quote(string value)
    {
        if (value != "" && !value.Any(c => char.IsWhiteSpace(c) || c == '"')) return value;
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                slashes++;
                continue;
            }
            if (ch == '"')
            {
                result.Append('\\', slashes * 2 + 1).Append('"');
                slashes = 0;
                continue;
            }
            result.Append('\\', slashes).Append(ch);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    public static string CommandLine(IEnumerable<string> parts) => string.Join(' ', parts.Select(Quote));
}
