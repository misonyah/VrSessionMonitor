using VrSessionMonitor.Config;
using VrSessionMonitor.Modules.ModuleSystem;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>The "Steam Frame" settings tab: the measured floor fix (the FrameFloor part). Moved here
/// from the Audio tab, where it only lived because that tab was the last one built.</summary>
internal static class FrameSettingsTab
{
    internal static Control Build(MonitorConfig config, ModuleSettingsHost host)
    {
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, Padding = new Padding(10), WrapContents = false, AutoScroll = true };

        layout.Controls.Add(new Label
        {
            Text = "Steam Frame floor (OSC buttons)",
            AutoSize = true,
            Font = new Font(Control.DefaultFont, FontStyle.Bold),
            Margin = new Padding(3, 0, 3, 2),
        });
        layout.Controls.Add(new Label
        {
            Text = "Enable the \"FrameFloor\" part on the Frame profile (Headsets tab). Then an avatar "
                   + "button sets the floor: lay a controller on the ground and press (probe), or stand "
                   + "upright and press (uses your learned height). Nothing is automatic. Takes effect on restart.",
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(3, 0, 3, 6),
        });
        layout.Controls.Add(host.TextRow("Probe button parameter", config.FrameFloor.ProbeParam,
            v => { config.FrameFloor.ProbeParam = v.Trim(); host.SaveConfig(); }));
        layout.Controls.Add(host.TextRow("Standing button parameter", config.FrameFloor.StandingParam,
            v => { config.FrameFloor.StandingParam = v.Trim(); host.SaveConfig(); }));

        var eyeRow = new FlowLayoutPanel { AutoSize = true };
        eyeRow.Controls.Add(new Label { Text = "Learned eye-height:", AutoSize = true, Width = 170, Margin = new Padding(3, 6, 3, 3) });
        var eyeLabel = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
        void RefreshEyeHeight() => eyeLabel.Text = config.FrameFloor.LearnedEyeHeightMeters > 0
            ? config.FrameFloor.LearnedEyeHeightMeters.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " m"
            : "(not set — do a floor probe)";
        RefreshEyeHeight();
        eyeRow.Controls.Add(eyeLabel);
        var clearEye = new Button { Text = "Clear", AutoSize = true, Margin = new Padding(8, 2, 3, 3) };
        clearEye.Click += (_, _) => { config.FrameFloor.LearnedEyeHeightMeters = 0; host.SaveConfig(); RefreshEyeHeight(); };
        eyeRow.Controls.Add(clearEye);
        layout.Controls.Add(eyeRow);

        var floorChatbox = new CheckBox { Text = "Confirm floor changes in the VRChat chatbox", Checked = config.FrameFloor.ChatboxFeedback, AutoSize = true, Margin = new Padding(3, 4, 3, 3) };
        floorChatbox.CheckedChanged += (_, _) => { config.FrameFloor.ChatboxFeedback = floorChatbox.Checked; host.SaveConfig(); };
        layout.Controls.Add(floorChatbox);

        return layout;
    }
}
