using AnimeStudio;

internal static class LiveCatalogChecks
{
    internal static void Run(Game game, string folder)
    {
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        using var catalog = new FolderAssetCatalog(game);
        using var first = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var worker = Task.Run(() => catalog.Build(folder, false, CancellationToken.None, new Reporter(p =>
        {
            if (p.CompletedFiles == 1) { first.Set(); if (!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException(); }
        })));
        try
        {
            Check(first.Wait(TimeSpan.FromSeconds(15)), "Scanner published first file");
            Check(catalog.IsBuilding && !catalog.IsComplete && catalog.Count == 1, "Partial catalog available before completion");
            var entry = catalog.Read(0);
            Check(catalog.TryGetSource(entry.SerializedFileName, out var source, out _) && source == entry.Source, "Partial row and CAB committed together");
            catalog.Filter(entry.Name, entry.Type, CancellationToken.None);
            catalog.Sort(CatalogSortColumn.Name, false, CancellationToken.None);
            Check(catalog.Count == 1 && catalog.Read(0) == entry, "Search/sort work on committed partial rows");
            // Queue the preview while the first file still owns the parser. It
            // must acquire at the next file boundary, then prevent further parsing.
            var pause = FolderAssetCatalog.PauseScanningAsync();
            resume.Set();
            Check(pause.Wait(TimeSpan.FromSeconds(15)), "Preview receives parser lease at file boundary");
            using (pause.Result)
            {
                Check(!worker.IsCompleted && catalog.TotalCount == 1, "Scan pauses while preview owns parser state");
                using var session = new CatalogAssetSession(catalog);
                Check(session.Load(entry) is TextAsset, "Lazy preview works before full scan completes");
                var offsets = Enumerable.Range(0, catalog.Count).Select(i => catalog.Read(i).Index).ToArray();
                Check(offsets.SequenceEqual(new[] { 0 }), "Partial selection identity stable during preview");
            }
            Check(worker.Wait(TimeSpan.FromSeconds(15)), "Scanner resumes after preview");
            worker.GetAwaiter().GetResult();
            Check(!catalog.IsBuilding && catalog.IsComplete && catalog.TotalCount == 3, "All completed rows published");
            Check(catalog.Count == 1 && catalog.Read(0) == entry, "Filtered/sorted partial snapshot remains stable as files arrive");
            catalog.Filter("", null, CancellationToken.None);
            Check(catalog.Count == 3 && Enumerable.Range(0, 3).Select(i => catalog.Read(i).Index).Order().SequenceEqual(Enumerable.Range(0, 3)),
                "Refreshing snapshot includes new files with contiguous stable IDs");
        }
        finally { resume.Set(); worker.GetAwaiter().GetResult(); }

        using var stopped = new FolderAssetCatalog(game);
        using var stop = new CancellationTokenSource();
        try
        {
            stopped.Build(folder, false, stop.Token, new Reporter(p => stop.Cancel()));
            throw new Exception("Expected cancellation");
        }
        catch (OperationCanceledException) { }
        Check(!stopped.IsBuilding && !stopped.IsComplete && stopped.Count == 1, "Cancel preserves usable partial list");
        using var preview = new CatalogAssetSession(stopped);
        Check(preview.Load(stopped.Read(0)) is TextAsset, "Canceled catalog remains previewable");
        Console.WriteLine("PASS: live partial rows/CABs, search/sort snapshots, parser handoff, preview-before-completion, stable identities, resume and canceled-list preview");
    }

    private sealed class Reporter(Action<CatalogProgress> callback) : IProgress<CatalogProgress>
    { public void Report(CatalogProgress value) => callback(value); }
}
