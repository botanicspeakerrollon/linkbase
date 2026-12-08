# Learning the stack

For anyone new to the technology here. Linkbase is one ASP.NET Core app on .NET 10, with pages in Blazor (Interactive Server)
and MudBlazor, EF Core over Postgres, and a little JavaScript for the graph. The ASP.NET Core links below are set to .NET 10;
check the version selector if you follow a link onwards.

## Start here

| To learn | Read |
| --- | --- |
| C# | [Tour of C#](https://learn.microsoft.com/en-us/dotnet/csharp/tour-of-csharp/) |
| .NET with guided exercises | [Microsoft Learn: .NET training](https://learn.microsoft.com/en-us/training/dotnet/) |
| How an ASP.NET Core app is put together | [Fundamentals](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/?view=aspnetcore-10.0), then [dependency injection](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/dependency-injection?view=aspnetcore-10.0) and [configuration](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/?view=aspnetcore-10.0) |
| Keeping secrets out of the code | [App secrets](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets?view=aspnetcore-10.0). Never run plain `dotnet user-secrets list`, which prints the values |

## The pages

| To learn | Read |
| --- | --- |
| Blazor | [Blazor overview](https://learn.microsoft.com/en-us/aspnet/core/blazor/?view=aspnetcore-10.0) |
| Server rendering, which this app uses | [Render modes](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/render-modes?view=aspnetcore-10.0) |
| When component code runs | [Component lifecycle](https://learn.microsoft.com/en-us/aspnet/core/blazor/components/lifecycle?view=aspnetcore-10.0) |
| The component library | [MudBlazor](https://mudblazor.com/docs/overview). This app is on version 9, so older examples may not build |
| The graph drawing | [Cytoscape.js](https://js.cytoscape.org/) |

## The data

| To learn | Read |
| --- | --- |
| EF Core | [Overview](https://learn.microsoft.com/en-us/ef/core/) and [your first app](https://learn.microsoft.com/en-us/ef/core/get-started/overview/first-app) |
| Queries | [Querying data](https://learn.microsoft.com/en-us/ef/core/querying/) |
| Context lifetime and factories | [DbContext configuration](https://learn.microsoft.com/en-us/ef/core/dbcontext-configuration/). This app uses a factory and a short-lived context per operation |
| Changing the schema | [Migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/), then [ours](migrations.md) |
| EF Core on Postgres | [Npgsql provider](https://www.npgsql.org/efcore/) |
| Postgres itself | [PostgreSQL 16 manual](https://www.postgresql.org/docs/16/index.html), and [getting into our databases](postgres.md) |

## Testing and running

| To learn | Read |
| --- | --- |
| Testing in .NET | [Testing overview](https://learn.microsoft.com/en-us/dotnet/core/testing/) |
| The test framework | [xUnit](https://xunit.net/) |
| Page tests without a browser | [bUnit](https://bunit.dev/) |
| Real Postgres in tests | [Testcontainers for .NET](https://dotnet.testcontainers.org/) |
| Browser tests | [Playwright for .NET](https://playwright.dev/dotnet/) |
| Containers | [Get started with Docker](https://docs.docker.com/get-started/) |

## Then this code

1. Run it: [README](../README.md).
2. See where things live and how a request reaches the data: [architecture](architecture.md).
3. Read the rules the code keeps to: [CLAUDE.md](../CLAUDE.md), written for an AI assistant but binding on anyone.
