using System.Text;
using AIO.Core.Configuration;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Files;

namespace AIO.Core.Registries
{
    /// <summary>
    /// Represents a single file type declaration contributed by a plugin.
    /// Multiple plugins may contribute contributions for the same file type identifier.
    /// </summary>
    /// <param name="PluginId">The identifier of the plugin that contributed the file type.</param>
    /// <param name="Descriptor">The descriptor describing the contributed file type metadata.</param>
    /// <example>
    /// <code>
    /// var contribution = new FileTypeContribution("my-plugin", descriptor);
    /// </code>
    /// </example>
    public sealed record FileTypeContribution(string PluginId, FileTypeDescriptor Descriptor);

    /// <summary>
    /// Represents the merged view of a file type across all plugin contributions that share its identifier.
    /// </summary>
    /// <example>
    /// <code>
    /// RegisteredFileType? type = registry.GetType("markdown");
    /// if (type is not null)
    /// {
    ///     Console.WriteLine(type.Name);
    /// }
    /// </code>
    /// </example>
    public sealed record RegisteredFileType
    {
        /// <summary>
        /// Gets the case-insensitive identifier of the file type.
        /// </summary>
        /// <value>The file type identifier.</value>
        public required string Id { get; init; }

        /// <summary>
        /// Gets the display name of the file type.
        /// </summary>
        /// <value>The human-readable file type name.</value>
        public required string Name { get; init; }

        /// <summary>
        /// Gets the combined description of the file type; defaults to an empty string.
        /// </summary>
        /// <value>The file type description.</value>
        public string Description { get; init; } = "";

        /// <summary>
        /// Gets the normalized, distinct file extensions associated with the file type.
        /// </summary>
        /// <value>Extensions including the leading dot, such as ".md".</value>
        public IReadOnlyList<string> Extensions { get; init; } = [];

        /// <summary>
        /// Gets the distinct MIME types associated with the file type.
        /// </summary>
        /// <value>The list of MIME type identifiers.</value>
        public IReadOnlyList<string> MimeTypes { get; init; } = [];

        /// <summary>
        /// Gets the content signatures used to detect the file type.
        /// </summary>
        /// <value>The list of declared file signatures.</value>
        public IReadOnlyList<FileSignature> Signatures { get; init; } = [];

        /// <summary>
        /// Gets the distinct operations supported for the file type.
        /// </summary>
        /// <value>The list of operation names.</value>
        public IReadOnlyList<string> Operations { get; init; } = [];

        /// <summary>
        /// Gets the distinct task categories associated with the file type.
        /// </summary>
        /// <value>The list of category names.</value>
        public IReadOnlyList<string> Categories { get; init; } = [];

        /// <summary>
        /// Gets the distinct capabilities associated with the file type.
        /// </summary>
        /// <value>The list of capability identifiers.</value>
        public IReadOnlyList<string> Capabilities { get; init; } = [];

        /// <summary>
        /// Gets the distinct input types accepted by the file type.
        /// </summary>
        /// <value>The list of input type names.</value>
        public IReadOnlyList<string> InputTypes { get; init; } = [];

        /// <summary>
        /// Gets the distinct output types produced by the file type.
        /// </summary>
        /// <value>The list of output type names.</value>
        public IReadOnlyList<string> OutputTypes { get; init; } = [];

        /// <summary>
        /// Gets the identifiers of plugins that contributed to this merged file type.
        /// </summary>
        /// <value>The sorted list of contributing plugin identifiers.</value>
        public IReadOnlyList<string> ContributingPlugins { get; init; } = [];
    }

    /// <summary>
    /// Represents a file handler that has been registered by a plugin, pairing its
    /// declaration metadata with the runtime handler and the permissions declared by the plugin.
    /// </summary>
    /// <param name="PluginId">The identifier of the plugin that contributed the handler.</param>
    /// <param name="Descriptor">The descriptor describing the handler's file type, operations, and permissions.</param>
    /// <param name="Handler">The delegate invoked to perform file operations.</param>
    /// <param name="DeclaredPermissions">The permission set declared by the owning plugin.</param>
    /// <example>
    /// <code>
    /// var handlers = registry.GetHandlersForTypes(["markdown"], "read");
    /// </code>
    /// </example>
    public sealed record RegisteredFileHandler(
        string PluginId,
        FileHandlerDescriptor Descriptor,
        FileHandler Handler,
        AioPermission DeclaredPermissions);

