using System.Text;

namespace MediClinicTrack.Services;

// Builds a CSV file the safe way. Every report export uses this one class, so the
// quoting rules and the formula-injection guard live in one place.
//  - RFC 4180: a cell holding a comma, a double quote or a line break is wrapped in
//    double quotes, and any double quote inside it is doubled. Lines end with CRLF.
//  - CSV/formula injection: a cell that starts with = + - @ or a tab / carriage return
//    gets a single quote (') in front, so Excel shows it as text and never runs it.
//  - The file starts with a UTF-8 byte order mark, so Excel reads accented letters correctly.
public sealed class CsvWriter
{
    private readonly StringBuilder _text = new();

    public CsvWriter AddRow(params string?[] cells)
    {
        _text.Append(string.Join(",", cells.Select(Cell)));
        _text.Append("\r\n");
        return this;
    }

    public CsvWriter AddBlankLine()
    {
        _text.Append("\r\n");
        return this;
    }

    public override string ToString() => _text.ToString();

    // The finished file: UTF-8 byte order mark, then the text.
    public byte[] ToBytes()
    {
        var bom = Encoding.UTF8.GetPreamble();
        var body = new UTF8Encoding(false).GetBytes(_text.ToString());
        return [.. bom, .. body];
    }

    // One cell: first the injection guard, then the quoting.
    public static string Cell(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            text = "'" + text;

        if (text.IndexOfAny([',', '"', '\n', '\r']) >= 0)
            text = "\"" + text.Replace("\"", "\"\"") + "\"";

        return text;
    }
}
