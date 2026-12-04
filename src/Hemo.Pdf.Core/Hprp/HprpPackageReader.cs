using System.IO.Compression;
using System.Text.Json;

namespace Hemo.Pdf.Core.Hprp;

public static class HprpPackageReader
{
    public const string ManifestFileName = "manifest.json";
    public const string LayoutFileName = "layout.json";

    public static HprpPackage ReadDirectory(string directory)
    {
        var manifest = ReadJson<HprpManifest>(Path.Combine(directory, ManifestFileName));
        var layout = ReadJson<HprpLayout>(Path.Combine(directory, LayoutFileName));
        var labels = ReadLabelFiles(directory);
        return Build(manifest, layout, labels, directory);
    }

    public static HprpPackage ReadZip(Stream zipStream, string sourcePath = "")
    {
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        HprpZipLimits.Check(archive.Entries);
        var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();

        // library/** (Phase 4) is read separately; everything else keeps the historical flat lookup.
        var files = entries
            .Where(e => !IsLibraryEntry(e.FullName))
            .ToDictionary(e => NormalizeEntryName(e.FullName), e => e, StringComparer.OrdinalIgnoreCase);

        if (!files.TryGetValue(ManifestFileName, out var manifestEntry))
            throw new InvalidOperationException($"{ManifestFileName} is missing from the .hprp package.");
        if (!files.TryGetValue(LayoutFileName, out var layoutEntry))
            throw new InvalidOperationException($"{LayoutFileName} is missing from the .hprp package.");

        var manifest = ReadJson<HprpManifest>(manifestEntry);
        var layout = ReadJson<HprpLayout>(layoutEntry);
        var labels = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, entry) in files)
        {
            if (!TryParseLabelFileName(name, out var language))
                continue;

            labels[language] = ReadJson<Dictionary<string, string>>(entry);
        }

        JsonElement? sample = null;
        if (files.TryGetValue(SampleFileName, out var sampleEntry))
            sample = ReadJson<JsonElement>(sampleEntry);

        var library = ReadLibrary(entries.Where(e => IsLibraryEntry(e.FullName)).ToList());
        return Build(manifest, layout, labels, sourcePath, library, sample);
    }

    public static async Task WriteZipAsync(HprpPackage package, Stream output, CancellationToken cancellationToken)
    {
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        await WriteEntryAsync(archive, ManifestFileName, package.Manifest, cancellationToken);
        await WriteEntryAsync(archive, LayoutFileName, package.Layout, cancellationToken);
        foreach (var (language, labels) in package.LabelsByLanguage)
        {
            await WriteEntryAsync(archive, $"labels.{language}.json", labels, cancellationToken);
        }

        if (package.Sample is { } sample && sample.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            await WriteEntryAsync(archive, SampleFileName, sample, cancellationToken);

        if (package.EmbeddedLibrary.Count == 0)
            return;

        var items = package.EmbeddedLibrary
            .OrderBy(i => i.Kind, StringComparer.Ordinal)
            .ThenBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        await WriteEntryAsync(archive, LibraryIndexEntry, items, cancellationToken);
        foreach (var item in items)
            await WriteEntryAsync(archive, $"{LibraryFolder}/{item.Kind}/{item.Id}.json", item.Content, cancellationToken);
    }

    /// <summary>ZIP folder holding embedded library items (<c>library/{kind}/{id}.json</c>).</summary>
    public const string LibraryFolder = "library";

    public const string LibraryIndexEntry = LibraryFolder + "/index.json";

    public const string SampleFileName = "sample.json";

    /// <summary>Upper bound for embedded items in one package (defensive; real templates use a handful).</summary>
    public const int MaxEmbeddedLibraryItems = 500;

    private static bool IsLibraryEntry(string fullName) =>
        fullName.Replace('\\', '/').TrimStart('/').StartsWith(LibraryFolder + "/", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<Library.HprpEmbeddedLibraryItem> ReadLibrary(IReadOnlyList<ZipArchiveEntry> entries)
    {
        if (entries.Count == 0)
            return [];

        var index = new Dictionary<string, Library.HprpEmbeddedLibraryItem>(StringComparer.OrdinalIgnoreCase);
        var indexEntry = entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), LibraryIndexEntry, StringComparison.OrdinalIgnoreCase));
        if (indexEntry is not null)
        {
            foreach (var meta in ReadJson<List<Library.HprpEmbeddedLibraryItem>>(indexEntry))
            {
                var kind = Library.HprpLibraryKinds.Normalize(meta.Kind);
                if (kind is not null && !string.IsNullOrWhiteSpace(meta.Id))
                    index[kind + "/" + meta.Id.Trim()] = meta;
            }
        }

        var items = new List<Library.HprpEmbeddedLibraryItem>();
        foreach (var entry in entries)
        {
            if (entry == indexEntry)
                continue;

            var parts = entry.FullName.Replace('\\', '/').TrimStart('/').Split('/');
            if (parts.Length != 3 || !parts[2].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Unexpected library entry '{entry.FullName}' (expected library/{{kind}}/{{id}}.json).");

            var kind = Library.HprpLibraryKinds.Normalize(parts[1])
                ?? throw new InvalidOperationException($"Unknown library kind '{parts[1]}' in '{entry.FullName}'.");
            var id = parts[2][..^".json".Length];
            if (!SafeLibraryId(id))
                throw new InvalidOperationException($"Invalid library id '{id}' in '{entry.FullName}'.");

            if (items.Count >= MaxEmbeddedLibraryItems)
                throw new InvalidOperationException($"Too many embedded library items (max {MaxEmbeddedLibraryItems}).");

            var content = ReadJson<JsonElement>(entry);
            index.TryGetValue(kind + "/" + id, out var meta);
            items.Add(new Library.HprpEmbeddedLibraryItem
            {
                Kind = kind,
                Id = id,
                DisplayName = meta?.DisplayName,
                Category = meta?.Category,
                Revision = meta?.Revision,
                ContentSha256 = meta?.ContentSha256,
                Content = content,
            });
        }

        return items
            .OrderBy(i => i.Kind, StringComparer.Ordinal)
            .ThenBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool SafeLibraryId(string id) =>
        id.Length is > 0 and <= 128
        && char.IsAsciiLetterOrDigit(id[0])
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static HprpPackage Build(
        HprpManifest manifest,
        HprpLayout layout,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> labels,
        string sourcePath,
        IReadOnlyList<Library.HprpEmbeddedLibraryItem>? library = null,
        JsonElement? sample = null)
    {
        var package = new HprpPackage
        {
            Manifest = manifest,
            Layout = layout,
            LabelsByLanguage = labels,
            SourcePath = sourcePath,
            EmbeddedLibrary = library ?? [],
            Sample = sample,
        };

        var result = HprpValidator.Validate(package);
        if (!result.IsValid)
        {
            throw new InvalidOperationException(
                "Invalid .hprp package: " + string.Join(" ", result.Errors));
        }

        return package;
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> ReadLabelFiles(string directory)
    {
        var labels = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, "labels.*.json"))
        {
            var name = Path.GetFileName(file);
            if (!TryParseLabelFileName(name, out var language))
                continue;

            labels[language] = ReadJson<Dictionary<string, string>>(file);
        }

        return labels;
    }

    private static bool TryParseLabelFileName(string fileName, out string language)
    {
        language = "";
        const string prefix = "labels.";
        const string suffix = ".json";
        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        language = fileName[prefix.Length..^suffix.Length];
        return !string.IsNullOrWhiteSpace(language);
    }

    private static string NormalizeEntryName(string fullName)
    {
        var name = fullName.Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        return slash >= 0 ? name[(slash + 1)..] : name;
    }

    private static T ReadJson<T>(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Missing {Path.GetFileName(path)}", path);

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<T>(json, HprpJson.Options)
            ?? throw new InvalidOperationException($"Empty JSON: {path}");
    }

    private static T ReadJson<T>(ZipArchiveEntry entry)
    {
        using var stream = HprpZipLimits.OpenLimited(entry);
        return JsonSerializer.Deserialize<T>(stream, HprpJson.Options)
            ?? throw new InvalidOperationException($"Empty JSON: {entry.FullName}");
    }

    private static async Task WriteEntryAsync<T>(
        ZipArchive archive,
        string name,
        T value,
        CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        await using var stream = entry.Open();
        await JsonSerializer.SerializeAsync(stream, value, HprpJson.Options, cancellationToken);
    }
}
