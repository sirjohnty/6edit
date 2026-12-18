using Microsoft.UI.Xaml;
using SixEdit.Infrastructure;

namespace SixEdit.Desktop;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource gameTrackingLifetime = new();
    private readonly List<LaunchedGameSession> launchedGames = [];
    private LaunchedGameSession? presenceGame;
    private DiscordPresence? discordPresence;
    private bool restoringPresenceToggle;

    private void ToggleDiscordPresence(object sender, RoutedEventArgs args)
    {
        if (!ready || restoringPresenceToggle) return;
        try
        {
            store.Save(store.Settings with { DiscordRichPresence = DiscordPresenceToggle.IsOn });
            RefreshDiscordPresence();
            SettingsNotice.Text = DiscordPresenceToggle.IsOn && !DiscordPresence.ValidApplicationId(store.Settings.DiscordApplicationId)
                ? "Discord Rich Presence needs the 6edit Discord application ID configured in 6edit.ini." : "";
        }
        catch (Exception ex)
        {
            restoringPresenceToggle = true;
            try { DiscordPresenceToggle.IsOn = store.Settings.DiscordRichPresence; }
            finally { restoringPresenceToggle = false; }
            SettingsNotice.Text = "Discord Rich Presence settings could not be saved. " + ex.Message;
        }
    }
    private void RefreshDiscordPresence()
    {
        bool enabled = store.Settings.DiscordRichPresence && DiscordPresence.ValidApplicationId(store.Settings.DiscordApplicationId);
        var game = enabled ? launchedGames.LastOrDefault() : null;
        if (enabled && discordPresence is not null && game == presenceGame) return;
        discordPresence?.Dispose(); discordPresence = null;
        presenceGame = game;
        if (!enabled) return;
        discordPresence = new();
        _ = discordPresence.RunAsync(store.Settings.DiscordApplicationId, game?.StartedAt);
    }
    private async Task TrackLaunchedGame(LaunchedGameSession game)
    {
        launchedGames.Add(game);
        RefreshDiscordPresence();
        try
        {
            while (await Task.Run(game.IsRunning, gameTrackingLifetime.Token))
                await Task.Delay(1000, gameTrackingLifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* Process access can change while a game exits. */ }
        finally
        {
            launchedGames.Remove(game);
            game.Dispose();
            if (!gameTrackingLifetime.IsCancellationRequested) RefreshDiscordPresence();
        }
    }
}
