using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = new UTF8Encoding(false);
MSBuildLocator.RegisterDefaults();
await RunAsync();

static async Task RunAsync()
{
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    var requests = Channel.CreateUnbounded<Request>();
    var active = new ConcurrentDictionary<int, CancellationTokenSource>();
    var worker = Task.Run(async () =>
    {
        using var projects = new ProjectIndex();
        await foreach (var request in requests.Reader.ReadAllAsync())
        {
            var cancellation = active[request.Id];
            try
            {
                var locations = await projects.FindAsync(request, cancellation.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { request.Id, locations }, json));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // The editor already discarded this request.
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception.ToString());
                Console.WriteLine(JsonSerializer.Serialize(new { request.Id, error = exception.Message }, json));
            }
            finally
            {
                active.TryRemove(request.Id, out _);
                lock (cancellation) cancellation.Dispose();
            }
        }
    });

    while (await Console.In.ReadLineAsync() is { } line)
    {
        using var message = JsonDocument.Parse(line);
        if (message.RootElement.TryGetProperty("cancel", out var id))
        {
            if (active.TryGetValue(id.GetInt32(), out var cancellation))
            {
                lock (cancellation)
                {
                    if (active.ContainsKey(id.GetInt32())) cancellation.Cancel();
                }
            }
        }
        else if (message.RootElement.Deserialize<Request>(json) is { } request)
        {
            active[request.Id] = new CancellationTokenSource();
            await requests.Writer.WriteAsync(request);
        }
    }

    requests.Writer.Complete();
    await worker;
}

internal sealed record Request(int Id, string File, int Offset, int Revision, string[] Projects, Buffer[] Buffers);
internal sealed record Buffer(string File, string Text);
internal sealed record Definition(string File, int Line, int Column, int EndLine, int EndColumn);

internal sealed class ProjectIndex : IDisposable
{
    private readonly Dictionary<string, MSBuildWorkspace?> workspaces = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly AdhocWorkspace looseFiles = new();
    private Project? looseProject;
    private int revision = -1;

    public async Task<Definition[]> FindAsync(Request request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (request.Revision != revision)
        {
            Clear();
            revision = request.Revision;
        }

        var (solution, id) = await FindDocumentAsync(request, cancellation);
        foreach (var buffer in request.Buffers)
        {
            cancellation.ThrowIfCancellationRequested();
            var content = SourceText.From(buffer.Text, Encoding.UTF8);
            foreach (var documentId in solution.GetDocumentIdsWithFilePath(buffer.File))
            {
                var existing = await solution.GetDocument(documentId)!.GetTextAsync(cancellation);
                if (!existing.ContentEquals(content))
                    solution = solution.WithDocumentText(documentId, content);
            }
        }

        var document = solution.GetDocument(id)!;
        var text = await document.GetTextAsync(cancellation);
        if ((uint)request.Offset > (uint)text.Length) return [];

        var symbol = await SymbolFinder.FindSymbolAtPositionAsync(document, request.Offset, cancellation);
        if (symbol is IAliasSymbol alias) symbol = alias.Target;
        if (symbol is IMethodSymbol { ReducedFrom: { } original }) symbol = original;
        if (symbol is null) return [];

        symbol = symbol.OriginalDefinition;
        if (!symbol.Locations.Any(location => location.IsInSource))
            symbol = await SymbolFinder.FindSourceDefinitionAsync(symbol, solution, cancellation) ?? symbol;
        if (symbol is IMethodSymbol { PartialImplementationPart: { } implementation })
            symbol = implementation;

        return symbol.Locations
            .Where(location => location.IsInSource)
            .Select(location => location.GetLineSpan())
            .Where(span => span.IsValid && Path.IsPathFullyQualified(span.Path) && File.Exists(span.Path))
            .Select(span => new Definition(span.Path, span.StartLinePosition.Line, span.StartLinePosition.Character,
                span.EndLinePosition.Line, span.EndLinePosition.Character))
            .Distinct()
            .ToArray();
    }

    private async Task<(Solution Solution, DocumentId Id)> FindDocumentAsync(Request request, CancellationToken cancellation)
    {
        foreach (var path in request.Projects)
        {
            if (!workspaces.TryGetValue(path, out var workspace))
            {
                workspace = await LoadAsync(path, cancellation);
                workspaces.Add(path, workspace);
            }

            var solution = workspace?.CurrentSolution;
            if (solution?.GetDocumentIdsWithFilePath(request.File).FirstOrDefault() is { } id)
                return (solution, id);
        }

        // A loose file still has useful semantic information for declarations within that file.
        var buffer = request.Buffers.First(item => workspaces.Comparer.Equals(item.File, request.File));
        looseProject ??= CreateLooseProject();
        var document = looseProject.AddDocument(Path.GetFileName(buffer.File),
            SourceText.From(buffer.Text, Encoding.UTF8), filePath: buffer.File);
        return (document.Project.Solution, document.Id);
    }

    private static async Task<MSBuildWorkspace?> LoadAsync(string path, CancellationToken cancellation)
    {
        var workspace = MSBuildWorkspace.Create();
        workspace.RegisterWorkspaceFailedHandler(args =>
            Console.Error.WriteLine($"MSBuild [{path}] {args.Diagnostic.Kind}: {args.Diagnostic.Message}"));
        try
        {
            Console.Error.WriteLine($"Loading {path}");
            await workspace.OpenProjectAsync(path, cancellationToken: cancellation);
            return workspace;
        }
        catch (OperationCanceledException)
        {
            workspace.Dispose();
            throw;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"MSBuild [{path}]: {exception.Message}");
            workspace.Dispose();
            return null;
        }
    }

    private Project CreateLooseProject()
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetDirectoryName(path) == runtime)
            .Select(path => MetadataReference.CreateFromFile(path));
        return looseFiles.AddProject("Standalone VB.NET file", LanguageNames.VisualBasic)
            .WithCompilationOptions(new Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(references);
    }

    private void Clear()
    {
        foreach (var workspace in workspaces.Values) workspace?.Dispose();
        workspaces.Clear();
    }

    public void Dispose()
    {
        Clear();
        looseFiles.Dispose();
    }
}
