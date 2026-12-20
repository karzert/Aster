using System.Globalization;
using System.Text;

namespace Aster;

// Record output only. Never replay OSC, terminal requests, clipboard writes, or other control data.
internal sealed class HistoryDecoder(Action<string> append, Action erase)
{
    enum State { Text, Escape, Csi, String, StringEscape, Charset }
    State state;
    readonly StringBuilder row = new();
    readonly StringBuilder style = new();
    readonly StringBuilder parameters = new();
    int cells;
    bool carriageReturn;
    char high;
    public volatile int Columns = 120;
    public volatile bool Alternate;

    public void Clear()
    {
        row.Clear();
        parameters.Clear();
        style.Clear();
        cells = 0;
        high = '\0';
        carriageReturn = false;
        state = State.Text;
        Alternate = false;
    }

    void Commit()
    {
        append(row.ToString());
        row.Clear();
        cells = 0;
        carriageReturn = false;
    }

    void Print(Rune rune)
    {
        if (carriageReturn)
        {
            row.Clear();
            cells = 0;
            carriageReturn = false;
        }
        int width = Width(rune);
        if (cells + width > Columns || row.Length >= 16384) Commit();
        if (row.Length == 0) row.Append(style);
        if (rune.IsBmp) row.Append((char)rune.Value);
        else row.Append(rune.ToString());
        cells += width;
    }

    static int Width(Rune r)
    {
        int n = r.Value;
        if (n < 0x300) return 1;
        if (Rune.GetUnicodeCategory(r) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
            return 0;
        return n is >= 0x1100 and <= 0x115f or >= 0x2e80 and <= 0xa4cf or >= 0xac00 and <= 0xd7a3
            or >= 0xf900 and <= 0xfaff or >= 0xfe10 and <= 0xfe6f or >= 0xff01 and <= 0xff60
            or >= 0xffe0 and <= 0xffe6 or >= 0x1f300 and <= 0x1faff or >= 0x20000 and <= 0x3fffd ? 2 : 1;
    }

    public void Feed(ReadOnlySpan<char> data)
    {
        foreach (char c in data)
        {
            if (state != State.Text || c < ' ' || c is >= '\x7f' and <= '\x9f')
            {
                Control(c);
                continue;
            }
            if (Alternate) continue;
            if (high != '\0')
            {
                char lead = high;
                high = '\0';
                if (Rune.TryCreate(lead, c, out var pair)) { Print(pair); continue; }
                Print(Rune.ReplacementChar);
            }
            if (char.IsHighSurrogate(c)) high = c;
            else Print(Rune.TryCreate(c, out var rune) ? rune : Rune.ReplacementChar);
        }
    }

    void Control(char c)
    {
        if (state is State.String or State.StringEscape)
        {
            if (c is '\a' or '\x9c' or '\x18' or '\x1a' || state == State.StringEscape && c == '\\') state = State.Text;
            else state = c == '\e' ? State.StringEscape : State.String;
            return;
        }
        if (c == '\e') { state = State.Escape; return; }
        if (c == '\x9b') { parameters.Clear(); state = State.Csi; return; }
        if (c is '\x90' or '\x98' or '\x9d' or '\x9e' or '\x9f') { state = State.String; return; }
        if (state == State.Escape)
        {
            parameters.Clear();
            state = c switch
            {
                '[' => State.Csi,
                ']' or 'P' or 'X' or '^' or '_' => State.String,
                >= ' ' and <= '/' => State.Charset,
                _ => State.Text
            };
            if (c == 'c') { Clear(); erase(); }
            return;
        }
        if (state == State.Charset) { if (c >= '0') state = State.Text; return; }
        if (state == State.Csi)
        {
            if (c is >= '@' and <= '~')
            {
                state = State.Text;
                Apply(c, parameters.ToString());
            }
            else if (parameters.Length < 128) parameters.Append(c);
            return;
        }
        if (Alternate) return;
        switch (c)
        {
            case '\n': Commit(); break;
            case '\r': carriageReturn = true; break;
            case '\t':
                int spaces = 8 - cells % 8;
                for (int i = 0; i < spaces; i++) Print(new Rune(' '));
                break;
            case '\b' when cells > 0 && row.Length > 0:
                if (row[^1] != 'm' || row.ToString().LastIndexOf('\e') < 0)
                {
                    row.Length -= char.IsLowSurrogate(row[^1]) && row.Length > 1 ? 2 : 1;
                    cells--;
                }
                break;
        }
    }

    void Apply(char command, string args)
    {
        if (command is 'h' or 'l' && args.StartsWith('?'))
        {
            foreach (var arg in args[1..].Split(';'))
                if (arg is "47" or "1047" or "1049") Alternate = command == 'h';
            return;
        }
        if (Alternate) return;
        if (command == 'J' && args == "3") { Clear(); erase(); }
        if (command == 'K' && (args == "2" || carriageReturn)) { row.Clear(); cells = 0; }
        if (command != 'm' || args.AsSpan().IndexOfAnyExcept("0123456789;:") >= 0) return;
        bool reset = args is "" or "0" or "00";
        if (reset || style.Length > 256 || args.StartsWith("0;", StringComparison.Ordinal)) style.Clear();
        if (!reset) style.Append("\e[").Append(args).Append('m');
        if (row.Length > 0 && row.Length < 16384) row.Append("\e[").Append(args).Append('m');
    }
}
