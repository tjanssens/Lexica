using ClosedXML.Excel;
using Lexica.Core.Entities;
using Lexica.Core.Enums;
using Lexica.Infrastructure.Data;
using Lexica.Shared.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Lexica.Infrastructure.Services;

public class ExcelImportService(AppDbContext db, IMemoryCache cache)
{
    // Preview-resultaten worden tijdelijk bewaard tot de gebruiker bevestigt. IMemoryCache is
    // thread-safe (dit is een Scoped service, dus geen gedeelde instantiestate mogelijk) en ruimt
    // niet-bevestigde sessies automatisch op na de vervaltijd.
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(30);

    private static string SessionKey(string sessionId) => $"import-session:{sessionId}";

    // Wat tussen preview en bevestiging bewaard wordt. TargetSetId is gezet bij een import
    // vanuit een set: alle geldige woorden (nieuw én bestaand) worden dan aan die set gekoppeld.
    private sealed record ImportSession(List<ImportPreviewRow> Rows, Guid? TargetSetId);

    // Eén ingelezen rij, nog niet gevalideerd. Komt uit een Excel-bestand of uit een lijst
    // (term, vertaling)-paren, bv. herkend op een foto.
    private sealed record RawRow(
        int RowNumber, string? Number, string? Language, string? Term, string? Translation,
        string? PartOfSpeech, string? Notes, string? Easiness, string? Interval,
        string? Repetitions, string? DueDate, string? Group);

