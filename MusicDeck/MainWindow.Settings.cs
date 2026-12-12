using System.Windows;
using System.Windows.Controls;
using MusicDeck.Services;

namespace MusicDeck;

internal sealed partial class MainWindow
{
    private UIElement SettingsPage()
    {
        var s = Store.Current;
        var page = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };

        // the music folder
        var folder = new StackPanel();
        var path = Ui.Muted(s.MusicPath, 13);
        path.Foreground = Ui.R("Text");
        folder.Children.Add(path);
        var count = Library.Count;
        folder.Children.Add(Ui.Muted(Library.Scanning ? "Looking for songs…" : $"{Text.Songs(count)} found", 12.5, new Thickness(0, 4, 0, 10)));
        folder.Children.Add(Buttons(PlainButton("", "Change…", ChangeMusicFolder),
                                    PlainButton("", "Open", () => App.OpenFolder(Store.Current.MusicPath)),
                                    PlainButton("", "Look again", () => Task.Run(Library.Scan))));
        page.Children.Add(Ui.Card("Music folder",
            "MusicDeck plays the songs in this folder and its folders, and keeps playlists in its \"Playlists\" folder. New songs show up by themselves. " +
            "To have the same songs and playlists on the phone, sync this folder with the phone's Music folder in SyncDeck.", folder));

        // the equalizer
        page.Children.Add(Ui.Card("Equalizer", "Shape the sound: pick a preset or move the bands (it applies at once).", EqualizerPanel()));

        // playback
        var playback = new StackPanel();
        playback.Children.Add(Ui.Switch("No gap between songs (gapless)", s.Gapless, v => Store.Update(x => x.Gapless = v)));
        playback.Children.Add(Ui.Muted("The next song is opened before the current one ends and follows on without a pause: live albums and DJ mixes play as one.", 12.5, new Thickness(0, 6, 0, 0)));
        playback.Children.Add(Choice("Crossfade", [("0", "Off"), ("2", "2 seconds"), ("4", "4 seconds"), ("6", "6 seconds"), ("8", "8 seconds"), ("12", "12 seconds")],
            s.Crossfade.ToString(), v => Store.Update(x => x.Crossfade = int.Parse(v))));
        playback.Children.Add(Ui.Muted("The end of a song and the start of the next play together. Not between an album's tracks in order (live albums stay as they are).", 12.5, new Thickness(0, 6, 0, 0)));
        var level = Ui.Switch("Volume levelling", s.Level, v => Store.Update(x => x.Level = v));
        level.Margin = new Thickness(0, 14, 0, 0);
        playback.Children.Add(level);
        playback.Children.Add(Ui.Muted("Every song about as loud as the others. Your own songs are measured once in the background, so each starts at the right volume straight away (the phone uses the same measurements); streams are levelled as they play.", 12.5, new Thickness(0, 6, 0, 0)));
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
        playback.Children.Add(measured);
        var smart = Ui.Switch("Smarter shuffle", s.SmartShuffle, v => Store.Update(x => x.SmartShuffle = v));
        smart.Margin = new Thickness(0, 14, 0, 0);
        playback.Children.Add(smart);
        playback.Children.Add(Ui.Muted("Shuffle plays your favourites a bit more often, holds back songs you've heard in the last few days, and doesn't play the same artist twice in a row. Off: plain random.", 12.5, new Thickness(0, 6, 0, 0)));
        var radio = Ui.Switch("Radio when the queue runs out", s.Radio, v => Store.Update(x => x.Radio = v));
        radio.Margin = new Thickness(0, 14, 0, 0);
        playback.Children.Add(radio);
        playback.Children.Add(Ui.Muted("Keeps playing songs like the last one: YouTube's mix for it with streaming on (your own copies play when you have them), otherwise your songs by the same artist and genre. Right-click any song › Start radio.", 12.5, new Thickness(0, 6, 0, 0)));
        page.Children.Add(Ui.Card("Playback", "The sleep timer is the clock button in the player bar.", playback));
        var lyricsOnline = Ui.Switch("Look up lyrics online", s.LyricsOnline, v => Store.Update(x => x.LyricsOnline = v));
        page.Children.Add(Ui.Card("Lyrics", "For songs without lyrics in their tags or a .lrc file next to them: from LRCLIB (lrclib.net), a free lyrics site. Only the artist, title and length are sent; what it finds is kept on this PC.", lyricsOnline));

