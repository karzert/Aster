using Microsoft.Terminal.Control;
using Windows.System;

namespace Aster;

internal sealed partial class AppKeyBindings : IKeyBindings
{
    public bool TryKeyChord(KeyChord key) => Main.Shortcut((VirtualKey)key.Vkey, key.Modifiers);
    public bool IsKeyChordExplicitlyUnbound(KeyChord key) => false;
}
