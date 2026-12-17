using DKP.Application.Characters;
using DKP.Domain;
using DKP.Infrastructure.Persistence;
using DKP.Infrastructure.Queries;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DKP.UnitTest;

public sealed class BattleNetCharacterImportTests : DatabaseTest
{
    [Fact]
    public async Task Reimport_compares_existing_names_and_creates_only_selected_new_characters()
    {
        var rig = As("member");
        var commands = rig.Characters;
        var oldMain = await commands.CreateAsync(new("  Aria", "Vale "));
        await commands.SetMainCharacterAsync(oldMain.Id);
        BattleNetCharacter[] source = [new(41, "ARIA", "vale"), new(42, "Wren", "Storm"), new(43, "Robin", "Dale")];

        await commands.StoreBattleNetRosterAsync("member", "eu", source, default);
        var preview = (await commands.GetImportPreviewAsync())!;
        Assert.True(preview.HasMain);
        Assert.Equal(41L, Assert.Single(preview.Characters, x => x.AlreadyRegistered).Id);
        Assert.Null(await As("other").Characters.GetImportPreviewAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => commands.ImportAsync(preview.RosterId, [42, 999], 42));
        await Assert.ThrowsAsync<InvalidOperationException>(() => commands.ImportAsync(preview.RosterId, [42], 43));

        Assert.Equal(1, await commands.ImportAsync(preview.RosterId, [42], 42));
        await Assert.ThrowsAsync<InvalidOperationException>(() => commands.ImportAsync(preview.RosterId, [42], 42));
        var dashboard = (await new AccountQueries(rig.Queries).GetDashboardAsync())!;
        Assert.Equal(2, dashboard.Characters.Count);
        var main = Assert.Single(dashboard.Characters, x => x.IsMain);
        Assert.True(main.IsBattleNetImported);
        Assert.Equal("Wren", main.FirstName);

        await commands.StoreBattleNetRosterAsync("member", "eu", [.. source, new(44, "New", "Alt")], default);
        var refreshed = (await commands.GetImportPreviewAsync())!;
        Assert.Equal(new long[] { 43, 44 }, refreshed.Characters.Where(x => !x.AlreadyRegistered).Select(x => x.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => commands.ImportAsync(preview.RosterId, [43], null));
        Assert.Equal(2, await commands.ImportAsync(refreshed.RosterId, [43, 44], null));
        var reloaded = (await new AccountQueries(rig.Queries).GetDashboardAsync())!;
        Assert.Equal(main.Id, Assert.Single(reloaded.Characters, x => x.IsMain).Id);
        Assert.Equal(4, reloaded.Characters.Count);
    }

    [Fact]
    public async Task Parallel_imports_and_a_stale_preview_cannot_duplicate_existing_names()
    {
        var store = new TestBattleNetRosterStore();
        var first = ImportCommands(store);
        var second = ImportCommands(store);
        await first.StoreBattleNetRosterAsync("member", "eu", [new(42, "Wren", "Storm")], default);
        var preview = (await first.GetImportPreviewAsync())!;
        async Task<bool> TryImport(CharacterCommandService commands)
        {
            try { return await commands.ImportAsync(preview.RosterId, [42], null) == 1; }
            catch (InvalidOperationException) { return false; }
        }
        Assert.Single(await Task.WhenAll(TryImport(first), TryImport(second)), success => success);

        await first.StoreBattleNetRosterAsync("member", "eu", [new(43, "Robin", "Dale")], default);
        var next = (await first.GetImportPreviewAsync())!;
        await As("member").Characters.CreateAsync(new("ROBIN", "dale"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.ImportAsync(next.RosterId, [43], null));
        await using var db = Factory.CreateDbContext();
        Assert.Equal(2, await db.Characters.CountAsync(x => x.UserId == Member.Id));
    }

    [Fact]
    public async Task Expired_import_does_not_block_setting_a_manual_character_as_main()
    {
        var commands = As("member").Characters;
        var manual = await commands.CreateAsync(new("Aria", "Vale"));
        await using (var db = Factory.CreateDbContext())
        {
            var expired = new Character(Member.Id, "Wren", "Storm");
            expired.VerifyBattleNetCharacter(42, "eu", DateTime.UtcNow.AddDays(-31));
            expired.SetAsMain();
            db.Characters.Add(expired);
            await db.SaveChangesAsync();
        }
        Assert.True(await commands.SetMainCharacterAsync(manual.Id));
        await using var read = Factory.CreateDbContext();
        Assert.Equal(manual.Id, (await read.Characters.IgnoreQueryFilters().SingleAsync(x => x.UserId == Member.Id)).Id);
    }

    private CharacterCommandService ImportCommands(TestBattleNetRosterStore store)
    {
        var rig = As("member");
        return new(rig.Context, new CharacterRepository(rig.Session), store, TimeProvider.System);
    }
}
