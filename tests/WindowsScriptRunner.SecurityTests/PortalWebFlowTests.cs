using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WindowsScriptRunner.Application.Abstractions;
using WindowsScriptRunner.Application.Reports;
using WindowsScriptRunner.Application.Servers;
using WindowsScriptRunner.Automation;
using WindowsScriptRunner.Contracts.Jobs;
using WindowsScriptRunner.Contracts.Servers;
using WindowsScriptRunner.Contracts.Workers;
using WindowsScriptRunner.Domain;
using WindowsScriptRunner.Domain.Auditing;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.Jobs;
using WindowsScriptRunner.Domain.Reports;
using WindowsScriptRunner.Domain.Scripts;
using WindowsScriptRunner.Domain.Servers;
using WindowsScriptRunner.Domain.ValueObjects;
using WindowsScriptRunner.Domain.Workers;
using WindowsScriptRunner.Reporting;
using WindowsScriptRunner.Web.Pages.Reports.LocalHostInventory;
using WindowsScriptRunner.Web.Security;

namespace WindowsScriptRunner.SecurityTests;

public sealed class PortalWebFlowTests
{
    private const string RequesterSid = "S-1-5-21-1001-1002-1003-1004";
    private const string OtherUserSid = "S-1-5-21-1001-1002-1003-1005";
    private const string ApproverSid = "S-1-5-21-1001-1002-1003-1006";
    private const string SecondRequesterSid = "S-1-5-21-1001-1002-1003-1007";
    private const string OperatorGroupSid = "S-1-5-32-547";
    private const string ReportReaderGroupSid = "S-1-5-32-545";
    private const string ApproverGroupSid = "S-1-5-32-546";
    private const string AdministratorGroupSid = "S-1-5-32-544";

