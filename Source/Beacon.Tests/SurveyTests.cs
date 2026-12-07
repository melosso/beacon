using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Storage;
using Beacon.Tokens;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Beacon.Tests;

[Collection(nameof(BeaconAppCollection))]
public sealed class SurveyTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FeedbackIsIdempotentPerOptOutAndReusableLinksSurveyEveryOptOut()
    {
        await SetModuleAsync(true);
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<BeaconDbContext>();
        var recipient = $"{Guid.NewGuid():N}@example.com";
        var (bucket, reasons) = await ConfigureBucketAsync();
        var token = services.GetRequiredService<TokenGenerator>().Generate(bucket, recipient, ["newsletter"]);
        using var browser = app.Client(authenticated: false);
        var preference = await browser.GetStringAsync($"/u/{token}", Ct);
        var antiforgery = Field(preference, "__RequestVerificationToken");

        var unsubscribe = await Task.WhenAll(
            UnsubscribeAsync(browser, token, antiforgery),
            UnsubscribeAsync(browser, token, antiforgery));
        var survey = Assert.Single(unsubscribe, page => page.Contains(SurveyField, StringComparison.Ordinal));
        Assert.Contains($"action=\"/u/{token}\"", survey);
        Assert.Contains("Too &lt;many&gt; emails", survey);
        Assert.DoesNotContain("<script", survey);

        using var missingAntiforgery = await browser.PostAsync($"/u/{token}", new FormUrlEncodedContent([
            new("action", "feedback"), new("survey", Field(survey, "survey")), new("reason", reasons[0].Id.ToString())]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingAntiforgery.StatusCode);
        Assert.Equal(0, await ResponseCountAsync(db, bucket));

        var results = await Task.WhenAll(reasons.Select(reason => FeedbackAsync(browser, token, survey, reason.Id)));
        Assert.All(results, page => Assert.Contains("Thanks for your feedback.", page));
        Assert.Equal(1, await ResponseCountAsync(db, bucket));
        Assert.Contains("Thanks for your feedback.", await FeedbackAsync(browser, token, survey, reasons[1].Id));
        Assert.Equal(1, await ResponseCountAsync(db, bucket));

        Assert.DoesNotContain(SurveyField, await UnsubscribeAsync(browser, token, antiforgery));

        var consent = services.GetRequiredService<ConsentService>();
        await consent.OverrideAsync(bucket, recipient, "newsletter", ConsentStatus.OptedIn);
        var again = await UnsubscribeAsync(browser, token, antiforgery);
        Assert.NotEqual(Field(survey, "survey"), Field(again, "survey"));
        Assert.Contains("Thanks for your feedback.", await FeedbackAsync(browser, token, again, reasons[1].Id));
        Assert.Equal(2, await ResponseCountAsync(db, bucket));

        using var admin = app.Client();
        var audit = await admin.GetFromJsonAsync<JsonElement>($"/api/admin/audit?bucket={bucket}", Ct);
        var records = audit.GetProperty("records").EnumerateArray().ToArray();
        var feedback = await admin.GetFromJsonAsync<JsonElement>($"/api/admin/audit?bucket={bucket}&type=feedback", Ct);
        var answers = feedback.GetProperty("records").EnumerateArray().ToArray();
        Assert.Equal(2, answers.Length);
        Assert.All(answers, row => Assert.Equal("Feedback", row.GetProperty("kind").GetString()));
        Assert.Equal(answers.Select(row => row.GetProperty("parentId").GetGuid()).Order(),
            records.Where(row => row.GetProperty("kind").GetString() == "ConsentChange" && row.GetProperty("newStatus").GetString() == "OptedOut")
                .Select(row => row.GetProperty("id").GetGuid()).Order());
        Assert.Contains(answers, row => row.GetProperty("survey").GetProperty("reason").GetString() == reasons[1].Label);
        var changes = await admin.GetFromJsonAsync<JsonElement>($"/api/admin/audit?bucket={bucket}&type=ConsentChange", Ct);
        Assert.Equal(records.Length - 2, changes.GetProperty("total").GetInt32());
        using var invalidType = await admin.GetAsync($"/api/admin/audit?type=1", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidType.StatusCode);

        var url = $"/api/admin/buckets/{bucket}/options";
        var options = await admin.GetFromJsonAsync<JsonElement>(url, Ct);
        Assert.Equal(2, options.GetProperty("surveyReasons").EnumerateArray()
            .Sum(reason => reason.GetProperty("responses").GetInt32()));
        Assert.Equal(JsonValueKind.Null, options.GetProperty("surveyBlocker").ValueKind);
        Assert.Equal(2, options.GetProperty("surveyOffered").GetInt32());
        Assert.Equal(2, options.GetProperty("surveyAnswered").GetInt32());

        using var cleared = await admin.PutAsJsonAsync(url, new { doubleOptIn = true, surveyReasons = Array.Empty<object>() }, Ct);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var retired = await admin.GetFromJsonAsync<JsonElement>(url, Ct);
        Assert.Empty(retired.GetProperty("surveyReasons").EnumerateArray());
        Assert.Equal("too_few_reasons", retired.GetProperty("surveyBlocker").GetString());
        Assert.Equal(2, await ResponseCountAsync(db, bucket));
    }

    [Fact]
    public async Task SpentSingleUseLinkAcceptsItsOwnSurveyAnswerOnly()
    {
        await SetModuleAsync(true);
        var (bucket, reasons) = await ConfigureBucketAsync();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
        var generator = scope.ServiceProvider.GetRequiredService<TokenGenerator>();
        var single = new GenerateTokenRequest { AllowReplay = false };
        var ownToken = generator.Generate(bucket, "own@example.invalid", ["newsletter"], single);
        var otherToken = generator.Generate(bucket, "other@example.invalid", ["newsletter"], single);
        using var browser = app.Client(authenticated: false);

        async Task<string> OptOutAsync(string token) =>
            await UnsubscribeAsync(browser, token, Field(await browser.GetStringAsync($"/u/{token}", Ct), "__RequestVerificationToken"));

        var own = await OptOutAsync(ownToken);
        var other = await OptOutAsync(otherToken);

        var foreign = await FeedbackAsync(browser, ownToken, Field(own, "__RequestVerificationToken"), Field(other, "survey"), reasons[0].Id);
        Assert.Contains("The survey is closed.", foreign);
        var forged = await FeedbackAsync(browser, ownToken, Field(own, "__RequestVerificationToken"), Guid.NewGuid().ToString(), reasons[0].Id);
        Assert.Contains("The survey is closed.", forged);
        Assert.Equal(0, await ResponseCountAsync(db, bucket));

        Assert.Contains("Thanks for your feedback.", await FeedbackAsync(browser, ownToken, own, reasons[0].Id));
        Assert.Equal(1, await ResponseCountAsync(db, bucket));
        using var reopened = await browser.GetAsync($"/u/{ownToken}", Ct);
        Assert.Equal(HttpStatusCode.Conflict, reopened.StatusCode);
    }

    [Fact]
    public async Task SavingIndividualOptOutLinksFeedbackToTheChangedPermissionAndErasureRemovesIt()
    {
        await SetModuleAsync(true);
        var (bucket, reasons) = await ConfigureBucketAsync();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
        var token = scope.ServiceProvider.GetRequiredService<TokenGenerator>()
            .Generate(bucket, "preferences@example.invalid", ["newsletter", "compliance", "marketing", "services"]);
        using var browser = app.Client(authenticated: false);
        var url = $"/u/{token}";
        var preference = await browser.GetStringAsync(url, Ct);
        async Task<string> SaveAsync()
        {
            using var result = await browser.PostAsync(url, new FormUrlEncodedContent([
                new("__RequestVerificationToken", Field(preference, "__RequestVerificationToken")),
                new("action", "update"), new("pref_compliance", "on"), new("pref_marketing", "on"),
                new("pref_services", "on")
            ]), Ct);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            return await result.Content.ReadAsStringAsync(Ct);
        }

        var survey = await SaveAsync();
        Assert.Contains("Unsubscribed from: Newsletter", survey);
        Assert.Contains("Compliance, Marketing, Services", survey);
        Assert.Contains("Thanks for your feedback.", await FeedbackAsync(browser, token, survey, reasons[0].Id));
        Assert.DoesNotContain(SurveyField, await SaveAsync());
        var remaining = await UnsubscribeAsync(browser, token, Field(preference, "__RequestVerificationToken"));
        Assert.NotEqual(Field(survey, "survey"), Field(remaining, "survey"));

        using var admin = app.Client();
        var activity = await admin.GetFromJsonAsync<JsonElement>($"/api/admin/audit?bucket={bucket}&type=Feedback", Ct);
        var entry = Assert.Single(activity.GetProperty("records").EnumerateArray());
        Assert.Equal("newsletter", entry.GetProperty("permission").GetString());
        Assert.Equal(reasons[0].Label, entry.GetProperty("survey").GetProperty("reason").GetString());
        var optOut = entry.GetProperty("parentId").GetGuid();
        var hash = entry.GetProperty("emailHash").GetString();
        using var erased = await admin.DeleteAsync($"/api/admin/buckets/{bucket}/records/{hash}", Ct);
        Assert.Equal(HttpStatusCode.OK, erased.StatusCode);
        Assert.False(await db.SurveyResponses.AnyAsync(row => row.AuditEntryId == optOut, Ct));
        Assert.False(await db.ConsentAuditEntries.AnyAsync(row => row.Bucket == bucket && row.Kind == AuditKind.Feedback, Ct));
    }

    [Fact]
    public async Task SurveyClosesAfterTheWindow()
    {
        await SetModuleAsync(true);
        var (bucket, reasons) = await ConfigureBucketAsync();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
        var token = scope.ServiceProvider.GetRequiredService<TokenGenerator>().Generate(bucket, "late@example.invalid", ["newsletter"]);
        using var browser = app.Client(authenticated: false);
        var preference = await browser.GetStringAsync($"/u/{token}", Ct);
        var survey = await UnsubscribeAsync(browser, token, Field(preference, "__RequestVerificationToken"));

        var expired = DateTime.UtcNow - SurveyReason.Window - TimeSpan.FromMinutes(1);
        await db.ConsentAuditEntries.Where(entry => entry.Bucket == bucket)
            .ExecuteUpdateAsync(update => update.SetProperty(entry => entry.ChangedAt, expired), Ct);

        var result = await FeedbackAsync(browser, token, survey, reasons[0].Id);
        Assert.Contains("The survey is closed.", result);
        Assert.Equal(0, await ResponseCountAsync(db, bucket));
    }

    [Fact]
    public async Task DisabledModuleSuppressesNewAndOutstandingSurveys()
    {
        await SetModuleAsync(true);
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<BeaconDbContext>();
        var (bucket, reasons) = await ConfigureBucketAsync();
        var generator = services.GetRequiredService<TokenGenerator>();
        var firstLink = generator.Generate(bucket, "before@example.invalid", ["newsletter"]);
        var secondLink = generator.Generate(bucket, "after@example.invalid", ["newsletter"]);
        using var browser = app.Client(authenticated: false);
        var preference = await browser.GetStringAsync($"/u/{firstLink}", Ct);
        var survey = await UnsubscribeAsync(browser, firstLink, Field(preference, "__RequestVerificationToken"));

        await SetModuleAsync(false);

        var unavailable = await FeedbackAsync(browser, firstLink, survey, reasons[0].Id);
        Assert.Contains("The survey is closed.", unavailable);
        Assert.Equal(0, await ResponseCountAsync(db, bucket));

        preference = await browser.GetStringAsync($"/u/{secondLink}", Ct);
        var confirmation = await UnsubscribeAsync(browser, secondLink, Field(preference, "__RequestVerificationToken"));
        Assert.DoesNotContain(SurveyField, confirmation);
        var consent = services.GetRequiredService<ConsentService>();
        Assert.Equal(ConsentStatus.OptedOut, await consent.CheckAsync(bucket, "after@example.invalid", "newsletter"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArchiveOrDeleteClosesOutstandingSurvey(bool archive)
    {
        await SetModuleAsync(true);
        var (bucket, reasons) = await ConfigureBucketAsync();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var generator = services.GetRequiredService<TokenGenerator>();
        using var browser = app.Client(authenticated: false);

        async Task<(string Token, string Page)> UnsubscribeRecipientAsync(string email)
        {
            var token = generator.Generate(bucket, email, ["newsletter"]);
            var page = await browser.GetStringAsync($"/u/{token}", Ct);
            return (token, await UnsubscribeAsync(browser, token, Field(page, "__RequestVerificationToken")));
        }

        var accepted = await UnsubscribeRecipientAsync("accepted@example.invalid");
        await FeedbackAsync(browser, accepted.Token, accepted.Page, reasons[0].Id);
        var pending = await UnsubscribeRecipientAsync("pending@example.invalid");

        using var admin = app.Client();
        var bucketUrl = $"/api/admin/buckets/{bucket}";
        using var closed = archive
            ? await admin.PostAsync($"{bucketUrl}/archive", null, Ct)
            : await admin.DeleteAsync(bucketUrl, Ct);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);

        var unavailable = await FeedbackAsync(browser, pending.Token, pending.Page, reasons[1].Id);
        Assert.Contains("The survey is closed.", unavailable);
        var db = services.GetRequiredService<BeaconDbContext>();
        // Bucket deletion keeps the audit log, including submitted answers.
        Assert.Equal(1, await ResponseCountAsync(db, bucket));
        Assert.Equal(archive, await db.BucketOptions.AnyAsync(row => row.Bucket == bucket, Ct));
    }

    [Fact]
    public async Task BucketOptionsRetainReasonIdsAndPreserveUnrelatedSettings()
    {
        var (bucket, reasons) = await ConfigureBucketAsync();
        using var admin = app.Client();
        var url = $"/api/admin/buckets/{bucket}/options";

        using var settings = await admin.PutAsJsonAsync(url, new { doubleOptIn = false, utmCampaign = "spring" }, Ct);
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
        var original = await admin.GetFromJsonAsync<JsonElement>(url, Ct);
        Assert.Equal(reasons[0].Id, original.GetProperty("surveyReasons")[0].GetProperty("id").GetGuid());

        var renamed = reasons[0] with { Label = "Too frequent" };
        using var rename = await admin.PutAsJsonAsync(url, new { doubleOptIn = false, utmCampaign = "spring", surveyReasons = new[] { renamed, reasons[1] } }, Ct);
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);

        var foreign = reasons[1] with { Id = Guid.NewGuid() };
        using var invalid = await admin.PutAsJsonAsync(url, new { doubleOptIn = false, surveyReasons = new[] { renamed, foreign } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var report = await admin.GetFromJsonAsync<JsonElement>(url, Ct);
        Assert.False(report.GetProperty("doubleOptIn").GetBoolean());
        Assert.Equal("spring", report.GetProperty("utmCampaign").GetString());
        var first = report.GetProperty("surveyReasons")[0];
        Assert.Equal(renamed.Id, first.GetProperty("id").GetGuid());
        Assert.Equal(renamed.Label, first.GetProperty("label").GetString());
        Assert.Equal(reasons[1].Id, report.GetProperty("surveyReasons")[1].GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("update")]
    [InlineData("unsubscribe_all")]
    public async Task UnsubscribeSummaryListsOnlyChangedPermissions(string action)
    {
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var bucket = $"summary-{Guid.NewGuid():N}";
        const string email = "summary@example.invalid";
        var consent = services.GetRequiredService<ConsentService>();
        await consent.OverrideAsync(bucket, email, "analytics", ConsentStatus.OptedOut);
        await consent.OverrideAsync(bucket, email, "compliance", ConsentStatus.OptedIn);
        await consent.OverrideAsync(bucket, email, "telemarketing", ConsentStatus.OptedOut);

        var token = services.GetRequiredService<TokenGenerator>()
            .Generate(bucket, email, ["analytics", "compliance", "telemarketing"]);
        using var browser = app.Client(authenticated: false);
        var page = await browser.GetStringAsync($"/u/{token}", Ct);
        var antiforgery = Field(page, "__RequestVerificationToken");

        var confirmation = await UnsubscribeAsync(browser, token, antiforgery, action);
        Assert.Contains("Compliance", confirmation);
        Assert.DoesNotContain("Analytics", confirmation);
        Assert.DoesNotContain("Telemarketing", confirmation);

        var repeated = await UnsubscribeAsync(browser, token, antiforgery, action);
        Assert.Contains("Preferences updated", repeated);
        Assert.DoesNotContain("Compliance", repeated);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReopeningPreferenceLinkFollowsItsReplayPolicy(bool allowReplay)
    {
        using var scope = app.Services.CreateScope();
        var bucket = $"reopen-{Guid.NewGuid():N}";
        var token = scope.ServiceProvider.GetRequiredService<TokenGenerator>()
            .Generate(bucket, "reopen@example.invalid", ["newsletter"], new GenerateTokenRequest { AllowReplay = allowReplay });
        using var browser = app.Client(authenticated: false);
        var url = $"/u/{token}";
        var firstPage = await browser.GetStringAsync(url, Ct);
        await UnsubscribeAsync(browser, token, Field(firstPage, "__RequestVerificationToken"));
        using var reopened = await browser.GetAsync(url, Ct);
        var page = await reopened.Content.ReadAsStringAsync(Ct);

        if (!allowReplay)
        {
            Assert.Equal(HttpStatusCode.Conflict, reopened.StatusCode);
            Assert.Contains("Already processed", page);
            Assert.Contains("Your preferences have already been updated using this link.", page);
            return;
        }

        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        using var saved = await browser.PostAsync(url, new FormUrlEncodedContent([
            new("__RequestVerificationToken", Field(page, "__RequestVerificationToken")),
            new("action", "update"), new("pref_newsletter", "on")
        ]), Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var consent = scope.ServiceProvider.GetRequiredService<ConsentService>();
        Assert.Equal(ConsentStatus.OptedIn, await consent.CheckAsync(bucket, "reopen@example.invalid", "newsletter"));
    }

    private async Task SetModuleAsync(bool enabled)
    {
        using var admin = app.Client();
        var settings = await admin.GetFromJsonAsync<JsonObject>("/api/admin/settings", Ct);
        Assert.NotNull(settings);
        settings["enableUnsubscribeSurveys"] = enabled;
        using var response = await admin.PutAsJsonAsync("/api/admin/settings", settings, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<(string Bucket, SurveyReason[] Reasons)> ConfigureBucketAsync()
    {
        var bucket = $"survey-{Guid.NewGuid():N}";
        using var admin = app.Client();
        var url = $"/api/admin/buckets/{bucket}/options";
        using var result = await admin.PutAsJsonAsync(url, new
        {
            doubleOptIn = true,
            surveyReasons = new[] { new { label = "Too <many> emails" }, new { label = "Other" } }
        }, Ct);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var options = await admin.GetFromJsonAsync<JsonElement>(url, Ct);
        var reasons = options.GetProperty("surveyReasons").Deserialize<SurveyReason[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(reasons);
        return (bucket, reasons);
    }

    private static Task<int> ResponseCountAsync(BeaconDbContext db, string bucket) =>
        db.SurveyResponses.Join(db.ConsentAuditEntries.Where(entry => entry.Bucket == bucket),
            response => response.AuditEntryId, entry => entry.Id, (response, _) => response)
            .CountAsync(response => response.ReasonId != null, Ct);

    private static string Field(string page, string name)
    {
        var match = Regex.Match(page, $"name=\"{Regex.Escape(name)}\"[^>]*? value=\"([^\"]+)\"");
        Assert.True(match.Success, $"Expected form field {name}.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static async Task<string> UnsubscribeAsync(
        HttpClient browser, string token, string antiforgery, string action = "unsubscribe_all")
    {
        using var result = await browser.PostAsync($"/u/{token}",
            new FormUrlEncodedContent([new("__RequestVerificationToken", antiforgery), new("action", action)]), Ct);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        return await result.Content.ReadAsStringAsync(Ct);
    }

    private const string SurveyField = "name=\"survey\"";

    private static Task<string> FeedbackAsync(HttpClient browser, string token, string surveyPage, Guid reason) =>
        FeedbackAsync(browser, token, Field(surveyPage, "__RequestVerificationToken"), Field(surveyPage, "survey"), reason);

    private static async Task<string> FeedbackAsync(HttpClient browser, string token, string antiforgery, string survey, Guid reason)
    {
        using var result = await browser.PostAsync($"/u/{token}", new FormUrlEncodedContent([
            new("__RequestVerificationToken", antiforgery), new("action", "feedback"), new("survey", survey), new("reason", reason.ToString())]), Ct);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        return await result.Content.ReadAsStringAsync(Ct);
    }
}
