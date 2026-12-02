namespace VrSessionMonitor.Modules.ModuleSystem;

/// <summary>Sends a VRChat in-headset chatbox line. Core-owned so modules can take one without
/// depending on the OSC packages; the implementation (<c>OscChatbox</c>) only exists in OSC builds.</summary>
public interface IChatbox
{
    void Send(string text);
}
