using ReleaseDeck.Core;

if (args.Length > 0 && args[0].Equals("scan", StringComparison.OrdinalIgnoreCase))
{
    var root = args.Length > 1 ? args[1] : @"E:\MyFiles\Program";
    var config = new AppConfig();
    config.ScanRoots.Add(root);
    config.Normalize();
    var catalog = await new ProjectScanner().ScanAsync(config);
    foreach (var p in catalog.Projects)
    {
        Console.WriteLine($"{p.Name,-22} {p.Version.Adopted?.ToString() ?? "(未判定)",-14} {p.Version.Confidence,-13} localStable={p.LatestLocalStable?.ToString() ?? "-",-12} dirty={p.GitDirty?.ToString() ?? "-",-5} git={p.RepositoryRoot ?? "-"}");
        Console.WriteLine("    root: " + p.ProjectRoot);
        foreach (var note in p.Version.Notes.Take(3)) Console.WriteLine("    note: " + note);
    }
    Console.WriteLine($"count={catalog.Projects.Count} warnings={catalog.Warnings.Count}");
    foreach (var warning in catalog.Warnings) Console.WriteLine("WARN: " + warning);
    return 0;
}

return await ReleaseDeck.Checks.TestRunner.RunAsync();
