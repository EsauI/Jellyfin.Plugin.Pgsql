using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.Database;

/// <summary>
/// Jellyfin's queries are written against SQLite; the provider must give the same results for the constructs PostgreSQL treats differently.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PostgreSqlFixtureDefinition.Name)]
public class SqliteQueryParityTests(PostgreSqlFixture fixture)
{
    // Text order picks Digit first and LetterLow before LetterHigh; the little-endian byte order of Guid.ToByteArray would invert Low/High.
    private static readonly Guid Digit = Guid.Parse("9fffffff-ffff-ffff-ffff-ffffffffffff");
    private static readonly Guid LetterLow = Guid.Parse("a0000001-0000-0000-0000-000000000000");
    private static readonly Guid LetterHigh = Guid.Parse("a1000000-0000-0000-0000-000000000000");
    private static readonly Guid Last = Guid.Parse("FEDCBA98-7654-3210-FEDC-BA9876543210");

    [Fact]
    public async Task MinOfIdPerGroup_ShapedLikeSeriesGrouping_ReturnsEachGroupsLowestId()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateDatabaseAsync();
        await using (var seed = database.CreateContext())
        {
            seed.BaseItems.AddRange(
                Item(LetterHigh, "one", seriesKey: "series-1"),
                Item(LetterLow, "two", seriesKey: "series-1"),
                Item(Last, "three", seriesKey: "series-2"),
                Item(Digit, "four", seriesKey: "series-2"));
            await seed.SaveChangesAsync(token);
        }

        await using var context = database.CreateContext();
        var groupedIds = Movies(context).GroupBy(e => e.SeriesPresentationUniqueKey).Select(g => g.Min(x => x.Id));
        var names = await context.BaseItems.Where(e => groupedIds.Contains(e.Id)).OrderBy(e => e.Name).Select(e => e.Name).ToListAsync(token);

