using System.Collections.Concurrent;

// "Makro prosi o utworzenie elementu" — podawane JUŻ OTWARTEJ karcie przeglądarki, zamiast
// otwierania nowej na każdy komponent.
//
// Po co to w ogóle istnieje: wysyłając złożenie, makro potrzebuje formularza dla KAŻDEGO
// nowego komponentu. Dotąd otwierało na to osobną kartę, a przed każdą musiało pokazać
// natywne okno "OK" — nie dla potwierdzenia, tylko dlatego, że ochrona Windows przed
// kradzieżą fokusu przepuszcza PIERWSZE programowe otwarcie przeglądarki w danym biegu, a
// każde kolejne otwiera po cichu w tle. Bez tego kliknięcia karta z formularzem powstawała
// niewidoczna, a makro czekało w nieskończoność na dane, których nie dało się wpisać.
// Przy złożeniu na kilkadziesiąt części oznaczało to kilkadziesiąt kliknięć "OK" i
// kilkadziesiąt kart.
//
// Skoro aplikacja webowa i tak odpytuje serwer (postęp wysyłki, powiadomienia), nie musi
// powstawać żadna nowa karta: makro zostawia prośbę tutaj, a karta, która już jest otwarta
// i ma fokus, sama ją podejmuje i pokazuje ten sam formularz co dotąd.
//
// Ten sam wybór co w CreateTicketStore i TransferProgressStore: w pamięci procesu, bez
// tabeli, kluczowane UŻYTKOWNIKIEM, bo makro i przeglądarka są zalogowane tym samym kontem
// (most bilet->ciasteczko). Stan żyje minuty i nie musi przeżyć restartu — po restarcie
// makro po prostu wróci do otwierania karty, czyli do zachowania sprzed tej zmiany.
class CadRequestStore
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<Guid, CadRequest> _byUser = new();

    public void Publish(Guid userId, CadRequest request)
    {
        Sweep();
        _byUser[userId] = request;
    }

    public CadRequest? Get(Guid userId)
    {
        Sweep();
        return _byUser.TryGetValue(userId, out var request) ? request : null;
    }

    // Przeglądarka zgłasza "biorę to na siebie". To JEDYNY sygnał, po którym makro poznaje,
    // że ktoś naprawdę patrzy -- bez niego nie da się odróżnić otwartej karty od zamkniętej
    // przeglądarki, a różnica jest zasadnicza: w drugim przypadku makro MUSI wrócić do
    // otwierania karty, inaczej czekałoby na formularz, którego nikt nigdy nie zobaczy.
    //
    // The first tab to ask gets it: two tabs of one run (a duplicated tab carries the same run id)
    // would otherwise both show the form. `tab` tells them apart, so the tab that already has the
    // request may ask again -- its first answer can get lost on the way. Without it (a page loaded
    // before this) the request goes to whoever asks, as before.
    public bool MarkTaken(Guid userId, string ticket, string? tab = null)
    {
        // TryUpdate replaces only the very request read here: one published in between stays.
        return _byUser.TryGetValue(userId, out var request) && request.Ticket == ticket
            && (request.TakenAt is null || request.TakenBy == tab)
            && _byUser.TryUpdate(userId, request with { TakenAt = DateTime.UtcNow, TakenBy = tab }, request);
    }

    public void Clear(Guid userId, string? ticket = null)
    {
        if (ticket is null)
        {
            _byUser.TryRemove(userId, out _);
            return;
        }

        // Kasujemy TYLKO wtedy, gdy to wciąż ta sama prośba -- inaczej sprzątanie po
        // poprzednim komponencie usunęłoby prośbę o następny, zgłoszoną w międzyczasie.
        // Remove(pair) takes it out only if it is still that very request, in one step.
        if (_byUser.TryGetValue(userId, out var request) && request.Ticket == ticket)
            ((ICollection<KeyValuePair<Guid, CadRequest>>)_byUser).Remove(new(userId, request));
    }

    private void Sweep()
    {
        var cutoff = DateTime.UtcNow - MaxAge;
        foreach (var (key, value) in _byUser)
        {
            if (value.CreatedAt < cutoff)
                ((ICollection<KeyValuePair<Guid, CadRequest>>)_byUser).Remove(new(key, value));
        }
    }
}

record CadRequest(
    DateTime CreatedAt,
    DateTime? TakenAt,
    // Identyfikator JEDNEGO biegu makra, wygenerowany po stronie CAD-a i przekazany karcie,
    // ktora ten bieg otworzyl. Karta podejmuje WYLACZNIE prosby ze swoim wlasnym runId.
    //
    // Bez tego wystarczylo, ze to samo konto bylo zalogowane w przegladarce na DRUGIM
    // komputerze: prosba z komputera A trafiala do karty na komputerze B, ktora pokazywala
    // formularz zupelnie komus innemu (zgloszone z praktyki). Kluczowanie samym uzytkownikiem
    // zakladalo jeden bieg na osobe -- zalozenie falszywe, gdy ktos pracuje na dwoch maszynach.
    string RunId,
    string Ticket,
    string Mode,
    string? Name,
    string? ItemType,
    string? Material,
    long? DocumentSize,
    int? SuggestedItemNumber,
    // Komponent zlozenia, a nie element glowny wysylki: przegladarka nie pokazuje dla niego
    // wyboru projektu ani rodzica, bo jego miejsce w strukturze wynika z drzewa CAD.
    bool Component = false,
    // The browser tab that took it, see MarkTaken.
    string? TakenBy = null);
