using VrSessionMonitor.Modules.ModuleSystem;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>Chatbox for a build without OSC: there is no OSC listener to trigger the floor fix
/// either, so nothing ever reaches it. Keeps the floor service free of null checks.</summary>
internal sealed class NullChatbox : IChatbox
{
    public static readonly NullChatbox Instance = new();
    private NullChatbox() { }
    public void Send(string text) { }
}
