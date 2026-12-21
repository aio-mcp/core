using System.Text;
using AIO.Core.Configuration;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Files;

namespace AIO.Core.Registries;

public sealed record FileTypeContribution(string PluginId, FileTypeDescriptor Descriptor);

public sealed record RegisteredFileType
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Extensions { get; init; } = [];
    public IReadOnlyList<string> MimeTypes { get; init; } = [];
    public IReadOnlyList<FileSignature> Signatures { get; init; } = [];
    public IReadOnlyList<string> Operations { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public IReadOnlyList<string> InputTypes { get; init; } = [];
    public IReadOnlyList<string> OutputTypes { get; init; } = [];
    public IReadOnlyList<string> ContributingPlugins { get; init; } = [];
}

public sealed record RegisteredFileHandler(
    string PluginId,
    FileHandlerDescriptor Descriptor,
    FileHandler Handler,
    AioPermission DeclaredPermissions);

public sealed record FileTypeDetectionCandidate(RegisteredFileType FileType, double Confidence, IReadOnlyList<string> MatchedBy);

public sealed record FileTypeQuery
{
    public string? Query { get; init; }
    public string? Extension { get; init; }
    public string? Category { get; init; }
    public string? PluginId { get; init; }
    public int Limit { get; init; } = 10;
    public int Offset { get; init; }
}

public sealed record FileTypeSearchHit(RegisteredFileType FileType, double Score, IReadOnlyList<string> Reasons);

