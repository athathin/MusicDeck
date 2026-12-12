using System.Windows;
using System.Windows.Controls;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>How fast a song plays (0.5× to 2×), with its pitch kept or going with the speed (a slowed or sped-up version).</summary>
internal static class SpeedEditor
{
    public static string Show(double speed) => speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";

    /// <summary>"0.85× slowed", "1.2× sped up, same pitch"…</summary>
    public static string Describe(Trim t) =>
        Show(t.Speed) + (t.KeepPitch ? " speed, same pitch" : t.Speed < 1 ? " slowed" : " sped up");

    public static void Open(Window owner, Song song)
    {
        var trim = Trims.For(song);
        var playing = Player.Current?.Id == song.Id;
        var w = new Window { SizeToContent = SizeToContent.WidthAndHeight };
        var panel = new StackPanel { Width = 380 };
        panel.Children.Add(Ui.Heading("Speed of " + song.Title));
        panel.Children.Add(Ui.Muted("Play it slower or faster, on this PC and on the phone. Its lyrics keep up." + (playing ? " You hear the change as you move the slider." : ""),
            margin: new Thickness(0, 8, 0, 14)));
        var value = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Accent"), Margin = new Thickness(0, 0, 0, 4) };
        var slider = new Slider { Minimum = 0.5, Maximum = 2, Value = trim?.Speed ?? 1, TickFrequency = 0.05, IsSnapToTickEnabled = true, SmallChange = 0.05, LargeChange = 0.1 };
        Ui.AutomationName(slider, "Speed");
        panel.Children.Add(value);
        panel.Children.Add(slider);
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 14) };
        foreach (var p in new[] { 0.8, 0.9, 1.0, 1.1, 1.25 })
        {
            var b = new Button { Content = Show(p), Margin = new Thickness(0, 0, 6, 0), MinWidth = 52 };
            b.Click += (_, _) => slider.Value = p;
            presets.Children.Add(b);
        }
        panel.Children.Add(presets);
        var keep = new CheckBox { Content = "Keep its pitch", IsChecked = trim?.KeepPitch ?? false };
        panel.Children.Add(keep);
        panel.Children.Add(Ui.Muted("Off: the pitch goes with the speed, the way slowed and sped-up versions sound.", 11.5, new Thickness(24, 2, 0, 14)));

        var before = (trim?.Speed ?? 1, trim?.KeepPitch ?? true);
        void Update()
        {
            value.Text = Show(slider.Value) + (Math.Abs(slider.Value - 1) < 0.001 ? " (as it is)" : "");
            if (playing) Player.PreviewSpeed(slider.Value, keep.IsChecked == true);
        }
        slider.ValueChanged += (_, _) => Update();
        keep.Checked += (_, _) => Update();
        keep.Unchecked += (_, _) => Update();
        Update();

        var (buttons, ok, _) = Dialog.Buttons("Save", "Cancel");
        ok.Click += (_, _) =>
        {
            Trims.SetSpeed(song, slider.Value, keep.IsChecked == true);
            w.DialogResult = true;
        };
        panel.Children.Add(buttons);
        Dialog.Card(w, owner, "Speed", panel);
        w.Loaded += (_, _) => slider.Focus();
        var saved = w.ShowDialog() == true;
        if (playing && !saved) Player.PreviewSpeed(before.Item1, before.Item2);
        Player.TrimChanged(song);
    }
}