        Assert.Equal(["four", "two"], names);
    }

    [Fact]
    public async Task MinOfIdPreferringPrimaryVersions_ShapedLikePresentationKeyGrouping_ReturnsThePrimaryOrTheLowestId()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateDatabaseAsync();
        await using (var seed = database.CreateContext())
        {
            // Group "movie": the alternate version has the lower id, so the primary must win through the filtered Min.
            seed.BaseItems.AddRange(
                Item(LetterHigh, "primary", presentationKey: "movie"),
                Item(LetterLow, "alternate", presentationKey: "movie", primaryVersionId: LetterHigh),
                Item(Last, "episode-b", presentationKey: "show"),
                Item(Digit, "episode-a", presentationKey: "show"));
            await seed.SaveChangesAsync(token);
        }

        await using var context = database.CreateContext();
        var ids = await Movies(context)
            .GroupBy(e => e.PresentationUniqueKey)
            .Select(g => g.Where(e => e.PrimaryVersionId == null).Min(e => (Guid?)e.Id) ?? g.Min(e => (Guid?)e.Id))
            .ToListAsync(token);

        Assert.Equal<Guid?>([Digit, LetterHigh], ids.OrderBy(id => id.ToString()));
    }

    [Fact]
    public async Task MinAndMaxOfId_OverTheWholeTable_FollowSqliteTextOrder()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateDatabaseAsync();
        await using (var seed = database.CreateContext())
        {
            seed.BaseItems.AddRange(Item(LetterHigh, "a"), Item(Digit, "b"), Item(Last, "c"), Item(LetterLow, "d"));
            await seed.SaveChangesAsync(token);
        }

        await using var context = database.CreateContext();
        var min = await Movies(context).MinAsync(e => e.Id, token);
        var max = await Movies(context).MaxAsync(e => e.Id, token);

        Assert.Equal(Digit, min);
        Assert.Equal(Last, max);
    }

    [Fact]
    public async Task OrderBy_OnANullableColumn_PutsNullsFirstAscendingAndLastDescendingLikeSqlite()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateDatabaseAsync();
        await using (var seed = database.CreateContext())
        {
            seed.BaseItems.AddRange(
                Item(Guid.NewGuid(), "never", premiereDate: null),
                Item(Guid.NewGuid(), "older", premiereDate: new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
                Item(Guid.NewGuid(), "newer", premiereDate: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
            await seed.SaveChangesAsync(token);
        }

        await using var context = database.CreateContext();
        var ascending = await Movies(context).OrderBy(e => e.PremiereDate).Select(e => e.Name).ToListAsync(token);
        var descending = await Movies(context).OrderByDescending(e => e.PremiereDate).Select(e => e.Name).ToListAsync(token);

        Assert.Equal(["never", "older", "newer"], ascending);
        Assert.Equal(["newer", "older", "never"], descending);
    }

    [Fact]
    public async Task OrderBy_OnANonNullableColumn_AddsNoNullsClauseSoAnIndexCanServeIt()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateDatabaseAsync();
        await using (var seed = database.CreateContext())
        {
            seed.BaseItems.AddRange(Item(LetterHigh, "a"), Item(Digit, "b"));
            await seed.SaveChangesAsync(token);
        }

        await using var context = database.CreateContext();
        var query = Movies(context).OrderBy(e => e.Id).Select(e => e.Name);

        Assert.Equal(["b", "a"], await query.ToListAsync(token));
        Assert.DoesNotContain("NULLS", query.ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OrderBy_ANonNullableColumnReachedThroughALeftJoin_PutsUnmatchedRowsFirstAscendingAndLastDescending()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateDatabaseAsync();
        var user = new User("user", "auth", "reset");
        await using (var seed = database.CreateContext())
        {
            seed.Users.Add(user);
            seed.BaseItems.AddRange(Item(LetterLow, "played-twice"), Item(LetterHigh, "never-played"), Item(Last, "played-once"));
            seed.UserData.AddRange(PlayCount(user.Id, LetterLow, 2), PlayCount(user.Id, Last, 1));
            await seed.SaveChangesAsync(token);
        }

        await using var context = database.CreateContext();
        var joined = Movies(context).LeftJoin(context.UserData.Where(u => u.UserId == user.Id), e => e.Id, u => u.ItemId, (e, u) => new { e, u });
        var ascending = joined.OrderBy(x => x.u!.PlayCount).ThenBy(x => x.e.Id).Select(x => x.e.Name);
        var descending = joined.OrderByDescending(x => x.u!.PlayCount).ThenBy(x => x.e.Id).Select(x => x.e.Name);

        Assert.Equal(["never-played", "played-once", "played-twice"], await ascending.ToListAsync(token));
        Assert.Equal(["played-twice", "played-once", "never-played"], await descending.ToListAsync(token));
        Assert.Contains("NULLS FIRST", ascending.ToQueryString(), StringComparison.Ordinal);
        Assert.Contains("NULLS LAST", descending.ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OrderBy_PremiereDateFallingBackToTheProductionYear_InterleavesYearOnlyItemsLikeSqlite()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateDatabaseAsync();
        await using (var seed = database.CreateContext())
        {
            var yearOnly = Item(Guid.NewGuid(), "year-only-2016");
            yearOnly.ProductionYear = 2016;
            seed.BaseItems.AddRange(
                Item(Guid.NewGuid(), "y2015", premiereDate: new DateTime(2015, 6, 1, 0, 0, 0, DateTimeKind.Utc)),
                yearOnly,
                Item(Guid.NewGuid(), "y2017", premiereDate: new DateTime(2017, 6, 1, 0, 0, 0, DateTimeKind.Utc)));
            await seed.SaveChangesAsync(token);
        }

        // Jellyfin's ItemSortBy.PremiereDate key (OrderMapper.cs).
        await using var context = database.CreateContext();
        var ascending = await Movies(context)
            .OrderBy(e => e.PremiereDate ?? (e.ProductionYear.HasValue ? DateTime.MinValue.AddYears(e.ProductionYear.Value - 1) : null))
            .Select(e => e.Name)
            .ToListAsync(token);
        var descending = await Movies(context)
            .OrderByDescending(e => e.PremiereDate ?? (e.ProductionYear.HasValue ? DateTime.MinValue.AddYears(e.ProductionYear.Value - 1) : null))
            .Select(e => e.Name)
            .ToListAsync(token);

        Assert.Equal(["y2015", "year-only-2016", "y2017"], ascending);
        Assert.Equal(["y2017", "year-only-2016", "y2015"], descending);
    }

    [Fact]
    public async Task PremiereDateYearOnlyFallback_OnAServerOutsideUtc_StillComputesJanuaryFirstUtc()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateEmptyDatabaseAsync();
        await using (var admin = await fixture.OpenAdminConnectionAsync(database.DatabaseName))
        await using (var alter = admin.CreateCommand())
        {
#pragma warning disable CA2100 // The name is generated by the fixture.
            alter.CommandText = $"ALTER DATABASE \"{database.DatabaseName}\" SET timezone = 'Europe/Madrid'";
#pragma warning restore CA2100
            await alter.ExecuteNonQueryAsync(token);
        }

        await using (var seed = database.CreateContext())
        {
            await seed.Database.MigrateAsync(token);
            var yearOnly = Item(Guid.NewGuid(), "year-only-2016");
            yearOnly.ProductionYear = 2016;
            seed.BaseItems.Add(yearOnly);
            await seed.SaveChangesAsync(token);
        }

        await using var context = database.CreateContext();
        var sortKey = await Movies(context)
            .Select(e => e.PremiereDate ?? (e.ProductionYear.HasValue ? DateTime.MinValue.AddYears(e.ProductionYear.Value - 1) : null))
            .SingleAsync(token);
        var session = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync(token);
        await using var show = session.CreateCommand();
        show.CommandText = "SHOW TimeZone";

        Assert.Equal(new DateTime(2016, 1, 1, 0, 0, 0, DateTimeKind.Utc), sortKey);
        Assert.Equal("UTC", await show.ExecuteScalarAsync(token));
    }

    [Fact]
    public async Task Where_OnAStoredMinValue_StillReadsAndComparesItAsDateTimeMinValue()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateDatabaseAsync();
        await using (var seed = database.CreateContext())
        {
            seed.BaseItems.AddRange(Item(Guid.NewGuid(), "unknown", premiereDate: DateTime.MinValue), Item(Guid.NewGuid(), "known", premiereDate: new DateTime(2015, 6, 1, 0, 0, 0, DateTimeKind.Utc)));
            await seed.SaveChangesAsync(token);
        }

        await using var context = database.CreateContext();
        var stored = await Movies(context).Where(e => e.PremiereDate == DateTime.MinValue).Select(e => new { e.Name, e.PremiereDate }).ToListAsync(token);

        var row = Assert.Single(stored);
        Assert.Equal("unknown", row.Name);
        Assert.Equal(DateTime.MinValue, row.PremiereDate);
    }

    // The baseline migration seeds a placeholder item; Jellyfin's queries always filter it out by type.
    private static IQueryable<BaseItemEntity> Movies(JellyfinDbContext context) => context.BaseItems.Where(e => e.Type == "Movie");

    private static BaseItemEntity Item(
        Guid id,
        string name,
        string? seriesKey = null,
        string? presentationKey = null,
        Guid? primaryVersionId = null,
        DateTime? premiereDate = null) => new()
        {
            Id = id,
            Type = "Movie",
            Name = name,
            CleanName = name,
            SeriesPresentationUniqueKey = seriesKey,
            PresentationUniqueKey = presentationKey,
            PrimaryVersionId = primaryVersionId,
            PremiereDate = premiereDate,
        };

    private static UserData PlayCount(Guid userId, Guid itemId, int playCount) => new()
    {
        ItemId = itemId,
        Item = null,
        UserId = userId,
        User = null,
        CustomDataKey = itemId.ToString("N"),
        PlayCount = playCount,
    };
}
