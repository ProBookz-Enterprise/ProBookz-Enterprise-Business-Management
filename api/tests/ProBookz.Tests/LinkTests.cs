using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace ProBookz.Tests;

/// <summary>Alert, expiry and search links are made by the API but opened by the web app, so both sides are compared here.</summary>
public class LinkTests
{
    private static string Read(string path, [CallerFilePath] string me = "") => File.ReadAllText(Path.Combine(Path.GetDirectoryName(me)!, "../../..", path));

    [Fact]
    public void Every_link_from_the_API_opens_an_existing_screen()
    {
        var app = Read("web/src/App.tsx");
        var screens = Regex.Matches(app, "case \"([a-z-]+)\":").Select(m => m.Groups[1].Value).ToHashSet();
        var office = Regex.Matches(Read("web/src/pages/Office.tsx"), "\\[\"([a-z]+)\", \"").Select(m => m.Groups[1].Value).ToHashSet();
        var links = new[] { "api/src/ProBookz.Application/Ledger/Ledger.Assets.cs", "api/src/ProBookz.Api/Features/SearchEndpoints.cs" }
            .SelectMany(f => Regex.Matches(Read(f), "\"(/[a-z][a-z?=&/-]*)").Select(m => m.Groups[1].Value)).Distinct().ToList();
        Assert.True(links.Count > 12, "links not found in the source");
        foreach (var link in links)
        {
            if (link == "/search") continue; // the API route itself
            Assert.Contains(link.Split('/', '?')[1], screens);
            if (Regex.Match(link, "^/office\\?tab=([a-z]+)") is { Success: true } t) Assert.Contains(t.Groups[1].Value, office);
            // these screens open one record with ?id=, not with a path
            Assert.DoesNotMatch("^/(companies|employees|hr)/", link);
        }
    }
}