        // the phone link
        var link = new StackPanel();
        link.Children.Add(Ui.Switch("Let the phone see and control the music here", s.PhoneLink, v => Store.Update(x => x.PhoneLink = v)));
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
                link.Children.Add(Ui.Muted("To pair a phone: in MusicDeck on the phone, ⋮ › PC remote, pick this PC and type this code (good for ten minutes)." +
                    (addresses.Count > 0 ? $" If the phone doesn't find the PC, type its address: {string.Join(" or ", addresses)}." : ""), 12.5, new Thickness(0, 4, 0, 0)));
            }
            foreach (var phone in s.PairedPhones)
            {
                var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
                var forget = PlainButton("", "Unpair", () => { Store.Update(x => x.PairedPhones = x.PairedPhones.Where(p => p.TokenHash != phone.TokenHash).ToList()); Redraw(); });
                DockPanel.SetDock(forget, Dock.Right);
                row.Children.Add(forget);
                row.Children.Add(new TextBlock { Text = "Paired: " + phone.Name, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
                link.Children.Add(row);
            }
        }
        page.Children.Add(Ui.Card("Phone link", "The phone shows what's playing here and works as a remote, and the music can move between the PC and the phone mid-song. Home network only; Windows may ask once to let MusicDeck through its firewall (allow it on private networks).", link));

        // streaming
        var stream = new StackPanel();
        if (Streaming.Ready)
        {
            stream.Children.Add(Ui.Muted("On. yt-dlp is kept up to date by itself (checked once a day when MusicDeck starts).", 13));
            stream.Children.Add(Choice("Search on", StreamSources, s.SearchSource, v => Store.Update(x => x.SearchSource = v)));
            stream.Children.Add(Choice("Streaming quality", [("saver", "Data saver (about 60 kbps)"), ("normal", "Normal (AAC, 128 kbps)"), ("best", "Best (Opus, about 130 kbps: the cleanest YouTube has)")],
                s.StreamQuality, v => Store.Update(x => x.StreamQuality = v)));
            stream.Children.Add(Choice("Download quality", [("normal", "Normal (AAC, 128 kbps, about 1 MB a minute)"), ("small", "Smaller files (AAC, about 50 kbps)")],
                s.DownloadQuality, v => Store.Update(x => x.DownloadQuality = v)));
            stream.Children.Add(Ui.Muted("Right-click streamed songs › Download saves them to Music\\Downloads (.m4a, with title, artist and cover). Playlists with them then play the files, also offline, and SyncDeck brings them to the phone.", 12.5, new Thickness(0, 8, 0, 0)));
            var off = PlainButton("", "Turn streaming off", () =>
            {
                if (!Dialog.Confirm(this, "Turn streaming off?", "yt-dlp is removed from this PC. Streamed songs in playlists stay there and play again when you turn it back on.", "Turn off")) return;
                try
                {
                    var dir = Paths.Tools;
                    foreach (var d in System.IO.Directory.GetDirectories(dir)) System.IO.Directory.Delete(d, true);
                    foreach (var f in System.IO.Directory.GetFiles(dir)) System.IO.File.Delete(f);
                }
                catch (Exception e) { Log.Write(e, "Remove yt-dlp"); }
                Store.Update(x => x.StreamingOn = false);
                Redraw();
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
        page.Children.Add(Ui.Card("Streaming", "Search and play songs from YouTube, SoundCloud and Bandcamp without saving them, and play Spotify playlists from your own songs or YouTube.", stream));

        // this PC
        var pc = new StackPanel();
        pc.Children.Add(Ui.Switch("Start MusicDeck with Windows (in the tray)", App.StartsWithWindows, v => App.StartsWithWindows = v));
        pc.Children.Add(Ui.Muted("Closing the window keeps the music playing; the tray icon opens it again (middle-click plays/pauses). Exit is in the tray icon's menu.", 12.5, new Thickness(0, 8, 0, 0)));
        page.Children.Add(Ui.Card("Updates", "New versions of MusicDeck, from its GitHub page.", DeckUpdates.UpdatesPanel.Create(this)));
        page.Children.Add(Ui.Card("This PC", "The keyboard's media keys and Windows' volume pop-up control MusicDeck too.", pc));

        // keys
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
        page.Children.Add(Ui.Card("Keys", "", keys));
        page.Children.Add(Ui.Muted("Settings and play counts: " + Paths.Data, 11.5, new Thickness(4, 0, 0, 0)));
        return CenteredPage("Settings", page);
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
        if (dialog.ShowDialog(this) != true) return;
        var chosen = dialog.FolderName;
        var root = System.IO.Path.GetPathRoot(chosen);
        if (string.Equals(chosen.TrimEnd('\\'), root?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(chosen, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
        {
            Dialog.Tell(this, "Pick a smaller folder", "A whole drive or your user folder would take very long to look through: pick the folder your music is in.");
            return;
        }
        Store.Update(x => x.MusicFolder = chosen);
        Library.Watch();
        Playlists.Watch();
        Task.Run(Library.Scan);
        Redraw();
    }

    /// <summary>A labelled drop-down of (value, text) choices.</summary>
    private static FrameworkElement Choice(string label, (string Value, string Text)[] options, string current, Action<string> set)
    {
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var text = new TextBlock { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.R("Text") };
        DockPanel.SetDock(text, Dock.Left);
        row.Children.Add(text);
        var box = new ComboBox { MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var o in options) box.Items.Add(new ComboBoxItem { Content = o.Text, Tag = o.Value });
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current) ?? box.Items[0];
        Ui.AutomationName(box, label);
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: string v }) set(v); };
        row.Children.Add(box);
        return row;
    }
}
