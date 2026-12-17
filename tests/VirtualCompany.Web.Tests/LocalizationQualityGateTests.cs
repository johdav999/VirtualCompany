using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Collections;
using System.Globalization;
using System.Resources;
using VirtualCompany.Web.Localization;
using VirtualCompany.Web.Localization.Agents;
using VirtualCompany.Web.Localization.Finance;
using VirtualCompany.Web.Localization.GuidedWork;
using VirtualCompany.Web.Localization.Sales;
using VirtualCompany.Web.Localization.Shared;
using VirtualCompany.Web.Localization.Support;

namespace VirtualCompany.Web.Tests;

public sealed partial class LocalizationQualityGateTests
{
    private static readonly Type[] RequiredResourceFamilies =
    [
        typeof(CommonResources),
        typeof(NavigationResources),
        typeof(ValidationResources),
        typeof(AgentsResources),
        typeof(GuidedWorkResources),
        typeof(FinanceResources),
        typeof(SalesResources),
        typeof(SupportResources)
    ];

    [Fact]
    public void SupportedCultures_HaveValidUniqueSelectorMetadata()
    {
        Assert.Equal("en-GB", SupportedWebCultures.Default);
        Assert.Contains(SupportedWebCultures.All, item => item.Name == "es-ES" && item.DisplayName == "Español (España)");
        Assert.Contains(SupportedWebCultures.All, value => value.Name == "fr-FR" && value.DisplayName == "Français (France)");
        Assert.Equal(SupportedWebCultures.All.Count, SupportedWebCultures.All.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(SupportedWebCultures.All, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.DisplayName));
            Assert.True(SupportedWebCultures.TryNormalize(item.Name, out var normalized));
            Assert.Equal(item.Name, normalized);
        });
    }

    [Fact]
    public void ResourceFiles_HaveNoDuplicateOrEmptyKeys()
    {
        var localizationRoot = Path.Combine(RepositoryRoot(), "src", "VirtualCompany.Web", "Localization");
        foreach (var path in Directory.EnumerateFiles(localizationRoot, "*.resx", SearchOption.AllDirectories))
        {
            var entries = XDocument.Load(path).Root!.Elements("data")
                .Select(x => new { Key = (string?)x.Attribute("name"), Value = (string?)x.Element("value") })
                .ToList();
            Assert.DoesNotContain(entries, x => string.IsNullOrWhiteSpace(x.Key) || string.IsNullOrWhiteSpace(x.Value));
            Assert.Empty(entries.GroupBy(x => x.Key, StringComparer.Ordinal).Where(group => group.Count() > 1));
        }
    }

    [Fact]
    public void EveryWebCatalogHasExplicitSwedishKeysAndMatchingFormatArguments()
    {
        var root = Path.Combine(RepositoryRoot(), "src", "VirtualCompany.Web", "Localization");
        foreach (var sourcePath in Directory.EnumerateFiles(root, "*.resx", SearchOption.AllDirectories)
                     .Where(path => !Path.GetFileNameWithoutExtension(path).Contains('.')))
        {
            var swedishPath = Path.ChangeExtension(sourcePath, "sv-SE.resx");
            Assert.True(File.Exists(swedishPath), $"Missing Swedish catalog for {sourcePath}");
            var source = Entries(sourcePath);
            var swedish = Entries(swedishPath);
            Assert.Equal(source.Keys.Order(StringComparer.Ordinal), swedish.Keys.Order(StringComparer.Ordinal));
            foreach (var (key, value) in source)
            {
                var translated = swedish[key];
                Assert.False(string.IsNullOrWhiteSpace(translated), $"{swedishPath}: {key}");
                Assert.Equal(Arguments(value), Arguments(translated));
            }
        }

        static Dictionary<string, string> Entries(string path) => XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(node => (string)node.Attribute("name")!, node => node.Element("value")!.Value);

        static string[] Arguments(string value) => Regex.Matches(value, @"(?<!\{)\{(\d+)(?:[,}:])")
            .Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void EverySupportedCulture_HasEveryResourceFamilyWithValidFormats()
    {
        foreach (var family in RequiredResourceFamilies)
        {
            var manager = new ResourceManager(family);
            var source = Read(manager, CultureInfo.InvariantCulture);
            foreach (var culture in SupportedWebCultures.CultureInfos)
            {
                var localized = Read(manager, culture);
                Assert.Equal(source.Keys.Order(StringComparer.Ordinal), localized.Keys.Order(StringComparer.Ordinal));
                foreach (var (key, value) in localized)
                {
                    Assert.False(string.IsNullOrWhiteSpace(value), $"{family.Name}/{culture.Name}/{key} is empty.");
                    AssertValidCompositeFormat(family.Name, culture.Name, key, value);
                }
            }
        }
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("es-ES")]
    public void WebAndMobileCatalogs_ContainEveryKeyAndPreserveFormatArguments(string culture)
    {
        var src = Path.Combine(RepositoryRoot(), "src");
        foreach (var project in new[] { "VirtualCompany.Web", "VirtualCompany.Mobile" })
        {
            var directory = Path.Combine(src, project, "Localization");
            foreach (var source in Directory.EnumerateFiles(directory, "*.resx", SearchOption.AllDirectories)
                .Where(path => !Path.GetFileNameWithoutExtension(path).Contains('.')))
            {
                var satellite = Path.ChangeExtension(source, culture + ".resx");
                Assert.True(File.Exists(satellite), $"Missing {culture} catalog for {source}.");
                var neutral = Entries(source);
                var localized = Entries(satellite);
                Assert.Equal(neutral.Keys.Order(StringComparer.Ordinal), localized.Keys.Order(StringComparer.Ordinal));
                foreach (var (key, value) in localized)
                {
                    Assert.False(string.IsNullOrWhiteSpace(value), $"{satellite}/{key}");
                    Assert.Equal(Arguments(neutral[key]), Arguments(value));
                }
            }
        }

        static Dictionary<string, string> Entries(string path) => XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(node => (string)node.Attribute("name")!, node => (string)node.Element("value")!);
        static string[] Arguments(string value) => Regex.Matches(value, @"\{\d+[^{}]*\}")
            .Select(match => match.Value).Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void SpanishSatellite_HasEveryWebResourceAndItsFormatArguments()
    {
        var assembly = typeof(CommonResources).Assembly;
        var spanish = CultureInfo.GetCultureInfo("es-ES");
        foreach (var name in assembly.GetManifestResourceNames()
                     .Where(name => name.EndsWith(".resources", StringComparison.Ordinal)))
        {
            var manager = new ResourceManager(name[..^".resources".Length], assembly);
            var source = Read(manager, CultureInfo.InvariantCulture);
            // Disable parent lookup so missing satellites cannot pass using English.
            var satellite = manager.GetResourceSet(spanish, createIfNotExists: true, tryParents: false);
            Assert.True(satellite is not null, $"Missing Spanish satellite for {name}");
            var entries = satellite.Cast<DictionaryEntry>().ToDictionary(x => (string)x.Key, x => (string)x.Value!);
            Assert.Equal(source.Keys.Order(), entries.Keys.Order());
            foreach (var (key, original) in source)
            {
                var value = entries[key];
                Assert.False(string.IsNullOrWhiteSpace(value), $"{name}/{key} is empty.");
                Assert.Equal(FormatArguments(original), FormatArguments(value));
                AssertValidCompositeFormat(name, spanish.Name, key, value);
            }
        }
    }

    private static string[] FormatArguments(string value) =>
        Regex.Matches(value, @"(?<!\{)\{\d+(?:,[^}:]+)?(?::[^}]+)?\}")
            .Select(match => match.Value).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void UnsupportedCulture_FallsBackToCompleteSourceResources()
    {
        var unsupported = CultureInfo.GetCultureInfo("de-DE");
        foreach (var family in RequiredResourceFamilies)
        {
            var manager = new ResourceManager(family);
            var source = Read(manager, CultureInfo.InvariantCulture);
            var fallback = Read(manager, unsupported);
            Assert.Equal(source.Keys.Order(StringComparer.Ordinal), fallback.Keys.Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void LocalizedShell_HasNoUnreviewedVisibleEnglishLiterals()
    {
        var webRoot = Path.Combine(RepositoryRoot(), "src", "VirtualCompany.Web");
        var files = new[] { "App.razor", Path.Combine("Layout", "MainLayout.razor"), Path.Combine("Layout", "NavMenu.razor"), Path.Combine("Pages", "UserPreferences.razor") };
        var allowList = new HashSet<string>(StringComparer.Ordinal) { "Virtual Company" };
        var violations = new List<string>();
        foreach (var file in files)
        {
            var path = Path.Combine(webRoot, file);
            var markup = string.Join(
                Environment.NewLine,
                File.ReadLines(path).Where(line =>
                    !line.TrimStart().StartsWith("@using ", StringComparison.Ordinal) &&
                    !line.TrimStart().StartsWith("@inject ", StringComparison.Ordinal)));
            foreach (Match match in VisibleTextPattern().Matches(markup))
            {
                var text = Regex.Replace(match.Groups[1].Value, "\\s+", " ").Trim();
                if (text.Length > 1 && !allowList.Contains(text)) violations.Add($"{file}: {text}");
            }
        }
        Assert.Empty(violations);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }

    private static Dictionary<string, string> Read(ResourceManager manager, CultureInfo culture)
    {
        var set = manager.GetResourceSet(culture, true, true)
            ?? throw new InvalidOperationException($"No resources for {manager.BaseName} and {culture.Name}.");
        return set.Cast<DictionaryEntry>().ToDictionary(
            entry => (string)entry.Key,
            entry => (string)entry.Value!,
            StringComparer.Ordinal);
    }

    private static void AssertValidCompositeFormat(string family, string culture, string key, string value)
    {
        try
        {
            _ = System.Text.CompositeFormat.Parse(value);
        }
        catch (FormatException exception)
        {
            Assert.Fail($"{family}/{culture}/{key} is not a valid composite format: {exception.Message}");
        }
    }

    [GeneratedRegex(@">\s*([^<@{}]*[A-Za-z][^<@{}]*)\s*<", RegexOptions.CultureInvariant)]
    private static partial Regex VisibleTextPattern();
}
