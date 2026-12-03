using System.Windows.Automation.Peers;
using System.Windows.Controls;
using MhwModManager.Core;

namespace MhwModManager.App;

public sealed class WorkspaceNavigationTabs : TabControl
{
    protected override AutomationPeer OnCreateAutomationPeer()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return new NavigationAutomationPeer(this);
    }

    private sealed class NavigationAutomationPeer(WorkspaceNavigationTabs owner) : TabControlAutomationPeer(owner)
    {
        protected override List<AutomationPeer>? GetChildrenCore()
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            var children = base.GetChildrenCore();
            // TabControl exposes tab items and selected content, but omits controls in the navigation template.
            if (owner.Template?.FindName("PART_NavigationSplitter", owner) is GridSplitter splitter &&
                UIElementAutomationPeer.CreatePeerForElement(splitter) is { } peer)
            {
                (children ??= []).Add(peer);
            }
            return children;
        }
    }
}