    /// <summary>
    /// Represents a candidate file type produced by content signature or extension detection.
    /// </summary>
    /// <param name="FileType">The detected file type.</param>
    /// <param name="Confidence">The confidence score in the range zero to one.</param>
    /// <param name="MatchedBy">The detection signals that matched, such as "signature" or "extension".</param>
    /// <example>
    /// <code>
    /// var candidates = registry.Detect("/path/to/file.bin");
    /// double topConfidence = candidates.Count > 0 ? candidates[0].Confidence : 0;
    /// </code>
    /// </example>
    public sealed record FileTypeDetectionCandidate(RegisteredFileType FileType, double Confidence, IReadOnlyList<string> MatchedBy);

    /// <summary>
    /// Represents the filter, pagination, and keyword criteria used to search registered file types.
    /// </summary>
    /// <example>
    /// <code>
    /// var query = new FileTypeQuery { Query = "markdown", Extension = ".md", Limit = 20 };
    /// var results = registry.Search(query);
    /// </code>
    /// </example>
    public sealed record FileTypeQuery
    {
        /// <summary>
        /// Gets the optional free-text keyword query.
        /// </summary>
        /// <value>The keyword query, or <see langword="null"/> for no keyword filtering.</value>
        public string? Query { get; init; }

        /// <summary>
        /// Gets the optional extension filter; values are normalized before comparison.
        /// </summary>
        /// <value>The extension filter, or <see langword="null"/> for no extension filtering.</value>
        public string? Extension { get; init; }

        /// <summary>
        /// Gets the optional category filter.
        /// </summary>
        /// <value>The category filter, or <see langword="null"/> for no category filtering.</value>
        public string? Category { get; init; }

        /// <summary>
        /// Gets the optional plugin identifier filter.
        /// </summary>
        /// <value>The plugin identifier filter, or <see langword="null"/> for no plugin filtering.</value>
        public string? PluginId { get; init; }

        /// <summary>
        /// Gets the maximum number of results to return; defaults to 10.
        /// </summary>
        /// <value>The page size.</value>
        public int Limit { get; init; } = 10;

        /// <summary>
        /// Gets the number of matching results to skip before returning a page.
        /// </summary>
        /// <value>The zero-based result offset.</value>
        public int Offset { get; init; }
    }

    /// <summary>
    /// Represents a scored file type search result together with the reasons it matched.
    /// </summary>
    /// <param name="FileType">The matching file type.</param>
    /// <param name="Score">The relevance score; higher values indicate stronger matches.</param>
    /// <param name="Reasons">The human-readable match reasons.</param>
    /// <example>
    /// <code>
    /// foreach (var hit in registry.Search(new FileTypeQuery { Query = "image" }))
    /// {
    ///     Console.WriteLine($"{hit.FileType.Name}: {hit.Score}");
    /// }
    /// </code>
    /// </example>
    public sealed record FileTypeSearchHit(RegisteredFileType FileType, double Score, IReadOnlyList<string> Reasons);

    /// <summary>
    /// Thread-safe registry of plugin-contributed file types and file handlers. Multiple plugin
    /// contributions for the same file type identifier are merged into a single view, while
    /// handlers are unique per identifier and support keyword search and content detection.
    /// </summary>
    /// <example>
    /// <code>
    /// var registry = new FileTypeRegistry(permissions);
    /// var errors = registry.Validate("my-plugin", fileTypes, handlers);
    /// if (errors.Count == 0)
    /// {
    ///     registry.Register("my-plugin", fileTypes, handlers, declaredPermissions);
    /// }
    /// </code>
    /// </example>
    public sealed class FileTypeRegistry
    {
        /// <summary>
        /// Stores all submitted file type contributions; entries are merged by descriptor identifier on read.
        /// </summary>
        private readonly List<FileTypeContribution> _types = [];

