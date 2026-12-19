using System.Windows;
using System.Windows.Controls;
using MusicDeck.Services;
using K = DeckUpdates.SettingsKit;

namespace MusicDeck;

internal sealed partial class MainWindow
{
    /// <summary>The settings window (the same in every Deck app).</summary>
    public void ShowSettings(string? section = null) => K.Show(this, section,
        new DeckUpdates.SettingsSection("General", "\uE713", GeneralSettings),
        new DeckUpdates.SettingsSection("Music folder", "\uE8B7", FolderSettings),
        new DeckUpdates.SettingsSection("Sound", "\uE767", SoundSettings),
        new DeckUpdates.SettingsSection("Playback", "\uE768", PlaybackSettings),
        new DeckUpdates.SettingsSection("Phone", "\uE8EA", PhoneSettings),
        new DeckUpdates.SettingsSection("Streaming", "\uE93E", StreamSettings));

    private UIElement GeneralSettings()
    {
        var keys = new Grid();
        keys.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        keys.ColumnDefinitions.Add(new ColumnDefinition());
        var rows = new (string Key, string What)[]
        {
            ("Space", "Play / pause"), ("Ctrl + → / ←", "Next / previous song"), ("Ctrl + ↑ / ↓", "Volume"), ("Ctrl + F", "Search"),
            ("Ctrl + L", "Now playing and lyrics"), ("Ctrl + 1 … 7", "The pages"), ("Enter", "Play the song picked in a list"), ("Ctrl + Enter", "Stream: play the first result")
        };
        for (var i = 0; i < rows.Length; i++)
        {
            keys.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = new TextBlock { Text = rows[i].Key, FontSize = 13, Margin = new Thickness(0, 0, 0, 6) };
            var w = Ui.Muted(rows[i].What, 13, new Thickness(0, 0, 0, 6));
            Grid.SetRow(k, i);
            Grid.SetRow(w, i);
            Grid.SetColumn(w, 1);
            keys.Children.Add(k);
            keys.Children.Add(w);
        }
        return K.Stack(
            K.Heading("Starting MusicDeck", first: true),
            K.Switch("Start MusicDeck with Windows (in the tray)", "Closing the window keeps the music playing; the tray icon opens it again (middle-click plays/pauses). Exit is in the tray icon's menu.",
                App.StartsWithWindows, v => App.StartsWithWindows = v),
            K.Heading("Keys"),
            K.Card("Keyboard shortcuts", "The keyboard's media keys and Windows' volume pop-up control MusicDeck too.", keys),
            K.Card("Settings and play counts", Paths.Data));
    }

    private UIElement FolderSettings()
    {
        var s = Store.Current;
        var folder = new StackPanel();
        var path = Ui.Muted(s.MusicPath, 13);
        path.Foreground = Ui.R("Text");
        folder.Children.Add(path);
        var count = Library.Count;
        folder.Children.Add(Ui.Muted(Library.Scanning ? "Looking for songs…" : $"{Text.Songs(count)} found", 12.5, new Thickness(0, 4, 0, 10)));
        folder.Children.Add(Buttons(PlainButton("", "Change…", ChangeMusicFolder),
                                    PlainButton("", "Open", () => App.OpenFolder(Store.Current.MusicPath)),
                                    PlainButton("", "Look again", () => Task.Run(Library.Scan))));
        return K.Stack(K.Heading("Your songs", first: true), K.Card("Music folder",
            "MusicDeck plays the songs in this folder and its folders, and keeps playlists in its \"Playlists\" folder. New songs show up by themselves. " +
            "To have the same songs and playlists on the phone, sync this folder with the phone's Music folder in SyncDeck.", folder));
    }

    private UIElement SoundSettings() => K.Stack(K.Heading("Equalizer", first: true),
        K.Card("Equalizer", "Shape the sound: pick a preset or move the bands (it applies at once).", EqualizerPanel()));

