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

// GET /uploads/{id} end to end with a signed-in principal and row security on. The request has no circuit, which the other
// upload tests, calling the service directly with a configured user, can't show. The consultancy model's users are made up.
[Trait("Category", "Database")]
public sealed class UploadDownloadTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Factory(string connectionString) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext() => new(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).Options);
    }

    [Fact]
    public async Task A_signed_in_person_downloads_a_file_they_may_see_and_anyone_else_gets_a_404()
    {
        var connectionString = await fixture.CreateModelDatabaseAsync("SELECT 1");
        var factory = new Factory(connectionString);
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);

        long id;
        await using (var owner = factory.CreateDbContext())
        {
            await RowSecurity.EnableAsync(owner);
            var node = await owner.Nodes.Where(n => n.Name.ToLower().Contains("greenleaf")).Select(n => n.Id).SingleAsync();
            var row = new UploadLog
            {
                FileName = "notes.txt",
                SizeBytes = 5,
                ContentType = "text/plain",
                SentBy = "sam.partner",
                LabelLevel = "confidential",
                Succeeded = true,
                NodeId = node,
                StoredInDatabase = true,
            };
            owner.UploadLogs.Add(row);
            await owner.SaveChangesAsync();
            owner.UploadContents.Add(new UploadContent { UploadId = row.Id, Content = "hello"u8.ToArray() });
            await owner.SaveChangesAsync();
            id = row.Id;
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Models:main:Name"] = "Main",
            ["Models:main:Order"] = "0",
            ["ConnectionStrings:main"] = connectionString,
        });
        builder.Services.AddLinkbaseSecurity("principal");
        builder.Services.AddLinkbaseCore(builder.Configuration);
        builder.Services.AddScoped<AuthenticationStateProvider, ServerAuthenticationStateProvider>();
        await using var app = builder.Build();
        await app.Services.GetRequiredService<ModelCreator>().LoadAsync();

        // Stands in for the deployment's own authentication scheme.
        app.Use((context, next) =>
        {
            var user = context.Request.Headers["X-Test-User"].ToString();
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("preferred_username", user)], "test", "preferred_username", null));
            return next(context);
        });
        app.MapUploadDownloads();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        async Task<HttpResponseMessage> GetAsAsync(string user)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/uploads/{id}");
            request.Headers.Add("X-Test-User", user);
            return await client.SendAsync(request);
        }

        using var allowed = await GetAsAsync("sam.partner");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal("hello", await allowed.Content.ReadAsStringAsync());

        using var refused = await GetAsAsync("ava.lindqvist");
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        await app.StopAsync();
    }
}
