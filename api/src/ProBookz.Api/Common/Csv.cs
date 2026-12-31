using System.Text;

namespace ProBookz.Api.Common;

/// <summary>CSV for Excel. A text that starts like a formula gets an apostrophe, so opening the file never runs what a customer typed as a name.</summary>
public static class Csv
{
    public static string Cell(object? v)
    {
        var s = v?.ToString() ?? "";
        if (v is string && s.Length > 0 && (s[0] is '=' or '+' or '@' or '\t' or '\r' || s[0] == '-' && s.Length > 1 && !char.IsDigit(s[1]))) s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    public static string Line(params IEnumerable<object?> cells) => string.Join(",", cells.Select(Cell));

    public static IResult File(string name, string header, IEnumerable<string> lines) =>
        Results.File(Encoding.UTF8.GetBytes(header + "\n" + string.Concat(lines.Select(l => l + "\n"))), "text/csv", name);
}