    // defaultLanguage: taal/vak voor rijen met een lege taalkolom (algemene import zonder set).
    public Task<ImportPreviewResponse> Preview(Stream fileStream, Guid userId, Guid? targetSetId = null, Language? defaultLanguage = null)
    {
        var fallbackLanguage = targetSetId.HasValue ? null : defaultLanguage?.ToString();
        var rawRows = new List<RawRow>();
        using (var workbook = OpenWorkbook(fileStream))
        {
            var worksheet = workbook.Worksheets.First();
            var headerRow = worksheet.Row(1);

            // Map column indices by header name
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int col = 1; col <= headerRow.LastCellUsed()?.Address.ColumnNumber; col++)
            {
                var header = headerRow.Cell(col).GetString().Trim().TrimEnd('*');
                if (!string.IsNullOrEmpty(header))
                    columns[header] = col;
            }

            for (int row = 2; row <= worksheet.LastRowUsed()?.RowNumber(); row++)
            {
                var wsRow = worksheet.Row(row);
                rawRows.Add(new RawRow(
                    row,
                    GetCellValue(wsRow, columns, "number"),
                    GetCellValue(wsRow, columns, "language") ?? fallbackLanguage,
                    GetCellValue(wsRow, columns, "term"),
                    GetCellValue(wsRow, columns, "translation"),
                    GetCellValue(wsRow, columns, "part_of_speech"),
                    GetCellValue(wsRow, columns, "notes"),
                    GetCellValue(wsRow, columns, "easiness"),
                    GetCellValue(wsRow, columns, "interval"),
                    GetCellValue(wsRow, columns, "repetitions"),
                    GetCellValue(wsRow, columns, "due_date"),
                    GetCellValue(wsRow, columns, "group")));
            }
        }
        return BuildPreview(rawRows, userId, targetSetId);
    }

    // Preview voor een lijst (term, vertaling)-paren zonder Excel, bv. herkend op een foto.
    // In een set valt de taal terug op die van de set; zonder set geeft de gebruiker de taal mee.
    // Een kapot of niet-ondersteund bestand geeft een duidelijke melding (400) in plaats van een crash.
    private static XLWorkbook OpenWorkbook(Stream fileStream)
    {
        try
        {
            return new XLWorkbook(fileStream);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException(
                "Dit Excel-bestand kan niet gelezen worden. Open het in Excel, sla het opnieuw op als .xlsx en probeer opnieuw.", ex);
        }
    }

    public Task<ImportPreviewResponse> PreviewRows(IEnumerable<ImportRowInput> input, Guid userId, Guid? targetSetId, Language? language = null)
    {
        var languageStr = targetSetId.HasValue ? null : language?.ToString();
        var rawRows = input
            .Select((r, i) => new RawRow(
                i + 1, null, languageStr, Clean(r.Term), Clean(r.Translation),
                null, null, null, null, null, null, null))
            .ToList();
        return BuildPreview(rawRows, userId, targetSetId);
    }

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private async Task<ImportPreviewResponse> BuildPreview(List<RawRow> rawRows, Guid userId, Guid? targetSetId)
    {
        var rows = new List<ImportPreviewRow>();

        // Bij import in een set: enkel woorden in de taal van de set zijn toegelaten. Een lege
        // taalkolom valt terug op de taal van de set. Woorden die al in de set zitten markeren we.
        Language? setLanguage = null;
        var termsInSet = new HashSet<string>();
        if (targetSetId.HasValue)
        {
            var set = await db.Sets.FirstOrDefaultAsync(s => s.Id == targetSetId.Value && s.UserId == userId)
                ?? throw new KeyNotFoundException("Set niet gevonden.");
            setLanguage = set.Language;
            var setTerms = await db.SetWords
                .Where(sw => sw.SetId == set.Id)
                .Select(sw => sw.Word.Term)
                .ToListAsync();
            termsInSet = setTerms.Select(NormalizeTerm).ToHashSet();
        }

        // Bestaande woorden bepalen de identiteit (genormaliseerde term + taal) en
        // het startpunt voor de hernummering (hoogste nummer per taal).
        var existingWords = await db.Words
            .Where(w => w.UserId == userId)
            .Select(w => new { w.Language, w.Number, w.Term })
            .ToListAsync();

        var existingTerms = new HashSet<(Language, string)>();
        var nextNumber = new Dictionary<Language, int>();
        foreach (var w in existingWords)
        {
            existingTerms.Add((w.Language, NormalizeTerm(w.Term)));
            nextNumber[w.Language] = Math.Max(nextNumber.GetValueOrDefault(w.Language), w.Number);
        }

        // Termen die binnen dít bestand al een nummer toegewezen kregen (in-bestand-dubbels).
        var seenInFile = new HashSet<(Language, string)>();
        // Unieke termen die bij bevestiging nieuw aan de set gekoppeld worden.
        var toAddToSet = new HashSet<string>();

        foreach (var raw in rawRows)
        {
            var errors = new List<string>();
            var row = raw.RowNumber;
            var numberStr = raw.Number;
            var langStr = raw.Language;
            var term = raw.Term;
            var translation = raw.Translation;
            var partOfSpeech = raw.PartOfSpeech;
            var notes = raw.Notes;
            var easinessStr = raw.Easiness;
            var intervalStr = raw.Interval;
            var repsStr = raw.Repetitions;
            var dueDateStr = raw.DueDate;
            var group = raw.Group;

            // Lege rij overslaan. Het nummer is niet langer leidend — de term is de identiteit.
            if (string.IsNullOrEmpty(term) && string.IsNullOrEmpty(translation)) continue;

            // Nummer uit Excel is enkel informatief; het wordt bij import opnieuw toegekend.
            int? originalNumber = int.TryParse(numberStr, out var parsedNumber) ? parsedNumber : null;

            if (string.IsNullOrEmpty(term)) errors.Add("Term is verplicht");
            if (string.IsNullOrEmpty(translation)) errors.Add("Vertaling is verplicht");
            if (setLanguage.HasValue && string.IsNullOrEmpty(langStr))
                langStr = setLanguage.Value.ToString();
            if (!TryParseLanguage(langStr, out var lang)) errors.Add("Ongeldige taal");
            else if (setLanguage.HasValue && lang != setLanguage.Value)
                errors.Add($"Taal past niet bij de set ({setLanguage.Value})");

            double? easiness = string.IsNullOrEmpty(easinessStr) ? null : double.TryParse(easinessStr, out var ef) ? ef : null;
            int? interval = string.IsNullOrEmpty(intervalStr) ? null : int.TryParse(intervalStr, out var iv) ? iv : null;
            int? reps = string.IsNullOrEmpty(repsStr) ? null : int.TryParse(repsStr, out var rp) ? rp : null;
            DateTime? dueDate = string.IsNullOrEmpty(dueDateStr) ? null : DateTime.TryParse(dueDateStr, out var dd) ? dd : null;

            var isDuplicate = false;
            var alreadyInSet = false;
            var assignedNumber = originalNumber ?? 0;
            var numberChanged = false;

            if (errors.Count == 0)
            {
                var key = (lang, NormalizeTerm(term!));
                alreadyInSet = setLanguage.HasValue && termsInSet.Contains(key.Item2);
                if (setLanguage.HasValue && !alreadyInSet) toAddToSet.Add(key.Item2);
                if (existingTerms.Contains(key) || seenInFile.Contains(key))
                {
                    isDuplicate = true;
                }
                else
                {
                    seenInFile.Add(key);
                    assignedNumber = NextNumber(nextNumber, lang);
                    numberChanged = originalNumber != assignedNumber;
                }
            }

            rows.Add(new ImportPreviewRow(
                row, originalNumber, assignedNumber, langStr ?? "", term ?? "", translation ?? "",
                partOfSpeech, notes, easiness, interval, reps, dueDate,
                group, isDuplicate, numberChanged, errors, alreadyInSet));
        }

        var sessionId = Guid.NewGuid().ToString();
        cache.Set(SessionKey(sessionId), new ImportSession(rows, targetSetId), SessionLifetime);

        return new ImportPreviewResponse(
            rows,
            rows.Count(r => r.Errors.Count == 0 && !r.IsDuplicate),
            rows.Count(r => r.IsDuplicate),
            rows.Count(r => r.Errors.Count > 0),
            rows.Count(r => r.NumberChanged),
            sessionId,
            toAddToSet.Count
        );
    }

    public async Task<ImportResultResponse> Confirm(string sessionId, Guid userId, bool updateDuplicates, Guid? targetSetId = null)
    {
        if (!cache.TryGetValue(SessionKey(sessionId), out ImportSession? session) || session is null)
            throw new InvalidOperationException("Import sessie niet gevonden.");

        // Een sessie hoort bij precies één doel: de algemene import of één specifieke set.
        if (session.TargetSetId != targetSetId)
            throw new InvalidOperationException("Import sessie hoort niet bij deze set.");

        var rows = session.Rows;
        int imported = 0, updated = 0, skipped = 0, errors = 0, addedToSet = 0;

        Set? targetSet = null;
        var wordIdsInSet = new HashSet<Guid>();
        if (targetSetId.HasValue)
        {
            targetSet = await db.Sets.FirstOrDefaultAsync(s => s.Id == targetSetId.Value && s.UserId == userId)
                ?? throw new KeyNotFoundException("Set niet gevonden.");
            wordIdsInSet = (await db.SetWords
                .Where(sw => sw.SetId == targetSet.Id)
                .Select(sw => sw.WordId)
                .ToListAsync()).ToHashSet();
        }

        void AddToSet(Word w)
        {
            if (targetSet == null || w.Language != targetSet.Language || !wordIdsInSet.Add(w.Id)) return;
            db.SetWords.Add(new SetWord { SetId = targetSet.Id, WordId = w.Id });
            addedToSet++;
        }

        // Match op (taal, genormaliseerde term) tegen de actuele DB en hernummer per taal.
        // We herberekenen hier i.p.v. het preview-nummer te hergebruiken, zodat de toegekende
        // nummers niet botsen met de unieke index (UserId, Language, Number) als de DB intussen wijzigde.
        var existing = await db.Words.Where(w => w.UserId == userId).ToListAsync();
        var byTerm = new Dictionary<(Language, string), Word>();
        var nextNumber = new Dictionary<Language, int>();
        foreach (var w in existing)
        {
            byTerm[(w.Language, NormalizeTerm(w.Term))] = w;
            nextNumber[w.Language] = Math.Max(nextNumber.GetValueOrDefault(w.Language), w.Number);
        }

        foreach (var row in rows)
        {
            if (row.Errors.Count > 0) { errors++; continue; }
            if (!TryParseLanguage(row.Language, out var lang)) { errors++; continue; }

            var key = (lang, NormalizeTerm(row.Term));

            // Bestaand woord (in DB of eerder in deze import aangemaakt) met dezelfde term+taal.
            if (byTerm.TryGetValue(key, out var existingWord))
            {
                AddToSet(existingWord);
                if (updateDuplicates)
                {
                    existingWord.Term = row.Term;
                    existingWord.Translation = row.Translation;
                    existingWord.PartOfSpeech = row.PartOfSpeech;

                    var progress = await db.UserWordProgress
                        .FirstOrDefaultAsync(p => p.UserId == userId && p.WordId == existingWord.Id);
                    if (progress == null)
                    {
                        progress = new UserWordProgress { UserId = userId, WordId = existingWord.Id };
                        db.UserWordProgress.Add(progress);
                    }
                    progress.Notes = row.Notes;
                    if (row.Easiness.HasValue) progress.Easiness = row.Easiness.Value;
                    if (row.Interval.HasValue) progress.Interval = row.Interval.Value;
                    if (row.Repetitions.HasValue) progress.Repetitions = row.Repetitions.Value;
                    if (row.DueDate.HasValue) progress.DueDate = row.DueDate.Value;
                    updated++;
                }
                else
                {
                    skipped++;
                }
                continue;
            }

            var word = new Word
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Number = NextNumber(nextNumber, lang),
                Language = lang,
                Term = row.Term,
                Translation = row.Translation,
                PartOfSpeech = row.PartOfSpeech
            };
            db.Words.Add(word);
            byTerm[key] = word;
            AddToSet(word);

            var wordProgress = new UserWordProgress
            {
                UserId = userId,
                WordId = word.Id,
                Notes = row.Notes,
                Easiness = row.Easiness ?? 2.5,
                Interval = row.Interval ?? 0,
                Repetitions = row.Repetitions ?? 0,
                DueDate = row.DueDate ?? DateTime.UtcNow.Date
            };
            db.UserWordProgress.Add(wordProgress);

            // Handle group assignment
            if (!string.IsNullOrEmpty(row.Group))
            {
                var group = await db.Groups.FirstOrDefaultAsync(g =>
                    g.UserId == userId && g.Name == row.Group && g.Language == lang);
                if (group == null)
                {
                    group = new Group
                    {
                        Id = Guid.NewGuid(),
                        UserId = userId,
                        Name = row.Group,
                        Language = lang
                    };
                    db.Groups.Add(group);
                }
                db.GroupWords.Add(new GroupWord { GroupId = group.Id, WordId = word.Id });
            }

            imported++;
        }

        await db.SaveChangesAsync();
        cache.Remove(SessionKey(sessionId));

        return new ImportResultResponse(imported, updated, skipped, errors, addedToSet);
    }

    // Identiteit van een woord binnen een taal: hoofdletter- en spatie-ongevoelig, accenten blijven onderscheidend.
    private static string NormalizeTerm(string term) => term.Trim().ToLowerInvariant();

    // Volgende vrije nummer voor een taal (hoogste tot nu toe + 1) en werkt de teller bij.
    private static int NextNumber(Dictionary<Language, int> counters, Language language)
    {
        var next = counters.GetValueOrDefault(language) + 1;
        counters[language] = next;
        return next;
    }

    private static readonly Dictionary<string, Language> LanguageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["el"] = Language.Greek,
        ["greek"] = Language.Greek,
        ["grieks"] = Language.Greek,
        ["la"] = Language.Latin,
        ["latin"] = Language.Latin,
        ["latijn"] = Language.Latin,
        ["en"] = Language.English,
        ["english"] = Language.English,
        ["engels"] = Language.English,
        ["fr"] = Language.French,
        ["french"] = Language.French,
        ["frans"] = Language.French,
        ["bio"] = Language.Biology,
        ["biology"] = Language.Biology,
        ["biologie"] = Language.Biology,
    };

    private static bool TryParseLanguage(string? value, out Language lang)
    {
        lang = default;
        if (string.IsNullOrEmpty(value)) return false;
        if (LanguageAliases.TryGetValue(value, out lang)) return true;
        return Enum.TryParse(value, true, out lang);
    }

    private static string? GetCellValue(IXLRow row, Dictionary<string, int> columns, string columnName)
    {
        if (!columns.TryGetValue(columnName, out var col)) return null;
        var value = row.Cell(col).GetString().Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
