using System.Text;
using System.Text.RegularExpressions;

namespace Aster;

// One parser per SSH shell. Never delay interactive output to wait for the end of a line.
internal sealed partial class SshHighlight
{
    enum State { Text, Escape, Csi, String, StringEscape, Intermediate }
    State state;
    readonly char[] parameters = new char[64];
    int length;
    bool alternate, styled, promptLine, lineStart = true;
    const string Default = "\e[39m";

    [GeneratedRegex(@"^\s*\[?[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,63}@[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,252}(?=[:\] #$>])")]
    private static partial Regex Prompt();

    [GeneratedRegex(@"(?<![\w./@-])(?:TRACE|DEBUG|INFO|NOTICE|WARN(?:ING)?|ERROR|SEVERE|FATAL|CRITICAL|PANIC|(?<=\[)(?:trace|debug|info|notice|warn(?:ing)?|error|fatal|critical|panic)(?=\]))(?![\w./@-])")]
    private static partial Regex Level();

    static string Color(ReadOnlySpan<char> level) => char.ToUpperInvariant(level[0]) switch
    {
        'T' => "\e[90m",
        'D' => "\e[94m",
        'I' or 'N' => "\e[92m",
        'W' => "\e[93m",
        'E' or 'S' => "\e[91m",
        _ => "\e[95m"
    };

    public char[] Render(ReadOnlySpan<char> source)
    {
        StringBuilder? output = null;
        int copied = 0;
        for (int i = 0; i < source.Length;)
        {
            char c = source[i];
            if (state != State.Text || c < ' ' || c is >= '\x7f' and <= '\x9f')
            {
                Control(c);
                i++;
                continue;
            }

            int start = i++;
            while (i < source.Length && source[i] >= ' ' && source[i] is not (>= '\x7f' and <= '\x9f'))
                i++;
            var text = source[start..i];
            bool first = lineStart;
            lineStart = false;
            if (alternate || styled || promptLine) continue;

            if (first && text.Contains('@'))
            {
                foreach (var match in Prompt().EnumerateMatches(text))
                {
                    var token = text[..match.Length];
                    int user = start + token.Length - token.TrimStart().Length;
                    if (source[user] == '[') user++;
                    int at = start + token.IndexOf('@');
                    int end = start + match.Length;
                    output ??= new StringBuilder(source.Length + 64);
                    output.Append(source[copied..user]).Append("\e[92m").Append(source[user..at])
                        .Append(Default).Append('@').Append("\e[96m").Append(source[(at + 1)..end]).Append(Default);
                    copied = end;
                    promptLine = true;
                }
            }
            if (promptLine || text.Length < 4) continue;
            foreach (var match in Level().EnumerateMatches(text))
            {
                int index = start + match.Index;
                var level = text.Slice(match.Index, match.Length);
                output ??= new StringBuilder(source.Length + 64);
                output.Append(source[copied..index]).Append(Color(level)).Append(level).Append(Default);
                copied = index + match.Length;
            }
        }
        if (output == null) return source.ToArray();
        output.Append(source[copied..]);
        var result = new char[output.Length];
        output.CopyTo(0, result, 0, result.Length);
        return result;
    }

    // Control strings, split CSI sequences, server styles and alternate screens pass through unchanged.
    void Control(char c)
    {
        if (c is '\x18' or '\x1a' or '\x9c') { state = State.Text; return; }
        if (state is State.String or State.StringEscape)
        {
            if (c == '\a' || state == State.StringEscape && c == '\\') state = State.Text;
            else state = c == '\e' ? State.StringEscape : State.String;
            return;
        }
        if (c == '\e') { state = State.Escape; return; }
        if (c == '\x9b') { state = State.Csi; length = 0; return; }
        if (c is '\x90' or '\x98' or '\x9d' or '\x9e' or '\x9f') { state = State.String; return; }
        if (c is '\n' or '\r') { lineStart = true; promptLine = false; return; }
        if (state == State.Escape)
        {
            length = 0;
            state = c switch
            {
                '[' => State.Csi,
                ']' or 'P' or 'X' or '^' or '_' => State.String,
                >= ' ' and <= '/' => State.Intermediate,
                _ => State.Text
            };
            if (c == 'c') { alternate = styled = promptLine = false; lineStart = true; }
            return;
        }
        if (state == State.Intermediate && c >= '0') state = State.Text;
        if (state != State.Csi) return;
        if (c is < '@' or > '~')
        {
            if (length < parameters.Length) parameters[length++] = c;
            return;
        }
        state = State.Text;
        ReadOnlySpan<char> args = parameters.AsSpan(0, length);
        if (c == 'm')
            styled = args is not ("" or "0" or "00" or "39" or "0;0");
        if (c is 'h' or 'l' && args.StartsWith("?"))
        {
            foreach (var range in args[1..].Split(';'))
                if (args[1..][range] is "47" or "1047" or "1049") alternate = c == 'h';
        }
    }
}
