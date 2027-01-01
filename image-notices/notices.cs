// Writes down what a container image carries besides its own program: every package in the program with its license and
// the texts that go with it, and what the base image is made of. Meant to run in a stage of the image's own build; see the README.
// dotnet run --file notices.cs <name of the program> <published>.deps.json <output folder> <name of the base image> <folder of its dpkg status and doc>
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

if (args is not [var title, var deps, var output, var image, var system])
{
    throw new ArgumentException("Give the name of the program, a .deps.json file, an output folder, the name of the base image and the folder of its notices.");
}

string[] notices = ["license", "notice", "third"];
var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
var known = Path.Combine(AppContext.GetData("EntryPointFileDirectoryPath") as string ?? ".", "licenses");
var texts = Path.Combine(output, "texts");
Directory.CreateDirectory(texts);
foreach (var file in Directory.GetFiles(known, "*.txt", SearchOption.AllDirectories))
{
    var copy = Path.Combine(output, "named", Path.GetRelativePath(known, file));
    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
    File.Copy(file, copy, overwrite: true);
}

var program = new List<string>();
using var read = JsonDocument.Parse(File.ReadAllText(deps));
foreach (var library in read.RootElement.GetProperty("libraries").EnumerateObject().Where(l => l.Value.GetProperty("type").GetString() == "package").OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase))
{
    var (name, version) = library.Name.Split('/') is [var n, var v] ? (n, v) : throw new InvalidDataException(library.Name);
    var folder = Path.Combine(packages, name.ToLowerInvariant(), version);
    var about = XDocument.Load(Directory.GetFiles(folder, "*.nuspec").Single()).Descendants().ToLookup(e => e.Name.LocalName);
    var license = about["license"].FirstOrDefault();
    var named = license?.Attribute("type")?.Value == "expression" ? license.Value : null;
    if (named is not null && !File.Exists(Path.Combine(known, named + ".txt")))
    {
        throw new InvalidDataException($"{library.Name} is under {named}, whose text is not in image-notices/licenses. Add it once the license fits.");
    }

    var own = Directory.GetFiles(folder).Where(f => notices.Any(w => Path.GetFileName(f).Contains(w, StringComparison.OrdinalIgnoreCase))).ToArray();
    if (named is null && own.Length == 0)
    {
        throw new InvalidDataException($"{library.Name} does not say what license it is under.");
    }

    foreach (var file in own)
    {
        File.Copy(file, Path.Combine(texts, $"{name}.{Path.GetFileName(file)}"), overwrite: true);
    }

    program.Add($"| {name} {version} | {named ?? "its own, in texts/"} | {about["copyright"].FirstOrDefault()?.Value.ReplaceLineEndings(" ") ?? about["authors"].FirstOrDefault()?.Value} |");
}

File.WriteAllLines(Path.Combine(output, "THIRD-PARTY.md"),
[
    $"# What is in this image besides {title}", "",
    "The base image brings .NET and the parts of Ubuntu it needs: see BASE-IMAGE.md. The texts of the licenses are in named/.", "",
    "| Package | License | Copyright |", "|---|---|---|", .. program,
]);

var bases = new List<string>();
foreach (var entry in File.ReadAllText(Path.Combine(system, "status")).Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Fields).OrderBy(e => e["Package"], StringComparer.Ordinal))
{
    var notice = File.ReadAllText(Path.Combine(system, "doc", entry["Package"], "copyright"));
    var from = Regex.Match(entry.GetValueOrDefault("Source", entry["Package"]), @"^(\S+)(?: \((.+)\))?$");
    var version = from.Groups[2].Success ? from.Groups[2].Value : entry["Version"];
    bases.Add($"| {entry["Package"]} | {entry["Version"]} | https://launchpad.net/ubuntu/+source/{from.Groups[1].Value}/{version} | {(Regex.IsMatch(notice, @"GPL|General\s+Public\s+License") ? "yes" : "")} |");
}

if (!bases.Any(l => l.EndsWith("| yes |", StringComparison.Ordinal)))
{
    throw new InvalidDataException("No package of the base image names the GPL: the notices were not read as they are written.");
}

File.WriteAllLines(Path.Combine(output, "BASE-IMAGE.md"),
[
    "# The base image", "", $"This image is built on {image}, unmodified.", "",
    ".NET is under the MIT license: /usr/share/dotnet/LICENSE.txt and /usr/share/dotnet/ThirdPartyNotices.txt.",
    "The Ubuntu packages keep their notices in /usr/share/doc/<package>/copyright. Where the last column says so, the notice names the GNU GPL or LGPL, for all of the package or for a part of it. The links lead to the exact source packages.", "",
    "| Package | Version | Source | GPL or LGPL |", "|---|---|---|---|", .. bases, "",
    "The texts of these licenses are in named/base-image/.",
]);
Console.WriteLine($"{title}: {program.Count} packages of the program, {bases.Count} of the base image");

static Dictionary<string, string> Fields(string entry) =>
    entry.Split('\n').Where(l => l.Length > 0 && !char.IsWhiteSpace(l[0]) && l.Contains(": ")).Select(l => l.Split(": ", 2)).ToDictionary(l => l[0], l => l[1].Trim());
