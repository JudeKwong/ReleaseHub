namespace ReleaseDeck.App;

/// <summary>
/// Only enabled by the explicit --ui-pipeline-test diagnostic switch. It lets the real WPF
/// orchestration run without a human clicking modal dialogs. Normal launches never set it.
/// </summary>
internal static class UiAutomation
{
    public static bool Enabled { get; set; }
    public static bool CleanupSelectAll { get; set; } = true;
    public static string? CleanupTestPath { get; set; }
}