    private UIElement PlaybackSettings()
    {
        var s = Store.Current;
        var measured = Ui.Muted("", 12.5, new Thickness(0, 4, 0, 0));
        void ShowMeasured()
        {
            var (done, total) = Loudness.Status;
            measured.Text = total == 0 ? "" : done >= total ? $"All {total} songs measured." : $"Measured {done} of {total} songs…";
        }
        ShowMeasured();
        Action onMeasured = () => measured.Dispatcher.BeginInvoke(ShowMeasured);
        Loudness.Changed += onMeasured;
        measured.Unloaded += (_, _) => Loudness.Changed -= onMeasured;
        measured.Margin = new Thickness(20, 0, 0, 8);
        return K.Stack(
            K.Heading("Between songs", first: true),
            K.Switch("No gap between songs (gapless)", "The next song is opened before the current one ends and follows on without a pause: live albums and DJ mixes play as one.",
                s.Gapless, v => Store.Update(x => x.Gapless = v)),
            K.Card("Crossfade", "The end of a song and the start of the next play together. Not between an album's tracks in order (live albums stay as they are).",
                Choice("", [("0", "Off"), ("2", "2 seconds"), ("4", "4 seconds"), ("6", "6 seconds"), ("8", "8 seconds"), ("12", "12 seconds")],
                    s.Crossfade.ToString(), v => Store.Update(x => x.Crossfade = int.Parse(v)), "Crossfade")),
            K.Switch("Volume levelling", "Every song about as loud as the others. Your own songs are measured once in the background, so each starts at the right volume straight away (the phone uses the same measurements); streams are levelled as they play.",
                s.Level, v => Store.Update(x => x.Level = v)),
            measured,
            K.Heading("What plays next"),
            K.Switch("Smarter shuffle", "Shuffle plays your favourites a bit more often, holds back songs you've heard in the last few days, and doesn't play the same artist twice in a row. Off: plain random.",
                s.SmartShuffle, v => Store.Update(x => x.SmartShuffle = v)),
            K.Switch("Radio when the queue runs out", "Keeps playing songs like the last one: YouTube's mix for it with streaming on (your own copies play when you have them), otherwise your songs by the same artist and genre. Right-click any song › Start radio.",
                s.Radio, v => Store.Update(x => x.Radio = v)),
            K.Card("Sleep timer", "The clock button in the player bar."),
            K.Heading("Lyrics"),
            K.Switch("Look up lyrics online", "For songs without lyrics in their tags or a .lrc file next to them: from LRCLIB (lrclib.net), a free lyrics site. Only the artist, title and length are sent; what it finds is kept on this PC.",
                s.LyricsOnline, v => Store.Update(x => x.LyricsOnline = v)));
    }

