using System.Text.RegularExpressions;

// Nazwy plików Windows nie mogą zawierać kilku znaków specjalnych -- ta sama lista i to samo
// zastąpienie podkreśleniem, dawniej reimplementowane niezależnie w każdym makrze CAD
// (SanitizeFilename w EasyPDM-SolidWorks/EasyPDM.Inventor, sanitize_filename w
// EasyPDM-FreeCAD -- każde z osobną, rozjeżdżającą się kopią: np. inny tekst zastępczy dla
// pustej nazwy w FreeCAD niż w SolidWorks/Inventor). Jedno miejsce tutaj -- odpowiedzi API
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
}