        /// <summary>
        /// Maps file handler identifiers to their registered entries using case-insensitive lookup.
        /// </summary>
        private readonly Dictionary<string, RegisteredFileHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The shared permission policy used to evaluate handler permission requests.
        /// </summary>
        private readonly PermissionPolicy _permissions;

        /// <summary>
        /// Synchronizes access to the contribution list and handler dictionary across concurrent callers.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="FileTypeRegistry"/> class.
        /// </summary>
        /// <param name="permissions">The permission policy used to evaluate handler permission requests.</param>
        /// <example>
        /// <code>
        /// var registry = new FileTypeRegistry(new PermissionPolicy());
        /// </code>
        /// </example>
        public FileTypeRegistry(PermissionPolicy permissions)
        {
            _permissions = permissions;
        }

        /// <summary>
        /// Gets the number of distinct file type identifiers currently registered.
        /// </summary>
        /// <value>The count of distinct file types across all contributions.</value>
        /// <example>
        /// <code>
        /// int typeCount = registry.TypeCount;
        /// </code>
        /// </example>
        public int TypeCount
        {
            get
            {
                // Contributions from several plugins may share an id, so count distinct identifiers.
                lock (_gate)
                {
                    return _types.Select(t => t.Descriptor.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                }
            }
        }

        /// <summary>
        /// Gets the number of file handlers currently registered.
        /// </summary>
        /// <value>The count of registered file handlers.</value>
        /// <example>
        /// <code>
        /// int handlerCount = registry.HandlerCount;
        /// </code>
        /// </example>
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

        /// <summary>
        /// Validates a plugin's file type and file handler registrations without mutating the registry.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the registrations.</param>
        /// <param name="fileTypes">The file type registrations to validate.</param>
        /// <param name="handlers">The file handler registrations to validate.</param>
        /// <returns>A list of human-readable validation errors; empty when the registrations are valid.</returns>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; errors = registry.Validate("my-plugin", fileTypes, handlers);
        /// if (errors.Count == 0)
        /// {
        ///     registry.Register("my-plugin", fileTypes, handlers, permissions);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<string> Validate(
            string pluginId,
            IReadOnlyList<FileTypeRegistration> fileTypes,
            IReadOnlyList<FileHandlerRegistration> handlers)
        {
            var errors = new List<string>();
            // Track handler identifiers declared within this batch to catch duplicates.
            var seenHandlers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Collect file type identifiers declared by the new batch before validating handlers.
            var newTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_gate)
            {
                foreach (var registration in fileTypes)
                {
                    var descriptor = registration.Descriptor;
                    if (string.IsNullOrWhiteSpace(descriptor.Id))
                    {
                        errors.Add("File type id is required.");
                        // Skip remaining checks for an entry that cannot be keyed.
                        continue;
                    }

                    // File types must expose a display name for discovery output.
                    if (string.IsNullOrWhiteSpace(descriptor.Name))
                    {
                        errors.Add($"File type '{descriptor.Id}' must have a name.");
                    }

                    newTypeIds.Add(descriptor.Id);
                }

                // A handler may reference either an already registered type or a type in this same batch.
                var knownTypeIds = _types.Select(t => t.Descriptor.Id)
                    .Concat(newTypeIds)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                foreach (var registration in handlers)
                {
                    var descriptor = registration.Descriptor;
                    if (string.IsNullOrWhiteSpace(descriptor.Id))
                    {
                        errors.Add("File handler id is required.");
                        // Skip remaining checks for an entry that cannot be keyed.
                        continue;
                    }

                    // Duplicate declarations inside the same plugin are reported so all issues surface.
                    if (!seenHandlers.Add(descriptor.Id))
                    {
                        errors.Add($"File handler '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                    }

                    // A collision with an already-registered handler from another plugin is a conflict.
                    if (_handlers.TryGetValue(descriptor.Id, out var existing))
                    {
                        errors.Add($"File handler '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                    }

                    // Handlers must target a known file type identifier.
                    if (!knownTypeIds.Contains(descriptor.FileTypeId))
                    {
                        errors.Add($"File handler '{descriptor.Id}' references unknown file type '{descriptor.FileTypeId}'.");
                    }

                    // A handler that supports no operations can never be selected.
                    if (descriptor.Operations.Count == 0)
                    {
                        errors.Add($"File handler '{descriptor.Id}' must support at least one operation.");
                    }
                }
            }

            return errors;
        }

        /// <summary>
        /// Registers a plugin's file type contributions and file handlers, replacing handlers
        /// with the same identifier.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the registrations.</param>
        /// <param name="fileTypes">The file type contributions to add.</param>
        /// <param name="handlers">The file handler registrations to store.</param>
        /// <param name="declaredPermissions">The permission set declared by the owning plugin.</param>
        /// <example>
        /// <code>
        /// registry.Register("my-plugin", fileTypes, handlers, declaredPermissions);
        /// </code>
        /// </example>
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
                    // Contributions are appended so they can later be merged per identifier.
                    _types.Add(new FileTypeContribution(pluginId, registration.Descriptor));
                }

                foreach (var registration in handlers)
                {
                    // Handlers are unique by identifier; a repeated registration overwrites the prior one.
                    _handlers[registration.Descriptor.Id] = new RegisteredFileHandler(
                        pluginId,
                        registration.Descriptor,
                        registration.Handler,
                        declaredPermissions);
                }
            }
        }

