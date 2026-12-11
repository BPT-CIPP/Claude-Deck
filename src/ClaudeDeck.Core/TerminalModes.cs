using System.Text;

namespace ClaudeDeck;

/// <summary>
/// The terminal modes a program sets once (CSI ? n h, CSI ? n l): the alternate screen, bracketed
/// paste, focus reports, mouse reporting, cursor visibility. They are in the oldest output, which
/// is dropped from the kept output first, so they are tracked as the output passes and given back
/// to a viewer that has been reset.
/// </summary>
public sealed class TerminalModes
{
    // The alternate screen first, so what follows is set in it.
    private static readonly int[] Tracked = [47, 1047, 1049, 1, 25, 1000, 1002, 1003, 1004, 1005, 1006, 1015, 2004];
    private readonly Dictionary<int, bool> state = [];
    private byte[] tail = [];

    /// <summary>Takes in a piece of output. A sequence cut at the end of a piece is finished by the next one.</summary>
    public void Feed(byte[] chunk)
    {
        var data = tail.Length == 0 ? chunk : [.. tail, .. chunk];
        tail = [];
        for (var i = 0; i < data.Length; i++)
        {
            if (data[i] != 0x1B) continue;
            // ESC [ ? params final
            if (i + 1 >= data.Length || (data[i + 1] == (byte)'[' && i + 2 >= data.Length) || (data[i + 1] == (byte)'[' && data[i + 2] == (byte)'?' && Unfinished(data, i + 3)))
            {
                if (data.Length - i <= 40) tail = data[i..];
                return;
            }
            if (data[i + 1] != (byte)'[' || data[i + 2] != (byte)'?') continue;
            var j = i + 3;
            while (j < data.Length && (data[j] is >= (byte)'0' and <= (byte)'9' || data[j] == (byte)';')) j++;
            if (j >= data.Length || data[j] is not ((byte)'h' or (byte)'l')) continue;
            var set = data[j] == (byte)'h';
            foreach (var part in Encoding.ASCII.GetString(data, i + 3, j - i - 3).Split(';'))
            {
                if (int.TryParse(part, out var mode) && Array.IndexOf(Tracked, mode) >= 0) state[mode] = set;
            }
            i = j;
        }
    }

    private static bool Unfinished(byte[] data, int from)
    {
        var j = from;
        while (j < data.Length && (data[j] is >= (byte)'0' and <= (byte)'9' || data[j] == (byte)';')) j++;
        return j >= data.Length;
    }

    /// <summary>The sequences that put a reset terminal in the modes the output last left it in; empty when none were seen.</summary>
    public byte[] Restore()
    {
        var text = new StringBuilder();
        foreach (var mode in Tracked)
        {
            if (state.TryGetValue(mode, out var set)) text.Append("\u001b[?").Append(mode).Append(set ? 'h' : 'l');
        }
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    public void Clear()
    {
        state.Clear();
        tail = [];
    }
}
