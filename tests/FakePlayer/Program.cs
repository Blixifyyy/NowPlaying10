// A silent "media player" for CI: registers a system media session (title, artist,
// album art, Playing) so the flyout's Now Playing panel has something to show.
// Runs until killed. Answers play/pause/next/previous by updating its state.
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var form = new Form { Text = "FakePlayer", ShowInTaskbar = false, WindowState = FormWindowState.Minimized };
        form.Load += async (_, _) =>
        {
            var smtc = SystemMediaTransportControlsInterop.GetForWindow(form.Handle);
            smtc.IsEnabled = smtc.IsPlayEnabled = smtc.IsPauseEnabled = smtc.IsNextEnabled = smtc.IsPreviousEnabled = true;
            smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
            int track = 1;
            var art = await StorageFile.GetFileFromPathAsync(Path.Combine(AppContext.BaseDirectory, "art.png"));

            void Update()
            {
                var d = smtc.DisplayUpdater;
                d.Type = MediaPlaybackType.Music;
                d.MusicProperties.Title = $"Test Track {track}: A Fairly Long Song Title That Should Truncate";
                d.MusicProperties.Artist = "The Continuous Integrators";
                d.MusicProperties.AlbumTitle = "Green Builds";
                d.Thumbnail = RandomAccessStreamReference.CreateFromFile(art);
                d.Update();
            }
            Update();

            smtc.ButtonPressed += (_, e) => form.BeginInvoke(() =>
            {
                switch (e.Button)
                {
                    case SystemMediaTransportControlsButton.Play: smtc.PlaybackStatus = MediaPlaybackStatus.Playing; break;
                    case SystemMediaTransportControlsButton.Pause: smtc.PlaybackStatus = MediaPlaybackStatus.Paused; break;
                    case SystemMediaTransportControlsButton.Next: track++; Update(); break;
                    case SystemMediaTransportControlsButton.Previous: track = Math.Max(1, track - 1); Update(); break;
                }
                Console.WriteLine($"FakePlayer: {e.Button}");
            });
        };
        Application.Run(form);
    }
}
