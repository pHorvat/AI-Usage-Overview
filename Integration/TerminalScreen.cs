using System.Text;

namespace AIUsageOverview;

// Minimal virtual terminal: applies cursor movement and erase sequences so full-screen output renders as plain text lines.
internal sealed class TerminalScreen(int width, int height)
{
    private readonly List<string> _scrolled = [];
    private char[][] _grid = Enumerable.Range(0, height).Select(_ => Blank(width)).ToArray();
    private int _row, _column;

    private static char[] Blank(int width) => Enumerable.Repeat(' ', width).ToArray();

    public void Feed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\x1b')
            {
                if (i + 1 >= text.Length) return;
                switch (text[i + 1])
                {
                    case '[':
                        var end = i + 2;
                        while (end < text.Length && (text[end] < '@' || text[end] > '~')) end++;
                        if (end >= text.Length) return;
                        Control(text[(i + 2)..end], text[end]);
                        i = end;
                        break;
                    case ']': // OSC runs until BEL or ESC \
                        var stop = i + 2;
                        while (stop < text.Length && text[stop] != '\a' && !(text[stop] == '\x1b' && stop + 1 < text.Length && text[stop + 1] == '\\')) stop++;
                        i = stop < text.Length && text[stop] == '\x1b' ? stop + 1 : stop;
                        break;
                    default: i++; break;
                }
            }
            else if (ch == '\r') _column = 0;
            else if (ch == '\n') LineFeed();
            else if (ch == '\b') _column = Math.Max(0, _column - 1);
            else if (ch == '\t') _column = Math.Min(width - 1, (_column / 8 + 1) * 8);
            else if (ch >= ' ')
            {
                if (_column >= width) { _column = 0; LineFeed(); }
                _grid[_row][_column++] = ch;
            }
        }
    }

    public string Render()
    {
        var lines = _scrolled.Concat(_grid.Select(row => new string(row))).Select(line => line.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join('\n', lines);
    }

    private void LineFeed()
    {
        if (_row < height - 1) { _row++; return; }
        _scrolled.Add(new string(_grid[0]));
        _grid = [.. _grid.Skip(1), Blank(width)];
    }

    private static int Number(string[] parts, int index, int fallback) =>
        index < parts.Length && int.TryParse(parts[index], out var value) && value > 0 ? value : fallback;

    private void Control(string parameters, char command)
    {
        if (parameters.Length > 0 && "?>=<".Contains(parameters[0])) return;
        var parts = parameters.Split(';');
        var count = Number(parts, 0, 1);
        switch (command)
        {
            case 'A': _row = Math.Max(0, _row - count); break;
            case 'B': _row = Math.Min(height - 1, _row + count); break;
            case 'C': _column = Math.Min(width - 1, _column + count); break;
            case 'D': _column = Math.Max(0, _column - count); break;
            case 'E': _row = Math.Min(height - 1, _row + count); _column = 0; break;
            case 'F': _row = Math.Max(0, _row - count); _column = 0; break;
            case 'G': _column = Math.Min(width - 1, count - 1); break;
            case 'd': _row = Math.Min(height - 1, count - 1); break;
            case 'H' or 'f': _row = Math.Min(height - 1, count - 1); _column = Math.Min(width - 1, Number(parts, 1, 1) - 1); break;
            case 'J':
                var display = Mode(parts);
                if (display == 0) { Clear(_row, _column, width - 1); for (var y = _row + 1; y < height; y++) _grid[y] = Blank(width); }
                else if (display == 1) { Clear(_row, 0, _column); for (var y = 0; y < _row; y++) _grid[y] = Blank(width); }
                else for (var y = 0; y < height; y++) _grid[y] = Blank(width);
                break;
            case 'K':
                var line = Mode(parts);
                Clear(_row, line == 0 ? _column : 0, line == 1 ? _column : width - 1);
                break;
            case 'X': Clear(_row, _column, _column + count - 1); break;
        }
    }

    private static int Mode(string[] parts) => parts[0].Length > 0 && int.TryParse(parts[0], out var mode) ? mode : 0;

    private void Clear(int row, int from, int to)
    {
        for (var x = from; x <= to && x < width; x++) _grid[row][x] = ' ';
    }
}
