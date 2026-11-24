using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BraveBackup.Extensions.TabManagerPlus;

/// <summary>
/// Writes saved windows in Tab Manager Plus's own sessions export format (<c>{"format":"tab-manager-plus-export","version":1,"kind":"sessions","sessions":[...]}</c>,
/// <c>src/popup/sessionsFile.ts</c> at the pinned revision), which its Options → Import reads. Nothing is written into a browser profile.
/// </summary>
public static class SavedWindowsExport
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>The extension's own file name for a sessions export, in local time: <c>tab-manager-plus-sessions-2030-01-02-03-04-05.json</c>.</summary>
    public static string FileName(DateTime local) => $"tab-manager-plus-sessions-{local:yyyy-MM-dd-HH-mm-ss}.json";

    /// <summary>
    /// Builds the export. Windows without tabs are left out because the extension's importer skips them too; <paramref name="skippedWithoutTabs"/>
    /// reports how many. Absent optional fields stay absent.
    /// </summary>
    public static byte[] Build(SavedWindowCollection data, out int exported, out int skippedWithoutTabs)
    {
        var windows = data.Windows.Where(window => window.Tabs.Length > 0).ToArray();
        exported = windows.Length; skippedWithoutTabs = data.Windows.Length - windows.Length;
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = "tab-manager-plus-export", version = 1, kind = "sessions",
            sessions = windows.Select(window => new
            {
                window.Id, window.Name, window.Color, window.Date, window.SessionStartTime, window.Updated,
                window.Order, window.CustomName, window.Incognito, windowsInfo = window.Geometry, window.Tabs
            })
        }, Options);
    }
}
