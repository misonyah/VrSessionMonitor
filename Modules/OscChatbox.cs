#if INCLUDE_OSC
using System.Net;
using LucHeart.CoreOSC;
using VrSessionMonitor.Logging;
using VrSessionMonitor.Modules.ModuleSystem;

namespace VrSessionMonitor.Modules;

/// <summary>Sends a VRChat chatbox line over OSC: <c>/chatbox/input [text, true, false]</c>
/// (show immediately, no notification sound) to VRChat's conventional receive port 9000, the same
/// transport <see cref="VrChatGroupAutomationMonitor"/> uses. Fail-soft: a send error is logged,
/// never thrown.</summary>
public sealed class OscChatbox : IChatbox
{
    private readonly OscSender _osc = new(new IPEndPoint(IPAddress.Loopback, 9000));

    public void Send(string text)
    {
        try
        {
            _osc.SendAsync(new OscMessage("/chatbox/input", new object[] { text, true, false })).GetAwaiter().GetResult();
        }
        catch (System.Exception ex)
        {
            Log.Debug("FrameFloor", $"Chatbox send failed: {ex.Message}");
        }
    }
}
#endif
