using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Mahakala.Core;

public sealed record SolutionProjectInfo(
    string Name,
    string FullPath,
    string RelativePath,
    string Language,
    string Sdk,
    string OutputType,
    string TargetFrameworks,
    bool IsRunnable,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<string> PackageReferences);

public sealed record ActiveSolutionInfo(
    string? SolutionPath,
    string RootDirectory,
    IReadOnlyList<SolutionProjectInfo> Projects,
    SolutionProjectInfo? StartupProject);

public sealed class SolutionWorkspaceService
{
    private static readonly Regex SlnProjectRegex = new(
        @"^Project\(""(?<type>\{[^}]+\})""\)\s*=\s*""(?<name>[^""]+)""\s*,\s*""(?<path>[^""]+)""\s*,",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private const string SolutionFolderTypeGuid = "{2150E333-8FDC-42A3-9474-1A3956D46DE8}";

    public ActiveSolutionInfo? Current { get; private set; }
    public event EventHandler<ActiveSolutionInfo?>? Changed;

    public ActiveSolutionInfo LoadFromSolutionOrProject(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        var root = Path.GetDirectoryName(full) ?? Environment.CurrentDirectory;
        var ext = Path.GetExtension(full).ToLowerInvariant();
        var projectPaths = new List<string>();

        if (ext == ".slnx")
        {
            var doc = XDocument.Load(full);
            foreach (var proj in doc.Descendants("Project"))
            {
                var rel = proj.Attribute("Path")?.Value;
                if (!string.IsNullOrWhiteSpace(rel))
                    projectPaths.Add(Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))));
            }
        }
        else if (ext == ".sln")
        {
            var text = File.ReadAllText(full);
            foreach (Match m in SlnProjectRegex.Matches(text))
            {
                if (m.Groups["type"].Value.Equals(SolutionFolderTypeGuid, StringComparison.OrdinalIgnoreCase))
                    continue;
                var rel = m.Groups["path"].Value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                if (rel.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                    || rel.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
                    || rel.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase))
                {
                    projectPaths.Add(Path.GetFullPath(Path.Combine(root, rel)));
                }
            }
        }
        else if (ext is ".csproj" or ".fsproj" or ".vbproj")
        {
            projectPaths.Add(full);
        }

        var projects = projectPaths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(File.Exists)
            .Select(p => InspectProject(p, root))
            .ToList();

        var startup = projects.FirstOrDefault(p => p.IsRunnable) ?? projects.FirstOrDefault();
        var info = new ActiveSolutionInfo(ext is ".sln" or ".slnx" ? full : null, root, projects, startup);
        Current = info;
        Changed?.Invoke(this, info);
        return info;
    }

    public ActiveSolutionInfo? DiscoverInFolder(string folderPath)
    {
        if (!Directory.Exists(folderPath))
            return null;

        var slnx = Directory.EnumerateFiles(folderPath, "*.slnx", SearchOption.TopDirectoryOnly).FirstOrDefault();
        if (slnx is not null)
            return LoadFromSolutionOrProject(slnx);

        var sln = Directory.EnumerateFiles(folderPath, "*.sln", SearchOption.TopDirectoryOnly).FirstOrDefault();
        if (sln is not null)
            return LoadFromSolutionOrProject(sln);

        var proj = Directory.EnumerateFiles(folderPath, "*.csproj", SearchOption.TopDirectoryOnly).FirstOrDefault()
                   ?? Directory.EnumerateFiles(folderPath, "*.fsproj", SearchOption.TopDirectoryOnly).FirstOrDefault()
                   ?? Directory.EnumerateFiles(folderPath, "*.vbproj", SearchOption.TopDirectoryOnly).FirstOrDefault();
        if (proj is not null)
            return LoadFromSolutionOrProject(proj);

        var deepProjs = Directory.EnumerateFiles(folderPath, "*.csproj", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        }).Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) && !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase))
          .Take(40)
          .Select(p => InspectProject(p, folderPath))
          .ToList();

        if (deepProjs.Count == 0)
        {
            Current = null;
            Changed?.Invoke(this, null);
            return null;
        }

        var info = new ActiveSolutionInfo(null, folderPath, deepProjs, deepProjs.FirstOrDefault(p => p.IsRunnable) ?? deepProjs[0]);
        Current = info;
        Changed?.Invoke(this, info);
        return info;
    }

    public void SetStartupProject(string projectFullPath)
    {
        if (Current is null) return;
        var match = Current.Projects.FirstOrDefault(p => p.FullPath.Equals(projectFullPath, StringComparison.OrdinalIgnoreCase));
        if (match is null) return;
        Current = Current with { StartupProject = match };
        Changed?.Invoke(this, Current);
    }

    private static SolutionProjectInfo InspectProject(string projectPath, string root)
    {
        var name = Path.GetFileNameWithoutExtension(projectPath);
        var rel = Path.GetRelativePath(root, projectPath);
        var lang = Path.GetExtension(projectPath).ToLowerInvariant() switch
        {
            ".fsproj" => "F#",
            ".vbproj" => "VB.NET",
            _ => "C#"
        };

        var sdk = "Microsoft.NET.Sdk";
        var outputType = "Library";
        var tfms = "";
        var projRefs = new List<string>();
        var pkgRefs = new List<string>();

        try
        {
            var doc = XDocument.Load(projectPath);
            var rootEl = doc.Root;
            if (rootEl is not null)
            {
                sdk = rootEl.Attribute("Sdk")?.Value ?? sdk;
                outputType = rootEl.Descendants("OutputType").FirstOrDefault()?.Value?.Trim()
                             ?? (sdk.Contains(".Web", StringComparison.OrdinalIgnoreCase) ? "Exe" : "Library");
                tfms = rootEl.Descendants("TargetFramework").FirstOrDefault()?.Value?.Trim()
                       ?? rootEl.Descendants("TargetFrameworks").FirstOrDefault()?.Value?.Trim()
                       ?? "";

                foreach (var pr in rootEl.Descendants("ProjectReference"))
                {
                    var inc = pr.Attribute("Include")?.Value;
                    if (!string.IsNullOrWhiteSpace(inc))
                        projRefs.Add(inc);
                }

                foreach (var pkg in rootEl.Descendants("PackageReference"))
                {
                    var inc = pkg.Attribute("Include")?.Value;
                    var ver = pkg.Attribute("Version")?.Value ?? pkg.Element("Version")?.Value;
                    if (!string.IsNullOrWhiteSpace(inc))
                        pkgRefs.Add(string.IsNullOrWhiteSpace(ver) ? inc : $"{inc} ({ver})");
                }
            }
        }
        catch { }

        var isRunnable = outputType.Equals("Exe", StringComparison.OrdinalIgnoreCase)
                         || outputType.Equals("WinExe", StringComparison.OrdinalIgnoreCase)
                         || sdk.Contains(".Web", StringComparison.OrdinalIgnoreCase)
                         || sdk.Contains(".Worker", StringComparison.OrdinalIgnoreCase);

        return new SolutionProjectInfo(name, projectPath, rel, lang, sdk, outputType, tfms, isRunnable, projRefs, pkgRefs);
    }
}