    [Fact]
    public async Task InventoryRequestRequiresOperatorAndAntiforgeryBeforeWriting()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        var denied = await SendAsAsync(client, HttpMethod.Get, "/Jobs/Request", RequesterSid);
        var get = await SendAsAsync(
            client,
            HttpMethod.Get,
            "/Jobs/Request",
            RequesterSid,
            OperatorGroupSid);
        var token = ExtractAntiforgeryToken(await get.Content.ReadAsStringAsync());
        var post = await SendAsAsync(
            client,
            HttpMethod.Post,
            "/Jobs/Request",
            RequesterSid,
            OperatorGroupSid,
            new Dictionary<string, string>());
        var wrongRolePost = await SendAsAsync(
            client,
            HttpMethod.Post,
            "/Jobs/Request",
            RequesterSid,
            form: new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
            });
        var invalidTokenPost = await SendAsAsync(
            client,
            HttpMethod.Post,
            "/Jobs/Request",
            RequesterSid,
            OperatorGroupSid,
            new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = "invalid",
            });
        var anonymousPost = await client.PostAsync(
            "/Jobs/Request",
            new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Contains("Request inventory", await get.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, wrongRolePost.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidTokenPost.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousPost.StatusCode);
        Assert.Null(factory.State.RequestedJob);
        Assert.Equal(0, factory.State.AuditCount);
        Assert.Equal(0, factory.State.CommitCount);
    }

    [Fact]
    public async Task InventoryRequestUsesOnlyAuthenticatedActorAndPinnedValues()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });
        var get = await SendAsAsync(
            client,
            HttpMethod.Get,
            "/Jobs/Request",
            RequesterSid,
            OperatorGroupSid);
        var form = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgeryToken(
                await get.Content.ReadAsStringAsync()),
            ["scriptVersionId"] = Guid.NewGuid().ToString("D"),
            ["requestedPhase"] = nameof(ExecutionPhase.Execute),
            ["target"] = "remote-host",
            ["requestedBy"] = $"sid:{OtherUserSid}",
            ["parameter"] = "forged",
        };

        var response = await SendAsAsync(
            client,
            HttpMethod.Post,
            "/Jobs/Request",
            RequesterSid,
            OperatorGroupSid,
            form);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        var job = Assert.IsType<Job>(factory.State.RequestedJob);
        Assert.Equal($"/Jobs/Details/{job.Id.Value:D}", response.Headers.Location?.OriginalString);
        Assert.Equal(LocalHostInventoryPackageMetadata.DefinitionId, job.ScriptDefinitionId);
        Assert.Equal(LocalHostInventoryPackageMetadata.VersionId, job.ScriptVersionId);
        Assert.Equal(ExecutionPhase.DryRun, job.RequestedPhase);
        Assert.Equal(JobStatus.DryRunQueued, job.Status);
        Assert.Equal($"sid:{RequesterSid}", job.RequestedBy.Value);
        Assert.Equal(
            LocalHostInventoryWorkerTargetPolicy.CreateTarget(factory.State.InventoryWorker.Id),
            Assert.Single(job.Targets).Name);
        Assert.Empty(job.Parameters);
        Assert.Equal(1, factory.State.AuditCount);
        Assert.Equal(1, factory.State.CommitCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InventoryRequestReportsUnavailableOrMismatchedPackageWithoutWriting(
        bool mismatchMetadata)
    {
        using var factory = new PortalWebApplicationFactory();
        if (mismatchMetadata)
        {
            factory.State.InventoryScript.UpdateDetails(
                factory.State.InventoryScript.DisplayName,
                "Mismatched inventory description.",
                DateTimeOffset.MaxValue);
        }
        else
        {
            factory.State.InventoryScript.Disable(DateTimeOffset.MaxValue);
        }
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });
        var get = await SendAsAsync(
            client,
            HttpMethod.Get,
            "/Jobs/Request",
            RequesterSid,
            OperatorGroupSid);
        var form = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgeryToken(
                await get.Content.ReadAsStringAsync()),
        };

        var response = await SendAsAsync(
            client,
            HttpMethod.Post,
            "/Jobs/Request",
            RequesterSid,
            OperatorGroupSid,
            form);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(
            "Local Host Inventory is unavailable",
            await response.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Null(factory.State.RequestedJob);
        Assert.Equal(0, factory.State.AuditCount);
        Assert.Equal(0, factory.State.CommitCount);
    }

    [Fact]
    public async Task AnonymousPortalRequestsAreChallenged()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        var protectedResponse = await client.GetAsync($"/Jobs/Details/{factory.State.Job.Id.Value:D}");

        Assert.Equal(HttpStatusCode.Unauthorized, protectedResponse.StatusCode);
    }

    [Fact]
    public async Task PortalRoleAndResourceRulesAreAppliedAtTheRenderedEndpoints()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });
        var jobPath = $"/Jobs/Details/{factory.State.Job.Id.Value:D}";
        var reportPath = $"/Reports/LocalHostInventory/Details/{factory.State.Report.Id.Value:D}";
        var reviewPath = $"/Approvals/Review/{factory.State.Job.Id.Value:D}";

        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(client, HttpMethod.Get, jobPath, RequesterSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendAsAsync(client, HttpMethod.Get, jobPath, OtherUserSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(client, HttpMethod.Get, reportPath, RequesterSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendAsAsync(client, HttpMethod.Get, reportPath, OtherUserSid)).StatusCode);

        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                jobPath,
                OtherUserSid,
                ReportReaderGroupSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                "/Approvals",
                OtherUserSid,
                ReportReaderGroupSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                "/Approvals",
                ApproverSid,
                ApproverGroupSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                reviewPath,
                ApproverSid,
                ApproverGroupSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                "/Administration",
                OtherUserSid,
                AdministratorGroupSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                "/Administration",
                ApproverSid,
                ApproverGroupSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                "/Account/SignOut",
                RequesterSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                "/AccessDenied",
                RequesterSid)).StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Jobs")]
    public async Task JobListsShowOnlyJobsTheUserMayView(string path)
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        var ownJob = factory.State.Job.Id.Value.ToString("D");
        var otherJob = factory.State.OtherReport.JobId.Value.ToString("D");
        async Task<string> GetAsync(string userSid, string? groupSid = null)
        {
            var response = await SendAsAsync(client, HttpMethod.Get, path, userSid, groupSid);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        var requester = await GetAsync(RequesterSid);
        var operatorOnly = await GetAsync(OtherUserSid, OperatorGroupSid);
        var reader = await GetAsync(OtherUserSid, ReportReaderGroupSid);

        Assert.Contains(ownJob, requester, StringComparison.Ordinal);
        Assert.DoesNotContain(otherJob, requester, StringComparison.Ordinal);
        Assert.DoesNotContain(ownJob, operatorOnly, StringComparison.Ordinal);
        Assert.DoesNotContain(otherJob, operatorOnly, StringComparison.Ordinal);
        Assert.Contains(ownJob, reader, StringComparison.Ordinal);
        Assert.Contains(otherJob, reader, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/Jobs?Status=Unknown")]
    [InlineData("/Jobs?PageNumber=0")]
    public async Task JobListRejectsInvalidFilters(string path)
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await SendAsAsync(client, HttpMethod.Get, path, RequesterSid)).StatusCode);
    }

    [Fact]
    public async Task WorkerHealthRequiresAPortalGroupAndReportsHeartbeatState()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();

        var denied = await SendAsAsync(client, HttpMethod.Get, "/Workers", RequesterSid);
        var ungroupedDashboard = await SendAsAsync(client, HttpMethod.Get, "/", RequesterSid);
        var offline = await SendAsAsync(client, HttpMethod.Get, "/Workers", RequesterSid, OperatorGroupSid);
        factory.State.InventoryWorker.RecordHeartbeat(
            new DateTimeOffset(2026, 8, 1, 12, 59, 0, TimeSpan.Zero));
        var online = await SendAsAsync(client, HttpMethod.Get, "/Workers", RequesterSid, OperatorGroupSid);
        var dashboard = await SendAsAsync(client, HttpMethod.Get, "/", RequesterSid, OperatorGroupSid);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain("Workers online", await ungroupedDashboard.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("<td>Offline</td>", await offline.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("<td>Online</td>", await online.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("1 of 1", await dashboard.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/Administration/Servers")]
    [InlineData("/Administration/Servers/Edit")]
    [InlineData("/Administration/Servers/Import")]
    public async Task ServerListPagesRequireAnAdministratorAndAntiforgery(string path)
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        const string otherGroups = $"{OperatorGroupSid}|{ReportReaderGroupSid}|{ApproverGroupSid}";
        var form = new Dictionary<string, string>
        {
            ["Name"] = "web01.contoso.com",
            ["Environment"] = "Test",
            ["Owner"] = "Web team",
            ["IsEnabled"] = "true",
        };

        var statuses = new List<HttpStatusCode>();
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            statuses.Add((await client.SendAsync(new HttpRequestMessage(method, path))).StatusCode);
            statuses.Add((await SendAsAsync(client, method, path, RequesterSid, otherGroups, form)).StatusCode);
        }

        Assert.Equal(
            [HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden],
            statuses);
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(client, HttpMethod.Get, path, RequesterSid, AdministratorGroupSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await SendAsAsync(client, HttpMethod.Post, path, RequesterSid, AdministratorGroupSid, form)).StatusCode);
        Assert.Equal(0, factory.State.CommitCount);
        Assert.Empty(factory.State.Servers);
    }

    [Theory]
    [InlineData("/Administration/PatchBaselines")]
    [InlineData("/Administration/PatchBaselines/Edit")]
    [InlineData("/Administration/PatchBaselines/Edit/20348")]
    public async Task PatchBaselinesRequireAnAdministratorAndAntiforgery(string path)
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        factory.State.Baselines.Add(new PatchBaseline(20348, 5700, new DateOnly(2026, 7, 14), factory.State.Job.CreatedUtc));
        const string otherGroups = $"{OperatorGroupSid}|{ReportReaderGroupSid}|{ApproverGroupSid}";
        var form = new Dictionary<string, string>
        {
            ["Build"] = "17763",
            ["Revision"] = "1",
            ["ReleaseDate"] = "2026-07-14",
            ["ExpectedUpdatedUtc"] = factory.State.Job.CreatedUtc.ToString("O"),
        };

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await client.SendAsync(new HttpRequestMessage(method, path))).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await SendAsAsync(client, method, path, RequesterSid, otherGroups, form)).StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(client, HttpMethod.Get, path, RequesterSid, AdministratorGroupSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await SendAsAsync(client, HttpMethod.Post, path, RequesterSid, AdministratorGroupSid, form)).StatusCode);
        Assert.Equal(0, factory.State.CommitCount);
        Assert.Equal(5700, Assert.Single(factory.State.Baselines).Revision);
    }

    [Fact]
    public async Task AdministratorAddsAndEditsPatchBaselines()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        const string editPath = "/Administration/PatchBaselines/Edit";
        Task<HttpResponseMessage> GetAsync(string path) =>
            SendAsAsync(client, HttpMethod.Get, path, RequesterSid, AdministratorGroupSid);
        var token = ExtractAntiforgeryToken(await (await GetAsync(editPath)).Content.ReadAsStringAsync());
        Task<HttpResponseMessage> SaveAsync(string path, string revision, string released, string expected = "") =>
            SendAsAsync(client, HttpMethod.Post, path, RequesterSid, AdministratorGroupSid, new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["Build"] = "20348",
                ["Revision"] = revision,
                ["ReleaseDate"] = released,
                ["ExpectedUpdatedUtc"] = expected.Length > 0 ? expected : "2026-01-01T00:00:00Z",
            });

        var empty = await SaveAsync(editPath, "", "");
        var future = await SaveAsync(editPath, "5700", "2026-08-02");
        var added = await SaveAsync(editPath, "5700", "2026-07-14");
        var baseline = Assert.Single(factory.State.Baselines);
        var path = $"{editPath}/20348";
        var opened = await (await GetAsync(path)).Content.ReadAsStringAsync();
        var stale = await SaveAsync(path, "5800", "2026-07-28");
        var edited = await SaveAsync(path, "5800", "2026-07-28", baseline.UpdatedUtc.ToString("O"));
        var list = await (await GetAsync("/Administration/PatchBaselines")).Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("Revision must be a number", await empty.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
        Assert.Contains("Release date must be a day", await future.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Found, added.StatusCode);
        Assert.Contains("readonly", opened, StringComparison.Ordinal);
        Assert.Matches("<input[^>]*type=\"date\"[^>]*value=\"2026-07-14\"", opened);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.Found, edited.StatusCode);
        Assert.Equal((5800, new DateOnly(2026, 7, 28)), (baseline.Revision, baseline.ReleaseDate));
        Assert.Contains("2026-07-28", list, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"{editPath}/1")).StatusCode);
        Assert.Equal((2, 2), (factory.State.AuditCount, factory.State.CommitCount));
    }

    [Fact]
    public async Task ServiceWatchRequiresAnAdministratorAndAntiforgery()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        const string path = "/Administration/ServiceWatch";
        const string otherGroups = $"{OperatorGroupSid}|{ReportReaderGroupSid}|{ApproverGroupSid}";
        var servers = AddServers(factory.State);
        var form = new Dictionary<string, string>
        {
            ["WatchedServerId"] = servers[0].Id.ToString(),
            ["SecondServerId"] = servers[1].Id.ToString(),
        };

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await client.SendAsync(new HttpRequestMessage(method, path))).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await SendAsAsync(client, method, path, RequesterSid, otherGroups, form)).StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsAsync(client, HttpMethod.Get, path, RequesterSid, AdministratorGroupSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await SendAsAsync(client, HttpMethod.Post, path, RequesterSid, AdministratorGroupSid, form)).StatusCode);
        Assert.Null(factory.State.Watch);
        Assert.Equal(0, factory.State.CommitCount);
    }

    [Fact]
    public async Task AdministratorSavesTheServiceWatchAndSeesWhatWasFound()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        const string path = "/Administration/ServiceWatch";
        const string overdue = "has not checked the service for more than 5 minutes";
        var servers = AddServers(factory.State);
        async Task<string> OpenAsync() =>
            await (await SendAsAsync(client, HttpMethod.Get, path, RequesterSid, AdministratorGroupSid))
                .Content.ReadAsStringAsync();
        var empty = await OpenAsync();
        var token = ExtractAntiforgeryToken(empty);
        Task<HttpResponseMessage> SaveAsync(string watched, string second, DateTimeOffset? expected = null) =>
            SendAsAsync(client, HttpMethod.Post, path, RequesterSid, AdministratorGroupSid, new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["WatchedServerId"] = watched,
                ["SecondServerId"] = second,
                ["ExpectedUpdatedUtc"] = expected?.ToString("O") ?? "",
            });
        var (first, other) = (servers[0].Id.ToString(), servers[1].Id.ToString());

        Assert.Contains("There is no rule yet", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("retired.contoso.com", empty, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync("", other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(Guid.NewGuid().ToString(), other)).StatusCode);
        var same = await SaveAsync(first, first);
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Contains("must be different", await same.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(factory.State.Watch);

        Assert.Equal(HttpStatusCode.Found, (await SaveAsync(first, other)).StatusCode);
        var saved = factory.State.Watch!;
        Assert.Equal((servers[0].Id, servers[1].Id), (saved.WatchedServerId, saved.SecondServerId));
        var stale = await SaveAsync(other, first);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("nothing was saved", await stale.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal((1, 1), (factory.State.AuditCount, factory.State.CommitCount));

        var waiting = await OpenAsync();
        Assert.Contains("Not checked yet", waiting, StringComparison.Ordinal);
        Assert.DoesNotContain(overdue, waiting, StringComparison.Ordinal);
        factory.State.Watch = new ServiceWatch(
            saved.WatchedServerId, saved.SecondServerId, saved.SavedBy, saved.UpdatedUtc.AddMinutes(-6));
        Assert.Contains(overdue, await OpenAsync(), StringComparison.Ordinal);
        factory.State.Watch = saved;
        saved.RecordCheck(saved.UpdatedUtc.AddMinutes(-7), ServiceWatchResult.Stopped);
        saved.RecordCheck(saved.UpdatedUtc.AddMinutes(-6), ServiceWatchResult.Running, saved.UpdatedUtc);
        var late = await OpenAsync();
        Assert.Contains(overdue, late, StringComparison.Ordinal);
        Assert.Contains("<td>Recorded only</td>", late, StringComparison.Ordinal);
        Assert.Contains("<td>2026-08-01 07:54:00</td>", late, StringComparison.Ordinal);

        // A server of the rule that was disabled later is still shown, so that saving does not change the rule.
        servers[1].Update("Production", "Web team", false, saved.UpdatedUtc);
        Assert.Matches(
            $"<option selected=\"selected\" value=\"{other}\">web02.contoso.com \\(disabled\\)</option>",
            await OpenAsync());
        Assert.Equal(HttpStatusCode.Found, (await SaveAsync(other, first, saved.UpdatedUtc)).StatusCode);
        Assert.Equal(servers[1].Id, factory.State.Watch!.WatchedServerId);
    }

    private static List<ManagedServer> AddServers(PortalState state)
    {
        state.Servers.AddRange(new[] { "web01", "web02", "retired" }.Select(name => new ManagedServer(
            ManagedServerId.New(),
            new ServerName($"{name}.contoso.com"),
            "Production",
            "Web team",
            name != "retired",
            state.Job.CreatedUtc)));
        return state.Servers;
    }

    [Theory]
    [InlineData("/Reports/Patches")]
    [InlineData("/Reports/Patches?handler=Csv")]
    public async Task PatchReportIsOnlyForReportReadersApproversAndAdministrators(string path)
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        async Task<bool> SeesLinkAsync(string? group) =>
            (await (await SendAsAsync(client, HttpMethod.Get, "/", RequesterSid, group)).Content.ReadAsStringAsync())
            .Contains("href=\"/Reports/Patches\"", StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        foreach (var group in new[] { null, OperatorGroupSid })
        {
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await SendAsAsync(client, HttpMethod.Get, path, RequesterSid, group)).StatusCode);
            Assert.False(await SeesLinkAsync(group));
        }

        foreach (var group in new[] { ReportReaderGroupSid, ApproverGroupSid, AdministratorGroupSid })
        {
            Assert.Equal(
                HttpStatusCode.OK,
                (await SendAsAsync(client, HttpMethod.Get, path, RequesterSid, group)).StatusCode);
            Assert.True(await SeesLinkAsync(group));
        }
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Jobs")]
    [InlineData("/Jobs/Details/{0}")]
    [InlineData("/Approvals/Review/{0}")]
    [InlineData("/Workers")]
    [InlineData("/Reports/LocalHostInventory")]
    [InlineData("/Reports/Patches")]
    [InlineData("/Administration/Servers")]
    [InlineData("/Administration/PatchBaselines")]
    [InlineData("/Administration/ServiceWatch")]
    public async Task PagesShowTimesInTheConfiguredTimeZone(string path)
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        var now = new DateTimeOffset(2026, 8, 1, 13, 0, 0, TimeSpan.Zero);
        factory.State.Baselines.Add(new PatchBaseline(20348, 5700, new DateOnly(2026, 7, 14), now));
        factory.State.PatchStates.Add(
            new("web01.contoso.com", "Production", "Web team", now, "Windows", 20348, 5700, false));
        factory.State.Servers.Add(new ManagedServer(
            ManagedServerId.New(), new ServerName("web01.contoso.com"), "Production", "Web team", true, now));
        factory.State.Watch = new ServiceWatch(
            factory.State.Servers[0].Id, ManagedServerId.New(), new UserIdentity("test"), now);

        var response = await SendAsAsync(
            client,
            HttpMethod.Get,
            string.Format(CultureInfo.InvariantCulture, path, factory.State.Job.Id),
            OtherUserSid,
            AdministratorGroupSid);
        var markup = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("(Central Time)", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("UTC", markup, StringComparison.Ordinal);
        if (path.StartsWith("/Administration", StringComparison.Ordinal) || path == "/Reports/Patches")
        {
            Assert.Contains("<td>2026-08-01 08:00:00</td>", markup, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task PatchReportShowsTotalsFiltersPagesAndDownloads()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        var now = new DateTimeOffset(2026, 8, 1, 13, 0, 0, TimeSpan.Zero);
        factory.State.Baselines.Add(new PatchBaseline(20348, 5700, new DateOnly(2026, 7, 14), now));
        factory.State.PatchStates.AddRange(
        [
            new("behind.contoso.com", "Production", "Web team", now, "<b>=Windows</b>", 20348, 5699, true),
            new("current.contoso.com", "production", "Data team", now, "Windows", 20348, 5700, false),
            new("old.contoso.com", "Test", "Web team", now, "Windows", 9600, 1, false),
            new("silent.contoso.com", "Test", "Web team", null, null, null, null, null),
            .. Enumerable.Range(1, 60).Select(number => new ServerPatchStateResponse(
                $"many{number:D2}.contoso.com", "Lab", "=1+1", now, "Windows", 20348, 5700, false)),
        ]);
        async Task<string> GetAsync(string query, string path = "/Reports/Patches") =>
            await (await SendAsAsync(client, HttpMethod.Get, path + query, OtherUserSid, ReportReaderGroupSid))
                .Content.ReadAsStringAsync();
        static int[] Totals(string markup) =>
            [.. Regex.Matches(markup, "<dd>(\\d+)</dd>").Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))];
        static int Rows(string markup) => Regex.Count(markup, "<td>[a-z0-9]+\\.contoso\\.com</td>");

        var all = await GetAsync("");
        Assert.Equal([64, 61, 1, 1, 1], Totals(all));
        Assert.Equal((50, 14), (Rows(all), Rows(await GetAsync("?PageNumber=2"))));
        Assert.Contains("&lt;b&gt;=Windows&lt;/b&gt;", all, StringComparison.Ordinal);

        var production = await GetAsync("?Environment=Production&Result=Behind");
        Assert.Equal([2, 1, 1, 0, 0], Totals(production));
        Assert.Equal(1, Rows(production));
        Assert.Matches("<td>Behind \\(18 days\\)</td>\\s*<td>Yes</td>", production);
        Assert.Matches("<option[^>]*selected[^>]*>Production</option>", production);
        Assert.Contains("handler=Csv", production, StringComparison.Ordinal);
        var web = await GetAsync("?Environment=Test&Owner=Web%20team");
        Assert.Equal([2, 0, 0, 1, 1], Totals(web));
        Assert.Contains("<td>Unknown build</td>", web, StringComparison.Ordinal);
        Assert.Contains("<td>No recent data</td>", web, StringComparison.Ordinal);
        Assert.Contains("No servers to show.", await GetAsync("?Owner=Nobody"), StringComparison.Ordinal);

        foreach (var invalid in new[] { "?Result=Unknown", "?Result=9", "?PageNumber=0", "?handler=Csv&Result=9" })
        {
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await SendAsAsync(client, HttpMethod.Get, "/Reports/Patches" + invalid, OtherUserSid, ReportReaderGroupSid)).StatusCode);
        }

        var download = await SendAsAsync(
            client, HttpMethod.Get, "/Reports/Patches?handler=Csv&Environment=Lab", OtherUserSid, ReportReaderGroupSid);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        var lines = System.Text.Encoding.UTF8.GetString(bytes)
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("text/csv", download.Content.Headers.ContentType!.MediaType);
        Assert.Equal("patch-report.csv", download.Content.Headers.ContentDisposition!.FileName);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal(61, lines.Length);
        Assert.EndsWith(",\"Collected (Central Time)\"", lines[0], StringComparison.Ordinal);
        Assert.EndsWith(",\"2026-08-01 08:00:00\"", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("\"many01.contoso.com\",\"Lab\",\"'=1+1\",\"Current\"", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task OperatorCollectsServerInventoryAndOnlyAllowedUsersSeeIt()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        const string path = "/Collections/Request";
        factory.State.Servers.Add(new ManagedServer(
            ManagedServerId.New(),
            new ServerName("web01.contoso.com"),
            "Production",
            "Web team",
            true,
            factory.State.Job.CreatedUtc));
        Task<HttpResponseMessage> GetAsync(string target, string user, string? group = null) =>
            SendAsAsync(client, HttpMethod.Get, target, user, group);
        async Task<HttpResponseMessage> CollectAsync(string? environment, bool withToken = true)
        {
            var form = new Dictionary<string, string> { ["Environment"] = environment ?? string.Empty };
            if (withToken)
            {
                form["__RequestVerificationToken"] = ExtractAntiforgeryToken(
                    await (await GetAsync(path, RequesterSid, OperatorGroupSid)).Content.ReadAsStringAsync());
            }

            return await SendAsAsync(client, HttpMethod.Post, path, RequesterSid, OperatorGroupSid, form);
        }

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await GetAsync(path, RequesterSid, $"{ReportReaderGroupSid}|{ApproverGroupSid}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CollectAsync(null, withToken: false)).StatusCode);
        var unknown = await CollectAsync("Unknown");
        Assert.Contains(
            "There are no enabled servers",
            await unknown.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Equal(0, factory.State.CommitCount);

        var started = await CollectAsync("Production");
        var details = $"/Collections/Details/{factory.State.CollectionRunId}";
        Assert.Equal(HttpStatusCode.Redirect, started.StatusCode);
        Assert.Equal(details, started.Headers.Location!.OriginalString);
        Assert.Equal((1, 1), (factory.State.CommitCount, factory.State.AuditCount));
        Assert.Equal("web01.contoso.com", Assert.Single(factory.State.RequestedJob!.Targets).Name.Value);
        Assert.Contains(
            "already being collected",
            await (await CollectAsync(null)).Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        foreach (var (user, group) in new[] { (RequesterSid, OperatorGroupSid), (OtherUserSid, ReportReaderGroupSid) })
        {
            var markup = await (await GetAsync(details, user, group)).Content.ReadAsStringAsync();
            Assert.Contains("Access denied or endpoint not registered", markup, StringComparison.Ordinal);
            Assert.Contains("20348.5622", markup, StringComparison.Ordinal);
            Assert.Contains("&lt;b&gt;Windows&lt;/b&gt;", markup, StringComparison.Ordinal);
            Assert.Contains(
                details,
                await (await GetAsync("/Collections", user, group)).Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(details, OtherUserSid, OperatorGroupSid)).StatusCode);
        Assert.Contains(
            "No collections to show.",
            await (await GetAsync("/Collections", OtherUserSid, OperatorGroupSid)).Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdministratorAddsEditsAndImportsServers()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        const string editPath = "/Administration/Servers/Edit";
        const string importPath = "/Administration/Servers/Import";
        Task<HttpResponseMessage> GetAsync(string path) =>
            SendAsAsync(client, HttpMethod.Get, path, RequesterSid, AdministratorGroupSid);
        var token = ExtractAntiforgeryToken(await (await GetAsync(editPath)).Content.ReadAsStringAsync());
        Task<HttpResponseMessage> SaveAsync(string path, string environment, string? expected = null)
        {
            var form = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["Name"] = "WEB01.contoso.com",
                ["Environment"] = environment,
                ["Owner"] = "<b>Web team</b>",
                ["IsEnabled"] = "true",
            };
            if (expected is not null)
            {
                form["ExpectedUpdatedUtc"] = expected;
            }

            return SendAsAsync(client, HttpMethod.Post, path, RequesterSid, AdministratorGroupSid, form);
        }

        async Task<(HttpStatusCode Status, string Markup)> ImportAsync(byte[] csv, string? antiforgery = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, importPath)
            {
                Content = new MultipartFormDataContent
                {
                    { new StringContent(antiforgery ?? token), "__RequestVerificationToken" },
                    { new ByteArrayContent(csv), "file", "servers.csv" },
                },
            };
            request.Headers.Add(TestWindowsAuthenticationHandler.UserSidHeader, RequesterSid);
            request.Headers.Add(TestWindowsAuthenticationHandler.GroupSidHeader, AdministratorGroupSid);
            var response = await client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var forged = await ImportAsync("Name,Environment,Owner,Enabled\nsql01.contoso.com,P,T,TRUE\n"u8.ToArray(), "forged");
        Assert.Equal(HttpStatusCode.BadRequest, forged.Status);
        Assert.Empty(factory.State.Servers);
        var invalid = await SaveAsync(editPath, "");
        var added = await SaveAsync(editPath, "Test");
        var server = Assert.Single(factory.State.Servers);
        var path = $"{editPath}/{server.Id}";
        var opened = await (await GetAsync(path)).Content.ReadAsStringAsync();
        var version = WebUtility.HtmlDecode(
            Regex.Match(opened, "name=\"ExpectedUpdatedUtc\" value=\"([^\"]+)\"").Groups[1].Value);
        var stale = await SaveAsync(path, "Production", version.Replace("2026", "2025", StringComparison.Ordinal));
        var edited = await SaveAsync(path, "Production", version);
        var editedEnvironment = server.Environment;
        var list = await (await GetAsync("/Administration/Servers")).Content.ReadAsStringAsync();
        var missing = await GetAsync($"{editPath}/{Guid.NewGuid()}");
        var rejected = await ImportAsync("Name,Environment,Owner,Enabled\nshort,<i>P</i>,T,TRUE\n"u8.ToArray());
        var notUtf8 = await ImportAsync([.. "Name,Environment,Owner,Enabled\nsql01.contoso.com,Caf"u8, 0xE9, .. ",T,TRUE\n"u8]);
        var imported = await ImportAsync("\uFEFFName,Environment,Owner,Enabled\r\nsql01.contoso.com,Production,T,TRUE\r\n"u8.ToArray());

        server.Update("Test", "Web team", true, new DateTimeOffset(2026, 8, 1, 14, 0, 0, TimeSpan.Zero));
        var savedMeanwhile = await ImportAsync("Name,Environment,Owner,Enabled\nweb01.contoso.com,Production,T,TRUE\n"u8.ToArray());

        Assert.Equal(HttpStatusCode.Conflict, savedMeanwhile.Status);
        Assert.Contains("Nothing was saved", savedMeanwhile.Markup, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("Environment is required.", await invalid.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Found, added.StatusCode);
        Assert.Contains("readonly", opened, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.Found, edited.StatusCode);
        Assert.Equal(("web01.contoso.com", "Production"), (server.Name.Value, editedEnvironment));
        Assert.Contains("&lt;b&gt;Web team&lt;/b&gt;", list, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.Status);
        Assert.Contains("Row 2: Server name must be a full DNS name", rejected.Markup, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, notUtf8.Status);
        Assert.Contains("not UTF-8", notUtf8.Markup, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, imported.Status);
        Assert.Contains("1 added, 0 updated, 0 unchanged", imported.Markup, StringComparison.Ordinal);
        Assert.Equal(2, factory.State.Servers.Count);
        Assert.Equal((3, 3), (factory.State.AuditCount, factory.State.CommitCount));
    }

    [Fact]
    public async Task AuthorizationFailuresRenderTheProtectedAccessDeniedPage()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        var response = await SendAsAsync(
            client,
            HttpMethod.Get,
            $"/Jobs/Details/{factory.State.Job.Id.Value:D}",
            OtherUserSid);
        var missing = await SendAsAsync(
            client,
            HttpMethod.Get,
            "/missing-route",
            RequesterSid);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(
            "Access denied",
            await response.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task EmptyPortalIdentifiersReturnNotFound()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        const string EmptyGuid = "00000000-0000-0000-0000-000000000000";

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendAsAsync(client, HttpMethod.Get, $"/Jobs/Details/{EmptyGuid}", RequesterSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                $"/Reports/LocalHostInventory/Details/{EmptyGuid}",
                RequesterSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                $"/Reports/LocalHostInventory?JobId={EmptyGuid}",
                RequesterSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                "/Reports/LocalHostInventory?JobId=not-a-guid",
                RequesterSid)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendAsAsync(
                client,
                HttpMethod.Get,
                $"/Approvals/Review/{EmptyGuid}",
                ApproverSid,
                ApproverGroupSid)).StatusCode);
    }

    [Fact]
    public async Task ApprovalReviewDisplaysThePinnedScriptPolicyAndAcceptedDryRunEvidence()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        var version = factory.State.Script.GetVersion(factory.State.Job.ScriptVersionId);
        var evidence = factory.State.Job.AcceptedDryRunEvidence!;

        var response = await SendAsAsync(
            client,
            HttpMethod.Get,
            $"/Approvals/Review/{factory.State.Job.Id.Value:D}",
            ApproverSid,
            ApproverGroupSid);
        var markup = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(factory.State.Script.Name.Value, markup, StringComparison.Ordinal);
        Assert.Contains(factory.State.Script.DisplayName, markup, StringComparison.Ordinal);
        Assert.Contains(version.Version.ToString(), markup, StringComparison.Ordinal);
        Assert.Contains(version.Sha256, markup, StringComparison.Ordinal);
        Assert.Contains(nameof(ExecutionPhase.Execute), markup, StringComparison.Ordinal);
        Assert.Contains(nameof(RiskLevel.Medium), markup, StringComparison.Ordinal);
        Assert.Contains(nameof(JobWorkKind.DryRun), markup, StringComparison.Ordinal);
        Assert.Contains(nameof(JobDryRunEvidenceSource.LeasedWorker), markup, StringComparison.Ordinal);
        Assert.Contains(
            evidence.ExecutionWindowOpenedUtc.ToOffset(TimeSpan.FromHours(-5)).ToString("yyyy-MM-dd HH:mm:ss"),
            markup,
            StringComparison.Ordinal);
        Assert.Contains(
            evidence.CompletedUtc.ToOffset(TimeSpan.FromHours(-5)).ToString("yyyy-MM-dd HH:mm:ss"),
            markup,
            StringComparison.Ordinal);
        Assert.DoesNotContain(evidence.WorkerNodeId!.Value.ToString(), markup, StringComparison.Ordinal);
        Assert.DoesNotContain(evidence.LeaseId!.Value.ToString(), markup, StringComparison.Ordinal);
        Assert.DoesNotContain(
            evidence.FencingToken!.Value.ToString(CultureInfo.InvariantCulture),
            markup,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenderedInventoryReportContainsOnlyTheTypedSafeSurface()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();

        var response = await SendAsAsync(
            client,
            HttpMethod.Get,
            $"/Reports/LocalHostInventory/Details/{factory.State.Report.Id.Value:D}",
            RequesterSid);
        var markup = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(factory.State.Report.Inventory.ComputerName, markup, StringComparison.Ordinal);
        Assert.Contains(factory.State.Report.Inventory.OsDescription, markup, StringComparison.Ordinal);
        Assert.Contains(factory.State.Report.Inventory.PowerShellVersion, markup, StringComparison.Ordinal);
        Assert.DoesNotContain(factory.State.Report.WorkerNodeId.ToString(), markup, StringComparison.Ordinal);
        Assert.DoesNotContain(factory.State.Report.LeaseId.ToString(), markup, StringComparison.Ordinal);
        Assert.DoesNotContain(factory.State.Report.FencingToken.ToString(), markup, StringComparison.Ordinal);
        Assert.DoesNotContain(factory.State.Report.PowerShellExecutionId.ToString(), markup, StringComparison.Ordinal);
        Assert.DoesNotContain(factory.State.Report.Sha256, markup, StringComparison.Ordinal);
        Assert.DoesNotContain(factory.State.SecureReference, markup, StringComparison.Ordinal);
        Assert.DoesNotContain("StandardOutput", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("StandardError", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("WorkingDirectory", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Json", markup, StringComparison.Ordinal);
        Assert.Equal(
            new[]
            {
                "ReportId",
                "JobId",
                "PackageId",
                "PackageVersion",
                "CreatedUtc",
                "CollectedUtc",
                "ComputerName",
                "OsDescription",
                "OsVersion",
                "OsArchitecture",
                "PowerShellVersion",
            }.Order(StringComparer.Ordinal),
            typeof(LocalHostInventoryReportView)
                .GetProperties()
                .Select(property => property.Name)
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task InventoryListAndLookupReturnOnlyReportsTheAuthenticatedUserMayView()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient();
        var reportsPath = "/Reports/LocalHostInventory";
        var lookupPath = $"{reportsPath}?JobId={factory.State.Job.Id.Value:D}";

        var requesterList = await SendAsAsync(
            client,
            HttpMethod.Get,
            reportsPath,
            RequesterSid);
        var requesterLookup = await SendAsAsync(
            client,
            HttpMethod.Get,
            lookupPath,
            RequesterSid);
        var secondRequesterList = await SendAsAsync(
            client,
            HttpMethod.Get,
            reportsPath,
            SecondRequesterSid);
        var unprivilegedList = await SendAsAsync(
            client,
            HttpMethod.Get,
            reportsPath,
            OtherUserSid);
        var unprivilegedLookup = await SendAsAsync(
            client,
            HttpMethod.Get,
            lookupPath,
            OtherUserSid);

        Assert.Equal(HttpStatusCode.OK, requesterList.StatusCode);
        var requesterMarkup = await requesterList.Content.ReadAsStringAsync();
        Assert.Contains(
            factory.State.Report.Inventory.ComputerName,
            requesterMarkup,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            factory.State.OtherReport.Inventory.ComputerName,
            requesterMarkup,
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, requesterLookup.StatusCode);
        Assert.Contains(
            factory.State.Report.Inventory.ComputerName,
            await requesterLookup.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, secondRequesterList.StatusCode);
        var secondRequesterMarkup = await secondRequesterList.Content.ReadAsStringAsync();
        Assert.Contains(
            factory.State.OtherReport.Inventory.ComputerName,
            secondRequesterMarkup,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            factory.State.Report.Inventory.ComputerName,
            secondRequesterMarkup,
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, unprivilegedList.StatusCode);
        Assert.DoesNotContain(
            factory.State.Report.Inventory.ComputerName,
            await unprivilegedList.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Equal(3, factory.State.RequesterReportListCount);
        Assert.Equal(HttpStatusCode.Forbidden, unprivilegedLookup.StatusCode);
    }

    [Fact]
    public async Task ApprovalPostRequiresAntiforgeryValidationBeforeAnyDecision()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        var response = await SendAsAsync(
            client,
            HttpMethod.Post,
            $"/Approvals/Review/{factory.State.Job.Id.Value:D}?handler=Approve",
            ApproverSid,
            ApproverGroupSid,
            new Dictionary<string, string>
            {
                ["jobId"] = Guid.NewGuid().ToString("D"),
                ["expectedFingerprint"] = PortalState.Fingerprint,
                ["Comment"] = "No antiforgery token.",
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(JobStatus.AwaitingApproval, factory.State.Job.Status);
        Assert.Empty(factory.State.Job.Approvals);
        Assert.Equal(0, factory.State.AuditCount);
    }

    [Fact]
    public async Task ApprovalPostUsesTheAuthenticatedActorIgnoresForgedFieldsAndIsReplaySafe()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });
        var reviewPath = $"/Approvals/Review/{factory.State.Job.Id.Value:D}";
        var get = await SendAsAsync(
            client,
            HttpMethod.Get,
            reviewPath,
            ApproverSid,
            ApproverGroupSid);
        var antiforgeryToken = ExtractAntiforgeryToken(await get.Content.ReadAsStringAsync());
        var form = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = antiforgeryToken,
            ["jobId"] = Guid.NewGuid().ToString("D"),
            ["expectedFingerprint"] = PortalState.Fingerprint,
            ["Comment"] = "Approved from the reviewed page.",
            ["requestedBy"] = $"sid:{ApproverSid}",
            ["approver"] = $"sid:{RequesterSid}",
            ["approvalFingerprint"] = new string('a', 64),
            ["role"] = "Administrator",
        };

        var approved = await SendAsAsync(
            client,
            HttpMethod.Post,
            $"{reviewPath}?handler=Approve",
            ApproverSid,
            ApproverGroupSid,
            form);

        Assert.Equal(HttpStatusCode.Found, approved.StatusCode);
        Assert.Equal("/Approvals", approved.Headers.Location?.OriginalString);
        Assert.Equal(JobStatus.Approved, factory.State.Job.Status);
        var approval = Assert.Single(factory.State.Job.Approvals);
        Assert.Equal($"sid:{ApproverSid}", approval.Approver.Value);
        Assert.Equal(PortalState.Fingerprint, approval.ApprovalFingerprint);
        Assert.Equal(1, factory.State.AuditCount);

        var redirected = await SendAsAsync(
            client,
            HttpMethod.Get,
            "/Approvals",
            ApproverSid,
            ApproverGroupSid);
        Assert.Equal(HttpStatusCode.OK, redirected.StatusCode);

        var replay = await SendAsAsync(
            client,
            HttpMethod.Post,
            $"{reviewPath}?handler=Approve",
            ApproverSid,
            ApproverGroupSid,
            form);
        Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);
        Assert.Single(factory.State.Job.Approvals);
        Assert.Equal(1, factory.State.AuditCount);
    }

    [Fact]
    public async Task RequesterCannotApproveTheirOwnMediumRiskJob()
    {
        using var factory = new PortalWebApplicationFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });
        var reviewPath = $"/Approvals/Review/{factory.State.Job.Id.Value:D}";
        var get = await SendAsAsync(
            client,
            HttpMethod.Get,
            reviewPath,
            RequesterSid,
            ApproverGroupSid);
        var form = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgeryToken(
                await get.Content.ReadAsStringAsync()),
            ["jobId"] = factory.State.Job.Id.Value.ToString("D"),
            ["expectedFingerprint"] = PortalState.Fingerprint,
            ["Comment"] = "Self approval must fail.",
        };

        var response = await SendAsAsync(
            client,
            HttpMethod.Post,
            $"{reviewPath}?handler=Approve",
            RequesterSid,
            ApproverGroupSid,
            form);
        var markup = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The reviewed job changed or cannot be decided.", markup, StringComparison.Ordinal);
        Assert.Equal(JobStatus.AwaitingApproval, factory.State.Job.Status);
        Assert.Empty(factory.State.Job.Approvals);
        Assert.Equal(0, factory.State.AuditCount);
    }

    private static async Task<HttpResponseMessage> SendAsAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string userSid,
        string? groupSid = null,
        IReadOnlyDictionary<string, string>? form = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(TestWindowsAuthenticationHandler.UserSidHeader, userSid);
        if (groupSid is not null)
        {
            request.Headers.Add(TestWindowsAuthenticationHandler.GroupSidHeader, groupSid);
        }

        if (form is not null)
        {
            request.Content = new FormUrlEncodedContent(form);
        }

        return await client.SendAsync(request);
    }

    private static string ExtractAntiforgeryToken(string markup)
    {
        var token = Regex.Match(
            markup,
            "<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"[^>]*>",
            RegexOptions.CultureInvariant);
        if (!token.Success)
        {
            token = Regex.Match(
                markup,
                "<input[^>]*value=\"([^\"]+)\"[^>]*name=\"__RequestVerificationToken\"[^>]*>",
                RegexOptions.CultureInvariant);
        }

        Assert.True(token.Success, "The approval form did not render an antiforgery token.");
        return WebUtility.HtmlDecode(token.Groups[1].Value);
    }

    private sealed class PortalWebApplicationFactory(
        bool includeApprovedWorker = true,
        string? approvedWorkerNodeId = null) : WebApplicationFactory<WindowsPrincipalMapper>
    {
        internal PortalState State { get; } = PortalState.Create();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting(
                "ConnectionStrings:WindowsScriptRunner",
                "Server=localhost;Database=WindowsScriptRunnerPortalTests;Integrated Security=true;TrustServerCertificate=true");
            builder.UseSetting("WindowsAuthorization:OperatorGroupSids:0", OperatorGroupSid);
            builder.UseSetting("WindowsAuthorization:ReportReaderGroupSids:0", ReportReaderGroupSid);
            builder.UseSetting("WindowsAuthorization:ApproverGroupSids:0", ApproverGroupSid);
            builder.UseSetting("WindowsAuthorization:AdministratorGroupSids:0", AdministratorGroupSid);
            builder.ConfigureAppConfiguration(configuration =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["ConnectionStrings:WindowsScriptRunner"] =
                        "Server=localhost;Database=WindowsScriptRunnerPortalTests;Integrated Security=true;TrustServerCertificate=true",
                    ["WindowsAuthorization:OperatorGroupSids:0"] = OperatorGroupSid,
                    ["WindowsAuthorization:ReportReaderGroupSids:0"] = ReportReaderGroupSid,
                    ["WindowsAuthorization:ApproverGroupSids:0"] = ApproverGroupSid,
                    ["WindowsAuthorization:AdministratorGroupSids:0"] = AdministratorGroupSid,
                };
                if (includeApprovedWorker)
                {
                    settings["Automation:LocalHostInventory:ApprovedWorkerNodeId"] =
                        approvedWorkerNodeId ?? State.InventoryWorker.Id.Value.ToString("D");
                }

                configuration.AddInMemoryCollection(settings);
            });
            builder.ConfigureTestServices(services =>
            {
                services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestWindowsAuthenticationHandler.SchemeName;
                        options.DefaultChallengeScheme = TestWindowsAuthenticationHandler.SchemeName;
                        options.DefaultForbidScheme = TestWindowsAuthenticationHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestWindowsAuthenticationHandler>(
                        TestWindowsAuthenticationHandler.SchemeName,
                        _ => { });
                services.RemoveAll<IAuthenticationSchemeProvider>();
                services.AddSingleton<IAuthenticationSchemeProvider, TestAuthenticationSchemeProvider>();
                services.PostConfigure<AuthorizationOptions>(options =>
                    options.FallbackPolicy = new AuthorizationPolicyBuilder(
                            TestWindowsAuthenticationHandler.SchemeName)
                        .RequireAuthenticatedUser()
                        .Build());

                services.RemoveAll<IJobRepository>();
                services.RemoveAll<IJobAuthorizationResourceReader>();
                services.RemoveAll<IPortalOverviewReader>();
                services.RemoveAll<IScriptDefinitionRepository>();
                services.RemoveAll<IJobReportRepository>();
                services.RemoveAll<IWorkerNodeRepository>();
                services.RemoveAll<IManagedServerRepository>();
                services.RemoveAll<IServerCollectionRepository>();
                services.RemoveAll<IPatchBaselineRepository>();
                services.RemoveAll<IServiceWatchRepository>();
                services.RemoveAll<IAuditWriter>();
                services.RemoveAll<IUnitOfWork>();
                services.RemoveAll<IWorkerCoordinationClock>();
                services.RemoveAll<IJobFingerprintService>();
                services.RemoveAll<IAuthenticatedPrincipalMapper>();
                services.RemoveAll<IValidateOptions<WindowsAuthorizationOptions>>();
                services.AddSingleton(State);
                services.AddSingleton<IAuthenticatedPrincipalMapper, PortalPrincipalMapper>();
                services.AddScoped<IJobRepository, PortalJobRepository>();
                services.AddScoped<IJobAuthorizationResourceReader, PortalJobAuthorizationResourceReader>();
                services.AddScoped<IPortalOverviewReader, PortalOverviewReader>();
                services.AddScoped<IScriptDefinitionRepository, PortalScriptRepository>();
                services.AddScoped<IJobReportRepository, PortalReportRepository>();
                services.AddScoped<IWorkerNodeRepository, PortalWorkerRepository>();
                services.AddScoped<IManagedServerRepository, PortalServerRepository>();
                services.AddScoped<IServerCollectionRepository, PortalServerCollectionRepository>();
                services.AddScoped<IPatchBaselineRepository, PortalPatchBaselineRepository>();
                services.AddScoped<IServiceWatchRepository, PortalServiceWatchRepository>();
                services.AddScoped<IAuditWriter, PortalAuditWriter>();
                services.AddScoped<IUnitOfWork, PortalUnitOfWork>();
                services.AddSingleton<IWorkerCoordinationClock, PortalClock>();
                services.AddSingleton<IJobFingerprintService, PortalFingerprintService>();
            });
        }
    }

    private sealed class TestWindowsAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(
            options,
            logger,
            encoder)
    {
        internal const string SchemeName = "SecurityTests.Windows";
        internal const string UserSidHeader = "X-Security-Test-User-Sid";
        internal const string GroupSidHeader = "X-Security-Test-Group-Sid";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var userSid = Request.Headers[UserSidHeader].SingleOrDefault();
            if (string.IsNullOrWhiteSpace(userSid))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.PrimarySid, userSid),
                new(ClaimTypes.Name, "CONTOSO\\PortalTest"),
            };
            claims.AddRange(
                Request.Headers[GroupSidHeader]
                    .Where(value => value is not null)
                    .SelectMany(value => value!.Split('|', StringSplitOptions.RemoveEmptyEntries))
                    .Select(groupSid => new Claim(ClaimTypes.GroupSid, groupSid)));
            var identity = new ClaimsIdentity(claims, SchemeName);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private sealed class TestAuthenticationSchemeProvider(
        IOptions<AuthenticationOptions> options) : AuthenticationSchemeProvider(options)
    {
        public override Task<IEnumerable<AuthenticationScheme>> GetRequestHandlerSchemesAsync() =>
            Task.FromResult<IEnumerable<AuthenticationScheme>>([]);
    }

    private sealed class PortalPrincipalMapper : IAuthenticatedPrincipalMapper
    {
        public AuthenticatedPrincipal Map(ClaimsPrincipal principal)
        {
            ArgumentNullException.ThrowIfNull(principal);
            var identity = principal.Identities.SingleOrDefault(item => item.IsAuthenticated)
                ?? throw new AuthenticationMappingException("The test principal must be authenticated.");
            var userSid = identity.FindFirst(ClaimTypes.PrimarySid)?.Value
                ?? throw new AuthenticationMappingException("The test principal must contain a primary SID.");
            var groupSids = identity.FindAll(ClaimTypes.GroupSid)
                .Select(claim => claim.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new AuthenticatedPrincipal(
                new UserIdentity($"sid:{userSid}"),
                "Portal test user",
                groupSids);
        }
    }

    private sealed class PortalState
    {
        internal const string Fingerprint = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

        private PortalState(
            Job job,
            ScriptDefinition script,
            ScriptDefinition inventoryScript,
            WorkerNode inventoryWorker,
            JobReport report,
            JobReport otherReport,
            UserIdentity otherRequester,
            string secureReference)
        {
            Job = job;
            Script = script;
            InventoryScript = inventoryScript;
            InventoryWorker = inventoryWorker;
            Report = report;
            OtherReport = otherReport;
            OtherRequester = otherRequester;
            SecureReference = secureReference;
        }

        internal Job Job { get; }
        internal ScriptDefinition Script { get; }
        internal ScriptDefinition InventoryScript { get; }
        internal WorkerNode InventoryWorker { get; }
        internal Job? RequestedJob { get; set; }
        internal JobReport Report { get; }
        internal JobReport OtherReport { get; }
        internal UserIdentity OtherRequester { get; }
        internal string SecureReference { get; }
        internal List<ManagedServer> Servers { get; } = [];
        internal List<PatchBaseline> Baselines { get; } = [];
        internal ServiceWatch? Watch { get; set; }
        internal List<ServerPatchStateResponse> PatchStates { get; } = [];
        internal Guid? CollectionRunId { get; set; }
        internal int AuditCount { get; set; }
        internal int CommitCount { get; set; }
        internal int RequesterReportListCount { get; set; }

        internal static PortalState Create()
        {
            var started = new DateTimeOffset(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);
            var requester = new UserIdentity($"sid:{RequesterSid}");
            var otherRequester = new UserIdentity($"sid:{SecondRequesterSid}");
            var system = new UserIdentity("system:portal-test");
            var inventoryScript = LocalHostInventoryPackageMetadata.CreateDefinition(started);
            var inventoryWorker = new WorkerNode(WorkerNodeId.New(), "inventory-worker", started);
            var parameter = new ScriptParameterDefinition(
                ScriptParameterDefinitionId.New(),
                "Credential",
                "Credential",
                null,
                ScriptParameterType.SecureReference,
                isRequired: false,
                defaultValue: null,
                allowedValues: null,
                isSensitive: true);
            var version = new ScriptVersion(
                ScriptVersionId.New(),
                ScriptVersionNumber.Parse("1.0.0"),
                "scripts/PortalTest.ps1",
                new string('c', 64),
                "abcdef1",
                "7.4.0",
                30,
                [ExecutionPhase.DryRun, ExecutionPhase.Execute],
                [ReportFormat.Json],
                started,
                requester);
            version.AddParameterDefinition(parameter);
            version.Publish();
            var script = ScriptDefinition.Create(
                ScriptDefinitionId.New(),
                new ScriptName("portal.test"),
                "Portal Test",
                "Test script for portal boundary coverage.",
                RiskLevel.Medium,
                requester,
                started);
            script.AddVersion(version, started);

            var secureReference = CredentialReferenceId.New().ToString();
            var job = Job.CreateDraft(
                JobId.New(),
                script.Id,
                version.Id,
                ExecutionPhase.Execute,
                requester,
                started,
                "Portal approval request");
            job.AddTarget(new TargetName("portal-target"), requester, started.AddMinutes(1));
            job.SetParameterValue("Credential", secureReference, requester, started.AddMinutes(2));
            job.Submit(script, requester, started.AddMinutes(3));
            job.MarkValidated(system, started.AddMinutes(4));
            job.QueueDryRun(system, started.AddMinutes(5));
            var dryRunCredentials = job.AcquireWorkLease(
                JobLeaseId.New(),
                WorkerNodeId.New(),
                JobWorkKind.DryRun,
                987654321012345678,
                system,
                started.AddMinutes(6),
                started.AddMinutes(16)).Credentials;
            job.StartDryRun(dryRunCredentials, system, started.AddMinutes(7));
            job.CompleteDryRun(dryRunCredentials, system, started.AddMinutes(8));
            job.RequireApproval(system, started.AddMinutes(9));

            var report = JobReport.CreateLocalHostInventory(
                job.Id,
                script.Id,
                version.Id,
                WorkerNodeId.New(),
                JobLeaseId.New(),
                fencingToken: 57,
                Guid.Parse("56565656-5656-5656-5656-565656565656"),
                started.AddMinutes(10),
                started.AddMinutes(10),
                new LocalHostInventoryReportPayload(
                    "PORTAL-01",
                    "Microsoft Windows 11 Enterprise",
                    "10.0.26100",
                    InventoryOsArchitecture.X64,
                    "7.4.0"),
                new string('d', 64));
            var otherReport = JobReport.CreateLocalHostInventory(
                new JobId(Guid.Parse("57575757-5757-5757-5757-575757575757")),
                script.Id,
                version.Id,
                WorkerNodeId.New(),
                JobLeaseId.New(),
                fencingToken: 58,
                Guid.Parse("58585858-5858-5858-5858-585858585858"),
                started.AddMinutes(11),
                started.AddMinutes(11),
                new LocalHostInventoryReportPayload(
                    "PORTAL-02",
                    "Microsoft Windows Server 2025",
                    "10.0.26100",
                    InventoryOsArchitecture.X64,
                    "7.4.0"),
                new string('e', 64));
            return new PortalState(
                job,
                script,
                inventoryScript,
                inventoryWorker,
                report,
                otherReport,
                otherRequester,
                secureReference);
        }
    }

    private sealed class PortalJobRepository(PortalState state) : IJobRepository
    {
        public Task<Job?> GetByIdAsync(JobId id, CancellationToken cancellationToken) =>
            Task.FromResult<Job?>(
                state.Job.Id == id
                    ? state.Job
                    : state.RequestedJob?.Id == id ? state.RequestedJob : null);

        public Task<IReadOnlyList<Job>> ListAwaitingApprovalAsync(
            int maximumCount,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Job>>(
                state.Job.Status == JobStatus.AwaitingApproval && maximumCount > 0
                    ? [state.Job]
                    : []);

        public Task<bool> ExistsAsync(JobId id, CancellationToken cancellationToken) =>
            Task.FromResult(state.Job.Id == id || state.RequestedJob?.Id == id);

        public Task AddAsync(Job job, CancellationToken cancellationToken)
        {
            state.RequestedJob = job;
            return Task.CompletedTask;
        }

        public Task UpdateAsync(Job job, CancellationToken cancellationToken)
        {
            Assert.Same(state.Job, job);
            return Task.CompletedTask;
        }

        public Task UpdateLeaseAsync(Job job, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> TryRefreshLeaseAsync(
            JobId jobId,
            JobLeaseCredentials credentials,
            CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class PortalScriptRepository(PortalState state) : IScriptDefinitionRepository
    {
        public Task<ScriptDefinition?> GetByIdAsync(
            ScriptDefinitionId id,
            CancellationToken cancellationToken) =>
            Task.FromResult<ScriptDefinition?>(
                state.Script.Id == id
                    ? state.Script
                    : state.InventoryScript.Id == id
                        ? state.InventoryScript
                        : id == RemoteServerInventoryPackage.DefinitionId
                            ? RemoteServerInventoryPackage.CreateDefinition(state.Job.CreatedUtc)
                            : null);

        public Task AddAsync(ScriptDefinition definition, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task UpdateAsync(ScriptDefinition definition, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "")]
    [InlineData(true, "not-a-worker-id")]
    public async Task InventoryRequestReportsUnavailableWorkerConfigurationWithoutWriting(
        bool includeConfiguration,
        string? configuredWorkerNodeId)
    {
        using var factory = new PortalWebApplicationFactory(
            includeConfiguration,
            configuredWorkerNodeId);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });
        var get = await SendAsAsync(
            client,
            HttpMethod.Get,
            "/Jobs/Request",
            RequesterSid,
            OperatorGroupSid);
        var response = await SendAsAsync(
            client,
            HttpMethod.Post,
            "/Jobs/Request",
            RequesterSid,
            OperatorGroupSid,
            new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = ExtractAntiforgeryToken(
                    await get.Content.ReadAsStringAsync()),
            });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(
            "Local Host Inventory is unavailable",
            await response.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Null(factory.State.RequestedJob);
        Assert.Equal(0, factory.State.AuditCount);
        Assert.Equal(0, factory.State.CommitCount);
    }

    private sealed class PortalWorkerRepository(PortalState state) : IWorkerNodeRepository
    {
        public Task<WorkerNode?> GetByIdAsync(
            WorkerNodeId id,
            CancellationToken cancellationToken) =>
            Task.FromResult<WorkerNode?>(
                state.InventoryWorker.Id == id ? state.InventoryWorker : null);

        public Task AddAsync(WorkerNode workerNode, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task UpdateAsync(WorkerNode workerNode, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class PortalJobAuthorizationResourceReader(PortalState state) :
        IJobAuthorizationResourceReader
    {
        public Task<IReadOnlyList<JobAuthorizationResourceResponse>> ListAsync(
            IReadOnlyCollection<JobId> jobIds,
            CancellationToken cancellationToken)
        {
            var resources = new List<JobAuthorizationResourceResponse>();
            if (jobIds.Contains(state.Job.Id))
            {
                resources.Add(new JobAuthorizationResourceResponse(
                    state.Job.Id.Value,
                    state.Job.Status.ToString(),
                    state.Job.RequestedBy.Value));
            }

            if (jobIds.Contains(state.OtherReport.JobId))
            {
                resources.Add(new JobAuthorizationResourceResponse(
                    state.OtherReport.JobId.Value,
                    nameof(JobStatus.Completed),
                    state.OtherRequester.Value));
            }

            return Task.FromResult<IReadOnlyList<JobAuthorizationResourceResponse>>(resources);
        }
    }

    private sealed class PortalOverviewReader(PortalState state) : IPortalOverviewReader
    {
        public Task<IReadOnlyList<JobSummaryResponse>> ListJobsAsync(
            UserIdentity? requester,
            JobStatus? status,
            int skip,
            int maximumCount,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JobSummaryResponse>>(Jobs(requester).ToArray());

        public Task<IReadOnlyDictionary<JobStatus, int>> CountJobsAsync(
            UserIdentity? requester,
            DateTimeOffset finishedSinceUtc,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<JobStatus, int>>(
                Jobs(requester).CountBy(job => Enum.Parse<JobStatus>(job.Status)).ToDictionary());

        public Task<IReadOnlyList<WorkerSummaryResponse>> ListWorkersAsync(
            int maximumCount,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WorkerSummaryResponse>>(
            [
                new(
                    state.InventoryWorker.Id.Value,
                    state.InventoryWorker.Name,
                    state.InventoryWorker.IsEnabled,
                    state.InventoryWorker.RegisteredUtc,
                    state.InventoryWorker.LastHeartbeatUtc,
                    new Dictionary<string, string>()),
            ]);

        public Task<IReadOnlyList<ServerSummaryResponse>> ListServersAsync(
            string? search,
            int skip,
            int maximumCount,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServerSummaryResponse>>(state.Servers
                .Select(server => new ServerSummaryResponse(
                    server.Id.Value,
                    server.Name.Value,
                    server.Environment,
                    server.Owner,
                    server.IsEnabled,
                    server.UpdatedUtc))
                .ToArray());

        public Task<IReadOnlyList<string>> ListEnabledServerEnvironmentsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(
                state.Servers.Select(server => server.Environment).Distinct().ToArray());

        public Task<IReadOnlyList<ServerCollectionRunResponse>> ListCollectionRunsAsync(
            UserIdentity? requester,
            Guid? runId,
            int maximumCount,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServerCollectionRunResponse>>(
                IsVisible(requester) && (runId is null || runId == state.CollectionRunId)
                    ?
                    [
                        new(
                            state.CollectionRunId!.Value,
                            state.RequestedJob!.RequestedBy.Value,
                            state.RequestedJob.CreatedUtc,
                            3,
                            2,
                            1),
                    ]
                    : []);

        public Task<IReadOnlyList<ServerCollectionResponse>> ListCollectionsAsync(
            UserIdentity? requester,
            Guid runId,
            int skip,
            int maximumCount,
            CancellationToken cancellationToken)
        {
            Assert.True(IsVisible(requester));
            var time = state.RequestedJob!.CreatedUtc;
            return Task.FromResult<IReadOnlyList<ServerCollectionResponse>>(
            [
                new(Guid.NewGuid(), "sql01.contoso.com", "Failed", "AccessDenied", null, null, null, null, null, null, null, null),
                new(Guid.NewGuid(), "sql02.contoso.com", "DryRunQueued", null, null, null, null, null, null, null, null, null),
                new(Guid.NewGuid(), "web01.contoso.com", "Completed", null, time, "<b>Windows</b>", "ServerStandard", 20348, 5622, null, time, true),
            ]);
        }

        public Task<IReadOnlyList<ServerPatchStateResponse>> ListPatchStatesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServerPatchStateResponse>>(state.PatchStates);

        private bool IsVisible(UserIdentity? requester) =>
            state.CollectionRunId is not null &&
            (requester is null || requester == state.RequestedJob!.RequestedBy);

        private IEnumerable<JobSummaryResponse> Jobs(UserIdentity? requester) =>
            new[]
            {
                Summary(state.Job.Id, state.Job.Status, state.Job.RequestedBy),
                Summary(state.OtherReport.JobId, JobStatus.Completed, state.OtherRequester),
            }.Where(job => requester is null || job.RequestedBy == requester.Value);

        private JobSummaryResponse Summary(JobId id, JobStatus status, UserIdentity requester) =>
            new(
                id.Value,
                state.Script.Id.Value,
                state.Job.ScriptVersionId.Value,
                state.Script.DisplayName,
                nameof(ExecutionPhase.DryRun),
                status.ToString(),
                requester.Value,
                state.Job.CreatedUtc,
                state.Job.UpdatedUtc,
                null,
                null);
    }

    private sealed class PortalServerCollectionRepository(PortalState state) : IServerCollectionRepository
    {
        public Task AddAsync(
            Guid runId,
            ManagedServerId serverId,
            JobId jobId,
            CancellationToken cancellationToken)
        {
            state.CollectionRunId = runId;
            return Task.CompletedTask;
        }

        public Task RecordInventoryAsync(
            JobId jobId,
            ValidatedServerInventory inventory,
            DateTimeOffset collectedUtc,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RecordFailureAsync(
            JobId jobId,
            ServerCollectionFailure failure,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> DeleteFinishedBeforeAsync(
            DateTimeOffset finishedBeforeUtc,
            int maximumCount,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class PortalPatchBaselineRepository(PortalState state) : IPatchBaselineRepository
    {
        public Task<PatchBaseline?> GetByBuildAsync(int build, CancellationToken cancellationToken) =>
            Task.FromResult(state.Baselines.SingleOrDefault(baseline => baseline.Build == build));

        public Task<IReadOnlyList<PatchBaseline>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PatchBaseline>>(state.Baselines);

        public Task AddAsync(PatchBaseline baseline, CancellationToken cancellationToken)
        {
            state.Baselines.Add(baseline);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(PatchBaseline baseline, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class PortalServiceWatchRepository(PortalState state) : IServiceWatchRepository
    {
        public Task<ServiceWatch?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(state.Watch);

        public Task AddAsync(ServiceWatch watch, CancellationToken cancellationToken) =>
            UpdateAsync(watch, cancellationToken);

        public Task UpdateAsync(ServiceWatch watch, CancellationToken cancellationToken)
        {
            state.Watch = watch;
            return Task.CompletedTask;
        }
    }

    private sealed class PortalServerRepository(PortalState state) : IManagedServerRepository
    {
        public Task<IReadOnlyList<EnabledServer>> ListEnabledAsync(
            string? environment,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EnabledServer>>(state.Servers
                .Where(server => server.IsEnabled && (environment is null || server.Environment == environment))
                .Select(server => new EnabledServer(server, state.CollectionRunId is null ? null : JobId.New()))
                .ToArray());

        public Task<ManagedServer?> GetByIdAsync(ManagedServerId id, CancellationToken cancellationToken) =>
            Task.FromResult(state.Servers.SingleOrDefault(server => server.Id == id));

        public Task<IReadOnlyList<ManagedServer>> ListByNameAsync(
            IReadOnlyCollection<ServerName> names,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ManagedServer>>(
                state.Servers.Where(server => names.Contains(server.Name)).ToArray());

        public Task AddAsync(ManagedServer server, CancellationToken cancellationToken)
        {
            state.Servers.Add(server);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(ManagedServer server, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class PortalReportRepository(PortalState state) : IJobReportRepository
    {
        public Task<JobReport?> GetByIdAsync(JobReportId id, CancellationToken cancellationToken) =>
            Task.FromResult<JobReport?>(
                state.Report.Id == id
                    ? state.Report
                    : state.OtherReport.Id == id ? state.OtherReport : null);

        public Task<JobReport?> GetByJobIdAsync(JobId id, CancellationToken cancellationToken) =>
            Task.FromResult<JobReport?>(
                state.Report.JobId == id
                    ? state.Report
                    : state.OtherReport.JobId == id ? state.OtherReport : null);

        public Task<IReadOnlyList<JobReport>> ListLocalHostInventoryAsync(
            int maximumCount,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JobReport>>(
                maximumCount > 0 ? [state.Report, state.OtherReport] : []);

        public Task<IReadOnlyList<JobReport>> ListLocalHostInventoryForRequesterAsync(
            UserIdentity requester,
            int maximumCount,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(requester);
            state.RequesterReportListCount++;
            IReadOnlyList<JobReport> reports = maximumCount > 0
                ? requester == state.Job.RequestedBy
                    ? [state.Report]
                    : requester == state.OtherRequester ? [state.OtherReport] : []
                : [];
            return Task.FromResult(reports);
        }

        public Task AddAsync(JobReport report, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class PortalAuditWriter(PortalState state) : IAuditWriter
    {
        public Task WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken)
        {
            state.AuditCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class PortalUnitOfWork(PortalState state) : IUnitOfWork
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            state.CommitCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class PortalClock : IWorkerCoordinationClock
    {
        public Task<DateTimeOffset> GetUtcNowAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new DateTimeOffset(2026, 8, 1, 13, 0, 0, TimeSpan.Zero));
    }

    private sealed class PortalFingerprintService : IJobFingerprintService
    {
        public Task<string> CreateFingerprintAsync(Job job, CancellationToken cancellationToken) =>
            Task.FromResult(PortalState.Fingerprint);

        public bool IsExpectedFingerprintCurrent(string? expectedFingerprint, string currentFingerprint) =>
            string.Equals(expectedFingerprint, currentFingerprint, StringComparison.Ordinal);
    }
}
