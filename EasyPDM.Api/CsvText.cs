using System.Text;

// Reads a CSV file as people save it: comma, semicolon or tab between the fields, quoted or not,
// UTF-8 or what an older Excel writes.
static class CsvText
{
    // Unicode when the bytes are valid as such; otherwise the Windows code page of the user's language.
    public static string Decode(byte[] bytes, string? language)
    {
        if (bytes is [0xFF, 0xFE, ..])
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..])
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        var start = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, start, bytes.Length - start);
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(language == "pl" ? 1250 : 1252)!.GetString(bytes);
        }
    }

    // Each record with its row as a spreadsheet numbers it: a cell of several lines is one row. Empty
    // ones are left out. badQuotes is the first row with a quoted field that never ends or goes on
    // after its closing quote: a forgotten quote swallows the rows after it, up to the next quote.
    public static List<(int Line, List<string> Fields)> Parse(string text, out int? badQuotes)
    {
        badQuotes = null;
        var closed = false;
        var separator = Separator(text);
        var records = new List<(int, List<string>)>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        int record = 1;

        void EndField()
        {
            fields.Add(field.ToString().Trim());
            field.Clear();
            closed = false;
        }
        void EndRecord()
        {
            EndField();
            if (fields.Any(f => f.Length > 0))
                records.Add((record, fields));
            fields = [];
            record++;
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"')
                    field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                    closed = true;
                }
            }
            else if (c == '"' && !closed && field.ToString().Trim().Length == 0)
            {
                field.Clear();
                quoted = true;
            }
            else if (c == separator)
                EndField();
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                EndRecord();
            }
            else
            {
                if (closed && !char.IsWhiteSpace(c))
                    badQuotes ??= record;
                field.Append(c);
            }
        }
        if (quoted)
            badQuotes ??= record;
        if (field.Length > 0 || fields.Count > 0)
            EndRecord();
        return records;
    }

    private static char Separator(string text)
    {
        var counts = new Dictionary<char, int> { [';'] = 0, ['\t'] = 0, [','] = 0 };
        var quoted = false;
        foreach (var c in text.TrimStart('\r', '\n'))
        {
            if (c == '"')
                quoted = !quoted;
            else if (!quoted && c is '\n' or '\r')
                break;
            else if (!quoted && counts.ContainsKey(c))
                counts[c]++;
        }
        return counts.MaxBy(p => p.Value).Key;
    }
}
