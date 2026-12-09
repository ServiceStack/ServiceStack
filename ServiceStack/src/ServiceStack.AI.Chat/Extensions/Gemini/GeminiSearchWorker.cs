using Microsoft.Extensions.Logging;
using ServiceStack.Text;

namespace ServiceStack.AI;

/// <summary>Durably drains local Search work; desired/completed hashes make restarts idempotent.</summary>
public class GeminiSearchWorker
{
    readonly int maxRetries = int.TryParse(Environment.GetEnvironmentVariable("GEMINI_SEARCH_MAX_RETRIES"), out var retries)
        ? Math.Max(1, retries) : 3;
    readonly ExtensionContext ctx;
    readonly GeminiDb db;
    readonly object syncRoot = new();
    CancellationTokenSource? cts;
    Task runTask=Task.CompletedTask;
    bool stopped;
    bool restartRequested, cancelRequested;
    long total, done, failed;
    DateTime? startedAt;
    public bool Running { get; private set; }

    public GeminiSearchWorker(ExtensionContext ctx, GeminiDb db) { this.ctx = ctx; this.db = db; }

    public JsonObject Status()
    {
        lock (syncRoot) return new JsonObject
        {
            ["total"] = total, ["done"] = done, ["failed"] = failed,
            ["startedAt"] = startedAt == null ? null : ChatDb.ToDateString(startedAt.Value),
            ["running"] = Running, ["cancelled"] = cancelRequested,
        };
    }

    public void Start()
    {
        lock (syncRoot)
        {
            if(stopped)return;
            restartRequested = true; cancelRequested = false;
            if (Running) return;
            Running = true; total = done = failed = 0; startedAt = DateTime.UtcNow;
            var source = cts = new CancellationTokenSource();
            runTask=Task.Run(() => RunAsync(source));
        }
    }

    public void Cancel() { lock (syncRoot) cancelRequested = true; }
    public void Stop() { lock (syncRoot) { stopped=true;restartRequested=false;cts?.Cancel(); } }
    public async Task StopAsync(CancellationToken token=default) {
        Task task;lock(syncRoot){stopped=true;restartRequested=false;cts?.Cancel();task=runTask;}
        await task.WaitAsync(token).ConfigAwait();
    }

    async Task RunAsync(CancellationTokenSource source)
    {
        var completed = new HashSet<(long Id, string Hash)>(); var token = source.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                lock (syncRoot) { if (cancelRequested) break; restartRequested = false; }
                List<ChatDocument> rows;
                try { rows = db.GetSearchCandidates(100, maxRetries).Where(x => !completed.Contains((x.Id, GeminiSearch.DesiredHash(x)))).ToList(); }
                catch (Exception e)
                {
                    ctx.Log.LogError(e, "Gemini SearchWorker failed reading its queue; retrying");
                    await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigAwait(); continue;
                }
                if (rows.Count == 0)
                {
                    lock (syncRoot) { if (restartRequested) continue; Running = false; if (ReferenceEquals(cts, source)) cts = null; break; }
                }
                lock (syncRoot) total += rows.Count;
                foreach (var doc in rows)
                {
                    completed.Add((doc.Id, GeminiSearch.DesiredHash(doc)));
                    try { await IndexDocumentAsync(doc, token).ConfigAwait(); lock (syncRoot) done++; }
                    catch (Exception e)
                    {
                        if (e is OperationCanceledException && token.IsCancellationRequested) throw;
                        var attempts = (doc.SearchRetries ?? 0) + 1;
                        ctx.Log.LogError(e, "Failed indexing document {DocumentId} for Search (attempt {Attempt}/{MaxRetries})",
                            doc.Id, attempts, maxRetries);
                        if (attempts >= maxRetries) db.RemoveSearchDocument(doc.Id);
                        db.UpdateSearchError(doc.Id, ChatJson.ToErrorMessage(e), attempts);
                        lock (syncRoot) failed++;
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { ctx.Log.LogError(e, "Gemini SearchWorker failed"); }
        finally
        {
            lock (syncRoot) { if (ReferenceEquals(cts, source)) { Running = false; restartRequested = false; cts = null; } }
            source.Dispose();
        }
    }

    async Task IndexDocumentAsync(ChatDocument doc, CancellationToken token)
    {
        var desired = GeminiSearch.DesiredHash(doc);
        db.MarkSearchStarted(doc.Id);
        if (doc.Url == null || !doc.Url.StartsWith(GeminiExtension.CacheUrlBase, StringComparison.Ordinal))
            throw new InvalidOperationException("Document has no local cached content");
        var path = ctx.AppData.TryGetCacheUrlPath(doc.Url[GeminiExtension.CacheUrlBase.Length..])
            ?? throw new InvalidOperationException("Document has an invalid cache url");
        if (!File.Exists(path)) throw new FileNotFoundException("Cached document content is missing", path);
        var bytes = await File.ReadAllBytesAsync(path, token).ConfigAwait();
        var filename = doc.Filename ?? doc.SourceKey ?? doc.DisplayName ?? "document.txt";
        var extracted = GeminiIngest.Extract(bytes, filename, new JsonObject { ["minWords"] = 0 });
        if (extracted.Skip != null)
        {
            db.ReplaceSearchSections(doc, [], desired);
            db.UpdateSearchError(doc.Id, $"Not locally searchable: {extracted.Skip}");
            return;
        }
        db.ReplaceSearchSections(doc, GeminiSearch.SplitSections(extracted.Text, doc,
            documentTitle: extracted.Frontmatter.GetString("title")), desired);
    }
}
