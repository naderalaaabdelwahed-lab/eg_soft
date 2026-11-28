using System;
using System.IO;
using System.Text.Json;

namespace EGPOS.Desktop.Pages;

public static class HallSettings
{
    private sealed class SettingsData
    {
        public int TableCount { get; set; } = 12;
    }

    private static readonly string SettingsDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EGPOS");
    private static readonly string SettingsPath = Path.Combine(SettingsDirectory, "hall-settings.json");

    public static int TableCount { get; private set; } = LoadTableCount();

    public static void SaveTableCount(int count)
    {
        if (count < 1 || count > 100)
            throw new ArgumentOutOfRangeException(nameof(count));

        Directory.CreateDirectory(SettingsDirectory);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new SettingsData { TableCount = count }));
        TableCount = count;
    }

    private static int LoadTableCount()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return 12;

            var data = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(SettingsPath));
            return data?.TableCount is >= 1 and <= 100 ? data.TableCount : 12;
        }
        catch
        {
            return 12;
        }
    }
}