        /// <summary>
        /// Returns all merged file types ordered by identifier.
        /// </summary>
        /// <returns>A list of merged file type views sorted case-insensitively by identifier.</returns>
        /// <example>
        /// <code>
        /// foreach (var type in registry.AllTypes())
        /// {
        ///     Console.WriteLine(type.Id);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredFileType> AllTypes()
        {
            // BuildViews reads a locked snapshot of contributions, then merges outside the lock.
            return BuildViews().OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Looks up a merged file type by identifier.
        /// </summary>
        /// <param name="id">The file type identifier to look up; comparison is case-insensitive.</param>
        /// <returns>The merged file type, or <see langword="null"/> when no contribution matches.</returns>
        /// <example>
        /// <code>
        /// RegisteredFileType? markdown = registry.GetType("markdown");
        /// </code>
        /// </example>
        public RegisteredFileType? GetType(string id)
        {
            return BuildViews().FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Returns all registered file handlers ordered by identifier.
        /// </summary>
        /// <returns>A snapshot list of handlers sorted case-insensitively by descriptor identifier.</returns>
        /// <example>
        /// <code>
        /// foreach (var handler in registry.AllHandlers())
        /// {
        ///     Console.WriteLine(handler.Descriptor.Id);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredFileHandler> AllHandlers()
        {
            lock (_gate)
            {
                // Materialize a sorted snapshot so callers can enumerate without holding the lock.
                return _handlers.Values.OrderBy(h => h.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Looks up a registered file handler by identifier.
        /// </summary>
        /// <param name="id">The handler identifier to look up; comparison is case-insensitive.</param>
        /// <returns>The matching handler, or <see langword="null"/> when no handler is registered.</returns>
        /// <example>
        /// <code>
        /// RegisteredFileHandler? handler = registry.GetHandler("markdown.reader");
        /// </code>
        /// </example>
        public RegisteredFileHandler? GetHandler(string id)
        {
            lock (_gate)
            {
                return _handlers.TryGetValue(id, out var handler) ? handler : null;
            }
        }

        /// <summary>
        /// Evaluates the permission request of a registered file handler against the plugin's declared permissions.
        /// </summary>
        /// <param name="handler">The registered handler whose permissions should be evaluated.</param>
        /// <returns>The permission evaluation result produced by the shared policy.</returns>
        /// <example>
        /// <code>
        /// var handler = registry.GetHandler("markdown.reader");
        /// if (handler is not null)
        /// {
        ///     PermissionEvaluation result = registry.Evaluate(handler);
        /// }
        /// </code>
        /// </example>
        public PermissionEvaluation Evaluate(RegisteredFileHandler handler)
        {
            // Pass the plugin identity, the plugin's declared permission set, and the handler's requested permissions.
            return _permissions.Evaluate(handler.PluginId, [handler.DeclaredPermissions], handler.Descriptor.Permissions);
        }

        /// <summary>
        /// Searches registered file types using optional extension, category, plugin, and keyword filters.
        /// </summary>
        /// <param name="query">The search criteria including pagination settings.</param>
        /// <returns>A page of scored search hits ordered by relevance, or by identifier when no keywords are given.</returns>
        /// <example>
        /// <code>
        /// var hits = registry.Search(new FileTypeQuery
        /// {
        ///     Query = "spreadsheet",
        ///     Category = "data",
        ///     Limit = 5
        /// });
        /// </code>
        /// </example>
        public IReadOnlyList<FileTypeSearchHit> Search(FileTypeQuery query)
        {
            // Tokenize the optional free-text query once for reuse across every candidate type.
            var tokens = TextSearch.Tokenize(query.Query);
            var hits = new List<FileTypeSearchHit>();

            foreach (var type in AllTypes())
            {
                // Restrict to file types that have a contribution from the requested plugin.
                if (!string.IsNullOrWhiteSpace(query.PluginId) &&
                    !type.ContributingPlugins.Contains(query.PluginId, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Filter by normalized extension (leading dot, lower case).
                if (!string.IsNullOrWhiteSpace(query.Extension))
                {
                    var extension = NormalizeExtension(query.Extension);
                    if (!type.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                // Filter by category membership.
                if (!string.IsNullOrWhiteSpace(query.Category) &&
                    !type.Categories.Contains(query.Category, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Fold handler names, descriptions, and operations into the searchable text so
                // users can find types via the operations they offer.
                var handlerText = string.Join(' ', AllHandlers()
                    .Where(h => string.Equals(h.Descriptor.FileTypeId, type.Id, StringComparison.OrdinalIgnoreCase))
                    .Select(h => $"{h.Descriptor.Name} {h.Descriptor.Description} {string.Join(' ', h.Descriptor.Operations)}"));
                var searchable = $"{type.Description} {string.Join(' ', type.Extensions)} {string.Join(' ', type.MimeTypes)} {handlerText}";
                // Without keywords the score is zero and every filtered type is eligible.
                var score = tokens.Count == 0
                    ? 0
                    : TextSearch.ScoreTokens(tokens, type.Id, type.Name, searchable, type.Categories, type.Operations);
                // With keywords, drop candidates that scored no match at all.
                if (tokens.Count > 0 && score <= 0)
                {
                    continue;
                }

                hits.Add(new FileTypeSearchHit(
                    type,
                    score,
                    TextSearch.MatchReasons(tokens, type.Id, type.Name, searchable, type.Categories, type.Operations)));
            }

            // Keyword searches are ordered by score; unfiltered listing uses deterministic identifier order.
            var ordered = tokens.Count == 0
                ? hits.OrderBy(h => h.FileType.Id, StringComparer.OrdinalIgnoreCase)
                : hits.OrderByDescending(h => h.Score).ThenBy(h => h.FileType.Id, StringComparer.OrdinalIgnoreCase);
            // Clamp pagination inputs so callers cannot request negative offsets or unbounded pages.
            var offset = Math.Max(0, query.Offset);
            var limit = Math.Clamp(query.Limit <= 0 ? 10 : query.Limit, 1, 100);
            return ordered.Skip(offset).Take(limit).ToList();
        }

        /// <summary>
        /// Counts all file types matching the query, ignoring pagination settings.
        /// </summary>
        /// <param name="query">The search criteria whose filters should be applied.</param>
        /// <returns>The total number of matching file types.</returns>
        /// <example>
        /// <code>
        /// int total = registry.CountSearch(new FileTypeQuery { Query = "image" });
        /// </code>
        /// </example>
        public int CountSearch(FileTypeQuery query)
        {
            // Reuse Search with a large page size at offset zero so all matches are counted.
            return Search(query with { Limit = 1000, Offset = 0 }).Count;
        }

        /// <summary>
        /// Detect candidate file types using content signatures first, then extension matching.
        /// Signature matches outrank extension matches so mislabeled files are still identified.
        /// </summary>
        /// <param name="absolutePath">The absolute filesystem path used to read the file header for signature matching.</param>
        /// <param name="projectRelativePath">An optional project-relative path used to derive the file extension.</param>
        /// <returns>Detection candidates ordered by descending confidence, then by file type identifier.</returns>
        /// <example>
        /// <code>
        /// var candidates = registry.Detect("/tmp/report.md", "docs/report.md");
        /// if (candidates.Count > 0)
        /// {
        ///     Console.WriteLine(candidates[0].FileType.Name);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<FileTypeDetectionCandidate> Detect(string? absolutePath, string? projectRelativePath = null)
        {
            var types = AllTypes();
            // Prefer the project-relative path for extension extraction, falling back to the absolute path.
            var fileName = projectRelativePath ?? absolutePath ?? "";
            var extension = NormalizeExtension(Path.GetExtension(fileName));
            byte[]? header = null;

            if (!string.IsNullOrWhiteSpace(absolutePath) && File.Exists(absolutePath))
            {
                try
                {
                    using var stream = new FileStream(absolutePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    // Compute how many bytes are needed to evaluate every declared signature.
                    var maxSignatureLength = types
                        .SelectMany(t => t.Signatures)
                        .Select(s => s.Offset + Math.Max(PatternLength(s), 1))
                        .DefaultIfEmpty(0)
                        .Max();
                    // Read at least 512 bytes, scaled up for deep signatures, and capped to avoid huge reads.
                    var buffer = new byte[Math.Clamp(Math.Max(maxSignatureLength + 64, 512), 512, 65_536)];
                    var read = stream.Read(buffer, 0, buffer.Length);
                    header = buffer.AsSpan(0, read).ToArray();
                }
                catch
                {
                    // Unreadable files fall back to extension-only detection.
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

                // Confidence reflects both the signal strength and whether the signals agree.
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

        /// <summary>
        /// Returns handlers that serve any of the supplied file type identifiers, optionally filtered by operation.
        /// </summary>
        /// <param name="fileTypeIds">The file type identifiers to match; comparison is case-insensitive.</param>
        /// <param name="operation">An optional operation name that a handler must support.</param>
        /// <returns>Matching handlers ordered by descriptor identifier.</returns>
        /// <example>
        /// <code>
        /// var readers = registry.GetHandlersForTypes(["markdown", "pdf"], "read");
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredFileHandler> GetHandlersForTypes(IEnumerable<string> fileTypeIds, string? operation = null)
        {
            // Normalize ids into a set so each handler is checked in constant time.
            var ids = fileTypeIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return AllHandlers()
                .Where(h => ids.Contains(h.Descriptor.FileTypeId))
                // A null or blank operation means "any operation".
                .Where(h => string.IsNullOrWhiteSpace(operation) ||
                            h.Descriptor.Operations.Contains(operation, StringComparer.OrdinalIgnoreCase))
                .OrderBy(h => h.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Normalizes a file extension to trimmed lowercase form with a leading dot.
        /// </summary>
        /// <param name="extension">The extension to normalize; may be null, blank, or lack a leading dot.</param>
        /// <returns>The normalized extension, or an empty string when the input is null or whitespace.</returns>
        /// <example>
        /// <code>
        /// string normalized = FileTypeRegistry.NormalizeExtension("MD");
        /// // Result: ".md"
        /// </code>
        /// </example>
        public static string NormalizeExtension(string? extension)
        {
            if (string.IsNullOrWhiteSpace(extension))
            {
                return "";
            }

            var value = extension.Trim().ToLowerInvariant();
            // Ensure exactly one leading dot so comparisons against stored extensions are consistent.
            return value.StartsWith('.') ? value : "." + value;
        }

        /// <summary>
        /// Snapshots contributions under the registry lock and merges contributions that share an identifier
        /// into unified <see cref="RegisteredFileType"/> views.
        /// </summary>
        /// <returns>The merged file type views in unspecified order.</returns>
        /// <example>
        /// <code>
        /// var views = registry.AllTypes();
        /// </code>
        /// </example>
        private List<RegisteredFileType> BuildViews()
        {
            List<FileTypeContribution> snapshot;
            lock (_gate)
            {
                // Copy the contribution list while holding the lock, then do grouping and merging
                // outside the lock to keep the critical section short.
                snapshot = _types.ToList();
            }

            return snapshot
                .GroupBy(t => t.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    // Order contributing plugins deterministically so merged metadata is stable.
                    var ordered = group.OrderBy(c => c.PluginId, StringComparer.OrdinalIgnoreCase).ToList();
                    var definitions = ordered.Select(c => c.Descriptor).ToList();
                    return new RegisteredFileType
                    {
                        Id = group.Key,
                        // Pick the first non-blank declared name, falling back to the identifier.
                        Name = definitions.Select(d => d.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? group.Key,
                        // Concatenate distinct descriptions so metadata from all contributors is retained.
                        Description = string.Join(" ", definitions.Select(d => d.Description).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct()),
                        // Merge, normalize, and deduplicate extensions; keep only non-trivial values (".x").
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
                        // Signatures are kept as declared so all offsets and patterns remain available.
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

        /// <summary>
        /// Determines whether a file header matches the supplied signature at its declared offset.
        /// Supports ASCII patterns and hex byte patterns (with optional spaces, dashes, or colons).
        /// </summary>
        /// <param name="header">The bytes read from the start of the file.</param>
        /// <param name="signature">The signature definition to test against the header.</param>
        /// <returns><see langword="true"/> when the signature matches; otherwise <see langword="false"/>.</returns>
        /// <example>
        /// <code>
        /// bool matched = MatchesSignature(headerBytes, new FileSignature { Ascii = "%PDF", Offset = 0 });
        /// </code>
        /// </example>
        private static bool MatchesSignature(byte[] header, FileSignature signature)
        {
            // Reject offsets that fall outside the captured header window.
            if (signature.Offset < 0 || signature.Offset > header.Length)
            {
                return false;
            }

            // Prefer an ASCII signature when one is supplied.
            if (!string.IsNullOrEmpty(signature.Ascii))
            {
                var pattern = Encoding.UTF8.GetBytes(signature.Ascii);
                return header.AsSpan(signature.Offset).StartsWith(pattern);
            }

            // Otherwise fall back to a hex byte pattern, stripping common separators first.
            if (!string.IsNullOrWhiteSpace(signature.Hex))
            {
                var hex = signature.Hex.Replace(" ", "", StringComparison.Ordinal)
                    .Replace("-", "", StringComparison.Ordinal)
                    .Replace(":", "", StringComparison.Ordinal);
                // A valid hex pattern must be non-empty and have an even number of digits.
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
                    // Malformed hex is treated as a non-match rather than throwing during detection.
                    return false;
                }
            }

            return false;
        }

        /// <summary>
        /// Computes the byte length of a signature's pattern so callers can size the header buffer.
        /// </summary>
        /// <param name="signature">The signature definition to measure.</param>
        /// <returns>The pattern length in bytes, or zero when the signature has no usable pattern.</returns>
        /// <example>
        /// <code>
        /// int length = PatternLength(new FileSignature { Hex = "89 50 4E 47" });
        /// // Result: 4
        /// </code>
        /// </example>
        private static int PatternLength(FileSignature signature)
        {
            // ASCII patterns are measured by their UTF-8 byte count.
            if (!string.IsNullOrEmpty(signature.Ascii))
            {
                return Encoding.UTF8.GetByteCount(signature.Ascii);
            }

            // Hex patterns are measured as half their digit count after removing separators.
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
}
