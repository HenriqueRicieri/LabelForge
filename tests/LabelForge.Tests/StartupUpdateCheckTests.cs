using LabelForge.Core.Settings;

namespace LabelForge.Tests;

public sealed class StartupUpdateCheckTests
{
    [Fact]
    public void ShouldCheckForUpdatesAtStartup_HonorsOptOutAnd24HourCooldown()
    {
        DateTimeOffset t0 = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        var defaults = new UserSettings();
        Assert.True(defaults.CheckForUpdatesOnStartup);
        Assert.True(defaults.ShouldCheckForUpdatesAtStartup(t0));

        UserSettings checkedNow = defaults with { LastUpdateCheckUtc = t0 };
        Assert.False(checkedNow.ShouldCheckForUpdatesAtStartup(t0.AddHours(23).AddMinutes(59)));
        Assert.True(checkedNow.ShouldCheckForUpdatesAtStartup(t0.AddHours(24)));

        UserSettings optedOut = defaults with { CheckForUpdatesOnStartup = false };
        Assert.False(optedOut.ShouldCheckForUpdatesAtStartup(t0.AddDays(30)));
    }

    [Fact]
    public void UserSettingsStore_RoundTripsStartupUpdateSettings()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lf-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new UserSettingsStore(path);
            DateTimeOffset ts = new(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);
            UserSettings saved = new()
            {
                CheckForUpdatesOnStartup = false,
                LastUpdateCheckUtc = ts,
            };

            Assert.Null(store.Save(saved));
            UserSettings loaded = store.Load();
            Assert.False(loaded.CheckForUpdatesOnStartup);
            Assert.Equal(ts, loaded.LastUpdateCheckUtc);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
