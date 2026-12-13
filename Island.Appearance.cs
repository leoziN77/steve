using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using System.Windows.Threading;

namespace Steve;

public partial class Island
{
    internal static readonly (string Name, Color Color)[] AccentThemes =
    [
        ("Roxo", Color.FromRgb(177, 133, 255)),
        ("Azul", Color.FromRgb(83, 157, 255)),
        ("Verde", Color.FromRgb(77, 201, 147)),
        ("Vermelho", Color.FromRgb(240, 104, 112)),
        ("Amarelo", Color.FromRgb(236, 192, 81))
    ];

    private readonly DispatcherTimer collapseTimer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private long? outsideSince;
    private bool mouseDown;
    private string? appliedAccent;

    private void ApplyAccent()
    {
        var theme = Array.Find(AccentThemes, item => item.Name == Options.AccentTheme);
        if (theme.Name is null)
            theme = AccentThemes[0];
        if (appliedAccent == theme.Name)
            return;
        appliedAccent = theme.Name;
        var color = theme.Color;
        Color Tint(byte baseline, double strength) => Color.FromRgb(
            (byte)(baseline * (1 - strength) + color.R * strength),
            (byte)(baseline * (1 - strength) + color.G * strength),
            (byte)(baseline * (1 - strength) + color.B * strength));
        var resources = System.Windows.Application.Current.Resources;
        resources["Accent"] = new SolidColorBrush(Tint(255, .48));
        resources["AccentSurface"] = new SolidColorBrush(Tint(21, .21));
        resources["AccentSelection"] = new SolidColorBrush(Tint(23, .15));
        resources["AccentTrack"] = new SolidColorBrush(Tint(27, .30));
        resources["AccentMuted"] = new SolidColorBrush(Tint(63, .40));
        resources["AccentStrong"] = new SolidColorBrush(Tint(155, .70));
        EyeGlow.Color = color;
        var glow = Tint(14, .24);
        ThemeBackdrop.Background = new RadialGradientBrush(glow, Color.FromRgb(13, 13, 18))
        {
            Center = new System.Windows.Point(.25, .2),
            GradientOrigin = new System.Windows.Point(.23, .05),
            RadiusX = .85,
            RadiusY = 1.15
        };
    }

    private void UpdateCollapseTimer()
    {
        outsideSince = null;
        if (ExpandedView && Options.AutoCollapseSeconds is 3 or 5 or 7)
        {
            mouseDown = MousePressed();
            collapseTimer.Start();
        }
        else
            collapseTimer.Stop();
    }

    private static bool MousePressed() =>
        GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || GetAsyncKeyState(4) < 0;

    private void CheckOutsideClick()
    {
        var pressed = MousePressed();
        if (Shell.IsMouseOver || voiceActive || draggingImage || converting)
            outsideSince = null;
        else if (pressed && !mouseDown)
            outsideSince ??= Environment.TickCount64;
        mouseDown = pressed;

        if (outsideSince is long start && Environment.TickCount64 - start >= Options.AutoCollapseSeconds * 1000L)
            SetPage(IslandPage.Compact);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}