    private UIElement PhoneSettings()
    {
        var s = Store.Current;
        var link = new StackPanel();
        if (s.PhoneLink)
        {
            if (Link.Problem is { } problem) link.Children.Add(Ui.Muted("Couldn't start it: " + problem, 13, new Thickness(0, 10, 0, 0)));
            else
            {
                var addresses = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(a => a.Address)
                    .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a) && Link.IsHomeNetwork(a))
                    .Select(a => a.ToString()).Distinct().ToList();
                var code = new TextBlock { Text = Link.Code(), FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Accent"), Margin = new Thickness(0, 12, 0, 0) };
                link.Children.Add(code);
                link.Children.Add(Ui.Muted("To pair a phone: in MusicDeck on the phone, tap the devices button (next to the song playing), pick Connect to a PC, then this PC, and type this code (good for ten minutes)." +
                    (addresses.Count > 0 ? $" If the phone doesn't find the PC, type its address: {string.Join(" or ", addresses)}." : ""), 12.5, new Thickness(0, 4, 0, 0)));
            }
            foreach (var phone in s.PairedPhones)
            {
                var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
                var forget = PlainButton("", "Unpair", () => { Store.Update(x => x.PairedPhones = x.PairedPhones.Where(p => p.TokenHash != phone.TokenHash).ToList()); Remote.Forget(phone.Name); K.Refresh(); });
                DockPanel.SetDock(forget, Dock.Right);
                row.Children.Add(forget);
                row.Children.Add(new TextBlock { Text = "Paired: " + phone.Name, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
                link.Children.Add(row);
            }
        }
        var page = K.Stack(K.Heading("Phone link", first: true), K.Switch("Play on the phone or the PC",
            "Like Spotify's devices: the devices button next to the volume moves the music between this PC and your phone mid-song, and the controls on either one then run the device that's playing. Home network only; Windows may ask once to let MusicDeck through its firewall (allow it on private networks).",
            s.PhoneLink, v => { Store.Update(x => x.PhoneLink = v); K.Refresh(); }));
        if (s.PhoneLink) page.Children.Add(K.Card("Pairing", null, link));
        return page;
    }

    private UIElement StreamSettings()
    {
        var s = Store.Current;
        var stream = new StackPanel();
        if (Streaming.Ready)
        {
            stream.Children.Add(Ui.Muted("On. yt-dlp is kept up to date by itself (checked once a day when MusicDeck starts).", 13));
            stream.Children.Add(Choice("Search on", StreamSources, s.SearchSource, v => Store.Update(x => x.SearchSource = v)));
            stream.Children.Add(Choice("Streaming quality", [("saver", "Data saver (about 60 kbps)"), ("normal", "Normal (AAC, 128 kbps)"), ("best", "Best (Opus, about 130 kbps: the cleanest YouTube has)")],
                s.StreamQuality, v => Store.Update(x => x.StreamQuality = v)));
            stream.Children.Add(Choice("Download quality", [("best", "Best (Opus, about 130 kbps: the cleanest YouTube has, .opus files)"), ("normal", "Normal (AAC, 128 kbps, .m4a files)"), ("small", "Smaller files (AAC, about 50 kbps)")],
                s.DownloadQuality, v => Store.Update(x => x.DownloadQuality = v)));
            stream.Children.Add(Ui.Muted("Right-click streamed songs › Download saves them to Music\\Downloads (.opus or .m4a, with title, artist and cover). Playlists with them then play the files, also offline, and SyncDeck brings them to the phone.", 12.5, new Thickness(0, 8, 0, 0)));
            var off = PlainButton("", "Turn streaming off", () =>
            {
                if (!Dialog.Confirm(K.Open ?? this, "Turn streaming off?", "yt-dlp is removed from this PC. Streamed songs in playlists stay there and play again when you turn it back on.", "Turn off")) return;
                try
                {
                    var dir = Paths.Tools;
                    foreach (var d in System.IO.Directory.GetDirectories(dir)) System.IO.Directory.Delete(d, true);
                    foreach (var f in System.IO.Directory.GetFiles(dir)) System.IO.File.Delete(f);
                }
                catch (Exception e) { Log.Write(e, "Remove yt-dlp"); }
                Store.Update(x => x.StreamingOn = false);
                K.Refresh();
            });
            off.Margin = new Thickness(0, 10, 0, 0);
            off.HorizontalAlignment = HorizontalAlignment.Left;
            stream.Children.Add(off);
        }
        else
        {
            var on = PlainButton("", "Set it up on the Stream page", () => Go("Stream"));
            on.HorizontalAlignment = HorizontalAlignment.Left;
            stream.Children.Add(on);
        }
        return K.Stack(K.Heading("Streaming", first: true), K.Card("YouTube, SoundCloud and Bandcamp",
            "Search and play songs from YouTube, SoundCloud and Bandcamp without saving them, and play Spotify playlists from your own songs or YouTube.", stream));
    }

    private UIElement EqualizerPanel()
    {
        var s = Store.Current;
        var panel = new StackPanel();
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var onSwitch = Ui.Switch("On", s.EqOn, v => Store.Update(x => x.EqOn = v));
        onSwitch.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(onSwitch);
        var presets = new ComboBox { Width = 200, Margin = new Thickness(20, 0, 0, 0) };
        foreach (var name in Equalizer.Presets.Keys) presets.Items.Add(name);
        presets.Items.Add("Custom");
        presets.SelectedItem = Equalizer.Presets.ContainsKey(s.EqPreset) ? s.EqPreset : "Custom";
        Ui.AutomationName(presets, "Equalizer preset");
        top.Children.Add(presets);
        panel.Children.Add(top);

        var sliders = new List<(Slider Slider, TextBlock Value)>();
        var bands = new Grid();
        bands.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        bands.ColumnDefinitions.Add(new ColumnDefinition());
        bands.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        var settingPreset = false;
        for (var i = 0; i < Equalizer.Bands.Length; i++)
        {
            bands.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = Ui.Muted(Equalizer.BandName(i) + " Hz", 12.5);
            label.VerticalAlignment = VerticalAlignment.Center;
            var slider = new Slider { Minimum = -Equalizer.MaxDb, Maximum = Equalizer.MaxDb, Value = s.Eq.ElementAtOrDefault(i), SmallChange = 0.5, LargeChange = 2, Margin = new Thickness(0, 2, 0, 2) };
            Ui.AutomationName(slider, Equalizer.BandName(i) + " Hz");
            var value = Ui.Muted("", 12.5);
            value.VerticalAlignment = VerticalAlignment.Center;
            value.TextAlignment = TextAlignment.Right;
            void ShowValue() => value.Text = $"{slider.Value:+0.0;-0.0;0} dB";
            ShowValue();
            var band = i;
            slider.ValueChanged += (_, _) =>
            {
                ShowValue();
                if (settingPreset) return;
                var gains = sliders.Select(x => Math.Round(x.Slider.Value * 2) / 2).ToArray();
                Store.Update(x => { x.Eq = gains; x.EqPreset = "Custom"; x.EqOn = true; });
                onSwitch.IsChecked = true;
                presets.SelectedItem = "Custom";
            };
            sliders.Add((slider, value));
            Grid.SetRow(label, i);
            Grid.SetRow(slider, i);
            Grid.SetColumn(slider, 1);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 2);
            bands.Children.Add(label);
            bands.Children.Add(slider);
            bands.Children.Add(value);
        }
        presets.SelectionChanged += (_, _) =>
        {
            if (presets.SelectedItem is not string name || !Equalizer.Presets.TryGetValue(name, out var gains)) return;
            settingPreset = true;
            for (var i = 0; i < sliders.Count; i++) sliders[i].Slider.Value = gains[i];
            settingPreset = false;
            Store.Update(x => { x.Eq = [.. gains]; x.EqPreset = name; x.EqOn = name != "Flat" || x.EqOn; });
            if (name != "Flat") onSwitch.IsChecked = true;
        };
        panel.Children.Add(bands);
        return panel;
    }

