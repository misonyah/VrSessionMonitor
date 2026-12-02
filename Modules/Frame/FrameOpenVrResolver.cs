namespace VrSessionMonitor.Modules.Frame;

/// <summary>
/// Points the vendored Valve.VR P/Invokes (<c>DllImport("openvr_api")</c>) at SteamVR's own
/// openvr_api.dll by absolute path. A plain <c>LoadLibrary</c> of the full path does NOT satisfy
/// .NET's bare-name import resolution, so without this an OpenVR child throws DllNotFoundException
/// unless openvr_api.dll happens to sit next to the exe. Lives in the Frame module because the
/// vendored binding does: only the Frame's child processes (playspace mover, floor measure) use it.
/// </summary>
internal static class FrameOpenVrResolver
{
    private static bool _hooked;

    /// <summary>Call once, before the first OpenVR call. Idempotent (SetDllImportResolver may be
    /// registered only once per assembly per process).</summary>
    internal static void Hook(string dllPath)
    {
        lock (OpenVrNativeGate.Lock)
        {
            if (_hooked || string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath)) return;
            System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(
                typeof(Valve.VR.OpenVR).Assembly, (name, _, _) =>
                    string.Equals(name, "openvr_api", System.StringComparison.OrdinalIgnoreCase)
                    && System.Runtime.InteropServices.NativeLibrary.TryLoad(dllPath, out var handle)
                        ? handle : System.IntPtr.Zero);
            _hooked = true;
        }
    }
}
