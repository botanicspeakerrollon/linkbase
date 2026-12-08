using Linkbase.Core.Extraction;
using Linkbase.Core;
using System.Net;
using System.Text;
using System.Text.Json;
using Linkbase.Data;
using Linkbase.Domains.Climbing.Data;
using Linkbase.Core.Graph;
using Linkbase.Domains.Climbing.Features;
using Linkbase.Core.Explore;
using Linkbase.Domains.Climbing.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Linkbase.Tests;

public class RepoPathsTests
{
    [Fact]
    public void Finds_the_repo_root_from_inside_it()
    {
        var path = RepoPaths.Resolve("data/corrections.json");
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!, "Linkbase.sln")));
    }

    [Fact]
    public void Says_so_when_started_outside_the_repo() =>
        Assert.Throws<DirectoryNotFoundException>(() => RepoPaths.Resolve("x", Path.GetTempPath()));

    // The published image has its models folder beside the app and no solution file above it.
    [Fact]
    public void Finds_a_shipped_file_beside_the_app_without_a_repo()
    {
        var app = Directory.CreateTempSubdirectory("linkbase-app-").FullName;
        try
        {
            var relative = Path.Combine("shipped-only", "replay.csv");
            Directory.CreateDirectory(Path.Combine(app, "shipped-only"));
            File.WriteAllText(Path.Combine(app, relative), "at_seconds,path,body");

            Assert.Equal(Path.Combine(app, relative), RepoPaths.Find(relative, app));
        }
        finally
        {
            Directory.Delete(app, recursive: true);
        }
    }

    [Fact]
    public void Finds_a_shipped_file_from_the_repo_root_when_it_isnt_beside_the_app() =>
        Assert.True(File.Exists(RepoPaths.Find(Path.Combine("models", "archimate", "apm", "replay.csv"), Path.GetTempPath())));
}