    private void ChangeMusicFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Where your songs are" };
        if (System.IO.Directory.Exists(Store.Current.MusicPath)) dialog.InitialDirectory = Store.Current.MusicPath;
        if (dialog.ShowDialog(K.Open ?? this) != true) return;
        var chosen = dialog.FolderName;
        var root = System.IO.Path.GetPathRoot(chosen);
        if (string.Equals(chosen.TrimEnd('\\'), root?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(chosen, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
        {
            Dialog.Tell(K.Open ?? this, "Pick a smaller folder", "A whole drive or your user folder would take very long to look through: pick the folder your music is in.");
            return;
        }
        Store.Update(x => x.MusicFolder = chosen);
        Library.Watch();
        Playlists.Watch();
        Task.Run(Library.Scan);
        Redraw();
        K.Refresh();
    }

    /// <summary>A labelled drop-down of (value, text) choices.</summary>
    private static FrameworkElement Choice(string label, (string Value, string Text)[] options, string current, Action<string> set, string? name = null)
    {
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (label.Length > 0)
        {
            var text = new TextBlock { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.R("Text") };
            DockPanel.SetDock(text, Dock.Left);
            row.Children.Add(text);
        }
        var box = new ComboBox { MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var o in options) box.Items.Add(new ComboBoxItem { Content = o.Text, Tag = o.Value });
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current) ?? box.Items[0];
        Ui.AutomationName(box, name ?? label);
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: string v }) set(v); };
        row.Children.Add(box);
        return row;
    }
}
