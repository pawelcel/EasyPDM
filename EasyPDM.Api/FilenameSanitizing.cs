using System.Text.RegularExpressions;

// Nazwy plików Windows nie mogą zawierać kilku znaków specjalnych -- ta sama lista i to samo
// zastąpienie podkreśleniem, dawniej reimplementowane niezależnie w każdym makrze CAD
// (SanitizeFilename w EasyPDM-SolidWorks, sanitize_filename w
// EasyPDM-FreeCAD -- każde z osobną, rozjeżdżającą się kopią: np. inny tekst zastępczy dla
// pustej nazwy w FreeCAD niż w SolidWorks). Jedno miejsce tutaj -- odpowiedzi API
// dorzucają gotowe "sanitizedFileName" obok "fileName".
//
// Fallback dla PUSTEJ nazwy celowo NIE jest tutaj -- to jedyny krok, gdzie ma znaczenie
// język interfejsu konkretnego makra (komunikat "brak nazwy" po polsku/angielsku/niemiecku),
// więc zostaje jako pojedyncza linijka po stronie klienta, używająca jego własnego systemu
// tłumaczeń. Ta funkcja może więc legalnie zwrócić pusty string.
static class FilenameSanitizing
{
    private static readonly Regex BadChars = new(@"[\\/:*?""<>|]", RegexOptions.Compiled);

    public static string Sanitize(string name) => BadChars.Replace(name, "_").Trim();

    // The name of an uploaded file as it may be stored and handed back: the last path segment
    // only, without control characters. The browser and the CAD add-ins send a bare name, but
    // the multipart header is the client's to write, and ASP.NET passes it on as it came -- a
    // name like "..\..\Desktop\x.FCStd" stored as is would come back to every add-in that
    // downloads the attachment, and an add-in joining it to its folder would write outside it.
    // The add-ins guard against that themselves too; this keeps such names out of the database.
    public static string Leaf(string? name)
    {
        var raw = name ?? "";
        var cut = Math.Max(raw.LastIndexOf('/'), raw.LastIndexOf('\\'));
        var leaf = new string(raw[(cut + 1)..].Where(c => !char.IsControl(c)).ToArray()).Trim();
        return leaf is "" or "." or ".." ? "file" : leaf;
    }

    // The ending of a file's own name for the name it gets in the storage. Only what every system
    // takes: a "?" from a Mac cannot be saved on Windows, a ":" there hides the content in a stream
    // beside an empty file, and a backup made on Linux has to be restorable on Windows. The name
    // the person sees is kept in the database as it was.
    public static string StoredExtension(string? name)
    {
        var extension = BadChars.Replace(Path.GetExtension(Leaf(name)), "_").TrimEnd('.', ' ');
        // Not in the middle of a character that takes two places.
        var end = Math.Min(extension.Length, 40);
        if (end < extension.Length && char.IsHighSurrogate(extension[end - 1]))
            end--;
        return extension[..end].TrimEnd('.', ' ');
    }

    // What unpacking a ZIP on Windows makes of a name the system does not take.
    public static string AsUnpackedOnWindows(string segment) => BadChars.Replace(segment, "_");
}
