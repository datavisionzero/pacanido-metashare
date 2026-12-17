using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// <b>Next in queue</b> keeps the reviewer's filters across pages, not only within the loaded page (vision 245;
/// reconciliation, still open row 18).
/// </summary>
public sealed class Round2QueueTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-11")]
    public async Task Next_in_queue_follows_the_filtered_order_across_pages_and_after_a_decision()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var people = new List<Guid>();
        foreach (var name in new[] { "Signe Varga", "Ada Lind", "Oskar Berg", "Lena Holm", "Pia Moll" })
        {
            people.Add(await world.Carla.SubmitForReviewAsync(M2Scenario.Create("p", "person", new { name })));
            share.Clock.Advance(TimeSpan.FromMinutes(1));
            // A genre between each person, which the record type filter leaves out.
            await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("g", "genre", new { name = $"Genre {name}" }));
            share.Clock.Advance(TimeSpan.FromMinutes(1));
        }
        // Maya's own submission cannot be decided by her, so Next in queue skips it.
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE submissions SET author_id = '{maya.Id()}' WHERE id = '{people[2]}'");

        const string Filters = "sort=submitted_asc&recordType=person";
        async Task<Guid?> Next(Guid current, string filters = Filters) =>
            (await maya.JsonAsync($"/api/web/review/submissions/{current}/next?{filters}"))["id"]?.GetValue<Guid?>();

        // A page of two: the last person of page one leads to the first of page two, which the page itself does not hold.
        var first = await maya.QueueAsync($"?{Filters}&pageSize=2");
        Assert.Equal(people[..2], first["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()));
        Assert.Equal(people[3], await Next(people[1]));
        Assert.Equal(people[1], await Next(people[0]));

        // After a decision the position still holds: the submission has left the queue, the next one follows it.
        await maya.RejectAsync(people[1], 1);
        Assert.Equal(people[3], await Next(people[1]));
        // The second item left the queue. Continuing from its key must still include the third.
        var cursor = Uri.EscapeDataString(first["nextCursor"]!.GetValue<string>());
        var following = await maya.QueueAsync($"?{Filters}&pageSize=2&cursor={cursor}");
        Assert.Equal(people[2..4], following["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()));
        // Newest first walks the other way; past the end the order starts again from the top.
        Assert.Equal(people[0], await Next(people[3], "sort=submitted_desc&recordType=person"));
        Assert.Equal(people[0], await Next(people[4]));
        // Without a filter the genres count too.
        Assert.NotEqual(people[3], await Next(people[1], "sort=submitted_asc"));

        // In the default order the manual decisions come first, then the submissions that wait for their timer.
        await M2Scenario.ExecuteAsync(share.Database, $"""
            UPDATE submissions SET auto_approve_at = submitted_at + interval '1 day', review_reason = 'automatic_approval'
            WHERE id IN ('{people[0]}', '{people[3]}')
            """);
        Assert.Equal(people[0], await Next(people[4], "recordType=person"));
        Assert.Equal(people[3], await Next(people[0], "recordType=person"));
        Assert.Equal(people[4], await Next(people[3], "recordType=person"));

        // Only reviewers ask, and the filters are validated like the queue's.
        await world.Carla.FailAsync(HttpMethod.Get, $"/api/web/review/submissions/{people[0]}/next", null, HttpStatusCode.Forbidden);
        Assert.Equal("invalid_value", (await maya.FailAsync(HttpMethod.Get, $"/api/web/review/submissions/{people[0]}/next?sort=random", null,
            HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        // Nothing left that Maya can decide.
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE submissions SET author_id = '{maya.Id()}' WHERE status = 'pending'");
        Assert.Null(await Next(people[0]));
    }
}
