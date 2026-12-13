using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;

namespace Mahakala.ExtensionHost;

public sealed record ExtensionManagerSnapshot(
    IReadOnlyList<ExtensionStatus> Extensions,
    IReadOnlyList<LanguageContribution> Languages,
    IReadOnlyList<ILanguageBuildProvider> BuildProviders,
    IReadOnlyList<ILanguageServiceProvider> LanguageServices,
    IReadOnlyList<SnippetContribution> Snippets,
    IReadOnlyList<CommandContribution> Commands,
    IReadOnlyList<PanelContribution> Panels,
    IReadOnlyList<ConflictReport> Conflicts);

public sealed class ExtensionManager(
    string extensionsDirectory,
    ICompilerResolver compilerResolver,
    IProcessRunner processRunner,
    IExtensionLogger logger) : IAsyncDisposable
{
    public const int SupportedApiVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly Regex IdPattern = new("^[a-z0-9]+(?:[.-][a-z0-9]+)*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly HashSet<string> _disabledIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<LoadedExtension> _loaded = [];
    private ExtensionManagerSnapshot _snapshot = new([], [], [], [], [], [], [], []);

    public event EventHandler? Changed;

    public ExtensionManagerSnapshot Snapshot => _snapshot;

    public async Task<ExtensionManagerSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            await UnloadAllAsync();
            var statuses = new List<ExtensionStatus>();
            var languages = new List<LanguageContribution>();
            var providers = new List<ILanguageBuildProvider>();
            var languageServices = new List<ILanguageServiceProvider>();
            var snippets = new List<SnippetContribution>();
            var commands = new List<CommandContribution>();
            var panels = new List<PanelContribution>();
            var conflictReports = new List<ConflictReport>();
            var conflicts = new ConflictResolutionEngine();
            var candidates = Discover(statuses);

            foreach (var duplicateGroup in candidates.GroupBy(c => c.Manifest.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                var firstId = duplicateGroup.First().Manifest.Id;
                foreach (var candidate in duplicateGroup)
                {
                    candidate.Rejected = true;
                    var msg = $"Extension id '{candidate.Manifest.Id}' is declared by more than one directory.";
                    statuses[candidate.StatusIndex] = candidate.Status(ExtensionState.Conflict, msg);
                    conflictReports.Add(new ConflictReport(candidate.Manifest.Id, firstId, "extension-id", candidate.Manifest.Id,
                        ConflictResolutionPolicy.RejectConflicting, msg));
                }
            }

            var pending = candidates.Where(c => !c.Rejected && !_disabledIds.Contains(c.Manifest.Id)).ToList();
            var madeProgress = true;
            while (pending.Count > 0 && madeProgress)
            {
                madeProgress = false;
                foreach (var candidate in pending.ToArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var missingDependency = candidate.Manifest.Dependencies.FirstOrDefault(d =>
                        !statuses.Any(s => s.Id.Equals(d, StringComparison.OrdinalIgnoreCase) && s.State == ExtensionState.Active));
                    if (missingDependency is not null)
                    {
                        if (candidates.Any(c => c.Manifest.Id.Equals(missingDependency, StringComparison.OrdinalIgnoreCase)
                                                && !c.Rejected && !_disabledIds.Contains(c.Manifest.Id)))
                            continue;

                        statuses[candidate.StatusIndex] = candidate.Status(ExtensionState.Failed,
                            $"Required extension '{missingDependency}' is missing, disabled, or failed to load.");
                        pending.Remove(candidate);
                        madeProgress = true;
                        continue;
                    }

                    var activation = await ActivateAsync(candidate, conflicts, conflictReports, cancellationToken);
                    statuses[candidate.StatusIndex] = candidate.Status(activation.State, activation.Message);
                    pending.Remove(candidate);
                    madeProgress = true;
                    if (activation.Loaded is not null)
                    {
                        _loaded.Add(activation.Loaded);
                        languages.AddRange(activation.Loaded.Context.Languages);
                        providers.AddRange(activation.Loaded.Context.BuildProviders);
                        languageServices.AddRange(activation.Loaded.Context.LanguageServices);
                        snippets.AddRange(activation.Loaded.Context.Snippets);
                        commands.AddRange(activation.Loaded.Context.Commands);
                        panels.AddRange(activation.Loaded.Context.Panels);
                    }
                }
            }

            foreach (var candidate in pending)
                statuses[candidate.StatusIndex] = candidate.Status(ExtensionState.Failed, "Extension dependency cycle detected.");

            foreach (var candidate in candidates.Where(c => _disabledIds.Contains(c.Manifest.Id)))
                statuses[candidate.StatusIndex] = candidate.Status(ExtensionState.Disabled, "Disabled by the user.");

            _snapshot = new ExtensionManagerSnapshot(
                statuses, languages, providers, languageServices, snippets, commands, panels, conflictReports);
            Changed?.Invoke(this, EventArgs.Empty);
            return _snapshot;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task SetEnabledAsync(string extensionId, bool enabled, CancellationToken cancellationToken = default)
    {
        if (enabled)
            _disabledIds.Remove(extensionId);
        else
            _disabledIds.Add(extensionId);
        await RefreshAsync(cancellationToken);
    }

    public ValueTask DisposeAsync() => new(UnloadAllAsync());

    private List<Candidate> Discover(List<ExtensionStatus> statuses)
    {
        var candidates = new List<Candidate>();
        if (!Directory.Exists(extensionsDirectory))
            Directory.CreateDirectory(extensionsDirectory);

        foreach (var directory in Directory.GetDirectories(extensionsDirectory).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var display = Path.GetFileName(directory);
            var statusIndex = statuses.Count;
            statuses.Add(new ExtensionStatus(display, display, "?", ExtensionState.Discovered, "Reading extension manifest.", directory));
            try
            {
                var manifestPath = Path.Combine(directory, "extension.json");
                var manifest = JsonSerializer.Deserialize<ExtensionManifest>(File.ReadAllText(manifestPath), JsonOptions)
                               ?? throw new InvalidDataException("The extension manifest is empty or invalid.");
                ValidateManifest(manifest, directory);
                var candidate = new Candidate(directory, manifest, statusIndex);
                candidates.Add(candidate);
                statuses[statusIndex] = candidate.Status(ExtensionState.Validated, "Manifest validated; waiting for activation.");
            }
            catch (Exception exception)
            {
                statuses[statusIndex] = new ExtensionStatus(display, display, "?", ExtensionState.Failed,
                    $"Manifest validation failed: {exception.Message}", directory);
            }
        }

        return candidates;
    }

    private static void ValidateManifest(ExtensionManifest manifest, string directory)
    {
        if (string.IsNullOrWhiteSpace(manifest.Id) || !IdPattern.IsMatch(manifest.Id))
            throw new InvalidDataException("Extension id must use lowercase letters, digits, dots, or hyphens.");
        if (string.IsNullOrWhiteSpace(manifest.Name))
            throw new InvalidDataException("Extension name is required.");
        if (!Version.TryParse(manifest.Version, out _))
            throw new InvalidDataException($"'{manifest.Version}' is not a valid extension version.");
        if (manifest.ApiVersion != SupportedApiVersion)
            throw new InvalidDataException($"Extension API {manifest.ApiVersion} is not supported; this host supports API {SupportedApiVersion}.");
        if (string.IsNullOrWhiteSpace(manifest.EntryPoint) || string.IsNullOrWhiteSpace(manifest.Assembly))
            throw new InvalidDataException("Assembly and entryPoint are required.");

        var assemblyPath = Path.GetFullPath(Path.Combine(directory, manifest.Assembly));
        var basePath = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        if (!assemblyPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Assembly path must stay inside the extension directory.");
        if (!File.Exists(assemblyPath))
            throw new FileNotFoundException("Extension assembly was not found.", assemblyPath);
    }

    private async Task<ActivationResult> ActivateAsync(
        Candidate candidate,
        ConflictResolutionEngine conflicts,
        List<ConflictReport> conflictReports,
        CancellationToken cancellationToken)
    {
        ExtensionLoadContext? loadContext = null;
        IMahakalaExtension? extension = null;
        try
        {
            var assemblyPath = Path.GetFullPath(Path.Combine(candidate.Directory, candidate.Manifest.Assembly));
            loadContext = new ExtensionLoadContext(assemblyPath);
            var assembly = loadContext.LoadFromAssemblyPath(assemblyPath);
            var type = assembly.GetType(candidate.Manifest.EntryPoint, throwOnError: true, ignoreCase: false)!;
            if (!typeof(IMahakalaExtension).IsAssignableFrom(type) || type.IsAbstract)
                throw new InvalidDataException("Entry point must be a concrete IMahakalaExtension implementation.");

            extension = (IMahakalaExtension?)Activator.CreateInstance(type)
                        ?? throw new InvalidDataException("Could not create the extension entry point.");
            var context = new ExtensionContributionContext(candidate.Manifest.Id, candidate.Directory,
                compilerResolver, processRunner, logger);
            await extension.InitializeAsync(context, cancellationToken);

            var hasCapabilities = context.Languages.Count > 0
                                  || context.BuildProviders.Count > 0
                                  || context.LanguageServices.Count > 0
                                  || context.Snippets.Count > 0
                                  || context.Commands.Count > 0
                                  || context.Panels.Count > 0;
            if (!hasCapabilities)
                throw new InvalidDataException("Extension initialized without registering any capabilities.");

            var report = conflicts.TryRegister(candidate.Manifest.Id, context.Claims, candidate.Manifest.Overrides, conflictReports);
            if (report is not null)
                throw new ExtensionConflictException(report.Outcome);

            return new ActivationResult(ExtensionState.Active,
                $"Active. Capabilities: {string.Join(", ", candidate.Manifest.Capabilities)}.",
                new LoadedExtension(extension, loadContext, context));
        }
        catch (ExtensionConflictException exception)
        {
            if (extension is not null)
                await extension.DisposeAsync();
            loadContext?.Unload();
            return new ActivationResult(ExtensionState.Conflict, exception.Message, null);
        }
        catch (Exception exception)
        {
            if (extension is not null)
                await extension.DisposeAsync();
            loadContext?.Unload();
            logger.Error($"Extension '{candidate.Manifest.Id}' failed to activate: {exception}");
            return new ActivationResult(ExtensionState.Failed, $"Activation failed: {exception.Message}", null);
        }
    }

    private async Task UnloadAllAsync()
    {
        for (var index = _loaded.Count - 1; index >= 0; index--)
        {
            var loaded = _loaded[index];
            try
            {
                await loaded.Extension.DisposeAsync();
            }
            catch (Exception exception)
            {
                logger.Warning($"Extension '{loaded.Context.ExtensionId}' failed while stopping: {exception.Message}");
            }
            loaded.LoadContext.Unload();
        }
        _loaded.Clear();
        _snapshot = new ExtensionManagerSnapshot([], [], [], [], [], [], [], []);
    }

    private sealed record ActivationResult(ExtensionState State, string Message, LoadedExtension? Loaded);
    private sealed record LoadedExtension(IMahakalaExtension Extension, ExtensionLoadContext LoadContext, ExtensionContributionContext Context);

    private sealed class Candidate(string directory, ExtensionManifest manifest, int statusIndex)
    {
        public string Directory { get; } = directory;
        public ExtensionManifest Manifest { get; } = manifest;
        public int StatusIndex { get; } = statusIndex;
        public bool Rejected { get; set; }
        public ExtensionStatus Status(ExtensionState state, string message) =>
            new(Manifest.Id, Manifest.Name, Manifest.Version, state, message, Directory);
    }

    private sealed class ExtensionConflictException(string message) : Exception(message);

    private sealed class ExtensionLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly Assembly _contractsAssembly = typeof(IMahakalaExtension).Assembly;

        public ExtensionLoadContext(string mainAssemblyPath) : base(isCollectible: true) =>
            _resolver = new AssemblyDependencyResolver(mainAssemblyPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (AssemblyName.ReferenceMatchesDefinition(assemblyName, _contractsAssembly.GetName()))
                return _contractsAssembly;

            // Share host UI / Avalonia assemblies so UI-contributing extensions use the host's Avalonia instance.
            if (assemblyName.Name is not null &&
                (assemblyName.Name.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase)
                 || assemblyName.Name.Equals("Mahakala.Core", StringComparison.OrdinalIgnoreCase)
                 || assemblyName.Name.Equals("Mahakala.AI.Shared", StringComparison.OrdinalIgnoreCase)))
            {
                var hostLoaded = Default.Assemblies.FirstOrDefault(a =>
                    string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));
                if (hostLoaded is not null)
                    return hostLoaded;
            }

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}

internal sealed class ExtensionContributionContext(
    string extensionId,
    string extensionDirectory,
    ICompilerResolver compilerResolver,
    IProcessRunner processRunner,
    IExtensionLogger logger) : IExtensionContext
{
    private readonly List<ContributionClaim> _claims = [];
    private readonly List<LanguageContribution> _languages = [];
    private readonly List<ILanguageBuildProvider> _buildProviders = [];
    private readonly List<ILanguageServiceProvider> _languageServices = [];
    private readonly List<SnippetContribution> _snippets = [];
    private readonly List<CommandContribution> _commands = [];
    private readonly List<PanelContribution> _panels = [];

    public string ExtensionId => extensionId;
    public string ExtensionDirectory => extensionDirectory;
    public ICompilerResolver CompilerResolver => compilerResolver;
    public IProcessRunner ProcessRunner => processRunner;
    public IExtensionLogger Logger => logger;
    public IReadOnlyList<ContributionClaim> Claims => _claims;
    public IReadOnlyList<LanguageContribution> Languages => _languages;
    public IReadOnlyList<ILanguageBuildProvider> BuildProviders => _buildProviders;
    public IReadOnlyList<ILanguageServiceProvider> LanguageServices => _languageServices;
    public IReadOnlyList<SnippetContribution> Snippets => _snippets;
    public IReadOnlyList<CommandContribution> Commands => _commands;
    public IReadOnlyList<PanelContribution> Panels => _panels;

    public void RegisterLanguage(LanguageContribution language)
    {
        if (string.IsNullOrWhiteSpace(language.Id) || string.IsNullOrWhiteSpace(language.DisplayName))
            throw new InvalidDataException("Language id and display name are required.");
        if (language.FileExtensions.Count == 0)
            throw new InvalidDataException($"Language '{language.Id}' must claim at least one file extension.");
        if (language.TextMatePackagePath is not null)
        {
            var path = Path.GetFullPath(Path.Combine(extensionDirectory, language.TextMatePackagePath));
            var basePath = Path.GetFullPath(extensionDirectory) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("TextMate package path must stay inside the extension directory.");
            if (!File.Exists(path))
                throw new FileNotFoundException("TextMate grammar package was not found.", path);
            language = language with { TextMatePackagePath = path };
        }

        _languages.Add(language);
        _claims.Add(new ContributionClaim("language-id", language.Id.ToLowerInvariant()));
        foreach (var extension in language.FileExtensions)
        {
            var normalized = extension.Trim().ToLowerInvariant();
            if (!normalized.StartsWith('.', StringComparison.Ordinal))
                throw new InvalidDataException($"File extension '{extension}' must begin with a dot.");
            _claims.Add(new ContributionClaim("file-extension", normalized));
        }
        if (!string.IsNullOrWhiteSpace(language.TextMateScopeName))
            _claims.Add(new ContributionClaim("textmate-scope", language.TextMateScopeName.ToLowerInvariant()));
    }

    public void RegisterBuildProvider(ILanguageBuildProvider buildProvider)
    {
        if (string.IsNullOrWhiteSpace(buildProvider.LanguageId))
            throw new InvalidDataException("Build provider language id is required.");
        _buildProviders.Add(buildProvider);
        _claims.Add(new ContributionClaim("build-provider", buildProvider.LanguageId.ToLowerInvariant()));
    }

    public void RegisterLanguageService(ILanguageServiceProvider languageService)
    {
        if (string.IsNullOrWhiteSpace(languageService.LanguageId))
            throw new InvalidDataException("Language service id is required.");
        _languageServices.Add(languageService);
        _claims.Add(new ContributionClaim("language-service", languageService.LanguageId.ToLowerInvariant()));
    }

    public void RegisterSnippet(SnippetContribution snippet)
    {
        if (string.IsNullOrWhiteSpace(snippet.LanguageId) || string.IsNullOrWhiteSpace(snippet.Prefix))
            throw new InvalidDataException("Snippet languageId and prefix are required.");
        _snippets.Add(snippet);
        _claims.Add(new ContributionClaim("snippet-trigger", $"{snippet.LanguageId.ToLowerInvariant()}:{snippet.Prefix.ToLowerInvariant()}"));
    }

    public void RegisterCommand(CommandContribution command)
    {
        if (string.IsNullOrWhiteSpace(command.Id) || string.IsNullOrWhiteSpace(command.Title))
            throw new InvalidDataException("Command id and title are required.");
        _commands.Add(command);
        _claims.Add(new ContributionClaim("command-id", command.Id.ToLowerInvariant()));
    }

    public void RegisterPanel(PanelContribution panel)
    {
        if (string.IsNullOrWhiteSpace(panel.Id) || string.IsNullOrWhiteSpace(panel.Title))
            throw new InvalidDataException("Panel id and title are required.");
        _panels.Add(panel);
        _claims.Add(new ContributionClaim("panel-id", panel.Id.ToLowerInvariant()));
    }
}

internal sealed record ContributionClaim(string Kind, string Key);

internal sealed class ConflictResolutionEngine
{
    private readonly Dictionary<(string Kind, string Key), string> _owners = new(ContributionKeyComparer.Instance);

    public ConflictReport? TryRegister(
        string extensionId,
        IReadOnlyList<ContributionClaim> claims,
        IReadOnlyList<string> declaredOverrides,
        List<ConflictReport> reports)
    {
        var duplicates = claims.GroupBy(c => (c.Kind, c.Key), ContributionKeyComparer.Instance)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicates is not null)
        {
            var msg = $"Extension '{extensionId}' declares {duplicates.Key.Kind} '{duplicates.Key.Key}' more than once.";
            var report = new ConflictReport(extensionId, extensionId, duplicates.Key.Kind, duplicates.Key.Key,
                ConflictResolutionPolicy.RejectConflicting, msg);
            reports.Add(report);
            return report;
        }

        var overrideSet = new HashSet<string>(declaredOverrides, StringComparer.OrdinalIgnoreCase);

        foreach (var claim in claims)
        {
            if (_owners.TryGetValue((claim.Kind, claim.Key), out var owner))
            {
                var overrideToken = $"{claim.Kind}:{claim.Key}";
                if (overrideSet.Contains(overrideToken))
                {
                    reports.Add(new ConflictReport(
                        extensionId,
                        owner,
                        claim.Kind,
                        claim.Key,
                        ConflictResolutionPolicy.OverrideDeclared,
                        $"Declared override applied: '{extensionId}' overrides '{owner}' for {claim.Kind} '{claim.Key}'."));
                    continue;
                }

                var msg = $"Contribution conflict: '{extensionId}' and '{owner}' both claim {claim.Kind} '{claim.Key}'.";
                var report = new ConflictReport(
                    extensionId,
                    owner,
                    claim.Kind,
                    claim.Key,
                    ConflictResolutionPolicy.RejectConflicting,
                    msg);
                reports.Add(report);
                return report;
            }
        }

        foreach (var claim in claims)
            _owners[(claim.Kind, claim.Key)] = extensionId;
        return null;
    }

    private sealed class ContributionKeyComparer : IEqualityComparer<(string Kind, string Key)>
    {
        public static ContributionKeyComparer Instance { get; } = new();
        public bool Equals((string Kind, string Key) x, (string Kind, string Key) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Kind, y.Kind) && StringComparer.OrdinalIgnoreCase.Equals(x.Key, y.Key);
        public int GetHashCode((string Kind, string Key) value) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(value.Kind), StringComparer.OrdinalIgnoreCase.GetHashCode(value.Key));
    }
}
