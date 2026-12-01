using ClosedXML.Excel;
using Lexica.Core.Entities;
using Lexica.Core.Enums;
using Lexica.Infrastructure.Data;
using Lexica.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace Lexica.Core.Tests;

public class ExcelImportServiceTests
{
    private static AppDbContext NewDb([System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"test-{name}-{Guid.NewGuid()}")
            .Options;
        return new AppDbContext(options);
    }

    private static ExcelImportService NewService(AppDbContext db) =>
        new(db, new MemoryCache(new MemoryCacheOptions()));

    // Bouwt een in-memory Excel-stream met vaste koppen en de meegegeven rijen (number, language, term, translation).
    private static Stream BuildExcel(params (string? number, string language, string term, string translation)[] rows)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Woorden");
        ws.Cell(1, 1).Value = "number";
        ws.Cell(1, 2).Value = "language";
        ws.Cell(1, 3).Value = "term";
        ws.Cell(1, 4).Value = "translation";

        for (int i = 0; i < rows.Length; i++)
        {
            var r = i + 2;
            ws.Cell(r, 1).Value = rows[i].number ?? "";
            ws.Cell(r, 2).Value = rows[i].language;
            ws.Cell(r, 3).Value = rows[i].term;
            ws.Cell(r, 4).Value = rows[i].translation;
        }

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    private static async Task<ApplicationUser> SeedUserAsync(AppDbContext db, params (int number, Language lang, string term)[] words)
    {
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = "user", DisplayName = "User" };
        db.Users.Add(user);
        foreach (var (number, lang, term) in words)
            db.Words.Add(new Word { Id = Guid.NewGuid(), UserId = user.Id, Number = number, Language = lang, Term = term, Translation = "x" });
        await db.SaveChangesAsync();
        return user;
    }

    [Fact]
    public async Task Preview_NieuweWoorden_WordenHernummerdVanafEerstvolgendeNummer()
    {
        using var db = NewDb();
        // Bestaand: Frans 1..3. Volgende vrije nummer = 4.
        var user = await SeedUserAsync(db,
            (1, Language.French, "un cinéma"),
            (2, Language.French, "un hôpital"),
            (3, Language.French, "un restaurant"));
        var service = NewService(db);

        // Import begint (zoals in het probleem) ook bij nummer 1, maar met andere termen.
        using var excel = BuildExcel(
            ("1", "Frans", "avoir", "hebben"),
            ("2", "Frans", "être", "zijn"));

        var result = await service.Preview(excel, user.Id);

        Assert.Equal(2, result.ValidCount);
        Assert.Equal(0, result.DuplicateCount);
        Assert.Equal(2, result.RenumberedCount);

        Assert.Equal(4, result.Rows[0].Number);
        Assert.Equal(1, result.Rows[0].OriginalNumber);
        Assert.True(result.Rows[0].NumberChanged);

        Assert.Equal(5, result.Rows[1].Number);
        Assert.Equal(2, result.Rows[1].OriginalNumber);
    }

    [Fact]
    public async Task Preview_TaalcodeBio_WordtBiologie()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db);
        var service = NewService(db);

        using var excel = BuildExcel(
            ("1", "BIO", "Prokaryoot", "Organisme zonder celkern: bacteriën en Archaea."),
            ("2", "Biologie", "Eukaryoot", "Organisme met een celkern."));

        var result = await service.Preview(excel, user.Id);

        Assert.Equal(2, result.ValidCount);
        Assert.Equal(0, result.ErrorCount);
        await service.Confirm(result.SessionId, user.Id, false);
        Assert.Equal(2, await db.Words.CountAsync(w => w.UserId == user.Id && w.Language == Language.Biology));
    }

    [Fact]
    public async Task Preview_LegeTaalkolom_ValtTerugOpGekozenTaal()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db);
        var service = NewService(db);

        (string?, string, string, string) rij = ("1", "", "Lichtmicroscoop", "Microscoop voor celwand, celkern en chloroplasten.");

        using var excelZonder = BuildExcel(rij);
        var zonder = await service.Preview(excelZonder, user.Id);
        Assert.Equal(1, zonder.ErrorCount);

        using var excelMet = BuildExcel(rij);
        var met = await service.Preview(excelMet, user.Id, null, Language.Biology);
        Assert.Equal(1, met.ValidCount);
        Assert.Equal("Biology", met.Rows[0].Language);
    }

    [Fact]
    public async Task Preview_TermDieAlBestaat_WordtAlsDuplicaatGemarkeerd()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db, (20, Language.French, "savoir"));
        var service = NewService(db);

        using var excel = BuildExcel(
            ("125", "Frans", "savoir", "weten, kennen, kunnen"),
            ("126", "Frans", "connaître", "kennen"));

        var result = await service.Preview(excel, user.Id);

        Assert.True(result.Rows[0].IsDuplicate);   // savoir bestaat al
        Assert.False(result.Rows[1].IsDuplicate);  // connaître is nieuw
        Assert.Equal(1, result.DuplicateCount);
        Assert.Equal(21, result.Rows[1].Number);   // hernummerd naar max(20)+1
    }

    [Fact]
    public async Task Preview_TermMatchIsHoofdletterEnSpatieOngevoelig()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db, (1, Language.French, "avoir"));
        var service = NewService(db);

        using var excel = BuildExcel(("9", "Frans", "  AVOIR ", "hebben"));

        var result = await service.Preview(excel, user.Id);

        Assert.True(result.Rows[0].IsDuplicate);
    }

    [Fact]
    public async Task Preview_AccentenZijnOnderscheidend()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db, (1, Language.French, "côté"));
        var service = NewService(db);

        using var excel = BuildExcel(("9", "Frans", "cote", "notering"));

        var result = await service.Preview(excel, user.Id);

        Assert.False(result.Rows[0].IsDuplicate); // "cote" != "côté"
    }

    [Fact]
    public async Task Preview_DubbeleTermInBestand_TweedeIsDuplicaat()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db); // geen bestaande woorden
        var service = NewService(db);

        using var excel = BuildExcel(
            ("1", "Frans", "avoir", "hebben"),
            ("2", "Frans", "avoir", "hebben (nogmaals)"));

        var result = await service.Preview(excel, user.Id);

        Assert.False(result.Rows[0].IsDuplicate);
        Assert.True(result.Rows[1].IsDuplicate);
        Assert.Equal(1, result.Rows[0].Number); // eerste taal-woord krijgt nummer 1
    }

    [Fact]
    public async Task Preview_NummeringIsPerTaalGescheiden()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db,
            (5, Language.French, "bonjour"),
            (10, Language.English, "hello"));
        var service = NewService(db);

        using var excel = BuildExcel(
            ("1", "Frans", "merci", "dank je"),
            ("1", "Engels", "thanks", "dank je"));

        var result = await service.Preview(excel, user.Id);

        Assert.Equal(6, result.Rows[0].Number);  // Frans: max(5)+1
        Assert.Equal(11, result.Rows[1].Number); // Engels: max(10)+1
    }

    [Fact]
    public async Task Confirm_MaaktNieuweWoordenMetHernummerdeNummers()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db, (3, Language.French, "un restaurant"));
        var service = NewService(db);

        using var excel = BuildExcel(
            ("1", "Frans", "avoir", "hebben"),
            ("2", "Frans", "être", "zijn"));

        var preview = await service.Preview(excel, user.Id);
        var result = await service.Confirm(preview.SessionId, user.Id, updateDuplicates: false);

        Assert.Equal(2, result.Imported);
        Assert.Equal(0, result.Updated);

        var frans = await db.Words.Where(w => w.UserId == user.Id && w.Language == Language.French)
            .OrderBy(w => w.Number).ToListAsync();
        Assert.Equal(new[] { 3, 4, 5 }, frans.Select(w => w.Number).ToArray());
        Assert.Contains(frans, w => w.Term == "avoir" && w.Number == 4);
        Assert.Contains(frans, w => w.Term == "être" && w.Number == 5);
    }

    [Fact]
    public async Task Confirm_DuplicaatTermWordtBijgewerktWanneerGevraagd()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db, (1, Language.French, "savoir"));
        var service = NewService(db);

        using var excel = BuildExcel(("99", "Frans", "savoir", "weten, kennen, kunnen"));

        var preview = await service.Preview(excel, user.Id);
        var result = await service.Confirm(preview.SessionId, user.Id, updateDuplicates: true);

        Assert.Equal(0, result.Imported);
        Assert.Equal(1, result.Updated);

        var word = await db.Words.SingleAsync(w => w.UserId == user.Id && w.Term == "savoir");
        Assert.Equal(1, word.Number); // behoudt bestaand nummer
        Assert.Equal("weten, kennen, kunnen", word.Translation);
    }

    [Fact]
    public async Task Confirm_DuplicaatTermWordtOvergeslagenWanneerNietGevraagd()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db, (1, Language.French, "savoir"));
        var service = NewService(db);

        using var excel = BuildExcel(("99", "Frans", "savoir", "andere vertaling"));

        var preview = await service.Preview(excel, user.Id);
        var result = await service.Confirm(preview.SessionId, user.Id, updateDuplicates: false);

        Assert.Equal(0, result.Imported);
        Assert.Equal(1, result.Skipped);

        var word = await db.Words.SingleAsync(w => w.UserId == user.Id && w.Term == "savoir");
        Assert.Equal("x", word.Translation); // ongewijzigd
    }

    private static async Task<Set> SeedSetAsync(AppDbContext db, Guid userId, Language lang, params string[] termsInSet)
    {
        var set = new Set { Id = Guid.NewGuid(), UserId = userId, Name = "Set", Language = lang };
        db.Sets.Add(set);
        foreach (var term in termsInSet)
        {
            var word = await db.Words.SingleAsync(w => w.UserId == userId && w.Term == term);
            db.SetWords.Add(new SetWord { SetId = set.Id, WordId = word.Id });
        }
        await db.SaveChangesAsync();
        return set;
    }

    [Fact]
    public async Task ImportInSet_NieuweEnBestaandeWoordenWordenAanSetToegevoegd()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db,
            (1, Language.French, "avoir"),
            (2, Language.French, "être"));
        var set = await SeedSetAsync(db, user.Id, Language.French, "être");
        var service = NewService(db);

        using var excel = BuildExcel(
            ("1", "Frans", "avoir", "hebben"),   // bestaat al, nog niet in set
            ("2", "Frans", "être", "zijn"),      // bestaat al, zit al in set
            ("3", "Frans", "aller", "gaan"),     // nieuw
            ("4", "", "venir", "komen"));        // nieuw, taal valt terug op set

        var preview = await service.Preview(excel, user.Id, set.Id);
        Assert.Equal(0, preview.ErrorCount);
        Assert.Equal(2, preview.ValidCount);
        Assert.Equal(2, preview.DuplicateCount);
        Assert.Equal(3, preview.ToAddToSetCount);
        Assert.True(preview.Rows.Single(r => r.Term == "être").AlreadyInSet);

        var result = await service.Confirm(preview.SessionId, user.Id, updateDuplicates: false, set.Id);
        Assert.Equal(2, result.Imported);
        Assert.Equal(2, result.Skipped);
        Assert.Equal(3, result.AddedToSet);

        var termsInSet = await db.SetWords.Where(sw => sw.SetId == set.Id).Select(sw => sw.Word.Term).ToListAsync();
        Assert.Equal(new[] { "aller", "avoir", "venir", "être" }, termsInSet.OrderBy(t => t, StringComparer.Ordinal));
        Assert.Equal(4, await db.Words.CountAsync(w => w.UserId == user.Id));
    }

    [Fact]
    public async Task ImportInSet_AndereTaalGeeftFout()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db);
        var set = await SeedSetAsync(db, user.Id, Language.French);
        var service = NewService(db);

        using var excel = BuildExcel(("1", "Latijn", "amare", "liefhebben"));
        var preview = await service.Preview(excel, user.Id, set.Id);

        Assert.Equal(1, preview.ErrorCount);
        var result = await service.Confirm(preview.SessionId, user.Id, updateDuplicates: false, set.Id);
        Assert.Equal(0, result.Imported);
        Assert.Equal(0, await db.SetWords.CountAsync());
    }

    [Fact]
    public async Task ImportInSet_SetVanAndereGebruikerWordtGeweigerd()
    {
        using var db = NewDb();
        var owner = await SeedUserAsync(db);
        var other = await SeedUserAsync(db);
        var set = await SeedSetAsync(db, owner.Id, Language.French);
        var service = NewService(db);

        using var excel = BuildExcel(("1", "Frans", "aller", "gaan"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.Preview(excel, other.Id, set.Id));
    }

    [Fact]
    public async Task ImportInSet_SessieKanNietVoorAndereSetGebruiktWorden()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db);
        var setA = await SeedSetAsync(db, user.Id, Language.French);
        var setB = await SeedSetAsync(db, user.Id, Language.French);
        var service = NewService(db);

        using var excel = BuildExcel(("1", "Frans", "aller", "gaan"));
        var preview = await service.Preview(excel, user.Id, setA.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.Confirm(preview.SessionId, user.Id, updateDuplicates: false, setB.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.Confirm(preview.SessionId, user.Id, updateDuplicates: false));
    }

    [Fact]
    public async Task PreviewRows_FotoWoordenGebruikenTaalVanSetEnWordenGeimporteerd()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db,
            (1, Language.Latin, "servus"),
            (2, Language.Latin, "puella"));
        var set = await SeedSetAsync(db, user.Id, Language.Latin, "puella");
        var service = NewService(db);

        var preview = await service.PreviewRows(new[]
        {
            new Lexica.Shared.DTOs.ImportRowInput("  amo, amare ", " beminnen "), // nieuw, wordt getrimd
            new Lexica.Shared.DTOs.ImportRowInput("servus", "slaaf"),             // bestaat al, nog niet in set
            new Lexica.Shared.DTOs.ImportRowInput("puella", "meisje"),            // zit al in set
            new Lexica.Shared.DTOs.ImportRowInput("bellum", ""),                  // vertaling ontbreekt
        }, user.Id, set.Id);

        Assert.Equal(1, preview.ValidCount);
        Assert.Equal(2, preview.DuplicateCount);
        Assert.Equal(1, preview.ErrorCount);
        Assert.Equal(2, preview.ToAddToSetCount);
        Assert.All(preview.Rows, r => Assert.Equal("Latin", r.Language));
        Assert.Equal("amo, amare", preview.Rows[0].Term);
        Assert.Equal("beminnen", preview.Rows[0].Translation);

        var result = await service.Confirm(preview.SessionId, user.Id, updateDuplicates: false, set.Id);
        Assert.Equal(1, result.Imported);
        Assert.Equal(2, result.AddedToSet);
        Assert.Equal(1, result.Errors);

        var termsInSet = await db.SetWords.Where(sw => sw.SetId == set.Id).Select(sw => sw.Word.Term).ToListAsync();
        Assert.Equal(new[] { "amo, amare", "puella", "servus" }, termsInSet.OrderBy(t => t, StringComparer.Ordinal));
    }

    [Fact]
    public async Task PreviewRows_SetVanAndereGebruikerWordtGeweigerd()
    {
        using var db = NewDb();
        var owner = await SeedUserAsync(db);
        var other = await SeedUserAsync(db);
        var set = await SeedSetAsync(db, owner.Id, Language.Latin);
        var service = NewService(db);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.PreviewRows(
            new[] { new Lexica.Shared.DTOs.ImportRowInput("et", "en") }, other.Id, set.Id));
    }

    [Fact]
    public async Task PreviewRows_ZonderSetGebruiktGekozenTaal()
    {
        using var db = NewDb();
        var user = await SeedUserAsync(db, (1, Language.Greek, "λόγος"));
        var service = NewService(db);

        var preview = await service.PreviewRows(new[]
        {
            new Lexica.Shared.DTOs.ImportRowInput("λόγος", "woord"),   // bestaat al
            new Lexica.Shared.DTOs.ImportRowInput("ἄνθρωπος", "mens"), // nieuw
        }, user.Id, null, Language.Greek);

        Assert.Equal(1, preview.ValidCount);
        Assert.Equal(1, preview.DuplicateCount);
        Assert.All(preview.Rows, r => Assert.Equal("Greek", r.Language));

        var result = await service.Confirm(preview.SessionId, user.Id, updateDuplicates: false);
        Assert.Equal(1, result.Imported);
        Assert.Equal(0, result.AddedToSet);
        var word = await db.Words.SingleAsync(w => w.Term == "ἄνθρωπος");
        Assert.Equal(Language.Greek, word.Language);
        Assert.Equal(2, word.Number);
    }
}