public sealed class FileTypeRegistry
{
    private readonly List<FileTypeContribution> _types = [];
    private readonly Dictionary<string, RegisteredFileHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);
    private readonly PermissionPolicy _permissions;
    private readonly object _gate = new();

    public FileTypeRegistry(PermissionPolicy permissions)
    {
        _permissions = permissions;
    }

    public int TypeCount
    {
        get
        {
            lock (_gate)
            {
                return _types.Select(t => t.Descriptor.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            }
        }
    }

    public int HandlerCount
    {
        get
        {
            lock (_gate)
            {
                return _handlers.Count;
            }
        }
    }

    public IReadOnlyList<string> Validate(
        string pluginId,
        IReadOnlyList<FileTypeRegistration> fileTypes,
        IReadOnlyList<FileHandlerRegistration> handlers)
    {
        var errors = new List<string>();
        var seenHandlers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var registration in fileTypes)
            {
                var descriptor = registration.Descriptor;
                if (string.IsNullOrWhiteSpace(descriptor.Id))
                {
                    errors.Add("File type id is required.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(descriptor.Name))
                {
                    errors.Add($"File type '{descriptor.Id}' must have a name.");
                }

                newTypeIds.Add(descriptor.Id);
            }

            var knownTypeIds = _types.Select(t => t.Descriptor.Id)
                .Concat(newTypeIds)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var registration in handlers)
            {
                var descriptor = registration.Descriptor;
                if (string.IsNullOrWhiteSpace(descriptor.Id))
                {
                    errors.Add("File handler id is required.");
                    continue;
                }

                if (!seenHandlers.Add(descriptor.Id))
                {
                    errors.Add($"File handler '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                }

                if (_handlers.TryGetValue(descriptor.Id, out var existing))
                {
                    errors.Add($"File handler '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                }

                if (!knownTypeIds.Contains(descriptor.FileTypeId))
                {
                    errors.Add($"File handler '{descriptor.Id}' references unknown file type '{descriptor.FileTypeId}'.");
                }

                if (descriptor.Operations.Count == 0)
                {
                    errors.Add($"File handler '{descriptor.Id}' must support at least one operation.");
                }
            }
        }

        return errors;
    }

    public void Register(
        string pluginId,
        IReadOnlyList<FileTypeRegistration> fileTypes,
        IReadOnlyList<FileHandlerRegistration> handlers,
        AioPermission declaredPermissions)
    {
        lock (_gate)
        {
            foreach (var registration in fileTypes)
            {
                _types.Add(new FileTypeContribution(pluginId, registration.Descriptor));
            }

            foreach (var registration in handlers)
            {
                _handlers[registration.Descriptor.Id] = new RegisteredFileHandler(
                    pluginId,
                    registration.Descriptor,
                    registration.Handler,
                    declaredPermissions);
            }
        }
    }

    public IReadOnlyList<RegisteredFileType> AllTypes()
    {
        return BuildViews().OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public RegisteredFileType? GetType(string id)
    {
        return BuildViews().FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<RegisteredFileHandler> AllHandlers()
    {
        lock (_gate)
        {
            return _handlers.Values.OrderBy(h => h.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public RegisteredFileHandler? GetHandler(string id)
    {
        lock (_gate)
        {
            return _handlers.TryGetValue(id, out var handler) ? handler : null;
        }
    }

    public PermissionEvaluation Evaluate(RegisteredFileHandler handler)
    {
        return _permissions.Evaluate(handler.PluginId, [handler.DeclaredPermissions], handler.Descriptor.Permissions);
    }

    public IReadOnlyList<FileTypeSearchHit> Search(FileTypeQuery query)
    {
        var tokens = TextSearch.Tokenize(query.Query);
        var hits = new List<FileTypeSearchHit>();

        foreach (var type in AllTypes())
        {
            if (!string.IsNullOrWhiteSpace(query.PluginId) &&
                !type.ContributingPlugins.Contains(query.PluginId, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(query.Extension))
            {
                var extension = NormalizeExtension(query.Extension);
                if (!type.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            if (!string.IsNullOrWhiteSpace(query.Category) &&
                !type.Categories.Contains(query.Category, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var handlerText = string.Join(' ', AllHandlers()
                .Where(h => string.Equals(h.Descriptor.FileTypeId, type.Id, StringComparison.OrdinalIgnoreCase))
                .Select(h => $"{h.Descriptor.Name} {h.Descriptor.Description} {string.Join(' ', h.Descriptor.Operations)}"));
            var searchable = $"{type.Description} {string.Join(' ', type.Extensions)} {string.Join(' ', type.MimeTypes)} {handlerText}";
            var score = tokens.Count == 0
                ? 0
                : TextSearch.ScoreTokens(tokens, type.Id, type.Name, searchable, type.Categories, type.Operations);
            if (tokens.Count > 0 && score <= 0)
            {
                continue;
            }

            hits.Add(new FileTypeSearchHit(
                type,
                score,
                TextSearch.MatchReasons(tokens, type.Id, type.Name, searchable, type.Categories, type.Operations)));
        }

        var ordered = tokens.Count == 0
            ? hits.OrderBy(h => h.FileType.Id, StringComparer.OrdinalIgnoreCase)
            : hits.OrderByDescending(h => h.Score).ThenBy(h => h.FileType.Id, StringComparer.OrdinalIgnoreCase);
        var offset = Math.Max(0, query.Offset);
        var limit = Math.Clamp(query.Limit <= 0 ? 10 : query.Limit, 1, 100);
        return ordered.Skip(offset).Take(limit).ToList();
    }

    public int CountSearch(FileTypeQuery query)
    {
        return Search(query with { Limit = 1000, Offset = 0 }).Count;
    }

    /// <summary>
    /// Detect candidate file types using content signatures first, then extension matching.
    /// Signature matches outrank extension matches so mislabeled files are still identified.
    /// </summary>
    public IReadOnlyList<FileTypeDetectionCandidate> Detect(string? absolutePath, string? projectRelativePath = null)
    {
        var types = AllTypes();
        var fileName = projectRelativePath ?? absolutePath ?? "";
        var extension = NormalizeExtension(Path.GetExtension(fileName));
        byte[]? header = null;

        if (!string.IsNullOrWhiteSpace(absolutePath) && File.Exists(absolutePath))
        {
            try
            {
                using var stream = new FileStream(absolutePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var maxSignatureLength = types
                    .SelectMany(t => t.Signatures)
                    .Select(s => s.Offset + Math.Max(PatternLength(s), 1))
                    .DefaultIfEmpty(0)
                    .Max();
                var buffer = new byte[Math.Clamp(Math.Max(maxSignatureLength + 64, 512), 512, 65_536)];
                var read = stream.Read(buffer, 0, buffer.Length);
                header = buffer.AsSpan(0, read).ToArray();
            }
            catch
            {
                header = null;
            }
        }

        var candidates = new List<FileTypeDetectionCandidate>();
        foreach (var type in types)
        {
            var signatureMatch = header is not null && type.Signatures.Any(s => MatchesSignature(header, s));
            var extensionMatch = extension.Length > 0 &&
                                 type.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

            if (!signatureMatch && !extensionMatch)
            {
                continue;
            }

            var matchedBy = new List<string>();
            double confidence;
            if (signatureMatch && extensionMatch)
            {
                matchedBy.Add("signature");
                matchedBy.Add("extension");
                confidence = 1.0;
            }
            else if (signatureMatch)
            {
                matchedBy.Add("signature");
                confidence = 0.9;
            }
            else
            {
                matchedBy.Add("extension");
                confidence = 0.7;
            }

            candidates.Add(new FileTypeDetectionCandidate(type, confidence, matchedBy));
        }

        return candidates
            .OrderByDescending(c => c.Confidence)
            .ThenBy(c => c.FileType.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<RegisteredFileHandler> GetHandlersForTypes(IEnumerable<string> fileTypeIds, string? operation = null)
    {
        var ids = fileTypeIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return AllHandlers()
            .Where(h => ids.Contains(h.Descriptor.FileTypeId))
            .Where(h => string.IsNullOrWhiteSpace(operation) ||
                        h.Descriptor.Operations.Contains(operation, StringComparer.OrdinalIgnoreCase))
            .OrderBy(h => h.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return "";
        }

        var value = extension.Trim().ToLowerInvariant();
        return value.StartsWith('.') ? value : "." + value;
    }

    private List<RegisteredFileType> BuildViews()
    {
        List<FileTypeContribution> snapshot;
        lock (_gate)
        {
            snapshot = _types.ToList();
        }

        return snapshot
            .GroupBy(t => t.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var ordered = group.OrderBy(c => c.PluginId, StringComparer.OrdinalIgnoreCase).ToList();
                var definitions = ordered.Select(c => c.Descriptor).ToList();
                return new RegisteredFileType
                {
                    Id = group.Key,
                    Name = definitions.Select(d => d.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? group.Key,
                    Description = string.Join(" ", definitions.Select(d => d.Description).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct()),
                    Extensions = definitions.SelectMany(d => d.Extensions)
                        .Select(NormalizeExtension)
                        .Where(e => e.Length > 1)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    MimeTypes = definitions.SelectMany(d => d.MimeTypes)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    Signatures = definitions.SelectMany(d => d.Signatures).ToList(),
                    Operations = definitions.SelectMany(d => d.Operations)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(o => o, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    Categories = definitions.SelectMany(d => d.Categories)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    Capabilities = definitions.SelectMany(d => d.Capabilities)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    InputTypes = definitions.SelectMany(d => d.InputTypes)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    OutputTypes = definitions.SelectMany(d => d.OutputTypes)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    ContributingPlugins = ordered.Select(c => c.PluginId)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .ToList()
                };
            })
            .ToList();
    }

    private static bool MatchesSignature(byte[] header, FileSignature signature)
    {
        if (signature.Offset < 0 || signature.Offset > header.Length)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(signature.Ascii))
        {
            var pattern = Encoding.UTF8.GetBytes(signature.Ascii);
            return header.AsSpan(signature.Offset).StartsWith(pattern);
        }

        if (!string.IsNullOrWhiteSpace(signature.Hex))
        {
            var hex = signature.Hex.Replace(" ", "", StringComparison.Ordinal)
                .Replace("-", "", StringComparison.Ordinal)
                .Replace(":", "", StringComparison.Ordinal);
            if (hex.Length == 0 || hex.Length % 2 != 0)
            {
                return false;
            }

            try
            {
                var pattern = Convert.FromHexString(hex);
                return header.AsSpan(signature.Offset).StartsWith(pattern);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        return false;
    }

    private static int PatternLength(FileSignature signature)
    {
        if (!string.IsNullOrEmpty(signature.Ascii))
        {
            return Encoding.UTF8.GetByteCount(signature.Ascii);
        }

        if (!string.IsNullOrWhiteSpace(signature.Hex))
        {
            var hex = signature.Hex.Replace(" ", "", StringComparison.Ordinal)
                .Replace("-", "", StringComparison.Ordinal)
                .Replace(":", "", StringComparison.Ordinal);
            return hex.Length / 2;
        }

        return 0;
    }
}
