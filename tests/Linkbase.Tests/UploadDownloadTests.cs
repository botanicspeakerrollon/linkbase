using System.Net;
using System.Security.Claims;
using Linkbase;
using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Core.Security;
using Linkbase.Core.Upload;
using Linkbase.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Linkbase.Tests;

// GET /uploads/{model}/{id} end to end with a signed-in principal and row security on. The request has no circuit, which the other
// upload tests, calling the service directly with a configured user, can't show. The consultancy model's users are made up.
[Trait("Category", "Database")]
public sealed class UploadDownloadTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Factory(string connectionString) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext() => new(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).Options);
    }

    // The consultancy model in a database of its own, with row security on and one confidential file kept in the database,
    // attached to a record sam.partner may see and ava.lindqvist may not.
    private async Task<(string ConnectionString, long FileId)> ModelWithFileAsync(string content)
    {
        var connectionString = await fixture.CreateModelDatabaseAsync("SELECT 1");
        var factory = new Factory(connectionString);
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);

        await using var owner = factory.CreateDbContext();
        await RowSecurity.EnableAsync(owner);
        var node = await owner.Nodes.Where(n => n.Name.ToLower().Contains("greenleaf")).Select(n => n.Id).SingleAsync();
        var row = new UploadLog
        {
            FileName = "notes.txt",
            SizeBytes = content.Length,
            ContentType = "text/plain",
            SentBy = "sam.partner",
            LabelLevel = "confidential",
            Succeeded = true,
            NodeId = node,
            StoredInDatabase = true,
        };
        owner.UploadLogs.Add(row);
        await owner.SaveChangesAsync();
        owner.UploadContents.Add(new UploadContent { UploadId = row.Id, Content = System.Text.Encoding.UTF8.GetBytes(content) });
        await owner.SaveChangesAsync();
        return (connectionString, row.Id);
    }

    // The app with these models, in this order, and nothing mapped but the downloads. The X-Test-User header stands in for the
    // deployment's own authentication scheme.
    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(params (string Key, string ConnectionString)[] models)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var settings = new Dictionary<string, string?>();
        for (var i = 0; i < models.Length; i++)
        {
            settings[$"Models:{models[i].Key}:Name"] = models[i].Key;
            settings[$"Models:{models[i].Key}:Order"] = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            settings[$"ConnectionStrings:{models[i].Key}"] = models[i].ConnectionString;
        }

        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddLinkbaseSecurity("principal");
        builder.Services.AddLinkbaseCore(builder.Configuration);
        builder.Services.AddScoped<AuthenticationStateProvider, ServerAuthenticationStateProvider>();
        var app = builder.Build();
        await app.Services.GetRequiredService<ModelCreator>().LoadAsync();

        app.Use((context, next) =>
        {
            var user = context.Request.Headers["X-Test-User"].ToString();
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("preferred_username", user)], "test", "preferred_username", null));
            return next(context);
        });
        app.MapUploadDownloads();
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) });
    }

    private static async Task<HttpResponseMessage> GetAsAsync(HttpClient client, string path, string user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Test-User", user);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task A_signed_in_person_downloads_a_file_they_may_see_and_anyone_else_gets_a_404()
    {
        var (connectionString, id) = await ModelWithFileAsync("hello");
        var (app, client) = await StartAsync(("main", connectionString));
        await using (app)
        using (client)
        {
            using var allowed = await GetAsAsync(client, FileDestinations.DownloadPath("main", id), "sam.partner");
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            Assert.Equal("hello", await allowed.Content.ReadAsStringAsync());
            Assert.Equal("attachment", allowed.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal("application/octet-stream", allowed.Content.Headers.ContentType?.MediaType);

            using var refused = await GetAsAsync(client, FileDestinations.DownloadPath("main", id), "ava.lindqvist");
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            await app.StopAsync();
        }
    }

    // Upload ids are numbered in each model's database, so two models can each have a file 1. The address names the model, and
    // each serves its own: the download once read whichever model came first, whatever page the link was on.
    [Fact]
    public async Task Each_model_serves_its_own_files_even_when_their_ids_are_the_same()
    {
        var (first, firstId) = await ModelWithFileAsync("from the first model");
        var (second, secondId) = await ModelWithFileAsync("from the second model");
        Assert.Equal(firstId, secondId);

        var (app, client) = await StartAsync(("first", first), ("second", second));
        await using (app)
        using (client)
        {
            using var fromFirst = await GetAsAsync(client, FileDestinations.DownloadPath("first", firstId), "sam.partner");
            Assert.Equal("from the first model", await fromFirst.Content.ReadAsStringAsync());

            using var fromSecond = await GetAsAsync(client, FileDestinations.DownloadPath("second", secondId), "sam.partner");
            Assert.Equal(HttpStatusCode.OK, fromSecond.StatusCode);
            Assert.Equal("from the second model", await fromSecond.Content.ReadAsStringAsync());
            await app.StopAsync();
        }
    }

    [Theory]
    [InlineData("/uploads/no-such-model/{0}")]
    [InlineData("/uploads/{0}")]
    [InlineData("/uploads/main/999999")]
    public async Task A_model_or_file_that_isnt_there_and_the_old_address_are_404s(string path)
    {
        var (connectionString, id) = await ModelWithFileAsync("hello");
        var (app, client) = await StartAsync(("main", connectionString));
        await using (app)
        using (client)
        {
            using var response = await GetAsAsync(client, string.Format(System.Globalization.CultureInfo.InvariantCulture, path, id), "sam.partner");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            await app.StopAsync();
        }
    }

    [Theory]
    [InlineData("main", 7L, "/uploads/main/7")]
    [InlineData("climbing-demo", 12345L, "/uploads/climbing-demo/12345")]
    public void The_download_path_names_the_model_and_the_file(string model, long id, string expected) =>
        Assert.Equal(expected, FileDestinations.DownloadPath(model, id));
}
