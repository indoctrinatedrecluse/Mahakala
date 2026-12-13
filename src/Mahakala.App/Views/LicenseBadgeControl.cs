using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class LicenseBadgeControl : Border
{
    private readonly TextBlock _label;

    public LicenseBadgeControl()
    {
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(8, 2);
        BorderThickness = new Thickness(1);
        VerticalAlignment = VerticalAlignment.Center;

        _label = new TextBlock
        {
            FontSize = 10,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Child = _label;
    }

    public void Update(LicenseSnapshot snapshot)
    {
        switch (snapshot.Tier)
        {
            case LicenseTier.Admin:
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    [
                        new GradientStop(Color.Parse("#3B2414"), 0),
                        new GradientStop(Color.Parse("#2B1717"), 1)
                    ]
                };
                BorderBrush = new SolidColorBrush(Color.Parse("#F1D08A"));
                _label.Foreground = new SolidColorBrush(Color.Parse("#F5D793"));
                _label.Text = "♛ ADMIN";
                break;

            case LicenseTier.Dev:
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    [
                        new GradientStop(Color.Parse("#19283D"), 0),
                        new GradientStop(Color.Parse("#1D3849"), 1)
                    ]
                };
                BorderBrush = new SolidColorBrush(Color.Parse("#56B6C2"));
                _label.Foreground = new SolidColorBrush(Color.Parse("#7CE0EC"));
                _label.Text = "✦ DEV";
                break;

            case LicenseTier.User:
                Background = new SolidColorBrush(Color.Parse("#183026"));
                BorderBrush = new SolidColorBrush(Color.Parse("#73C991"));
                _label.Foreground = new SolidColorBrush(Color.Parse("#8BE0A8"));
                _label.Text = "◆ USER";
                break;

            default:
                Background = new SolidColorBrush(Color.Parse("#22252D"));
                BorderBrush = new SolidColorBrush(Color.Parse(snapshot.IsLockedOut ? "#F14C4C" : "#6F5A33"));
                _label.Foreground = new SolidColorBrush(Color.Parse(snapshot.IsLockedOut ? "#F14C4C" : "#C9B182"));
                _label.Text = snapshot.IsLockedOut ? "TRIAL EXPIRED" : $"TRIAL · {snapshot.DaysRemaining}D";
                break;
        }
    }
}
