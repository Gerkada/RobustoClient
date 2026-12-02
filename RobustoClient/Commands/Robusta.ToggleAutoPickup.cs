using Content.Shared.Administration;
using Robust.Shared.Console;
using RobustoClient.UI.ImGui;

namespace RobustoClient.Commands;

[AnyCommand]
public class ToggleAutoPickupCommand : IConsoleCommand
{
    public string Command => "robusta.auto_pickup.toggle";
    public string Description => "Toggles auto pickup on or off";
    public string Help => "robusta.auto_pickup.toggle";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        RobustaConfig.AutoPickup.Enabled = !RobustaConfig.AutoPickup.Enabled;
        RobustaConfig.Save();

        QuickFeedback.Toggle("Auto Pickup", RobustaConfig.AutoPickup.Enabled);
        shell.WriteLine($"[Robusta] Auto pickup {(RobustaConfig.AutoPickup.Enabled ? "enabled" : "disabled")}.");
    }
}
