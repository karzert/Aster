using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using WinRT;

namespace Aster;

public sealed partial class MainWindow
{
    readonly SystemBackdropConfiguration acrylicState = new();
    DesktopAcrylicController? acrylic;

    internal bool UseTabAcrylic(bool enabled)
    {
        if (!enabled || !DesktopAcrylicController.IsSupported())
        {
            acrylic?.Dispose();
            acrylic = null;
            return false;
        }

        if (acrylic == null)
        {
            SystemBackdrop = null;
            var controller = new DesktopAcrylicController();
            try
            {
                controller.SetSystemBackdropConfiguration(acrylicState);
                if (!controller.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>()))
                    return false;
                acrylic = controller;
            }
            finally
            {
                if (acrylic == null) controller.Dispose();
            }
        }
        return true;
    }

    internal void ApplyTabAcrylic()
    {
        if (acrylic == null) return;
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        acrylicState.Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        var tint = Ink(dark ? 0x262626u : 0xF3F3F3u).Color;
        acrylic.FallbackColor = tint;
        acrylic.TintColor = tint;
        SetTabTransparency(Options.TabBarTransparency);
    }

    internal void SetTabTransparency(int percent)
    {
        if (acrylic == null) return;
        float opacity = (100 - percent) / 100f;
        acrylic.TintOpacity = opacity;
        // Match the tab row luminance of Windows Terminal at 50% tint.
        acrylic.LuminosityOpacity = Math.Min(1f, opacity * 1.08f);
    }
}
